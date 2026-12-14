// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.Metrics;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What the SDK measures.</b> One <see cref="Meter"/>, <c>Fathom.Snmp.Core</c>, from the host's
/// <see cref="IMeterFactory"/> — so a test's collector and an application's exporter each see only their own
/// container's numbers — with instruments named the OpenTelemetry way and tagged by the tree's own names:
/// a poll's ticks, failures and duration by node; the exchange's retransmits by target; and two gauges read
/// at collection over what stands, the environment's targets and the substrate's pending exchanges. Polly's
/// <c>resilience.polly.*</c> instruments sit beside these for the breaker and the deadline.
/// </summary>
public sealed class FathomMetrics
{
    /// <summary>The meter's name.</summary>
    public const string MeterName = "Fathom.Snmp.Core";

    private readonly Counter<long> _ticks;
    private readonly Counter<long> _failed;
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _retransmits;
    private readonly Counter<long> _reads;
    private readonly Meter _meter;
    private readonly Microsoft.Extensions.Diagnostics.Buffering.GlobalLogBuffer? _buffer;
    private int _targets, _pending, _readers, _dropped;

    // The v3 engines an operator can be told about. Registered by the agent host as each is composed, read at
    // collection -- an engine is long-lived and there are few of them, so a dictionary keyed by agent name is
    // both the identity and the tag.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, UsmEngine> _engines = new(StringComparer.Ordinal);

    /// <summary>The instruments, on a meter from the host's factory.</summary>
    /// <param name="meters">The host's factory.</param>
    /// <param name="buffer">The host's log buffer, when it has one: a failure flushes it, so the wire trace that led there is emitted.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a meter from IMeterFactory is the factory's to dispose, with the container -- the documented contract of the factory")]
    public FathomMetrics(IMeterFactory meters, Microsoft.Extensions.Diagnostics.Buffering.GlobalLogBuffer? buffer = null)
    {
        ArgumentNullException.ThrowIfNull(meters);
        _buffer = buffer;
        // Versioned, so a collector that sees two releases' instruments in one fleet can tell them apart.
        Meter meter = _meter = meters.Create(new MeterOptions(MeterName) { Version = typeof(FathomMetrics).Assembly.GetName().Version?.ToString() });
        _reads = meter.CreateCounter<long>(FathomTelemetryNames.Reads, unit: "{pdu}", description: "PDUs sent to a target, by target and operation.");
        _ticks = meter.CreateCounter<long>(FathomTelemetryNames.PollTicks, unit: "{tick}", description: "Poll ticks taken, by node.");
        _failed = meter.CreateCounter<long>(FathomTelemetryNames.PollFailed, unit: "{tick}", description: "Poll ticks that failed, by node and error type.");
        // Buckets for what a poll takes: a LAN answer in milliseconds, a WAN one in tens to hundreds, a timeout and
        // its retries in seconds. The SDK's default boundaries are for request latencies in milliseconds and would put
        // every poll, measured in seconds, into the first bucket or two.
        _duration = meter.CreateHistogram<double>(FathomTelemetryNames.PollDuration, unit: "s", description: "How long a poll tick's read took, by node.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30] });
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

    /// <summary>A tick was taken.</summary>
    /// <param name="node">Which node polled.</param>
    /// <param name="seconds">How long its read took.</param>
    public void Ticked(string node, double seconds)
    {
        _ticks.Add(1, new KeyValuePair<string, object?>(FathomTelemetryNames.TagNode, node));
        _duration.Record(seconds, new KeyValuePair<string, object?>(FathomTelemetryNames.TagNode, node));
    }

    /// <summary>A tick failed.</summary>
    /// <param name="node">Which node polled.</param>
    /// <param name="failure">What went wrong; its type is the tag, never its message.</param>
    public void Failed(string node, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        _failed.Add(1, new KeyValuePair<string, object?>(FathomTelemetryNames.TagNode, node), new KeyValuePair<string, object?>(FathomTelemetryNames.TagErrorType, failure.GetType().Name));
        // What the buffer held -- the wire at Trace, say -- is exactly what a failure makes worth reading.
        _buffer?.Flush();
    }

    /// <summary>A PDU was sent.</summary>
    /// <param name="target">To which target.</param>
    /// <param name="operation">Which operation.</param>
    public void Read(string target, string operation)
        => _reads.Add(1, new KeyValuePair<string, object?>(FathomTelemetryNames.TagTarget, target), new KeyValuePair<string, object?>(FathomTelemetryNames.TagOperation, operation));

    /// <summary>The plane's readers, read when an exporter collects. Once per meter.</summary>
    /// <param name="count">How many readers are attached to the plane.</param>
    public void Readers(Func<int> count)
    {
        ArgumentNullException.ThrowIfNull(count);
        if (Interlocked.Exchange(ref _readers, 1) == 0)
            _meter.CreateObservableGauge(FathomTelemetryNames.PlaneReaders, count, unit: "{reader}", description: "Readers attached to the data plane right now.");
    }

    /// <summary>
    /// What the plane's readers dropped because they fell behind, read when an exporter collects: an observable
    /// counter over the plane's own count, so nothing mirrors it. Once per meter.
    /// </summary>
    /// <param name="count">How many samples they have dropped.</param>
    public void Dropped(Func<long> count)
    {
        ArgumentNullException.ThrowIfNull(count);
        if (Interlocked.Exchange(ref _dropped, 1) == 0)
            _meter.CreateObservableCounter(FathomTelemetryNames.PlaneDropped, count, unit: "{sample}", description: "Samples the data plane's readers dropped because they fell behind, the oldest first.");
    }

    /// <summary>
    /// The tree's targets, read when an exporter collects: an observable gauge over what the environment
    /// holds right now, so a discovered target arriving or a configuration losing one changes the number with
    /// nothing counting. Once per meter; a later call is ignored.
    /// </summary>
    /// <param name="count">How many targets the environment holds.</param>
    public void Targets(Func<int> count)
    {
        ArgumentNullException.ThrowIfNull(count);
        if (Interlocked.Exchange(ref _targets, 1) == 0)
            _meter.CreateObservableGauge(FathomTelemetryNames.Targets, count, unit: "{target}", description: "Targets the environment holds right now.");
    }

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
