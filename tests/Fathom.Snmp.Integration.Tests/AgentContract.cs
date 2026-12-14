// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>One contract, two estates: the twins prove the SDK on every push, the lab proves the twins.</b>
/// </summary>
/// <remarks>
/// <para>
/// Every fact here runs twice. <see cref="TwinAgentContractTests"/> runs it against in-process agents that mirror
/// the lab -- the same users, protocols, names and tables -- in milliseconds, on every OS, in the gate.
/// <see cref="LabAgentContractTests"/> runs the same body against the lab's real net-snmp agents, nightly. When
/// both pass, the twin is shown to behave as net-snmp does for everything the contract says, so the fast tier
/// that is built on the twin can be trusted; when only the lab fails, the twin has drifted from the real thing,
/// and that is the bug to fix.
/// </para>
/// <para>
/// What only a real network or another implementation can say -- a sweep of a subnet, net-snmp's own trap and
/// inform bytes, Zabbix and snmp_exporter accepting what Fathom exports -- is not a contract with a twin, and
/// lives in the lab-only facts (<see cref="LabTests"/>, the Zabbix and Prometheus facts).
/// </para>
/// </remarks>
public abstract class AgentContract(IAgentEstate estate, ITestOutputHelper output)
{
    private void RequireEstate() => Assert.SkipWhen(estate.Unavailable is not null, estate.Unavailable ?? "");

    [Fact]
    public async Task The_agents_read_as_one_environment()
    {
        RequireEstate();
        using FathomContext context = FathomContext.From(estate.Configuration());

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        await foreach (SnmpVariableSample sample in context.Environments.GetAsync([context.Mib.Reference("sysName.0")]))
            names[sample.Target!] = sample.Value.As<string>();

        foreach ((string target, string name) in names) output.WriteLine($"{target}: {name}");
        Assert.Equal(estate.Agents.Count, names.Count);
        Assert.Equal(names.Count, names.Values.Distinct(StringComparer.Ordinal).Count());          // every agent, its own name
    }

    [Fact]
    public async Task A_v3_agent_answers_an_authPriv_read_and_refuses_the_wrong_passphrase()
    {
        RequireEstate();
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser(estate.V3User, AuthProtocol.HmacSha1, estate.V3Auth, PrivProtocol.Aes128, estate.V3Priv)
            .AddUser("impostor", AuthProtocol.HmacSha1, "not-the-passphrase", PrivProtocol.Aes128, estate.V3Priv)
            .Environment("v3", v3 => v3
                .Target("secure", estate.Agents[0], t => { t.Version = SnmpVersion.V3; t.User = estate.V3User; })
                .Target("impostor", estate.Agents[0], t => { t.Version = SnmpVersion.V3; t.User = "impostor"; t.WithChannel(c => { c.Timeout = TimeSpan.FromSeconds(1); c.Retries = 0; }); }));
        using FathomContext context = FathomContext.From(configuration);

        SnmpVariableSet read = await context.Channels.Create(context.Environments.Targets["secure"].Target).ReadAsync(["sysName.0", "sysContact.0"]);
        output.WriteLine($"v3 authPriv: {read.Get<string>("sysName.0")} / {read.Get<string>("sysContact.0")}");
        Assert.NotEmpty(read.Get<string>("sysName.0"));

        await Assert.ThrowsAnyAsync<SnmpException>(async () => await context.Channels.Create(context.Environments.Targets["impostor"].Target).ReadAsync(["sysName.0"]));
    }

