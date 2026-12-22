// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The same verbs at every level, against real agents.</b> A channel, a module client, a branch, a target, a scope and
/// an environment read and write one MIB object the same way, each reaching everything beneath it — composed from YAML, and
/// composed by hand with no configuration at all.
/// </summary>
public sealed class EveryLevelTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    /// <summary>Two agents that take writes, and a third that only answers reads when asked for one.</summary>
    private sealed class Lab : IAsyncDisposable
    {
        private readonly List<ISnmpListener> _agents = [];
        private readonly UdpSnmpExchange _exchange = new();
        private FathomContext? _context;

        public ISnmpListener Serve(string name, bool writable = true)
        {
            ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = name, SysContact = "nobody" })
                .Serve(community: writable ? "public" : "private", writeCommunity: writable ? "private" : null);
            _agents.Add(agent);
            return agent;
        }

        public SnmpChannel Channel(string name, ISnmpListener agent) => new(
            new SnmpTarget { Name = name, EndPoint = agent.EndPoint, Community = "private", Timeout = TimeSpan.FromSeconds(10) },
            _exchange, new BerSnmpCodec());

        public FathomTargetNode Target(string name, ISnmpListener agent)
        {
            SnmpChannel channel = Channel(name, agent);
            return new FathomTargetNode(channel.Target, channel, [new SnmpVariableScope("1.3.6.1.2.1.1", channel)]);
        }

        // The whole environment, by either door: the YAML an operator writes, or the parts a developer news up.
        public IFathomScope Environment(string door, bool lastWritable = true)
        {
            ISnmpListener[] agents = [Serve("core-1"), Serve("core-2", lastWritable)];
            if (door == "by hand")
                return FathomScope.Of("lab", [FathomScope.Of("dallas", [Target("core-1", agents[0]), Target("core-2", agents[1])])]);

            string yaml = $$"""
                Environments:
                  lab:
                    Community: private
                    Scopes:
                      dallas:
                        Targets:
                          core-1: { Address: "{{agents[0].EndPoint}}" }
                          core-2: { Address: "{{agents[1].EndPoint}}" }
                """;
            using var text = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(yaml));
            _context = FathomContext.From(new ConfigurationBuilder().AddYamlStream(text).Build());
            return _context.Environments["lab"];
        }

        public async ValueTask DisposeAsync()
        {
            _context?.Dispose();
            foreach (ISnmpListener agent in _agents) await agent.DisposeAsync();
            await _exchange.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("YAML")]
    [InlineData("by hand")]
    public async Task One_object_is_read_and_written_at_every_level(string door)
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment(door);
        IFathomScope site = environment.Scopes["dallas"];
        IFathomTargetNode core1 = site["core-1"];

        Assert.Equal("branch", await core1.Variables["1.3.6.1.2.1.1"].SetAsync(SnmpV2Mib.SysContact, "branch", Stop));
        Assert.Equal("branch", await core1.GetAsync(SnmpV2Mib.SysContact, Stop));

        Assert.Equal("target", await core1.SetAsync(SnmpV2Mib.SysContact, "target", Stop));
        Assert.Equal("target", await core1.GetClient<SnmpV2Mib.Client>().GetAsync(SnmpV2Mib.SysContact, Stop));

        Assert.Equal("client", await core1.GetClient<SnmpV2Mib.Client>().SetAsync(SnmpV2Mib.SysContact, "client", Stop));
        IReadOnlyDictionary<string, string> before = await environment.GetAsync(SnmpV2Mib.SysContact, Stop);
        Assert.Equal(("client", "nobody"), (before["core-1"], before["core-2"]));             // one device's write is one device's

        IReadOnlyDictionary<string, string> held = await site.SetAsync(SnmpV2Mib.SysContact, "site", Stop);
        Assert.Equal(("site", "site"), (held["core-1"], held["core-2"]));
        Assert.All((await site.GetAsync(SnmpV2Mib.SysContact, Stop)).Values, contact => Assert.Equal("site", contact));

        await environment.SetAsync(SnmpV2Mib.SysContact, "environment", Stop);
        Assert.All((await environment.GetAsync(SnmpV2Mib.SysContact, Stop)).Values, contact => Assert.Equal("environment", contact));
    }

    [Fact]
    public async Task A_channel_and_a_client_over_it_write_the_one_device()
    {
        await using var lab = new Lab();
        await using SnmpChannel channel = lab.Channel("core-1", lab.Serve("core-1"));
        var client = new SnmpV2Mib.Client(channel);

        Assert.Equal("channel", await channel.SetAsync(SnmpV2Mib.SysContact, "channel", Stop));
        Assert.Equal("channel", await client.GetAsync(SnmpV2Mib.SysContact, Stop));
        Assert.Equal("client", await client.SetAsync(SnmpV2Mib.SysContact, "client", Stop));
        Assert.Equal("client", await channel.GetAsync(SnmpV2Mib.SysContact, Stop));
    }

    [Theory]
    [InlineData("YAML")]
    [InlineData("by hand")]
    public async Task A_device_that_refuses_is_named_and_the_others_are_written(string door)
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment(door, lastWritable: false);

        FathomSetException partly = await Assert.ThrowsAsync<FathomSetException>(
            async () => await environment.SetAsync(SnmpV2Mib.SysContact, "noc", Stop));

        Assert.Equal("core-1", Assert.Single(partly.Written));
        KeyValuePair<string, Exception> refused = Assert.Single(partly.Failures);
        Assert.Equal("core-2", refused.Key);
        Assert.IsType<SnmpErrorException>(refused.Value);
        Assert.Contains("1 of 2 devices", partly.Message, StringComparison.Ordinal);
        Assert.Contains("core-2", partly.Message, StringComparison.Ordinal);

        IReadOnlyDictionary<string, string> now = await environment.GetAsync(SnmpV2Mib.SysContact, Stop);
        Assert.Equal(("noc", "nobody"), (now["core-1"], now["core-2"]));
    }

    [Fact]
    public async Task The_stream_answers_each_devices_outcome_stamped_with_its_name()
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment("by hand", lastWritable: false);

        List<SnmpVariableSample> outcomes = await environment
            .SetAsync([new Varbind(SnmpV2Mib.SysContact.Instance.ToOid(), SnmpValue.OctetString("noc"u8.ToArray()))], Stop).ToListAsync(Stop);

        Assert.Null(Assert.Single(outcomes, sample => sample.Target == "core-1").Failure);
        Assert.IsType<SnmpErrorException>(Assert.Single(outcomes, sample => sample.Target == "core-2").Failure);
    }

    /// <summary>Two devices of one name would hide one's outcome behind the other's, so nothing is sent.</summary>
    [Fact]
    public async Task Two_devices_of_one_name_are_refused_before_anything_is_sent()
    {
        await using var lab = new Lab();
        FathomScope both = FathomScope.Of("lab",
        [
            FathomScope.Of("dallas", [lab.Target("core-1", lab.Serve("a"))]),
            FathomScope.Of("austin", [lab.Target("core-1", lab.Serve("b"))]),
        ]);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await both.SetAsync(SnmpV2Mib.SysContact, "noc", Stop));

        Assert.Equal("nobody", await both.Scopes["dallas"]["core-1"].GetAsync(SnmpV2Mib.SysContact, Stop));
        Assert.Equal("nobody", await both.Scopes["austin"]["core-1"].GetAsync(SnmpV2Mib.SysContact, Stop));
    }

    /// <summary>Held as something that answers one value, a scope of two refuses rather than writing both and answering one.</summary>
    [Fact]
    public async Task A_write_that_answers_one_value_never_reaches_two_devices()
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment("by hand");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await ((ISnmpWritable)environment).SetAsync(SnmpV2Mib.SysContact, "noc", Stop));

        Assert.All((await environment.GetAsync(SnmpV2Mib.SysContact, Stop)).Values, contact => Assert.Equal("nobody", contact));
    }

    [Fact]
    public async Task A_branch_writes_what_it_covers_and_refuses_the_rest()
    {
        await using var lab = new Lab();
        ISnmpVariableScope system = lab.Environment("by hand")["core-1"].Variables["1.3.6.1.2.1.1"];

        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await system.SetAsync(IfMib.IfAdminStatus, Oid.Parse("1"), IfMib.IfAdminStatusValue.Down, Stop));
    }

    [Theory]
    [InlineData("YAML")]
    [InlineData("by hand")]
    public async Task A_read_only_level_is_read_only_however_far_beneath_it_you_go(string door)
    {
        await using var lab = new Lab();
        IFathomScope tree = lab.Environment(door);
        IFathomScope environment = tree.AsReadOnly();

        ISnmpWritable[] beneath =
        [
            environment,
            environment.Scopes["dallas"],
            environment.Scopes["dallas"]["core-1"],
            environment.Targets["core-1"],
            environment.Where(target => target.Name == "core-1"),
            .. environment,
            .. environment.Children,
            .. environment.Children[0].Children,
            environment.Targets["core-1"].Variables["1.3.6.1.2.1.1"],
            environment.Targets["core-1"].GetClient<SnmpV2Mib.Client>(),
            environment.Targets["core-1"].GetClient<SnmpV2Mib.Client>().Channel,
        ];
        Varbind[] write = [new(SnmpV2Mib.SysContact.Instance.ToOid(), SnmpValue.OctetString("noc"u8.ToArray()))];
        foreach (ISnmpWritable level in beneath)
            await Assert.ThrowsAsync<SnmpRefusedException>(async () => await level.SetAsync(write, Stop).ToListAsync(Stop));

        Assert.All((await environment.GetAsync(SnmpV2Mib.SysContact, Stop)).Values, contact => Assert.Equal("nobody", contact));
        await tree.SetAsync(SnmpV2Mib.SysContact, "noc", Stop);                              // a view: the tree itself is as it was
    }

    [Fact]
    public async Task A_confined_level_confines_everything_beneath_it()
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment("YAML").WithinSubtree(SnmpV2Mib.SysContact);
        IFathomTargetNode core1 = environment.Targets["core-1"];

        await environment.SetAsync(SnmpV2Mib.SysContact, "noc", Stop);
        Assert.Equal("noc", await core1.GetClient<SnmpV2Mib.Client>().GetAsync(SnmpV2Mib.SysContact, Stop));

        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await environment.SetAsync(SnmpV2Mib.SysName, "x", Stop));
        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await environment.GetAsync(SnmpV2Mib.SysName, Stop));
        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await core1.GetAsync(SnmpV2Mib.SysName, Stop));
        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await core1.GetClient<SnmpV2Mib.Client>().SetAsync(SnmpV2Mib.SysName, "x", Stop));
    }

    [Fact]
    public async Task A_read_only_client_reads_and_cannot_write()
    {
        await using var lab = new Lab();
        await using SnmpChannel channel = lab.Channel("core-1", lab.Serve("core-1"));
        SnmpV2Mib.Client client = new SnmpV2Mib.Client(channel).AsReadOnly();

        Assert.Equal("core-1", await client.GetAsync(SnmpV2Mib.SysName, Stop));
        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await client.SetAsync(SnmpV2Mib.SysName, "x", Stop));
    }
}
