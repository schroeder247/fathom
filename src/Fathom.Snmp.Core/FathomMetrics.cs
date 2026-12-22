// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.Metrics;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What the core measures.</b> One <see cref="Meter"/>, <c>Fathom.Snmp.Core</c>, from the host's
/// <see cref="IMeterFactory"/> — so a test's collector and an application's exporter each see only their own
/// container's numbers — with instruments named the OpenTelemetry way: the exchange's retransmits by target, the
/// agents' usmStats, and the substrate's pending exchanges read at collection. Polly's <c>resilience.polly.*</c>
/// instruments sit beside these for the breaker and the deadline; the tree's own are the environment's meter,
/// <c>Fathom.Snmp.Environment</c>.
/// </summary>
public sealed class FathomMetrics
{
    /// <summary>The meter's name.</summary>
    public const string MeterName = "Fathom.Snmp.Core";

    private readonly Counter<long> _retransmits;
    private readonly Counter<long> _reads;
    private readonly Meter _meter;
    private int _pending;

    // What a part no container made measures on. A MIB import is a static verb, called from a shell as often as from a
    // host, so its one instrument is here and nowhere else.
    private static readonly Meter Shared = new(FathomTelemetry.MeterOf<FathomMetrics>());

    /// <summary>How long a MIB import took.</summary>
    internal static Histogram<double> MibImportDuration { get; } = Shared.CreateHistogram(
        FathomTelemetryNames.MibImportDuration, unit: "s", description: "How long reading and resolving a set of MIB modules took.", advice: FathomTelemetry.Seconds);

    // The v3 engines an operator can be told about. Registered by the agent host as each is composed, read at
    // collection -- an engine is long-lived and there are few of them, so a dictionary keyed by agent name is
    // both the identity and the tag.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, UsmEngine> _engines = new(StringComparer.Ordinal);

    /// <summary>The instruments, on a meter from the host's factory.</summary>
    /// <param name="meters">The host's factory.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a meter from IMeterFactory is the factory's to dispose, with the container -- the documented contract of the factory")]
    public FathomMetrics(IMeterFactory meters)
    {
        ArgumentNullException.ThrowIfNull(meters);
        Meter meter = _meter = meters.Create(FathomTelemetry.MeterOf<FathomMetrics>());
        _reads = meter.CreateCounter<long>(FathomTelemetryNames.Reads, unit: "{pdu}", description: "PDUs sent to a target, by target and operation.");
        _retransmits = meter.CreateCounter<long>(FathomTelemetryNames.ExchangeRetransmits, unit: "{datagram}", description: "Datagrams re-sent because a target did not answer, by target.");
        // The host's own count of UDP datagrams it could not deliver -- a receive buffer that overflowed, a
        // port nobody listened on -- read at collection from the platform's statistics: the number that says
        // whether the kernel is dropping what the sockets were sized for.
        meter.CreateObservableGauge(FathomTelemetryNames.HostUdpUndelivered, HostUdpUndelivered, unit: "{datagram}", description: "UDP datagrams the host received and could not deliver, both families, since boot.");

        // usmStats (RFC 3414 §5) and snmpEngineBoots. Observable rather than pushed: the engine already holds
        // the authoritative counts and an observer samples them, so nothing has to be mirrored. Both are
        // monotonic, hence counters -- a collector derives the rate from successive absolute readings.
        meter.CreateObservableCounter(FathomTelemetryNames.UsmStats, UsmStatistics, unit: "{message}", description: "usmStats counters (RFC 3414 §5), by agent and counter.");
        meter.CreateObservableCounter(FathomTelemetryNames.UsmEngineBoots, EngineBoots, unit: "{boot}", description: "snmpEngineBoots as this engine last persisted it, by agent.");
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

    /// <summary>A PDU was sent.</summary>
    /// <param name="target">To which target.</param>
    /// <param name="operation">Which operation.</param>
    public void Read(string target, string operation)
        => _reads.Add(1, new KeyValuePair<string, object?>(FathomTelemetryNames.TagTarget, target), new KeyValuePair<string, object?>(FathomTelemetryNames.TagOperation, operation));

    /// <summary>The exchanges outstanding on the substrate, read when an exporter collects. Once per meter.</summary>
    /// <param name="count">How many exchanges are in flight.</param>
    public void Pending(Func<int> count)
    {
        ArgumentNullException.ThrowIfNull(count);
        if (Interlocked.Exchange(ref _pending, 1) == 0)
            _meter.CreateObservableGauge(FathomTelemetryNames.ExchangePending, count, unit: "{exchange}", description: "Exchanges outstanding on the substrate right now.");
    }

    /// <summary>A datagram was re-sent.</summary>
    /// <param name="target">Which target did not answer.</param>
    public void Retransmitted(string target) => _retransmits.Add(1, new KeyValuePair<string, object?>(FathomTelemetryNames.TagTarget, target));
}
