// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>AgentX against net-snmp, both ways.</b> Fathom's subagent registers a subtree with snmpd's master, and a manager
/// reads it through snmpd; snmpd, run as a subagent (<c>snmpd -X</c>), registers its whole MIB with Fathom's master,
/// and a manager reads net-snmp's objects through Fathom. What the in-process tests cannot say: that the PDUs each side
/// writes are the ones the reference implementation reads, in its byte order, with its registrations — net-snmp
/// registers hundreds of regions, instances and ranges among them — and its AgentCaps.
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
            SnmpVariableSet read = await snmpd.ReadAsync([SnmpMib.Default.Reference("sysName.0"), SnmpMib.Default.Reference("1.3.6.1.4.1.99999.1.0")]);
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
            SnmpVariableSet read = await fathom.ReadAsync([SnmpMib.Default.Reference("sysName.0"), SnmpMib.Default.Reference("sysDescr.0"), SnmpMib.Default.Reference("1.3.6.1.4.1.99999.1.0")]);
            Assert.Equal("lab-agentx-subagent", read.Get<string>("sysName.0"));             // net-snmp's, through Fathom
            Assert.StartsWith("Linux", read.Get<string>("sysDescr.0"), StringComparison.Ordinal);
            Assert.Equal("the Fathom master", read.Get<string>("1.3.6.1.4.1.99999.1.0"));     // the master's own

            // A table across the subagent: ifTable by GETBULK, every row net-snmp has (lo and the lab's interface at least).
            SnmpTable interfaces = await fathom.TableAsync("ifTable", SnmpMib.Default);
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
