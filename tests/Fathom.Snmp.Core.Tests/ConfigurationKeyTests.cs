// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What only code could say, the configuration says too.</b> A walk's page size, an agent's write grants
/// and what an agent serves were reachable from C# alone; each is now a key, cascading or validated the way
/// its neighbours are, and the code paths keep working beside it.
/// </summary>
public sealed class ConfigurationKeyTests
{
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");

    private static SnmpVariableSet Served(string name = "sim") => SnmpVariableSet.From(
        [new Varbind(SysName, SnmpValue.OctetString(System.Text.Encoding.UTF8.GetBytes(name)))], SnmpMib.Default);

    private static string Saved(SnmpVariableSet set)
    {
        string path = Path.Combine(Path.GetTempPath(), $"fathom-serves-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, set.ToJson());
        return path;
    }

    // ── MaxRepetitions ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The walk's page size cascades like Timeout.</b> The environment says 10, a scope 40, one row 5: each
    /// target takes the nearest word, and a target nothing speaks for walks at the SDK's 25.
    /// </summary>
    [Fact]
    public void A_walks_page_size_is_a_key_and_the_nearest_level_wins()
    {
        FathomConfiguration configuration = FathomConfiguration.Bind(new Dictionary<string, object?>
        {
            ["Environments"] = new Dictionary<string, object?>
            {
                ["lab"] = new Dictionary<string, object?>
                {
                    ["MaxRepetitions"] = 10,
                    ["Targets"] = new List<object?> { new Dictionary<string, object?> { ["Name"] = "edge-1", ["Address"] = "10.9.0.1" } },
                    ["Scopes"] = new Dictionary<string, object?>
                    {
                        ["dc-a"] = new Dictionary<string, object?>
                        {
                            ["MaxRepetitions"] = 40,
                            ["Targets"] = new List<object?>
                            {
                                new Dictionary<string, object?> { ["Name"] = "core-1", ["Address"] = "10.0.0.1" },
                                new Dictionary<string, object?> { ["Name"] = "core-2", ["Address"] = "10.0.0.2", ["MaxRepetitions"] = 5 },
                            },
                        },
                    },
                },
                ["other"] = new Dictionary<string, object?>
                {
                    ["Targets"] = new List<object?> { new Dictionary<string, object?> { ["Name"] = "lone-1", ["Address"] = "10.8.0.1" } },
                },
            },
        });

        Dictionary<string, int> pages = FathomConfiguration.Targets(configuration).ToDictionary(t => t.Name!, t => t.MaxRepetitions);

        Assert.Equal(10, pages["edge-1"]);                                                 // the environment's
        Assert.Equal(40, pages["core-1"]);                                                 // the scope's
        Assert.Equal(5, pages["core-2"]);                                                  // the row's
        Assert.Equal(25, pages["lone-1"]);                                                 // nobody's: the default
    }

    /// <summary>A page of nothing walks nowhere: a level that says less than one is refused, naming the key.</summary>
    [Fact]
    public void A_walks_page_size_below_one_is_refused_naming_the_key()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind(new Dictionary<string, object?>
        {
            ["Environments"] = new Dictionary<string, object?>
            {
                ["lab"] = new Dictionary<string, object?>
                {
                    ["Scopes"] = new Dictionary<string, object?> { ["dc-a"] = new Dictionary<string, object?> { ["MaxRepetitions"] = 0 } },
                },
            },
        }));

        Assert.Contains("MaxRepetitions", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The fluent verb writes the same key a file says.</summary>
    [Fact]
    public void The_fluent_verb_writes_the_page_size_key()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.WithMaxRepetitions(12).Target("core-1", "10.0.0.1"));

