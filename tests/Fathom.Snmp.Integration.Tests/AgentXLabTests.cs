// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>AgentX against net-snmp.</b> Fathom's subagent registers a subtree with snmpd's master, and a manager reads it
/// through snmpd. What the in-process tests cannot say: that the PDUs Fathom writes are the ones the reference
/// implementation reads, in its byte order, and that it accepts the registration and notification.
/// </summary>
public sealed class AgentXLabTests(ITestOutputHelper output)
{
    private static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;

    /// <summary>snmpd as an AgentX master (compose.yaml's agentx-master), its SNMP port and its AgentX port.</summary>
    private static string SnmpdMaster { get; } = Env("FATHOM_LAB_AGENTX_MASTER", "10.99.7.130");

    /// <summary>A representative port a remote subagent would try to reach.</summary>
    private static int MasterPort { get; } = int.Parse(Env("FATHOM_LAB_AGENTX_PORT", "7705"), System.Globalization.CultureInfo.InvariantCulture);

    private static SnmpValue Text(string text) => SnmpValue.OctetString(Encoding.UTF8.GetBytes(text));

    private static SnmpChannel Channel(IPEndPoint agent, UdpSnmpExchange exchange)
        => new(new SnmpTarget { Name = "lab", EndPoint = agent, Community = Lab.Community, Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec());

    [LabFact]
    public async Task Fathom_serves_a_subtree_into_snmpd_as_its_subagent()
    {
        SnmpVariableSet served = SnmpVariableSet.From([
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), Text("served by Fathom")),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.2"), SnmpValue.Counter64(1UL << 40)),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.3"), SnmpValue.IpAddress([192, 0, 2, 7])),
        ]);
        using var subagent = new SnmpAgentXSubagent("lab", new SnmpAgent(served), new SnmpAgentXSubagentOptions
        {
            Master = $"tcp:{SnmpdMaster}:705",
            Subtrees = { "1.3.6.1.4.1.99999" },
            Description = "Fathom in the lab",
        });
        await subagent.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == 1), "snmpd accepted the registration");
            output.WriteLine($"session {subagent.SessionId} with snmpd at {SnmpdMaster}");

            await using var exchange = new UdpSnmpExchange();
            await using SnmpChannel snmpd = Channel(new IPEndPoint(IPAddress.Parse(SnmpdMaster), 161), exchange);
            SnmpVariableSet read = await snmpd.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0"), SnmpMib.Default.Reference("1.3.6.1.4.1.99999.1.0")]);
            Assert.Equal("lab-agentx-master", read.Get<string>("sysName.0"));                // snmpd's own
            Assert.Equal("served by Fathom", read.Get<string>("1.3.6.1.4.1.99999.1.0"));     // Fathom's, through snmpd

            // A walk (GETBULK at v2c) through snmpd into the subtree and out of it at its end.
            List<SnmpVariableSample> walked = [.. await snmpd.WalkAsync(SnmpMib.Default.Reference("1.3.6.1.4.1.99999")).ToListAsync()];
            Assert.Equal(served.Keys.Order().Select(oid => oid.ToString()), walked.Select(sample => sample.Object.Oid.ToString()));
            Assert.Equal(SnmpValue.IpAddress([192, 0, 2, 7]), walked[^1].Value);

            // A notification goes to snmpd, which accepts it for its own trap sinks.
            Assert.True(await subagent.Trap(Oid.Parse("1.3.6.1.4.1.99999.0.1")).Add(Oid.Parse("1.3.6.1.4.1.99999.2.1"), SnmpValue.Integer(1)).SendAsync());
        }
        finally
        {
            await subagent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Fathom_refuses_to_expose_its_master_to_a_remote_snmpd_subagent()
    {
        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { $"tcp:0.0.0.0:{MasterPort}" } });

        FormatException refused = await Assert.ThrowsAsync<FormatException>(() => master.StartAsync(CancellationToken.None));

        Assert.Contains("only on a Unix socket or loopback", refused.Message, StringComparison.Ordinal);
        Assert.Empty(master.Endpoints);
    }
}
