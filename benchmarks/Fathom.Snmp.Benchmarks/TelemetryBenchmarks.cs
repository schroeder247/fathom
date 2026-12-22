// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using BenchmarkDotNet.Attributes;
using Fathom.Snmp;

namespace Fathom.Benchmarks;

/// <summary>
/// What an operation's telemetry costs, listened to and not: the same GET through a channel over an exchange that
/// answers from memory, so nothing but the SDK's own work is timed. With nobody listening the operation is the channel's
/// own stream and nothing is built for it, so <c>None</c> is the baseline the other rows are read against.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
    Justification = "BenchmarkDotNet ends a benchmark class with its GlobalCleanup, which disposes them")]
public class TelemetryBenchmarks
{
    private static readonly SnmpObjectReference[] Name = [Oid.Parse("1.3.6.1.2.1.1.5.0")];
    private readonly Answering _wire = new();
    private SnmpChannel _channel = null!;
    private ActivityListener? _spans;
    private MeterListener? _metrics;

    /// <summary>Who listens.</summary>
    public enum Listening
    {
        /// <summary>Nobody.</summary>
        None,

        /// <summary>A metrics exporter.</summary>
        Metrics,

        /// <summary>A metrics exporter and one that records every span.</summary>
        MetricsAndSpans,
    }

    /// <summary>Who listens to it.</summary>
    [Params(Listening.None, Listening.Metrics, Listening.MetricsAndSpans)]
    public Listening Listeners { get; set; }

    /// <summary>The channel, and the listeners this row has.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _channel = new SnmpChannel(new SnmpTarget { Name = "bench", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161), Retries = 0 }, _wire, new BerSnmpCodec());
        if (Listeners is Listening.None) return;

        _metrics = new MeterListener { InstrumentPublished = static (instrument, listener) => { if (instrument.Meter.Name == FathomMetrics.MeterName) listener.EnableMeasurementEvents(instrument); } };
        _metrics.SetMeasurementEventCallback<double>(static (_, _, _, _) => { });
        _metrics.Start();
        if (Listeners is Listening.Metrics) return;

        _spans = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == FathomTracing.SourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(_spans);
    }

    /// <summary>The listeners and the channel, disposed.</summary>
    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        _spans?.Dispose();
        _metrics?.Dispose();
        await _channel.DisposeAsync();
    }

    /// <summary>One GET of one instance.</summary>
    [Benchmark]
    public async Task<int> GetAsync() => await _channel.GetAsync(Name).CountAsync();

    // The request handed back as its own answer: the same id and the same binding, as a response.
    private sealed class Answering : ISnmpExchange
    {
        private readonly BerSnmpCodec _codec = new();

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, System.Net.IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            SnmpMessage asked = _codec.Parse(request);
            var reply = new System.Buffers.ArrayBufferWriter<byte>();
            _codec.Encode(asked with { Pdu = asked.Pdu with { Type = PduType.Response, Varbinds = [new Varbind(asked.Pdu.Varbinds[0].Oid, SnmpValue.Integer(1))] } }, reply);
            return ValueTask.FromResult(reply.WrittenMemory);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, System.Net.IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
