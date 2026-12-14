// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.Concepts;

// docfx/articles/concepts/components.md: every component alone, then the verb it composes into.
internal static class Components
{
    public static async Task SetupAsync()
    {
        #region components-setup
        await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
        ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();
        SnmpMib mib = provider.GetRequiredService<SnmpMib>();
        var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "public" };
        #endregion
    }

    public static void WireValues()
    {
        #region components-wire-values
        Oid oid = Oid.Parse("1.3.6.1.2.1.1.3.0");
        SnmpValue value = SnmpValue.TimeTicks(4200);
        var varbind = new Varbind(oid, value);
        Console.WriteLine(varbind.Value.Type);        // prints: TimeTicks
        Console.WriteLine(value.As<TimeSpan>());      // prints: 00:00:42
        #endregion
    }

    public static void Target()
    {
        #region components-target
        var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "public", Retries = 1 };
        Console.WriteLine(target.Name);               // prints: core-1
        #endregion
    }

    public static async Task ChannelAsync(SnmpTarget target, SnmpMib mib)
    {
        #region components-channel
        await using var exchange = new UdpSnmpExchange();
        await using ISnmpChannel channel = new SnmpChannel(target, exchange, new BerSnmpCodec()).WithMib(mib);
        await foreach (SnmpVariableSample sample in channel.GetAsync([mib.Reference("sysName")]))
            Console.WriteLine($"{sample.Object.Name} = {sample.Value}");   // prints: sysName.0 = core-1
        #endregion
    }

    public static void Mib()
    {
        #region components-mib
        SnmpMib mib = SnmpMib.Default;
        Console.WriteLine(mib.Reference("ifInOctets.3").Oid);            // prints: 1.3.6.1.2.1.2.2.1.10.3
        Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.1.5.0")));  // prints: sysName.0
        #endregion
    }

    public static SnmpVariableSet VariableSet(SnmpMib mib)
    {
        #region components-variable-set
        SnmpVariableSet data = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim-1"))], mib);
        Console.WriteLine(data.Get<string>("sysName"));                 // prints: sim-1
        #endregion
        return data;
    }

    public static async Task TableAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region components-table
        SnmpTable table = await channel.TableAsync("ifTable", mib);
        foreach (SnmpRow row in table) Console.WriteLine($"{row.Index}: {row.Get<string>("ifDescr")}");   // prints: 1: lo
        #endregion
    }

    [ConfigurationExample("components-tree")]
    public static FathomConfiguration Tree()
    {
        #region components-tree
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1").Target("core-2", "10.0.0.2")));
        #endregion
        return configuration;
    }

    public static async Task TreeContextAsync(FathomConfiguration configuration)
    {
        #region components-tree-context
        await using FathomContext context = FathomContext.From(configuration);
        Console.WriteLine(context.Environments.Targets.Count);           // prints: 2
        Console.WriteLine(context.Environments["lab"]["dc-a"]["core-1"].Target.Name);   // prints: core-1
        #endregion
    }

    public static async Task MonitorAsync(FathomContext context, SnmpMib mib)
    {
        #region components-monitor
        await using FathomMonitor monitor = context.Environments.Observe(new FathomPollPlan([mib.Reference("sysUpTime")], TimeSpan.FromSeconds(10)));
        await foreach (SnmpVariableSample sample in monitor)
            Console.WriteLine($"{sample.Target}: {sample.Object.Name} = {sample.Value}");   // prints: core-1: sysUpTimeInstance = 00:00:42
        #endregion
    }

    public static async Task PlaneAsync(FathomContext context, SnmpMib mib)
    {
        #region components-plane
        await using var plane = new FathomDataPlane(context.Environments, new FathomPollPlan([mib.Reference("ifOperStatus")], TimeSpan.FromSeconds(30)));
        await foreach (SnmpVariableSample down in plane.Where("Value.ToInt64() == 2"))
            Console.WriteLine($"{down.Target}: {down.Object.Name} is down");
        #endregion
    }

    public static async Task AgentAsync(SnmpVariableSet data)
    {
        #region components-agent
        await using ISnmpListener agent = data.Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public");
        Console.WriteLine(agent.EndPoint.Port > 0);                      // prints: True
        #endregion
    }

    public static async Task TwinsAsync(FathomDataPlane plane)
    {
        #region components-twins
        await using SnmpServedTwins twins = plane.Serve(community: "public");
        foreach ((string name, IPEndPoint endPoint) in twins.EndPoints) Console.WriteLine($"{name} served at {endPoint}");
        #endregion
    }

    public static async Task NotificationsAsync(ISnmpNotificationSender sender)
    {
        #region components-notifications
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        bool acknowledged = await SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender).SendAsync();
        await foreach (SnmpNotification notification in receiver) Console.WriteLine(notification.TrapOid);
        #endregion
        _ = acknowledged;
    }

    public static string Templates(FathomPollPlan plan, SnmpMib mib)
    {
        #region components-templates
        string yaml = new ZabbixTemplateExporter("Acme Switch", "Templates/Network").Export(plan, mib);
        #endregion
        return yaml;
    }
}
