// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
#region tutorial-serve-and-proxy-usings
using Microsoft.Extensions.DependencyInjection;
#endregion

namespace Snippets.Tutorial;

// docfx/articles/tutorial/07-serve-and-proxy.md: a snapshot served, the plane served as twins, history replayed, notifications.
internal static class ServeAndProxy
{
    public static async Task StartAsync(FathomContext context, FathomEnvironment environment, Func<IFathomTargetNode, ISnmpChannelFactory, FathomDataPlane, Task> steps)
    {
        #region tutorial-serve-and-proxy-start
        IFathomTargetNode core = environment.Targets["core-1"];
        ISnmpChannelFactory factory = context.Channels;
        await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)) { IntervalFixed = true });
        #endregion
        await steps(core, factory, plane);
    }

    public static async Task SnapshotAsync(IFathomTargetNode core, ISnmpChannelFactory factory)
    {
        #region tutorial-serve-and-proxy-snapshot
        SnmpVariableSet snapshot = await core.GetSubtreeAsync("system");
        await using ISnmpListener proxy = snapshot.Serve(new IPEndPoint(IPAddress.Loopback, 17170), community: "public");

        ISnmpChannel viaProxy = factory.Create(new SnmpTarget { Name = "proxy", EndPoint = proxy.EndPoint });
        Console.WriteLine((await viaProxy.GetVariablesAsync(["sysName"])).Get<string>("sysName"));
        #endregion
    }

    [ConfigurationExample("tutorial-serve-and-proxy-agent")]
    public static FathomConfiguration Agent()
    {
        #region tutorial-serve-and-proxy-agent
        FathomConfiguration agents = new FathomConfiguration()
            .Agent("sim", sim => sim
                .WithBind("0.0.0.0:161")
                .WithCommunity("public")
                .WithNetworkCommunity("10.0.0.0/8", "ops"));   // the longest prefix wins; a listed network with another community earns silence
        #endregion
        return agents;
    }

    public static async Task PlaneAsync(FathomDataPlane plane, ISnmpChannelFactory factory)
    {
        #region tutorial-serve-and-proxy-plane
        await using SnmpServedTwins twins = plane.Serve();                                 // one twin per target, on its own socket
        await Task.WhenAll(twins.WhenServedAsync("core-1"), twins.WhenServedAsync("core-2")); // a twin is bound when its target first reports
        ISnmpChannel viaTwin = factory.Create(new SnmpTarget { Name = "core-1 (proxy)", EndPoint = twins.EndPoints["core-1"] });
        SnmpVariableSet read = await viaTwin.GetVariablesAsync(["ifInOctets.1", "sysUpTime"]);
        Console.WriteLine($"{twins.Count} twins; core-1's twin answers ifInOctets.1 = {read["ifInOctets.1"]}");
        #endregion
    }

    public static async Task ReplayAsync()
    {
        #region tutorial-serve-and-proxy-replay
        SnmpVariableSample[] yesterday =
        [
            new(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-9"), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
            new(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(31337), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
        ];
        await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-9", EndPoint = SnmpAddress.Parse("10.0.0.9") });
        await twin.WriteAsync(yesterday.ToAsyncEnumerable());                              // a store's ReadAsync feeds it the same way
        await using var core9 = new FathomTargetNode(twin.Target, twin);
        await using var replayed = new FathomEnvironment([FathomScope.Of("archive", [core9])], name: "yesterday");

        await foreach (SnmpVariableSample sample in replayed.GetAsync(["sysName", "ifInOctets.1"]))
            Console.WriteLine($"{sample.Environment}/{sample.Scope}/{sample.Target} {sample} (from {sample.At:yyyy-MM-dd})");
        #endregion
    }

    public static async Task TrapsAndInformsAsync(FathomContext context)
    {
        #region tutorial-serve-and-proxy-traps
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        ISnmpNotificationSender sender = context.Services.GetRequiredService<ISnmpNotificationSenderFactory>()
            .Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint });

        await SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender)             // linkDown
            .Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), SnmpValue.Integer(7))
            .SendAsync();

        await foreach (SnmpNotification trap in receiver)
        {
            Console.WriteLine($"{SnmpMib.Default.Describe(trap.TrapOid)} from {trap.Source}: {string.Join(", ", trap.Varbinds.Select(v => $"{SnmpMib.Default.Describe(v.Oid)} = {v.Value}"))}");
            break;
        }
        #endregion
    }
}