    /// <summary>The other protocols a real estate still speaks: MD5 with DES, and SHA-256 with AES.</summary>
    [Fact]
    public async Task A_legacy_v3_agent_answers_md5_des_and_sha256_aes()
    {
        RequireEstate();
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("legacy", AuthProtocol.HmacMd5, "LegacyAuth2026!", PrivProtocol.Des, "LegacyPriv2026!")
            .AddUser("sha256user", AuthProtocol.HmacSha256, "Sha256Auth2026!", PrivProtocol.Aes128, "Sha256Priv2026!")
            .Environment("legacy", legacy => legacy
                .Target("md5-des", estate.LegacyAgent, t => { t.Version = SnmpVersion.V3; t.User = "legacy"; t.WithChannel(c => { c.Timeout = TimeSpan.FromSeconds(10); c.Retries = 1; }); })
                .Target("sha256-aes", estate.LegacyAgent, t => { t.Version = SnmpVersion.V3; t.User = "sha256user"; t.WithChannel(c => { c.Timeout = TimeSpan.FromSeconds(10); c.Retries = 1; }); }));
        using FathomContext context = FathomContext.From(configuration);

        SnmpTargetProbe legacy = await SnmpProbe.ProbeAsync(context.Environments.Targets["md5-des"].Target, context.Channels);
        Assert.True(legacy.Answers, legacy.Error);
        Assert.Equal("lab-legacy-md5", legacy.SysName);

        SnmpTargetProbe sha256 = await SnmpProbe.ProbeAsync(context.Environments.Targets["sha256-aes"].Target, context.Channels);
        Assert.True(sha256.Answers, sha256.Error);
        Assert.Equal("lab-legacy-md5", sha256.SysName);
        output.WriteLine($"md5/des {legacy.RoundTrip?.TotalMilliseconds:0}ms, sha256/aes {sha256.RoundTrip?.TotalMilliseconds:0}ms");
    }

    [Fact]
    public async Task A_walk_of_ifTable_shapes_as_a_table()
    {
        RequireEstate();
        using FathomContext context = FathomContext.From(estate.Configuration());
        await using ISnmpChannel channel = context.Channels.Create(context.Environments.Targets["agent-01"].Target);

        var walk = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in channel.WalkAsync(context.Mib.Reference("ifTable"))) walk.Add(sample);
        SnmpTable table = SnmpTable.Shape(context.Mib, "ifTable", walk);

        output.WriteLine($"ifTable: {table.Count} row(s), {walk.Count} cell(s)");
        Assert.True(table.Count >= 1, "an agent has at least a loopback interface");
        Assert.All(table, row => Assert.True(row.ContainsKey("ifDescr")));
    }

    [Fact]
    public async Task A_probe_says_the_agent_answers()
    {
        RequireEstate();
        using FathomContext context = FathomContext.From(estate.Configuration());

        SnmpTargetProbe probe = await SnmpProbe.ProbeAsync(context.Environments.Targets["agent-02"].Target, context.Channels);

        output.WriteLine(probe.ToString());
        Assert.True(probe.Answers, probe.Error);
        Assert.NotNull(probe.SysName);
        Assert.NotNull(probe.UpTime);
    }

    [Fact]
    public async Task The_agents_polled_as_a_service_report_every_agent_answering()
    {
        RequireEstate();
        FathomConfiguration configuration = estate.Configuration(TimeSpan.FromSeconds(2), stagger: TimeSpan.FromSeconds(1))
            .Watch("system", w => w.WithObjects("sysUpTime.0", "sysName.0"));
        using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();

        long started = Stopwatch.GetTimestamp();
        Assert.True(await Eventually.TrueAsync(() => context.Status.Ticks >= 2 * estate.Agents.Count), context.Status.ToString());
        output.WriteLine($"{context.Status} after {Stopwatch.GetElapsedTime(started).TotalSeconds:0.0}s");
        Assert.Equal(estate.Agents.Count, context.Status.Answering);
        Assert.Equal(0, context.Status.Failures);
        Assert.Equal(0, context.Status.Broken);
        await context.StopAsync();
    }
}

/// <summary>The contract against in-process twins of the lab: every push, every OS.</summary>
public sealed class TwinAgentContractTests(TwinEstate estate, ITestOutputHelper output) : AgentContract(estate, output), IClassFixture<TwinEstate>;

/// <summary>The contract against the lab's net-snmp agents: nightly, and skipped with the reason anywhere else.</summary>
public sealed class LabAgentContractTests(LabEstate estate, ITestOutputHelper output) : AgentContract(estate, output), IClassFixture<LabEstate>;
