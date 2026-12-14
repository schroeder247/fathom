// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
            Assert.Equal(2, dispatched.GetMeasurementSnapshot().Count(measurement => (string?)measurement.Tags[SnmpAgentXTelemetryNames.TagPdu] == "Get"));
            Assert.Equal("the silent one", Assert.Single(timeouts.GetMeasurementSnapshot()).Tags[SnmpAgentXTelemetryNames.TagSubagent]);
            Assert.Equal("measured", Assert.Single(opened.GetMeasurementSnapshot()).Tags[SnmpAgentXTelemetryNames.TagSubagent]);
        }
        finally
        {
            await subagent.StopAsync(CancellationToken.None);
            await master.StopAsync(CancellationToken.None);
        }
    }
}
