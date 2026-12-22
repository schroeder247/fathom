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
        public IFathomScope Environment(string door, bool lastWritable = true, bool polled = false)
        {
            ISnmpListener[] agents = [Serve("core-1"), Serve("core-2", lastWritable)];
            if (door == "by hand")
                return FathomScope.Of("lab", [FathomScope.Of("dallas", [Target("core-1", agents[0]), Target("core-2", agents[1])])]);

            string yaml = $$"""
                Environments:
                  lab:
                    Community: private
                    {{(polled ? "Variables: [ { Objects: [sysName, sysUpTime], Interval: '00:00:00.2' } ]" : "")}}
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

    private static readonly TimeSpan Often = TimeSpan.FromMilliseconds(100);

    /// <summary>Two devices answer a watch of the site and of the environment, one a watch of the target, the branch, the client and the channel.</summary>
    [Fact]
    public async Task One_object_is_watched_at_every_level_composed_by_hand()
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment("by hand");
        IFathomTargetNode core1 = environment.Targets["core-1"];

        foreach (IFathomScope level in new[] { environment, environment.Scopes["dallas"] })
            Assert.Equal(["core-1", "core-2"], await DevicesAsync(level.Watch(SnmpV2Mib.SysName, Often, Stop), 2));
        foreach (ISnmpQueryable one in new ISnmpQueryable[] { core1, core1.Variables["1.3.6.1.2.1.1"], core1.GetClient<SnmpV2Mib.Client>(), core1.GetClient<SnmpV2Mib.Client>().Channel })
            Assert.Equal("core-1", (await one.Watch(SnmpV2Mib.SysName, Often, Stop).FirstAsync(Stop)).Value);
        Assert.Equal("core-1", (await core1.GetClient<SnmpV2Mib.Client>().Watch(SnmpV2Mib.SysName, Often, Stop).FirstAsync(Stop)).Target);
    }

    [Fact]
    public async Task What_the_configuration_polls_is_watched_at_every_level_of_it()
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment("YAML", polled: true);
        IFathomTargetNode core1 = environment.Targets["core-1"];

        foreach (IFathomScope level in new[] { environment, environment.Scopes["dallas"], environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal)), environment.AsReadOnly() })
            Assert.Equal(["core-1", "core-2"], await DevicesAsync(level.Watch(SnmpV2Mib.SysName, Stop), 2));

        SnmpValueSample<string> named = await core1.Watch(SnmpV2Mib.SysName, Stop).FirstAsync(Stop);
        Assert.Equal(("core-1", "core-1", "dallas", "lab"), (named.Value, named.Target, named.Scope, named.Environment));
        Assert.Equal("core-1", (await core1.Variables[SnmpV2Mib.SysName.Instance.Value.ToString()].Watch(SnmpV2Mib.SysName, Stop).FirstAsync(Stop)).Value);
        Assert.Equal(["sysName.0", "sysUpTimeInstance"], (await core1.Watch(Stop).Take(2).ToListAsync(Stop)).Select(sample => sample.Object.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("YAML")]
    [InlineData("by hand")]
    public async Task A_watch_of_what_nothing_polls_says_what_to_write(string door)
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment(door, polled: true);

        foreach (ISnmpQueryable level in new ISnmpQueryable[] { environment, environment.Scopes["dallas"], environment.Targets["core-1"] })
        {
            InvalidOperationException nothing = await Assert.ThrowsAsync<InvalidOperationException>(async () => await level.Watch(SnmpV2Mib.SysContact, Stop).FirstAsync(Stop));
            Assert.Contains("sysContact", nothing.Message, StringComparison.Ordinal);
            Assert.Contains(door == "YAML" ? "Variables: [ { Objects: [sysContact" : "TimeSpan.FromSeconds", nothing.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_configured_level_does_not_take_an_interval_from_the_call()
    {
        await using var lab = new Lab();
        IFathomScope environment = lab.Environment("YAML", polled: true);

        foreach (ISnmpQueryable level in new ISnmpQueryable[] { environment, environment.Scopes["dallas"], environment.Targets["core-1"], environment.AsReadOnly() })
            Assert.Contains("Variables", (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await level.Watch(SnmpV2Mib.SysContact, Often, Stop).FirstAsync(Stop))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_that_stops_answering_does_not_stop_the_others()
    {
        await using var lab = new Lab();
        ISnmpListener gone = lab.Serve("core-2");
        SnmpChannel down = new(new SnmpTarget { Name = "core-2", EndPoint = gone.EndPoint, Community = "private", Timeout = TimeSpan.FromMilliseconds(100), Retries = 0 },
            new UdpSnmpExchange(), new BerSnmpCodec());
        await gone.DisposeAsync();
        FathomScope site = FathomScope.Of("dallas", [lab.Target("core-1", lab.Serve("core-1")), new FathomTargetNode(down.Target, down)]);

        Assert.Equal(["core-1"], await FromAsync(site.Watch(SnmpV2Mib.SysName, Often, Stop), 3));
        SnmpVariableSample failed = await site.Watch("sysName", Often, Stop).FirstAsync(sample => sample.Failure is not null, Stop);
        Assert.Equal("core-2", failed.Target);                                                  // by name, the failure is a sample too
    }

    /// <summary>Two watchers of one object are one poll: joined by the second, and still running for it when the first leaves.</summary>
    [Fact]
    public async Task Watchers_of_one_object_share_one_poll()
    {
        await using var lab = new Lab();
        await using SnmpChannel channel = lab.Channel("core-1", lab.Serve("core-1"));
        var asked = new Counting(channel);
        var client = new SnmpV2Mib.Client(asked);
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var plan = new FathomPollPlan([SnmpV2Mib.SysName], TimeSpan.FromSeconds(10));
        var target = new FathomTargetNode(asked.Target, asked, clock: clock);

        FathomMonitor first = target.Watch(plan);
        await using FathomMonitor second = target.Watch(plan);
        await using IAsyncEnumerator<SnmpVariableSample> one = first.GetAsyncEnumerator(Stop);
        await using IAsyncEnumerator<SnmpVariableSample> two = second.GetAsyncEnumerator(Stop);
        Task<bool> toOne = one.MoveNextAsync().AsTask(), toTwo = two.MoveNextAsync().AsTask();
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await toOne);
        Assert.True(await toTwo);
        Assert.Equal(1, asked.Gets);

        await first.DisposeAsync();
        Assert.False(await one.MoveNextAsync());                                                // the first's stream ends with it
        toTwo = two.MoveNextAsync().AsTask();
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await toTwo);                                                               // and the second's goes on
        Assert.Equal(2, asked.Gets);
        await second.DisposeAsync();

        // The same through the calls a developer writes, over one channel and a client of it.
        int before = asked.Gets;
        await using IAsyncEnumerator<SnmpValueSample<string>> wire = asked.Watch(SnmpV2Mib.SysName, Often, Stop).GetAsyncEnumerator(Stop);
        await using IAsyncEnumerator<SnmpValueSample<string>> typed = client.Watch(SnmpV2Mib.SysName, Often, Stop).GetAsyncEnumerator(Stop);
        Task<bool> toWire = wire.MoveNextAsync().AsTask(), toTyped = typed.MoveNextAsync().AsTask();
        Assert.True(await toWire);
        Assert.True(await toTyped);
        Assert.Equal(wire.Current.At, typed.Current.At);                                        // one answer, given to both
        Assert.True(asked.Gets > before);
    }

    /// <summary>The plane, a site's watch and a target's are one poll of the device, because the configuration declared one.</summary>
    [Fact]
    public async Task Everyone_watching_what_the_configuration_polls_shares_the_planes_poll()
    {
        await using var lab = new Lab();
        await using SnmpChannel channel = lab.Channel("core-1", lab.Serve("core-1"));
        var asked = new Counting(channel);
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        IConfigurationSection section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dallas:Targets:core-1:Address"] = "10.0.0.1",
            ["Fathom:Environments:lab:Variables:0:Objects:0"] = "sysName",
            ["Fathom:Environments:lab:Variables:0:Interval"] = "10s",
        }).Build().GetSection("Fathom");
        await using FathomEnvironments root = FathomEnvironments.Build(section, channels: _ => asked, clock: clock);
        await using var plane = new FathomDataPlane(root, FathomPollPlan.Declared);

        await using IAsyncEnumerator<SnmpValueSample<string>> site = root["lab"].Scopes["dallas"].Watch(SnmpV2Mib.SysName, Stop).GetAsyncEnumerator(Stop);
        await using IAsyncEnumerator<SnmpValueSample<string>> one = root.Targets["core-1"].Watch(SnmpV2Mib.SysName, Stop).GetAsyncEnumerator(Stop);
        await using IAsyncEnumerator<SnmpVariableSample> all = plane.GetAsyncEnumerator(Stop);
        Task<bool>[] next = [site.MoveNextAsync().AsTask(), one.MoveNextAsync().AsTask(), all.MoveNextAsync().AsTask()];
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.All(await Task.WhenAll(next), Assert.True);
        Assert.Equal(1, asked.Gets);
    }

    // The first so many devices heard from: each polls on its own clock, so one may answer twice before another answers once.
    private static async Task<IReadOnlyList<string>> DevicesAsync(IAsyncEnumerable<SnmpValueSample<string>> samples, int devices)
        => [.. (await samples.Select(sample => sample.Target!).Distinct().Take(devices).ToListAsync(Stop)).Order(StringComparer.Ordinal)];

    private static async Task<IReadOnlyList<string>> FromAsync(IAsyncEnumerable<SnmpValueSample<string>> samples, int first)
        => [.. (await samples.Take(first).ToListAsync(Stop)).Select(sample => sample.Target!).Distinct().Order(StringComparer.Ordinal)];

    private sealed class Counting(ISnmpChannel inner) : SnmpChannelDecorator(inner)
    {
        private int _gets;

        public int Gets => Volatile.Read(ref _gets);

        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _gets);
            return base.GetAsync(objects, cancellationToken);
        }
    }
}
