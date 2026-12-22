// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// What is held across a changed configuration follows it, and a read of many devices never comes back short without saying
/// so (beta BRK-003, BRK-008, BRK-009, BRK-011, BRK-012, DEV-006).
/// </summary>
public sealed class HeldAcrossAReloadTests
{
    private const string Device = "Environments:lab:Scopes:dc-a:Targets:core-1";

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static ISnmpListener Serve(string name)
        => SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = name, SysContact = "nobody" }).Serve(community: "public", writeCommunity: "private");

    private static FathomContext Context(params (string Key, string Value)[] words)
        => FathomContext.From(new ConfigurationBuilder().AddInMemoryCollection(
            words.ToDictionary(word => word.Key, word => (string?)word.Value)).Build());

    [Fact]
    public async Task What_is_held_asks_the_device_the_configuration_has_now()
    {
        await using ISnmpListener first = Serve("d1"), second = Serve("d2");
        await using FathomContext context = Context(("Environments:lab:Community", "private"), ($"{Device}:Address", $"{first.EndPoint}"));
        IFathomScope environment = context.Environments["lab"];
        IFathomScope site = environment.Scopes["dc-a"];
        IFathomTargetNode node = site["core-1"];
        SnmpV2Mib.Client client = node.GetClient<SnmpV2Mib.Client>();
        IFathomScope view = environment.Where(target => target.Name == "core-1");
        IFathomScope guarded = environment.AsReadOnly();
        Assert.Equal("d1", await node.GetAsync(SnmpV2Mib.SysName, Stop));

        context.Set($"{Device}:Address", $"{second.EndPoint}");

        Assert.Equal("d2", await node.GetAsync(SnmpV2Mib.SysName, Stop));
        Assert.Equal("d2", await client.GetAsync(SnmpV2Mib.SysName, Stop));
        foreach (IFathomScope level in new[] { environment, site, view, guarded })
            Assert.Equal("d2", (await level.GetAsync(SnmpV2Mib.SysName, Stop))["core-1"]);
        Assert.Equal(second.EndPoint, node.Target.EndPoint);
        Assert.Equal("d2", (await node.WalkAsync("system", Stop).ToListAsync(Stop)).Single(sample => sample.Object.Name == "sysName.0").Value.ToString());

        await node.SetAsync(SnmpV2Mib.SysContact, "noc", Stop);
        Assert.Equal("noc", await context.Environments["lab"].Targets["core-1"].GetAsync(SnmpV2Mib.SysContact, Stop));
    }

    [Fact]
    public async Task A_device_added_beneath_a_held_level_is_of_it()
    {
        await using ISnmpListener first = Serve("d1"), second = Serve("d2");
        await using FathomContext context = Context(($"{Device}:Address", $"{first.EndPoint}"));
        IFathomScope environment = context.Environments["lab"];
        IFathomScope site = environment.Scopes["dc-a"];

        context.Set("Environments:lab:Scopes:dc-a:Targets:core-2:Address", $"{second.EndPoint}");

        Assert.Equal(["core-1", "core-2"], (await environment.GetAsync(SnmpV2Mib.SysName, Stop)).Keys.Order(StringComparer.Ordinal));
        Assert.Equal((2, 2), (site.Count, environment.Targets.Count));
        Assert.Equal("d2", await site["core-2"].GetAsync(SnmpV2Mib.SysName, Stop));
    }

    [Fact]
    public async Task A_held_device_the_configuration_no_longer_has_refuses_by_name()
    {
        await using ISnmpListener first = Serve("d1"), second = Serve("d2");
        await using FathomContext context = Context(
            ($"{Device}:Address", $"{first.EndPoint}"), ("Environments:lab:Scopes:dc-a:Targets:core-2:Address", $"{second.EndPoint}"));
        IFathomScope environment = context.Environments["lab"];
        IFathomTargetNode node = environment.Targets["core-1"];
        SnmpV2Mib.Client client = node.GetClient<SnmpV2Mib.Client>();
        IFathomScope view = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));

        context.Set(Device, null);

        foreach (Func<Task> use in new Func<Task>[]
        {
            async () => await node.GetAsync(SnmpV2Mib.SysName, Stop),
            async () => await node.SetAsync(SnmpV2Mib.SysContact, "x", Stop),
            async () => await node.WalkAsync("system", Stop).ToListAsync(Stop),
            async () => await client.GetAsync(SnmpV2Mib.SysName, Stop),
        })
        {
            InvalidOperationException gone = await Assert.ThrowsAsync<InvalidOperationException>(use);
            Assert.Contains("lab/dc-a/core-1", gone.Message, StringComparison.Ordinal);
        }

        Assert.Equal(["core-2"], (await view.GetAsync(SnmpV2Mib.SysName, Stop)).Keys);
        Assert.Equal("core-1", node.Name);

        context.Set($"{Device}:Address", $"{second.EndPoint}");                           // and is itself again once it is back
        Assert.Equal("d2", await node.GetAsync(SnmpV2Mib.SysName, Stop));
    }

    [Fact]
    public async Task A_device_moved_to_another_scope_is_still_that_device()
    {
        await using ISnmpListener agent = Serve("d1");
        await using FathomContext context = Context(($"{Device}:Address", $"{agent.EndPoint}"));
        var node = (FathomTargetNode)context.Environments["lab"].Targets["core-1"];

        context.Set(new Dictionary<string, object?> { [Device] = null, ["Environments:lab:Scopes:dc-b:Targets:core-1:Address"] = $"{agent.EndPoint}" });

        Assert.Equal("d1", await node.GetAsync(SnmpV2Mib.SysName, Stop));
        Assert.Contains("dc-b", node.Path, StringComparison.Ordinal);
    }

    /// <summary>A node made in code may be named apart from its channel: what it read and wrote is the node's.</summary>
    [Fact]
    public async Task A_node_named_apart_from_its_channel_answers_by_its_own_name()
    {
        await using ISnmpListener agent = Serve("d1");
        await using var exchange = new UdpSnmpExchange();
        SnmpTarget Named(string name) => new() { Name = name, EndPoint = agent.EndPoint, Community = "private" };
        await using var channel = new SnmpChannel(Named("chan"), exchange, new BerSnmpCodec());
        IFathomScope scope = FathomScope.Of("dc", [new FathomTargetNode(Named("node"), channel)]);

        Assert.Equal("d1", (await scope.GetAsync(SnmpV2Mib.SysName, Stop))["node"]);
        Assert.Equal("noc", (await scope.SetAsync(SnmpV2Mib.SysContact, "noc", Stop))["node"]);
    }

    [Fact]
    public async Task A_read_the_context_is_disposed_under_throws_and_is_not_short()
    {
        await using ISnmpListener agent = Serve("d1");
        using var silent = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        FathomContext context = Context(
            ("Environments:lab:Timeout", "00:00:30"),
            ("Environments:lab:Targets:live:Address", $"{agent.EndPoint}"), ("Environments:lab:Targets:dark:Address", $"{silent.LocalEndPoint}"));

        Task<IReadOnlyDictionary<string, string>> read = context.Environments.GetAsync(SnmpV2Mib.SysName, Stop).AsTask();
        await silent.ReceiveAsync(new byte[1500], Stop);                                    // it has been asked, and will not answer
        await context.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await read.WaitAsync(TimeSpan.FromSeconds(10), Stop));
    }

    [Fact]
    public async Task More_devices_than_the_exchange_has_slots_are_all_read()
    {
        await using ISnmpListener agent = Serve("d1");
        await using FathomContext context = Context([
            ("Exchange:InFlight", "2"), ("Exchange:Queue", "2"),
            .. Enumerable.Range(1, 40).Select(i => ($"Environments:lab:Targets:core-{i}:Address", $"{agent.EndPoint}"))]);

        Assert.Equal(40, (await context.Environments.GetAsync(SnmpV2Mib.SysName, Stop)).Count);
        Assert.Equal(40, (await context.Environments["lab"].Where(_ => true).GetAsync(SnmpV2Mib.SysName, Stop)).Count);
    }

    [Fact]
    public async Task A_device_there_was_no_room_to_ask_is_thrown_and_not_left_out()
    {
        await using var exchange = new UdpSnmpExchange(new SnmpExchangeOptions { InFlight = 1, Queue = 1 });
        using var silent = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        IFathomScope scope = FathomScope.Of("dc", [.. Enumerable.Range(1, 6).Select(i =>
        {
            var target = new SnmpTarget { Name = $"core-{i}", EndPoint = (IPEndPoint)silent.LocalEndPoint!, Timeout = TimeSpan.FromMilliseconds(200) };
            return (IFathomNode)new FathomTargetNode(target, new SnmpChannel(target, exchange, new BerSnmpCodec()));
        })]);

        SnmpOverloadedException refused = await Assert.ThrowsAsync<SnmpOverloadedException>(async () => await scope.GetAsync(SnmpV2Mib.SysName, Stop));

        Assert.Contains("'dc'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Exchange:InFlight", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Refused as the read is, at each level: a watch that filtered it out waited for ever.</summary>
    [Theory]
    [InlineData("configured")]
    [InlineData("by hand")]
    public async Task A_guarded_watch_outside_its_subtree_is_refused(string door)
    {
        await using ISnmpListener agent = Serve("d1");
        await using FathomContext context = Context(
            ($"{Device}:Address", $"{agent.EndPoint}"),
            ("Environments:lab:Variables:0:Objects:0", "sysName"), ("Environments:lab:Variables:0:Interval", "00:00:00.2"));
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint }, exchange, new BerSnmpCodec());
        TimeSpan? every = door == "configured" ? null : TimeSpan.FromMilliseconds(100);
        ISnmpQueryable[] levels = door == "configured"
            ? [context.Environments["lab"].WithinSubtree(SnmpV2Mib.SysContact), context.Environments["lab"].Targets["core-1"].WithinSubtree(SnmpV2Mib.SysContact)]
            : [channel.WithinSubtree(SnmpV2Mib.SysContact), new SnmpV2Mib.Client(channel).WithinSubtree(SnmpV2Mib.SysContact)];

        foreach (ISnmpQueryable level in levels)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            patience.CancelAfter(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<SnmpRefusedException>(async () => await (every is { } typed
                ? level.Watch(SnmpV2Mib.SysName, typed, patience.Token) : level.Watch(SnmpV2Mib.SysName, patience.Token)).FirstAsync(patience.Token));
            await Assert.ThrowsAsync<SnmpRefusedException>(async () => await (every is { } named
                ? level.Watch("sysName", named, patience.Token) : level.Watch("sysName", patience.Token)).FirstAsync(patience.Token));
        }
    }

    /// <summary>The same graph said in code polls what its variables say, so an interval in the call is refused there too.</summary>
    [Fact]
    public async Task A_tree_composed_in_code_is_a_configured_one()
    {
        await using ISnmpListener agent = Serve("d1");
        await using ServiceProvider services = new ServiceCollection()
            .AddFathom((FathomConfiguration fathom) => fathom.Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromMilliseconds(200))
                .Variable("sysName")
                .Target("core-1", $"{agent.EndPoint}"))).BuildServiceProvider();
        IFathomScope environment = services.GetRequiredService<FathomEnvironments>()["lab"];

        foreach (ISnmpQueryable level in new ISnmpQueryable[] { environment, environment.Targets["core-1"], environment.AsReadOnly() })
        {
            Assert.Contains("Variables", (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await level.Watch(SnmpV2Mib.SysContact, TimeSpan.FromSeconds(1), Stop).FirstAsync(Stop))).Message, StringComparison.Ordinal);
            Assert.Equal("d1", (await level.Watch(SnmpV2Mib.SysName, Stop).FirstAsync(Stop)).Value);
        }
    }
}
