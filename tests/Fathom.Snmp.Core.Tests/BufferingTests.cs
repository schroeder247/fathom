// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The wire trace is held until it is worth reading.</b> The configuration's Buffer word becomes a rule on the
/// host's global log buffer; a failure flushes it. And a probe answers the first two questions about a device.
/// </summary>
public sealed class BufferingTests
{
    [Fact]
    public void A_buffered_kind_is_held_and_a_failure_lets_it_out()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Logging:Buffer"] = "Debug",
            ["Fathom:Environments:lab:Targets:0:Name"] = "core-1",
            ["Fathom:Environments:lab:Targets:0:Address"] = "10.0.0.1",
        }).Build();
        using ServiceProvider services = new ServiceCollection()
            .AddLogging(logging => { logging.SetMinimumLevel(LogLevel.Trace); logging.AddFakeLogging(); logging.AddGlobalBuffer(_ => { }); })
            .AddFathom(configuration.GetSection("Fathom"))
            .BuildServiceProvider();
        FakeLogCollector collected = services.GetRequiredService<FakeLogCollector>();
        ILogger wire = services.GetRequiredService<ILoggerFactory>().CreateLogger(FathomLogKind.Category(FathomLogKind.Wire, "lab.core-1"));

        wire.LogDebug("a datagram went out");
        wire.LogWarning("something worth saying at once");
        Assert.DoesNotContain(collected.GetSnapshot(), record => record.Message.Contains("went out", StringComparison.Ordinal));   // held
        Assert.Contains(collected.GetSnapshot(), record => record.Message.Contains("worth saying", StringComparison.Ordinal));      // above the word: emitted

        services.GetRequiredService<FathomMetrics>().Failed("lab.core-1", new SnmpUnreachableException("silent"));

        Assert.Contains(collected.GetSnapshot(), record => record.Message.Contains("went out", StringComparison.Ordinal));         // flushed by the failure
    }

    [Fact]
    public async Task A_probe_says_whether_the_agent_answers()
    {
        await using ISnmpListener device = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("probed"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(6000)),
        ], SnmpMib.Default).Serve();
        await using ServiceProvider services = new ServiceCollection().AddFathom().BuildServiceProvider();
        ISnmpChannelFactory channels = services.GetRequiredService<ISnmpChannelFactory>();

        SnmpTargetProbe answering = await SnmpProbe.ProbeAsync(new SnmpTarget { Name = "up", EndPoint = device.EndPoint, Retries = 0 }, channels);
        Assert.True(answering.Answers);
        Assert.Equal("probed", answering.SysName);
        Assert.Equal(TimeSpan.FromMinutes(1), answering.UpTime);
        Assert.NotNull(answering.RoundTrip);

        SnmpTargetProbe silent = await SnmpProbe.ProbeAsync(new SnmpTarget { Name = "down", EndPoint = new IPEndPoint(IPAddress.Loopback, 1), Retries = 0, Timeout = TimeSpan.FromMilliseconds(200) }, channels);
        Assert.False(silent.Answers);
        Assert.Contains("did not answer", silent.Error, StringComparison.Ordinal);
    }
}
