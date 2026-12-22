// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An answer is the device's that gave it.</b> A name may be two devices' — one in each environment, one in each scope
/// — and a target node is a scope of one: whichever way a device is reached, its values are never another's, and what was
/// written is never reported as not written.
/// </summary>
public sealed class SharedNameTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static ISnmpListener Agent(string name)
        => SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = name, SysContact = "nobody" }).Serve(community: "public", writeCommunity: "private");

    // Two devices called core-1, in two environments or in two scopes of one.
    private static FathomContext Two(string apart, ISnmpListener acme, ISnmpListener globex) => FathomContext.From(apart == "environments"
        ? new FathomConfiguration()
            .Environment("acme", level => level.WithCommunity("private").Target("core-1", acme.EndPoint.ToString()))
            .Environment("globex", level => level.WithCommunity("private").Target("CORE-1", globex.EndPoint.ToString()))
        : new FathomConfiguration()
            .Environment("lab", lab => lab.WithCommunity("private")
                .Scope("acme", scope => scope.Target("core-1", acme.EndPoint.ToString()))
                .Scope("globex", scope => scope.Target("core-1", globex.EndPoint.ToString()))));

    [Theory]
    [InlineData("environments")]
    [InlineData("scopes")]
    public async Task Each_set_a_scope_reads_holds_what_its_own_device_said(string apart)
    {
        await using ISnmpListener acme = Agent("acme's"), globex = Agent("globex's");
        await using FathomContext context = Two(apart, acme, globex);

        foreach (SnmpVariableSetCollection read in new[]
        {
            await context.Environments.GetVariablesAsync(["sysName"], cancellationToken: Stop),
            await context.Environments.GetSubtreeAsync("system", cancellationToken: Stop),
        })
        {
            Assert.Equal("acme's", Assert.Single(read, set => set.Target!.EndPoint.Equals(acme.EndPoint)).Get<string>("sysName"));
            Assert.Equal("globex's", Assert.Single(read, set => set.Target!.EndPoint.Equals(globex.EndPoint)).Get<string>("sysName"));
        }
    }

    [Theory]
    [InlineData("environments")]
    [InlineData("scopes")]
    public async Task An_answer_by_name_is_refused_when_two_devices_have_the_name(string apart)
    {
        await using ISnmpListener acme = Agent("acme's"), globex = Agent("globex's");
        await using FathomContext context = Two(apart, acme, globex);
        FathomEnvironments root = context.Environments;

        InvalidOperationException[] refused =
        [
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await root.GetAsync(SnmpV2Mib.SysName, Stop)),
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await root.GetAsync(SnmpV2Mib.SystemGroup.Definition, Stop)),
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await root.GetTableAsync("ifTable", cancellationToken: Stop)),
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await root.GetAsync<SnmpV2Mib.Snapshot>(Stop)),
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await root.SetAsync(SnmpV2Mib.SysContact, "noc", Stop)),
            Assert.Throws<InvalidOperationException>(() => root.GetClients<SnmpV2Mib.Client>()),
        ];

        Assert.All(refused, why =>
        {
            Assert.Contains("2 targets beneath", why.Message, StringComparison.Ordinal);
            Assert.Contains("acme/core-1", why.Message, StringComparison.Ordinal);
            Assert.Contains("globex/core-1", why.Message, StringComparison.OrdinalIgnoreCase);
        });
        Assert.All(await root.GetVariablesAsync(["sysContact"], cancellationToken: Stop), set => Assert.Equal("nobody", set.Get<string>("sysContact")));
    }

    [Fact]
    public async Task A_name_two_devices_beneath_share_names_neither_and_a_scopes_own_target_is_itself()
    {
        await using ISnmpListener own = Agent("own"), deeper = Agent("deeper");
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab
                .Scope("hq", hq => hq.Target("core-1", own.EndPoint.ToString()).Scope("rack", rack => rack.Target("core-1", deeper.EndPoint.ToString())))));
        IFathomScope hq = context.Environments["lab"]["hq"];

        Assert.Equal(own.EndPoint, hq["core-1"].Target.EndPoint);                          // hq/core-1, and not hq/rack/core-1
        Assert.False(((IFathomScope)context.Environments["lab"]).TryGet("core-1", out _));
        Assert.Contains("lab/hq/rack/core-1", Assert.Throws<InvalidOperationException>(() => ((IFathomScope)context.Environments["lab"])["core-1"]).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("guarded")]
    public async Task A_target_held_as_a_scope_is_a_scope_of_one(string held)
    {
        await using ISnmpListener agent = Agent("core-1");
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab.WithCommunity("private").Target("core-1", agent.EndPoint.ToString())));
        IFathomTargetNode node = context.Environments.Targets["core-1"];
        IFathomScope scope = held == "guarded" ? node.WithinSubtree("system") : node;

        Assert.Equal("core-1", Assert.Single(scope.Targets).Target.Name);
        Assert.Equal("core-1", (await scope.GetAsync(SnmpV2Mib.SysName, Stop))["core-1"]);
        Assert.Equal("noc", (await scope.SetAsync(SnmpV2Mib.SysContact, "noc", Stop))["core-1"]);
        Assert.Equal("noc", Assert.Single(await scope.GetVariablesAsync(["sysContact"], cancellationToken: Stop)).Get<string>("sysContact"));
        Assert.Equal("core-1", (await scope.GetClients<SnmpV2Mib.Client>()["core-1"].GetAsync(SnmpV2Mib.SysName, Stop)));
    }

    [Fact]
    public async Task A_node_whose_channel_has_another_name_is_still_answered_for()
    {
        await using ISnmpListener agent = Agent("core-1");
        await using var exchange = new UdpSnmpExchange();
        SnmpTarget node = new() { Name = "node", EndPoint = agent.EndPoint };
        await using FathomScope scope = FathomScope.Of("lab",
            [new FathomTargetNode(node, new SnmpChannel(new SnmpTarget { Name = "chan", EndPoint = agent.EndPoint, Community = "private" }, exchange, new BerSnmpCodec()))]);

        Assert.Equal("core-1", (await scope.GetAsync(SnmpV2Mib.SysName, Stop))["node"]);
        Assert.Equal("written", (await scope.SetAsync(SnmpV2Mib.SysContact, "written", Stop))["node"]);
    }

    [Fact]
    public async Task Two_scopes_devices_of_one_name_are_identified_apart()
    {
        await using ISnmpListener acme = Vendor(9), globex = Vendor(2636);
        await using FathomContext context = Two("scopes", acme, globex);

        Assert.Equal(2, await context.Environments.IdentifyAsync(Stop));

        Assert.Equal(9u, Enterprise("acme"));
        Assert.Equal(2636u, Enterprise("globex"));
        Assert.Null(context.Environments.Identity("lab", "core-1"));                       // the name says neither

        uint Enterprise(string scope) => context.Environments["lab"][scope]["core-1"].Target.Identity!.Enterprise!.Value;
        static ISnmpListener Vendor(uint enterprise)
            => SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1", SysDescr = "a router", SysObjectID = Oid.Parse($"1.3.6.1.4.1.{enterprise}.1") }).Serve(community: "private");
    }

    [Fact]
    public async Task A_monitors_current_holds_both_devices_of_one_name()
    {
        await using ISnmpListener acme = Agent("acme's"), globex = Agent("globex's");
        await using FathomContext context = Two("environments", acme, globex);
        await using FathomMonitor monitor = context.Environments.Watch(new FathomPollPlan([SnmpV2Mib.SysName.Instance.ToOid()], TimeSpan.FromMilliseconds(100)));

        for (int i = 0; i < 1500 && monitor.Current.Count(sample => sample.Failure is null) < 2; i++) await Task.Delay(10, Stop);

        Assert.Equal(["acme acme's", "globex globex's"], monitor.Current.Select(sample => $"{sample.Environment} {sample.Text}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Twins_of_two_devices_of_one_name_answer_apart()
    {
        await using SnmpServedTwins twins = Samples().Serve();
        SnmpTwin first = await twins.WhenServedAsync("core-1", Stop), second = await twins.WhenServedAsync("globex/core-1", Stop);

        Assert.Equal("acme's", Name(first));
        Assert.Equal("globex's", Name(second));
        Assert.Equal(2, twins.Count);

        static string Name(SnmpTwin twin) => twin.Single().Value.As<string>();
        static async IAsyncEnumerable<SnmpVariableSample> Samples()
        {
            foreach (string environment in new[] { "acme", "globex" })
                yield return new SnmpVariableSample(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString(Encoding.UTF8.GetBytes($"{environment}'s")), DateTimeOffset.UnixEpoch)
                { Environment = environment, Target = "core-1" };
            await Task.CompletedTask;
        }
    }

    [Fact]
    public void A_windows_latest_keeps_two_devices_of_one_name_apart()
    {
        SnmpVariableSample[] samples = [.. new[] { "acme", "globex" }.Select(environment =>
            new SnmpVariableSample(SnmpV2Mib.SysUpTime.Instance.ToOid(), SnmpValue.TimeTicks(1), DateTimeOffset.UnixEpoch) { Environment = environment, Target = "core-1" })];

        Assert.Equal(2, new SnmpVariableSampleBatch(DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(1), samples).Latest.Count);
    }
}
