// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What the SDK traces</b>, listened to the framework's way: an <see cref="ActivityListener"/> on its
/// sources, a trace per tick with a span per datagram beneath it, and a span for each thing the tree does.
/// </summary>
public sealed class TracingTests
{
    [Fact]
    public async Task A_poll_tick_is_a_span_and_each_exchange_beneath_it_is_a_child_span()
    {
        List<Activity> stopped = [];
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Fathom.Snmp.", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);

        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("traced"u8.ToArray()))], SnmpMib.Default).Serve();
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "traced-1", EndPoint = device.EndPoint, Retries = 0 };
        await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());
        var clock = new FakeTimeProvider();
        await using var node = new FathomTargetNode(target, channel, clock: clock);
        await using FathomMonitor monitor = node.Observe(new FathomPollPlan(["1.3.6.1.2.1.1.5.0"], TimeSpan.FromSeconds(5)));

        clock.Advance(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 300; i++)
        {
            lock (stopped) if (stopped.Any(a => a.OperationName == FathomTelemetryNames.SpanPoll && Equals(a.GetTagItem("fathom.node"), "traced-1"))) break;
            await Task.Delay(10);
        }

        // Other tests poll too, and the listener hears every source in the process: this test's spans are the
        // ones tagged with its node, and the datagrams beneath that tick.
        Activity poll, datagram;
        lock (stopped)
        {
            poll = Assert.Single(stopped, a => a.OperationName == FathomTelemetryNames.SpanPoll && Equals(a.GetTagItem("fathom.node"), "traced-1"));
            datagram = Assert.Single(stopped, a => a.OperationName == "snmp.exchange" && a.ParentSpanId == poll.SpanId);
        }

        Assert.Equal("traced-1", poll.GetTagItem("fathom.node"));
        Assert.Equal(poll.SpanId, datagram.ParentSpanId);                                 // the datagram is the tick's
        Assert.Equal(ActivityKind.Client, datagram.Kind);
        Assert.Equal(device.EndPoint.Port, datagram.GetTagItem("server.port"));
        Assert.NotNull(datagram.GetTagItem("snmp.request_id"));
    }

    [Fact]
    public async Task A_target_that_does_not_answer_ends_its_span_in_error()
    {
        List<Activity> stopped = [];
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Fathom.Snmp.", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);

        // A request id no other test uses: the listener hears every span in the process, and tests run in
        // parallel, so a fixed small id once matched another test's exchange as well as this one's.
        int id = System.Security.Cryptography.RandomNumberGenerator.GetInt32(1_000_000, int.MaxValue);
        await using var exchange = new UdpSnmpExchange();
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
            await exchange.ExchangeAsync(new byte[] { 0x30, 0x00 }, id, new IPEndPoint(IPAddress.Loopback, 1), TimeSpan.FromMilliseconds(50)));

        Activity datagram;
        lock (stopped) datagram = Assert.Single(stopped, a => a.OperationName == "snmp.exchange" && Equals(a.GetTagItem("snmp.request_id"), id));
        Assert.Equal(ActivityStatusCode.Error, datagram.Status);
    }

    private static ActivityListener Listening(List<Activity> stopped)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Fathom.Snmp.", StringComparison.Ordinal) || source.Name == nameof(TracingTests),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static readonly ActivitySource Callers = new(nameof(TracingTests));

    /// <summary>
    /// <b>A poll belongs to nobody</b>: one started by a request, or by the reload that added its target, is a trace of its
    /// own on every tick. It used to carry the span it was started under, so a poll ran for days inside one request's trace.
    /// </summary>
    [Fact]
    public async Task A_poll_started_under_a_callers_span_is_a_trace_of_its_own_and_says_why_it_failed()
    {
        List<Activity> stopped = [];
        using ActivityListener listener = Listening(stopped);
        var clock = new FakeTimeProvider();
        var target = new SnmpTarget { Name = "detached-1", EndPoint = new IPEndPoint(IPAddress.Loopback, 161) };
        await using var node = new FathomTargetNode(target, new Refusing(), clock: clock);

        FathomMonitor monitor;
        using (Activity caller = Callers.StartActivity("a request")!)
        {
            monitor = node.Observe(new FathomPollPlan(["1.3.6.1.2.1.1.5.0"], TimeSpan.FromSeconds(5)));
            Assert.Same(caller, Activity.Current);                                            // and the caller keeps its own
        }

        await using (monitor)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            Activity poll = await SpanAsync(stopped, a => a.OperationName == FathomTelemetryNames.SpanPoll && Equals(a.GetTagItem(FathomTelemetryNames.TagNode), "detached-1"));
            Assert.Null(poll.ParentId);
            Assert.Equal(ActivityStatusCode.Error, poll.Status);
            Assert.Equal("it is silent", poll.StatusDescription);
            Assert.Equal(FathomErrorType.Timeout, poll.GetTagItem(FathomTelemetryNames.TagErrorType));
        }
    }

    /// <summary>Asking the devices what they are, and composing the tree again with the answers, are spans: the second beneath the first.</summary>
    [Fact]
    public async Task Identifying_the_tree_is_a_span_with_its_recomposition_beneath_it()
    {
        List<Activity> stopped = [];
        using ActivityListener listener = Listening(stopped);
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.2.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.9.1.1"))), new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("traced", lab => lab.Target("core-1", device.EndPoint.ToString()!)));

        using Activity caller = Callers.StartActivity("identify")!;
        await context.Environments.IdentifyAsync();

        Activity identify = await SpanAsync(stopped, a => a.OperationName == FathomTelemetryNames.SpanIdentify && a.ParentSpanId == caller.SpanId);
        Assert.Equal(1, identify.GetTagItem(FathomTelemetryNames.TagTargets));
        Assert.Equal(1, identify.GetTagItem(FathomTelemetryNames.TagIdentified));
        _ = await SpanAsync(stopped, a => a.OperationName == FathomTelemetryNames.SpanReconcile && a.ParentSpanId == identify.SpanId);
    }

    /// <summary>An import is a span saying how much it read; a module it had to skip is counted, not a failed import.</summary>
    [Fact]
    public async Task A_mib_import_is_a_span_that_says_what_it_read()
    {
        List<Activity> stopped = [];
        using ActivityListener listener = Listening(stopped);
        using Activity caller = Callers.StartActivity("import")!;

        SmiImporter.Import([("TRACED-MIB", "TRACED-MIB DEFINITIONS ::= BEGIN\nIMPORTS enterprises FROM SNMPv2-SMI;\ntraced OBJECT IDENTIFIER ::= { enterprises 99999 }\nEND\n")], SnmpMib.Default);

        Activity import = await SpanAsync(stopped, a => a.OperationName == FathomTelemetryNames.SpanMibImport && a.ParentSpanId == caller.SpanId);
        Assert.Equal(1, import.GetTagItem(FathomTelemetryNames.TagMibModules));
        Assert.Equal(1, import.GetTagItem(FathomTelemetryNames.TagMibObjects));
        Assert.Equal(0, import.GetTagItem(FathomTelemetryNames.TagMibErrors));
    }

    /// <summary>A name discovery resolves is a span that says which name it was.</summary>
    [Fact]
    public async Task A_discovered_network_is_a_span_named_by_its_service()
    {
        List<Activity> stopped = [];
        using ActivityListener listener = Listening(stopped);
        await using ServiceProvider services = new ServiceCollection()
            .AddFathom(graph => graph.Environment("swept", lab => lab.Discover = new FathomDiscoverOptions { Service = "10.97.0.0/30" }))
            .BuildServiceProvider();

        await services.GetRequiredService<FathomDiscovery>().RefreshAsync(CancellationToken.None);

        Activity discovery = await SpanAsync(stopped, a => a.OperationName == FathomTelemetryNames.SpanDiscovery && Equals(a.GetTagItem(FathomTelemetryNames.TagService), "10.97.0.0/30"));
        Assert.Equal(ActivityStatusCode.Unset, discovery.Status);
    }

    private static async Task<Activity> SpanAsync(List<Activity> stopped, Func<Activity, bool> which)
    {
        for (int i = 0; i < 500; i++)
        {
            lock (stopped) if (stopped.Find(a => which(a)) is { } found) return found;
            await Task.Delay(10);
        }

        lock (stopped) return Assert.Single(stopped, a => which(a));
    }

    private sealed class Refusing : ISnmpQueryable
    {
        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default) => throw new SnmpUnreachableException("it is silent");

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default) => throw new SnmpUnreachableException("it is silent");
    }
}
