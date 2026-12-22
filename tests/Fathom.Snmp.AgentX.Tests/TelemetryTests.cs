// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Xunit;

namespace Fathom.AgentX.Tests;

/// <summary>
/// <b>What the master and the subagents measure</b>, on the meter <see cref="SnmpAgentXTelemetryNames.MeterName"/>, by the
/// names the constants give: a dashboard written against them sees what is there.
/// </summary>
public sealed class TelemetryTests
{
    [Fact]
    public async Task The_master_measures_its_sessions_what_it_dispatches_and_what_goes_unanswered()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meters = services.GetRequiredService<IMeterFactory>();
        using var sessions = new MetricCollector<int>(meters, SnmpAgentXTelemetryNames.MeterName, SnmpAgentXTelemetryNames.Sessions);
        using var registrations = new MetricCollector<int>(meters, SnmpAgentXTelemetryNames.MeterName, SnmpAgentXTelemetryNames.Registrations);
        using var dispatched = new MetricCollector<long>(meters, SnmpAgentXTelemetryNames.MeterName, SnmpAgentXTelemetryNames.Dispatched);
        using var timeouts = new MetricCollector<long>(meters, SnmpAgentXTelemetryNames.MeterName, SnmpAgentXTelemetryNames.Timeouts);
        using var durations = new MetricCollector<double>(meters, SnmpAgentXTelemetryNames.MeterName, SnmpAgentXTelemetryNames.DispatchDuration);
        using var opened = new MetricCollector<long>(meters, SnmpAgentXTelemetryNames.MeterName, SnmpAgentXTelemetryNames.Opened);

        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { "tcp:127.0.0.1:0" }, Timeout = TimeSpan.FromSeconds(1) }, meterFactory: meters);
        await master.StartAsync(CancellationToken.None);
        string address = $"tcp:127.0.0.1:{((IPEndPoint)master.Endpoints[0]).Port}";
        using var subagent = new SnmpAgentXSubagent("measured", new SnmpAgent(Lab.Values(("1.3.6.1.4.1.99999.1.0", SnmpValue.Integer(1)))),
            new SnmpAgentXSubagentOptions { Master = address, Subtrees = { "1.3.6.1.4.1.99999" } }, meterFactory: meters);
        await subagent.StartAsync(CancellationToken.None);
        await using RawPeer silent = await RawPeer.ConnectAsync(address);
        try
        {
            await silent.OpenAsync(description: "the silent one");
            await silent.RegisterAsync("1.3.6.1.4.1.88888");
            Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == 1));
            ISnmpAgent agent = master.Extend(new SnmpAgent(Lab.Values()));

            await Lab.GetAsync(agent, "1.3.6.1.4.1.99999.1.0", "1.3.6.1.4.1.88888.1.0");

            sessions.RecordObservableInstruments();
            registrations.RecordObservableInstruments();
            Assert.Equal(2, sessions.LastMeasurement?.Value);
            Assert.Equal(2, registrations.LastMeasurement?.Value);
            Assert.Equal(2, dispatched.GetMeasurementSnapshot().Count(measurement => (string?)measurement.Tags[SnmpAgentXTelemetryNames.TagPdu] == "get"));
            Assert.Equal([null, FathomErrorType.Timeout], durations.GetMeasurementSnapshot().Select(m => (string?)m.Tags.GetValueOrDefault(FathomTelemetryNames.TagErrorType)).Order(StringComparer.Ordinal));
            Assert.Equal("the silent one", Assert.Single(timeouts.GetMeasurementSnapshot()).Tags[SnmpAgentXTelemetryNames.TagSubagent]);
            Assert.Equal("measured", Assert.Single(opened.GetMeasurementSnapshot()).Tags[SnmpAgentXTelemetryNames.TagSubagent]);
        }
        finally
        {
            await subagent.StopAsync(CancellationToken.None);
            await master.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// What a request needed of a subagent is beneath its span on the master, and a trace of the subagent's own on the other
    /// side; a notification is a span where it is sent and where it arrives, which its reader links to.
    /// </summary>
    [Fact]
    public async Task What_a_request_asks_of_a_subagent_is_a_span_on_each_side()
    {
        var stopped = new List<Activity>();
        using var callers = new ActivitySource(nameof(What_a_request_asks_of_a_subagent_is_a_span_on_each_side));
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SnmpAgentXTelemetryNames.MeterName || source == callers,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);
        // Every span in the process is heard; this test's are the ones that name its subagent.
        Activity[] Heard(ActivityKind kind)
        {
            lock (stopped) return [.. stopped.Where(a => a.Kind == kind && (string?)a.GetTagItem(SnmpAgentXTelemetryNames.TagSubagent) == "traced")];
        }

        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { "tcp:127.0.0.1:0" } });
        using var subagent = new SnmpAgentXSubagent("traced", new SnmpAgent(Lab.Values(("1.3.6.1.4.1.99999.1.0", SnmpValue.Integer(1)))),
            new SnmpAgentXSubagentOptions { Master = await StartAsync(), Subtrees = { "1.3.6.1.4.1.99999" }, Description = "traced" });
        try
        {
            await using IAsyncEnumerator<SnmpNotification> notifications = master.ReadNotificationsAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
            ValueTask<bool> next = notifications.MoveNextAsync();
            using (callers.StartActivity("whoever starts it")) await subagent.StartAsync(CancellationToken.None);
            Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == 1));

            using Activity request = callers.StartActivity("a request")!;
            await Lab.GetAsync(master.Extend(new SnmpAgent(Lab.Values())), "1.3.6.1.4.1.99999.1.0");
            Assert.True(await SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), subagent).SendAsync(TestContext.Current.CancellationToken));
            Assert.True(await next);

            Activity asked = Assert.Single(Heard(ActivityKind.Client));
            Assert.Equal((SnmpAgentXTelemetryNames.SpanGet, request.SpanId), (asked.OperationName, asked.ParentSpanId));
            Assert.True(await Eventually.TrueAsync(() => Heard(ActivityKind.Server).Length == 1));
            Activity answered = Heard(ActivityKind.Server)[0];
            Assert.Equal((SnmpAgentXTelemetryNames.SpanGet, null), (answered.OperationName, answered.ParentId));
            Activity sent = Assert.Single(Heard(ActivityKind.Producer)), arrived = Assert.Single(Heard(ActivityKind.Consumer));
            Assert.Equal((SnmpAgentXTelemetryNames.SpanNotify, SnmpAgentXTelemetryNames.SpanNotify), (sent.OperationName, arrived.OperationName));
            Assert.Null(arrived.ParentId);
            Assert.Equal(arrived.Context, notifications.Current.ReceiveContext);
        }
        finally
        {
            await subagent.StopAsync(CancellationToken.None);
            await master.StopAsync(CancellationToken.None);
        }

        async Task<string> StartAsync()
        {
            using Activity? _ = callers.StartActivity("whoever starts it");
            await master.StartAsync(CancellationToken.None);
            return $"tcp:127.0.0.1:{((IPEndPoint)master.Endpoints[0]).Port}";
        }
    }
}
