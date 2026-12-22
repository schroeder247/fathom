// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What the core measures.</b> One <see cref="Meter"/>, <c>Fathom.Snmp.Core</c>: how long each operation on a target
/// takes, failures among them, its retransmits, the requests waiting now, and the agents' usmStats. From the host's
/// <see cref="IMeterFactory"/> when there is one, so a test's collector and an application's exporter each see only their
/// own container's numbers; on the package's own meter otherwise, so a bare <c>new SnmpEngine()</c> reports too. Polly's
/// <c>resilience.polly.*</c> instruments sit beside these for the breaker and the deadline; the tree's own are the
/// environment's meter, <c>Fathom.Snmp.Environment</c>.
/// </summary>
public sealed class FathomMetrics
{
    /// <summary>The meter's name.</summary>
    public const string MeterName = "Fathom.Snmp.Core";

    private readonly Histogram<double> _operations;
    private readonly Counter<long> _retransmits;
    private readonly Histogram<double> _served;
    private readonly Counter<long> _refused;
    private readonly Counter<long> _notificationsSent;
    private readonly Counter<long> _notificationsReceived;
    private readonly Counter<long> _notificationsDropped;
    private readonly Histogram<double> _sessionSetups;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Transport, string Role), int> _sessions = new();
    private int _active;

    // What a part no container made measures on. A MIB import is a static verb, called from a shell as often as from a
    // host, so its one instrument is here and nowhere else.
    private static readonly Meter Shared = new(FathomTelemetry.MeterOf<FathomMetrics>());

    /// <summary>What a channel or an engine given no metrics measures on, made when the first of them is: a host's own process never makes it.</summary>
    internal static FathomMetrics Unhosted => Bare.Metrics;

    private static class Bare
    {
        public static readonly FathomMetrics Metrics = new();
    }

    /// <summary>How long a MIB import took.</summary>
    internal static Histogram<double> MibImportDuration { get; } = Shared.CreateHistogram(
        FathomTelemetryNames.MibImportDuration, unit: "s", description: "How long reading and resolving a set of MIB modules took.", advice: FathomTelemetry.Seconds);

    // The v3 engines an operator can be told about. Registered by the agent host as each is composed, read at
    // collection -- an engine is long-lived and there are few of them, so a dictionary keyed by agent name is
    // both the identity and the tag.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, UsmEngine> _engines = new(StringComparer.Ordinal);

    /// <summary>The instruments, on a meter from the host's factory or on the package's own.</summary>
    /// <param name="meters">The host's factory; the package's own meter when <see langword="null"/>.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a meter from IMeterFactory is the factory's to dispose, with the container -- the documented contract of the factory")]
    public FathomMetrics(IMeterFactory? meters = null)
    {
        Meter meter = meters?.Create(FathomTelemetry.MeterOf<FathomMetrics>()) ?? Shared;
        _operations = meter.CreateHistogram(FathomTelemetryNames.ClientOperationDuration, unit: "s", description: "How long an SNMP operation on a target took, its retransmits included.", advice: FathomTelemetry.Seconds);
        _retransmits = meter.CreateCounter<long>(FathomTelemetryNames.ClientRetransmits, unit: "{request}", description: "Requests sent again because a target did not answer.");
        meter.CreateObservableUpDownCounter(FathomTelemetryNames.ClientActiveRequests, () => Volatile.Read(ref _active), unit: "{request}", description: "Requests waiting for their answer, or for a permit to be sent.");
        _served = meter.CreateHistogram(FathomTelemetryNames.ServerOperationDuration, unit: "s", description: "How long an agent took to answer a request.", advice: FathomTelemetry.Seconds);
        _refused = meter.CreateCounter<long>(FathomTelemetryNames.ServerRejected, unit: "{message}", description: "Messages a listener or a receiver did not take, by why.");
        _notificationsSent = meter.CreateCounter<long>(FathomTelemetryNames.NotificationSent, unit: "{notification}", description: "Traps and informs sent.");
        _notificationsReceived = meter.CreateCounter<long>(FathomTelemetryNames.NotificationReceived, unit: "{notification}", description: "Traps and informs received.");
        _notificationsDropped = meter.CreateCounter<long>(FathomTelemetryNames.NotificationDropped, unit: "{notification}", description: "Notifications received and lost to a full buffer.");
        _sessionSetups = meter.CreateHistogram(FathomTelemetryNames.SessionSetupDuration, unit: "s", description: "How long setting up a TCP, TLS or DTLS session took.", advice: FathomTelemetry.Seconds);
        meter.CreateObservableUpDownCounter(FathomTelemetryNames.SessionActive, SessionsNow, unit: "{session}", description: "TCP, TLS and DTLS sessions open now.");
        // The host's own count of UDP datagrams it could not deliver -- a receive buffer that overflowed, a
        // port nobody listened on -- read at collection from the platform's statistics: the number that says
        // whether the kernel is dropping what the sockets were sized for.
        meter.CreateObservableGauge(FathomTelemetryNames.HostUdpUndelivered, HostUdpUndelivered, unit: "{datagram}", description: "UDP datagrams the host received and could not deliver, both families, since boot.");

        // usmStats (RFC 3414 §5) and snmpEngineBoots. Observable rather than pushed: the engine already holds
        // the authoritative counts and an observer samples them, so nothing has to be mirrored. Both are
        // monotonic, hence counters -- a collector derives the rate from successive absolute readings.
        meter.CreateObservableCounter(FathomTelemetryNames.UsmStats, UsmStatistics, unit: "{message}", description: "usmStats counters (RFC 3414 §5), by agent and counter.");
        meter.CreateObservableCounter(FathomTelemetryNames.EngineBoots, EngineBoots, unit: "{boot}", description: "snmpEngineBoots as this engine last persisted it, by agent.");
    }

    /// <summary>
    /// Report this agent's v3 engine to the meter. Called as each agent is composed; an engine that is never
    /// registered is simply never reported, which is what an agent with no USM users should look like.
    /// </summary>
    /// <param name="agent">The agent's name, which becomes the tag.</param>
    /// <param name="engine">The engine holding the counts.</param>
    public void Observe(string agent, UsmEngine engine)
    {
        ArgumentException.ThrowIfNullOrEmpty(agent);
        ArgumentNullException.ThrowIfNull(engine);
        _engines[agent] = engine;
    }

    private IEnumerable<Measurement<long>> UsmStatistics() =>
        from entry in _engines
        from counter in entry.Value.Stats
        select new Measurement<long>(counter.Value,
            new KeyValuePair<string, object?>(FathomTelemetryNames.TagAgent, entry.Key),
            new KeyValuePair<string, object?>(FathomTelemetryNames.TagUsmCounter, UsmStats.NameOf(counter.Key) ?? counter.Key.ToString()));

    private IEnumerable<Measurement<long>> EngineBoots() =>
        from entry in _engines
        select new Measurement<long>(entry.Value.EngineBoots, new KeyValuePair<string, object?>(FathomTelemetryNames.TagAgent, entry.Key));

    private static long HostUdpUndelivered()
    {
        if (OperatingSystem.IsAndroid()) return 0;
        try
        {
            System.Net.NetworkInformation.IPGlobalProperties host = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties();
            System.Net.NetworkInformation.UdpStatistics v4 = host.GetUdpIPv4Statistics();
            long undelivered = v4.IncomingDatagramsDiscarded + v4.IncomingDatagramsWithErrors;
            if (System.Net.Sockets.Socket.OSSupportsIPv6)
            {
                System.Net.NetworkInformation.UdpStatistics v6 = host.GetUdpIPv6Statistics();
                undelivered += v6.IncomingDatagramsDiscarded + v6.IncomingDatagramsWithErrors;
            }

            return undelivered;
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            return 0;                                                                     // a platform that does not count: nothing to say
        }
    }

    /// <summary>
    /// Whether the client's instruments name the agent (<see cref="FathomTelemetryNames.TagServerAddress"/> and its port):
    /// the configuration's <c>Telemetry:PerDevice</c>, followed live by the container that made this. Off by default.
    /// </summary>
    public bool PerDevice { get; set; }

    /// <summary>Whether anything collects an operation's duration.</summary>
    internal bool Measuring => _operations.Enabled;

    /// <summary>An operation ended, answered or failed.</summary>
    internal void Operated(string span, SnmpTarget target, string? transport, TimeSpan took, Exception? failure = null)
    {
        if (!_operations.Enabled) return;
        TagList tags = Carried(span["SNMP ".Length..], target.Version, transport);
        Named(ref tags, target);
        if (failure is not null) tags.Add(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure));
        _operations.Record(took.TotalSeconds, tags);
    }

    /// <summary>A request was sent again.</summary>
    /// <param name="target">Which target did not answer.</param>
    internal void Retransmitted(SnmpTarget target)
    {
        var tags = new TagList();
        Named(ref tags, target);
        _retransmits.Add(1, tags);
    }

    /// <summary>A request is out, until disposed.</summary>
    internal ActiveRequest Requesting()
    {
        Interlocked.Increment(ref _active);
        return new ActiveRequest(this);
    }

    /// <summary>An agent answered a request, or failed to.</summary>
    internal void Served(string span, SnmpVersion version, string transport, TimeSpan took, string? error)
    {
        if (!_served.Enabled) return;
        TagList tags = Carried(span["SNMP ".Length..], version, transport);
        if (error is not null) tags.Add(FathomTelemetryNames.TagErrorType, error);
        _served.Record(took.TotalSeconds, tags);
    }

    /// <summary>A message was not taken.</summary>
    internal void Refused(string transport, string reason)
        => _refused.Add(1, new(FathomTelemetryNames.TagNetworkTransport, transport), new(FathomTelemetryNames.TagErrorType, reason));

    /// <summary>A notification was sent, or was not.</summary>
    internal void NotificationSent(bool inform, SnmpVersion version, string? transport, SnmpTarget target, string? error)
    {
        TagList tags = Carried(inform ? "inform" : "trap", version, transport);
        Named(ref tags, target);
        if (error is not null) tags.Add(FathomTelemetryNames.TagErrorType, error);
        _notificationsSent.Add(1, tags);
    }

    /// <summary>A notification arrived.</summary>
    internal void NotificationReceived(bool inform, SnmpVersion version, string transport)
    {
        TagList tags = Carried(inform ? "inform" : "trap", version, transport);
        _notificationsReceived.Add(1, tags);
    }

    /// <summary>A notification that had arrived was discarded by its buffer's policy.</summary>
    internal void NotificationDropped() => _notificationsDropped.Add(1);

    /// <summary>A session was set up, or could not be.</summary>
    internal void SessionSetUp(string transport, string role, TimeSpan took, Exception? failure = null)
    {
        var tags = new TagList { { FathomTelemetryNames.TagSessionTransport, transport }, { FathomTelemetryNames.TagSessionRole, role } };
        if (failure is not null) tags.Add(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure));
        _sessionSetups.Record(took.TotalSeconds, tags);
    }

    /// <summary>One session more, or fewer.</summary>
    internal void SessionsOpen(string transport, string role, int change)
        => _sessions.AddOrUpdate((transport, role), static (_, by) => by, static (_, open, by) => open + by, change);

    private IEnumerable<Measurement<int>> SessionsNow() =>
        from entry in _sessions
        select new Measurement<int>(entry.Value, new(FathomTelemetryNames.TagSessionTransport, entry.Key.Transport), new(FathomTelemetryNames.TagSessionRole, entry.Key.Role));

    private static TagList Carried(string operation, SnmpVersion version, string? transport)
    {
        var tags = new TagList { { FathomTelemetryNames.TagOperation, operation }, { FathomTelemetryNames.TagVersion, VersionOf(version) } };
        if (transport is not null) tags.Add(FathomTelemetryNames.TagNetworkTransport, transport);
        return tags;
    }

    private void Named(ref TagList tags, SnmpTarget target)
    {
        if (!PerDevice) return;
        tags.Add(FathomTelemetryNames.TagServerAddress, target.ResolvedEndPoint.Address.ToString());
        tags.Add(FathomTelemetryNames.TagServerPort, target.ResolvedEndPoint.Port);
    }

    /// <summary>A version as its RFCs write it.</summary>
    internal static string VersionOf(SnmpVersion version) => version switch { SnmpVersion.V1 => "1", SnmpVersion.V2c => "2c", _ => "3" };

    /// <summary>One request waiting, no longer when disposed.</summary>
    internal readonly struct ActiveRequest(FathomMetrics metrics) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref metrics._active);
    }
}
