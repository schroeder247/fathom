// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What a client operation says of itself</b>: one span and one duration for each thing a caller asked a target for,
/// at every version, failures among them, with the requests it took counted on it rather than spans of their own.
/// </summary>
public sealed class ClientTelemetryTests : IAsyncDisposable
{
    private static readonly ActivitySource Callers = new(nameof(ClientTelemetryTests));
    private static readonly Oid Column = Oid.Parse("1.3.6.1.2.1.2.2.1.10");
    private static readonly Oid Name = Oid.Parse("1.3.6.1.2.1.1.5.0");

    private readonly List<Activity> _stopped = [];
    private readonly ActivityListener _listener;
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly IMeterFactory _meters;
    private readonly FathomMetrics _metrics;
    private readonly MetricCollector<double> _durations;

    public ClientTelemetryTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Fathom.Snmp.Core" or nameof(ClientTelemetryTests),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (_stopped) _stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(_listener);
        _meters = _services.GetRequiredService<IMeterFactory>();
        _metrics = new FathomMetrics(_meters);
        _durations = new MetricCollector<double>(_meters, FathomMetrics.MeterName, FathomTelemetryNames.ClientOperationDuration);
    }

    public async ValueTask DisposeAsync()
    {
        _durations.Dispose();
        _listener.Dispose();
        await _services.DisposeAsync();
    }

    // Every test in the process is heard, so a test's spans are the ones in its own trace.
    private Activity[] Trace(Activity caller)
    {
        lock (_stopped) return [.. _stopped.Where(a => a.TraceId == caller.TraceId && a != caller)];
    }

    private static SnmpVariableSet Device(int rows = 0) => SnmpVariableSet.From(
        [new Varbind(Name, SnmpValue.OctetString("core-1")), .. Enumerable.Range(1, rows).Select(i => new Varbind(Column.Append((uint)i), SnmpValue.Counter32((uint)i)))], SnmpMib.Default);

    // Refuses the first so many requests, then hands each to an agent; advances the clock by what an answer takes.
    private sealed class Wire(ISnmpExchange inner, int silent = 0, Action? answering = null) : ISnmpExchange
    {
        private int _left = silent;

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            answering?.Invoke();
            return Interlocked.Decrement(ref _left) >= 0
                ? throw new SnmpUnreachableException("silent")
                : inner.ExchangeAsync(request, requestId, target, timeout, cancellationToken);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => inner.SendAsync(datagram, target, cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>
    /// A walk of many pages is one operation with its round trips counted, and a GET inside one -- the instance a walk falls
    /// back to -- is not another. The tags are those a sampler and a dashboard need, and the agent is on the span alone.
    /// </summary>
    [Fact]
    public async Task Each_operation_is_one_span_and_one_duration_whatever_it_took()
    {
        await using ISnmpListener device = Device(rows: 200).Serve();
        await using var engine = new SnmpEngine(metrics: _metrics);
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint });
        using Activity caller = Callers.StartActivity("caller")!;

        Assert.Single(await channel.GetAsync([Name]).ToListAsync());
        Assert.Equal(200, await channel.WalkAsync(Column).CountAsync());
        Assert.Single(await channel.WalkAsync(Name).ToListAsync());                          // an instance: a walk that ends in a GET
        Assert.Single(await channel.GetNextAsync([Column]).ToListAsync());
        Assert.NotEmpty(await channel.GetBulkAsync([Column], nonRepeaters: 0, maxRepetitions: 5).ToListAsync());

        Activity[] spans = Trace(caller);
        Assert.Equal(["SNMP get", "SNMP walk", "SNMP walk", "SNMP get_next", "SNMP get_bulk"], spans.Select(a => a.OperationName));
        Assert.All(spans, span =>
        {
            Assert.Equal(caller.SpanId, span.ParentSpanId);
            Assert.Equal(ActivityKind.Client, span.Kind);
            Assert.Equal("core-1", span.GetTagItem(FathomTelemetryNames.TagTarget));
            Assert.Equal("127.0.0.1", span.GetTagItem(FathomTelemetryNames.TagServerAddress));
            Assert.Equal(device.EndPoint.Port, span.GetTagItem(FathomTelemetryNames.TagServerPort));
            Assert.Equal("2c", span.GetTagItem(FathomTelemetryNames.TagVersion));
            Assert.Equal("udp", span.GetTagItem(FathomTelemetryNames.TagNetworkTransport));
            Assert.Equal(ActivityStatusCode.Unset, span.Status);
        });
        Assert.Equal(1, spans[0].GetTagItem(FathomTelemetryNames.TagRequests));
        Assert.True((int)spans[1].GetTagItem(FathomTelemetryNames.TagRequests)! > 1);

        IReadOnlyList<CollectedMeasurement<double>> durations = _durations.GetMeasurementSnapshot();
        Assert.Equal(["get", "walk", "walk", "get_next", "get_bulk"], durations.Select(m => m.Tags[FathomTelemetryNames.TagOperation]));
        Assert.All(durations, m => Assert.Equal(["network.transport", "snmp.operation", "snmp.version"], m.Tags.Keys.Order(StringComparer.Ordinal)));
    }

    /// <summary>v3 is measured as v2c is, and learning the agent's engine is a span beneath the first operation that needed it.</summary>
    [Fact]
    public async Task A_v3_operation_is_measured_too_and_its_discovery_is_beneath_it()
    {
        UsmUser ops = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));
        await using ISnmpListener device = new UdpSnmpListener(new SnmpAgent(Device()), new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(SnmpEngineIdentity.Create(99999).EngineId.ToArray(), [ops], engineBoots: 1));
        await using var engine = new SnmpEngine(metrics: _metrics);
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Version = SnmpVersion.V3, User = ops });
        using Activity caller = Callers.StartActivity("caller")!;

        Assert.Single(await channel.GetAsync([Name]).ToListAsync());
        Assert.Single(await channel.GetAsync([Name]).ToListAsync());

        Activity[] spans = Trace(caller);
        Assert.Equal(["SNMP discover", "SNMP get", "SNMP get"], spans.Select(a => a.OperationName));
        Assert.Equal(spans[1].SpanId, spans[0].ParentSpanId);
        Assert.All(_durations.GetMeasurementSnapshot(), m => Assert.Equal("3", m.Tags[FathomTelemetryNames.TagVersion]));
        Assert.Equal(["discover", "get", "get"], _durations.GetMeasurementSnapshot().Select(m => m.Tags[FathomTelemetryNames.TagOperation]));
        // Nothing of the user or its keys is written anywhere.
        Assert.DoesNotContain(spans.SelectMany(a => a.TagObjects), tag => tag.Value is string text && text.Contains("ops", StringComparison.Ordinal));
    }

    /// <summary>A request sent again is an event on the operation it belongs to and one more on the counter; the operation that answers after it succeeded.</summary>
    [Fact]
    public async Task A_retransmit_is_an_event_on_the_operation_not_a_span()
    {
        using var retransmits = new MetricCollector<long>(_meters, FathomMetrics.MeterName, FathomTelemetryNames.ClientRetransmits);
        await using ISnmpListener device = Device().Serve();
        await using var wire = new Wire(new UdpSnmpExchange(), silent: 2);
        await using var engine = new SnmpEngine(wire, metrics: _metrics);
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Retries = 3 });
        using Activity caller = Callers.StartActivity("caller")!;

        Assert.Single(await channel.GetAsync([Name]).ToListAsync());

        Activity get = Assert.Single(Trace(caller));
        Assert.Equal([1, 2], get.Events.Where(e => e.Name == FathomTelemetryNames.EventRetransmit).Select(e => e.Tags.Single().Value));
        Assert.Equal(1, get.GetTagItem(FathomTelemetryNames.TagRequests));
        Assert.Equal(ActivityStatusCode.Unset, get.Status);
        Assert.Null(get.GetTagItem(FathomTelemetryNames.TagNetworkTransport));                // an exchange of a caller's own does not say
        Assert.Empty(caller.Events);
        Assert.Equal(2, retransmits.GetMeasurementSnapshot().EvaluateAsCounter());
    }

    /// <summary>A silent agent and one that refuses are both durations with why, and spans in error; the exception still reaches the caller.</summary>
    [Fact]
    public async Task A_failed_operation_is_a_duration_with_its_error_type()
    {
        await using ISnmpListener device = Device().Serve();
        await using var silent = new Wire(new UdpSnmpExchange(), silent: 1);
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Retries = 0 }, silent, new BerSnmpCodec(), metrics: _metrics);
        using Activity caller = Callers.StartActivity("caller")!;

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetAsync([Name]).ToListAsync());
        await Assert.ThrowsAsync<SnmpErrorException>(async () => await channel.SetAsync([new Varbind(Name, SnmpValue.OctetString("no"))]).ToListAsync());

        Activity[] spans = Trace(caller);
        Assert.Equal(["SNMP get", "SNMP set"], spans.Select(a => a.OperationName));
        Assert.All(spans, span => Assert.Equal(ActivityStatusCode.Error, span.Status));
        Assert.Equal("silent", spans[0].StatusDescription);
        object?[] errors = [.. _durations.GetMeasurementSnapshot().Select(m => m.Tags[FathomTelemetryNames.TagErrorType])];
        Assert.Equal(FathomErrorType.Timeout, errors[0]);
        Assert.Equal(spans[1].GetTagItem(FathomTelemetryNames.TagErrorType), errors[1]);
    }

    /// <summary>
    /// The duration is the device's, not the reader's: what a caller does between samples is not counted, and what it
    /// starts there is its own work, not the walk's. A reader that has enough and stops did not fail.
    /// </summary>
    [Fact]
    public async Task What_the_reader_does_between_samples_is_not_the_devices_time()
    {
        var clock = new FakeTimeProvider();
        await using ISnmpListener device = Device(rows: 200).Serve();
        await using var wire = new Wire(new UdpSnmpExchange(), answering: () => clock.Advance(TimeSpan.FromSeconds(1)));
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Retries = 0 }, wire, new BerSnmpCodec(), clock: clock, metrics: _metrics);
        using Activity caller = Callers.StartActivity("caller")!;

        await foreach (SnmpVariableSample _ in channel.WalkAsync(Column))
        {
            Assert.Same(caller, Activity.Current);
            clock.Advance(TimeSpan.FromMinutes(1));
            break;
        }

        Activity walk = Assert.Single(Trace(caller));
        Assert.Equal(ActivityStatusCode.Unset, walk.Status);
        CollectedMeasurement<double> took = Assert.Single(_durations.GetMeasurementSnapshot());
        Assert.Equal((int)walk.GetTagItem(FathomTelemetryNames.TagRequests)!, took.Value);
        Assert.False(took.Tags.ContainsKey(FathomTelemetryNames.TagErrorType));
    }

    /// <summary>A request is active from when it is asked until it is answered or given up on.</summary>
    [Fact]
    public async Task A_request_is_active_while_it_waits()
    {
        using var active = new MetricCollector<int>(_meters, FathomMetrics.MeterName, FathomTelemetryNames.ClientActiveRequests);
        await using ISnmpListener device = Device().Serve();
        await using var wire = new Wire(new UdpSnmpExchange(), silent: 1, answering: active.RecordObservableInstruments);
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Retries = 0 }, wire, new BerSnmpCodec(), metrics: _metrics);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetAsync([Name]).ToListAsync());
        Assert.Single(await channel.GetAsync([Name]).ToListAsync());
        active.RecordObservableInstruments();

        Assert.Equal([1, 1, 0], active.GetMeasurementSnapshot().Select(m => m.Value));
    }

    /// <summary>An engine nobody composed reports as a hosted one does, on the package's own meter.</summary>
    [Fact]
    public async Task A_bare_engine_reports_on_the_packages_meter()
    {
        int port = 0;
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using ISnmpListener device = Device().Serve();
        port = device.EndPoint.Port;
        await using var engine = new SnmpEngine();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, listening) =>
            {
                if (instrument.Name == FathomTelemetryNames.ClientOperationDuration && instrument.Meter.Scope is null) listening.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<double>((_, _, _, _) => { if (Activity.Current?.GetTagItem(FathomTelemetryNames.TagServerPort) is int at && at == port) heard.TrySetResult(); });
        listener.Start();

        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint });
        Assert.Single(await channel.GetAsync([Name]).ToListAsync());

        await heard.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    /// <summary>The configuration's word puts the agent on the client's metrics, and a reload takes it off again.</summary>
    [Fact]
    public async Task The_agent_is_on_a_metric_only_while_the_configuration_asks()
    {
        await using ISnmpListener device = Device().Serve();
        var source = new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource { InitialData = [new("Telemetry:PerDevice", "true")] };
        Microsoft.Extensions.Configuration.IConfigurationRoot configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Add(source).Build();
        var builder = new ServiceCollection();
        builder.AddSnmp(configuration);
        await using ServiceProvider services = builder.BuildServiceProvider();
        using var durations = new MetricCollector<double>(services.GetRequiredService<IMeterFactory>(), FathomMetrics.MeterName, FathomTelemetryNames.ClientOperationDuration);
        await using ISnmpChannel channel = services.GetRequiredService<ISnmpChannelFactory>().Create(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint });

        Assert.Single(await channel.GetAsync([Name]).ToListAsync());
        configuration["Telemetry:PerDevice"] = "false";
        configuration.Reload();
        Assert.Single(await channel.GetAsync([Name]).ToListAsync());

        IReadOnlyList<CollectedMeasurement<double>> seen = durations.GetMeasurementSnapshot();
        Assert.Equal([device.EndPoint.Port, null], seen.Select(m => m.Tags.GetValueOrDefault(FathomTelemetryNames.TagServerPort)));
        Assert.Equal(["127.0.0.1", null], seen.Select(m => m.Tags.GetValueOrDefault(FathomTelemetryNames.TagServerAddress)));
    }

    /// <summary>
    /// <b>A transport says what it is.</b> Every exchange a Fathom package ships names its <c>network.transport</c>, so one
    /// added later cannot reach a span that leaves it out.
    /// </summary>
    [Fact]
    public void Every_exchange_the_packages_ship_names_its_transport()
    {
        Type[] exchanges = [.. new[] { typeof(SnmpEngine).Assembly, typeof(DtlsSnmpExchange).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ISnmpExchange).IsAssignableFrom(type))];

        Assert.Contains(typeof(DtlsSnmpExchange), exchanges);
        Assert.All(exchanges, type => Assert.Contains(type.GetInterfaces(), implemented => implemented.Name == "ISnmpTransport"));
    }
}
