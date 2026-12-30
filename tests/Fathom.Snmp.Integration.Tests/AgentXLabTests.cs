// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>AgentX against net-snmp.</b> The lab's remote plain-TCP master is refused because AgentX cannot authenticate it;
/// snmpd, run as a subagent (<c>snmpd -X</c>), registers its whole MIB with Fathom's master, and a manager reads net-snmp's
/// objects through Fathom. What the in-process tests cannot say: that the PDUs the reference implementation writes are
/// read in its byte order, with its registrations — net-snmp registers hundreds of regions, instances and ranges among
/// them — and its AgentCaps.
/// </summary>
public sealed class AgentXLabTests(ITestOutputHelper output)
{
    private static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;

    /// <summary>snmpd as an AgentX master (compose.yaml's agentx-master), its SNMP port and its AgentX port.</summary>
    private static string SnmpdMaster { get; } = Env("FATHOM_LAB_AGENTX_MASTER", "10.99.7.130");

    /// <summary>Where this process's master listens for snmpd's subagent (compose.yaml's agentx-subagent connects there).</summary>
    private static int MasterPort { get; } = int.Parse(Env("FATHOM_LAB_AGENTX_PORT", "7705"), System.Globalization.CultureInfo.InvariantCulture);

    private static SnmpValue Text(string text) => SnmpValue.OctetString(Encoding.UTF8.GetBytes(text));

    private static SnmpChannel Channel(IPEndPoint agent, UdpSnmpExchange exchange)
        => new(new SnmpTarget { Name = "lab", EndPoint = agent, Community = Lab.Community, Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec());

    [LabFact]
    public void Fathom_refuses_snmpds_remote_plain_tcp_master()
    {
        SnmpVariableSet served = SnmpVariableSet.From([
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), Text("served by Fathom")),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.2"), SnmpValue.Counter64(1UL << 40)),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.3"), SnmpValue.IpAddress([192, 0, 2, 7])),
        ]);

        ArgumentException refused = Assert.Throws<ArgumentException>(() => new SnmpAgentXSubagent("lab", new SnmpAgent(served), new SnmpAgentXSubagentOptions
        {
            Master = $"tcp:{SnmpdMaster}:705",
            Subtrees = { "1.3.6.1.4.1.99999" },
            Description = "Fathom in the lab",
        }));

        Assert.Contains(SnmpdMaster, refused.Message, StringComparison.Ordinal);
        Assert.Contains("no authenticated remote transport", refused.Message, StringComparison.Ordinal);
    }

    [LabFact]
    public async Task Snmpd_serves_its_mib_into_Fathom_as_its_subagent()
    {
        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { $"tcp:0.0.0.0:{MasterPort}" } });
        await master.StartAsync(CancellationToken.None);
        try
        {
            ISnmpAgent extended = master.Extend(new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), Text("the Fathom master"))])));
            await using ISnmpListener agent = extended.Serve(new IPEndPoint(IPAddress.Loopback, 0));

            // net-snmp registers its modules one region at a time; the system group is among the first.
            Assert.True(await Eventually.TrueAsync(() => master.Registrations.Any(region => region.Subtree.StartsWith(Oid.Parse("1.3.6.1.2.1.1"))), TimeSpan.FromSeconds(60)),
                "snmpd -X registered the system group");
            await Task.Delay(TimeSpan.FromSeconds(2));                                        // and the rest of its regions after it
            SnmpAgentXSession session = Assert.Single(master.Sessions);
            // The how-to's line (docfx/articles/how-to/agentx.md §3), run against net-snmp.
            output.WriteLine($"session {session.Id} '{session.Description}' ({session.ObjectId}): "
                + $"{master.Registrations.Count(region => region.Session == session.Id)} region(s)");
            output.WriteLine($"{master.Registrations.Count(region => region.Instance)} of them instances, {master.Registrations.Count(region => region.RangeSubid != 0)} ranges");

            await using var exchange = new UdpSnmpExchange();
            await using SnmpChannel fathom = Channel(agent.EndPoint, exchange);
            SnmpVariableSet read = await fathom.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0"), SnmpMib.Default.Reference("sysDescr.0"), SnmpMib.Default.Reference("1.3.6.1.4.1.99999.1.0")]);
            Assert.Equal("lab-agentx-subagent", read.Get<string>("sysName.0"));             // net-snmp's, through Fathom
            Assert.StartsWith("Linux", read.Get<string>("sysDescr.0"), StringComparison.Ordinal);
            Assert.Equal("the Fathom master", read.Get<string>("1.3.6.1.4.1.99999.1.0"));     // the master's own

            // A table across the subagent: ifTable by GETBULK, every row net-snmp has (lo and the lab's interface at least).
            SnmpTable interfaces = await fathom.GetTableAsync("ifTable", SnmpMib.Default);
            Assert.True(interfaces.Count >= 2, $"ifTable had {interfaces.Count} row(s)");

            // The whole of mib-2, walked through the master: in order, ending, and net-snmp's capabilities in sysORTable.
            List<SnmpVariableSample> mib2 = [.. await fathom.WalkAsync(SnmpMib.Default.Reference("1.3.6.1.2.1")).ToListAsync()];
            output.WriteLine($"mib-2 through Fathom's master: {mib2.Count} object(s)");
            Assert.True(mib2.Count > 100, $"mib-2 had {mib2.Count} object(s)");
            Assert.Contains(mib2, sample => sample.Object.Oid.StartsWith(Oid.Parse("1.3.6.1.2.1.1.9.1.2")));
            Assert.Contains(mib2, sample => sample.Object.Oid.StartsWith(Oid.Parse("1.3.6.1.2.1.74.1.4.2.1.3")));   // the master's own registration table
        }
        finally
        {
            await master.StopAsync(CancellationToken.None);
        }
    }
}