        Assert.Equal(12, configuration.Environments["lab"].MaxRepetitions);
        Assert.Equal(12, Assert.Single(FathomConfiguration.Targets(configuration)).MaxRepetitions);
    }

    // ── Serves ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The saved form of a variable set is its JSON, and it comes back as what it was</b> — every syntax,
    /// text and bytes alike, so a capture served from a file answers what the device answered.
    /// </summary>
    [Fact]
    public void A_variable_set_round_trips_through_its_json()
    {
        SnmpVariableSet set = SnmpVariableSet.From(
        [
            new Varbind(SysName, SnmpValue.OctetString("lab-router"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.6.1"), SnmpValue.OctetString([0x00, 0x1b, 0x21, 0xff, 0x00, 0x07])),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.2.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.8072.3.2.10"))),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(123456)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.7.0"), SnmpValue.Integer(-72)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(4000000000)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.5.1"), SnmpValue.Gauge32(1000000000)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.6.1"), SnmpValue.Counter64(18000000000000000000)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.20.1.1.10.0.0.1"), SnmpValue.IpAddress([10, 0, 0, 1])),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.Opaque([0x9f, 0x78, 0x04])),
        ], SnmpMib.Default);

        SnmpVariableSet back = SnmpVariableSet.FromJson(set.ToJson());

        Assert.Equal(set.Count, back.Count);
        foreach ((Oid oid, SnmpValue value) in set)
            Assert.Equal(value, back[oid]);
    }

    /// <summary>
    /// <b>An agent the configuration declares serves a saved capture, with no code.</b> <c>Serves: lab.json</c>
    /// names a file of a variable set's JSON; the agent binds when the context starts and answers from it.
    /// </summary>
    [Fact]
    public async Task An_agent_serves_the_saved_variable_set_its_configuration_names()
    {
        string path = Saved(Served("from-file"));
        try
        {
            await using FathomContext context = FathomContext.From(
                new FathomConfiguration().Agent("sim", a => a.WithBind("127.0.0.1:0").WithServes(path)));
            await context.StartAsync();

            ISnmpListener sim = context.Agents.Create("sim");
            ISnmpChannel channel = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint });
            Assert.Equal("from-file", (await channel.ReadAsync(["sysName.0"])).Get<string>("sysName.0"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A file that is not there is a configuration problem, refused before anything binds, naming the key.</summary>
    [Fact]
    public void An_agent_serving_a_file_that_is_not_there_is_refused_naming_the_key()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind(
            (System.Collections.IDictionary)FathomConfiguration.ToDictionary(
                new FathomConfiguration().Agent("sim", a => a.WithBind("127.0.0.1:0").WithServes("/no/such/capture.json")))));

        Assert.Contains("Fathom:Agents:sim:Serves", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>An agent with nothing to serve says both ways to give it something.</summary>
    [Fact]
    public async Task An_agent_with_nothing_to_serve_names_the_key_and_the_code_path()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Agent("sim", a => a.WithBind("127.0.0.1:0")));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => context.Agents.Create("sim"));

        Assert.Contains("Serves", refused.Message, StringComparison.Ordinal);
        Assert.Contains("AddSnmpAgent", refused.Message, StringComparison.Ordinal);
    }

    // ── WriteCommunity, WriteUsers ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The write community is a key of the agent.</b> The read community reads and is refused a SET; the
    /// write community writes, and may read — net-snmp's <c>rocommunity</c> and <c>rwcommunity</c>.
    /// </summary>
    [Fact]
    public async Task An_agents_write_community_is_a_key()
    {
        string path = Saved(Served("closed"));
        try
        {
            await using FathomContext context = FathomContext.From(new FathomConfiguration().Agent("sim", a => a
                .WithBind("127.0.0.1:0").WithServes(path).WithCommunity("public").WithWriteCommunity("private")));
            ISnmpListener sim = context.Agents.Create("sim");
            ISnmpChannel reader = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint, Community = "public" });
            ISnmpChannel writer = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint, Community = "private" });
            Varbind opened = new(SysName, SnmpValue.OctetString("opened"u8.ToArray()));

            SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(async () => await reader.SetAsync([opened]).ToListAsync());
            await writer.SetAsync([opened]).ToListAsync();

            Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.ErrorStatus);
            Assert.Equal("opened", (await reader.ReadAsync(["sysName.0"])).Get<string>("sysName.0"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// <b>The write users are a key of the agent.</b> Two USM users the security section declares both read;
    /// only the one the agent's <c>WriteUsers</c> names writes — net-snmp's <c>rouser</c> and <c>rwuser</c>.
    /// </summary>
    [Fact]
    public async Task An_agents_write_users_are_a_key()
    {
        string path = Saved(Served("closed"));
        try
        {
            await using FathomContext context = FathomContext.From(new FathomConfiguration()
                .AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-pass", PrivProtocol.Aes128, "ops-priv-pass")
                .AddUser("reader", AuthProtocol.HmacSha256, "reader-auth-pass")
                .Agent("sim", a => a.WithBind("127.0.0.1:0").WithServes(path).WithEngineId("80001F88046F7073").WithWriteUsers("ops")));
            ISnmpListener sim = context.Agents.Create("sim");
            ISnmpChannel ops = context.Channels.Create(new SnmpTarget
            {
                Name = "sim",
                EndPoint = sim.EndPoint,
                Version = SnmpVersion.V3,
                User = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "ops-auth-pass").WithPriv(PrivProtocol.Aes128, "ops-priv-pass")),
            });
            ISnmpChannel reader = context.Channels.Create(new SnmpTarget
            {
                Name = "sim",
                EndPoint = sim.EndPoint,
                Version = SnmpVersion.V3,
                User = UsmUsers.Define("reader", u => u.WithAuth(AuthProtocol.HmacSha256, "reader-auth-pass")),
            });
            Varbind opened = new(SysName, SnmpValue.OctetString("opened"u8.ToArray()));

            await Assert.ThrowsAsync<SnmpErrorException>(async () => await reader.SetAsync([opened]).ToListAsync());
            await ops.SetAsync([opened]).ToListAsync();

            Assert.Equal("opened", (await reader.ReadAsync(["sysName.0"])).Get<string>("sysName.0"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// <b>The write community respects the network restrictions.</b> Where <c>Communities</c> restricts a network to
    /// another community, the agent-wide <c>WriteCommunity</c> is not accepted from it: the request is refused as
    /// any wrong community from a listed network is, and nothing changes. Reading is as before.
    /// </summary>
    [Fact]
    public async Task An_agents_write_community_is_refused_from_a_network_restricted_to_another_community()
    {
        string path = Saved(Served("closed"));
        try
        {
            await using FathomContext context = FathomContext.From(new FathomConfiguration().Agent("sim", a => a
                .WithBind("127.0.0.1:0").WithServes(path).WithWriteCommunity("private").WithNetworkCommunity("127.0.0.0/8", "public")));
            ISnmpListener sim = context.Agents.Create("sim");
            ISnmpChannel reader = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint, Community = "public" });
            ISnmpChannel writer = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint, Community = "private", Timeout = TimeSpan.FromMilliseconds(300), Retries = 0 });

            await Assert.ThrowsAnyAsync<SnmpException>(async () => await writer.SetAsync([new Varbind(SysName, SnmpValue.OctetString("opened"u8.ToArray()))]).ToListAsync());

            Assert.Equal("closed", (await reader.ReadAsync(["sysName.0"])).Get<string>("sysName.0"));      // nothing changed, and reading still works
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// <b>A write community per network.</b> <c>WriteCommunities: { 127.0.0.0/8: private }</c> beside
    /// <c>Communities: { 127.0.0.0/8: public }</c>: from that network the read community reads and is refused a
    /// SET, and that network's write community writes.
    /// </summary>
    [Fact]
    public async Task A_networks_write_community_writes_from_that_network()
    {
        string path = Saved(Served("closed"));
        try
        {
            await using FathomContext context = FathomContext.From(new FathomConfiguration().Agent("sim", a => a
                .WithBind("127.0.0.1:0").WithServes(path).WithNetworkCommunity("127.0.0.0/8", "public").WithNetworkWriteCommunity("127.0.0.0/8", "private")));
            ISnmpListener sim = context.Agents.Create("sim");
            ISnmpChannel reader = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint, Community = "public" });
            ISnmpChannel writer = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint, Community = "private" });
            Varbind opened = new(SysName, SnmpValue.OctetString("opened"u8.ToArray()));

            SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(async () => await reader.SetAsync([opened]).ToListAsync());
            await writer.SetAsync([opened]).ToListAsync();

            Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.ErrorStatus);
            Assert.Equal("opened", (await reader.ReadAsync(["sysName.0"])).Get<string>("sysName.0"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A write community is a credential: every exit to a reader withholds it, as it does the read community.</summary>
    [Fact]
    public void An_agents_write_community_never_leaves_in_a_readers_view()
    {
        FathomConfiguration configuration = new FathomConfiguration().Agent("sim", a => a
            .WithBind("127.0.0.1:0").WithCommunity("public").WithWriteCommunity("wr1te-s3cret").WithNetworkWriteCommunity("10.0.0.0/8", "net-wr1te").WithWriteUsers("ops"));

        string redacted = FathomConfiguration.ToRedactedJson(configuration);

        Assert.DoesNotContain("wr1te-s3cret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("net-wr1te", redacted, StringComparison.Ordinal);
        Assert.Contains("\"WriteCommunity\": \"***\"", redacted, StringComparison.Ordinal);
        Assert.Contains("ops", redacted, StringComparison.Ordinal);                        // a user's name is not a secret
    }
}
