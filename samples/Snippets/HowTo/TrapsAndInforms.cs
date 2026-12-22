// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Threading.Channels;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.HowTo;

// docfx/articles/how-to/traps-and-informs.md: one builder to send, one stream to receive, v2c and v3.
internal static class TrapsAndInforms
{
    public static async Task<(ISnmpNotificationSender Sender, Oid LinkDown)> TrapAsync(FathomContext context)
    {
        #region traps-and-informs-trap
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        ISnmpNotificationSender sender = context.Services.GetRequiredService<ISnmpNotificationSenderFactory>()
            .Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint });

        await sender.Trap(new IfMib.LinkDownNotification
        {
            IfIndex = 7,                                                          // also says which row the other two are of
            IfAdminStatus = IfMib.IfAdminStatusValue.Up,
            IfOperStatus = IfMib.IfOperStatusValue.Down,
        }).SendAsync();

        await foreach (SnmpNotificationSample<IfMib.LinkDownNotification> down in receiver.OfType(IfMib.LinkDown))
        {
            Console.WriteLine($"port {down.Value.IfIndex} on {down.Received.Source}: admin {down.Value.IfAdminStatus}, oper {down.Value.IfOperStatus}");
            break;
        }
        #endregion
        return (sender, IfMib.LinkDown.Oid);
    }

    [ConfigurationExample("traps-and-informs-receiver-configuration")]
    public static FathomConfiguration ReceiverConfiguration()
    {
        #region traps-and-informs-receiver-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .Receiver("traps", traps => traps.WithBind("0.0.0.0:162").WithBuffer(1000, BoundedChannelFullMode.DropOldest));
        #endregion
        return configuration;
    }

    public static async Task ReceiversAsync(FathomContext context)
    {
        #region traps-and-informs-receivers
        await using ISnmpNotificationReceiver traps = context.Receivers.Create("traps");
        await foreach (SnmpNotification notification in traps)
            Console.WriteLine($"{notification.Kind} {context.Mib.Describe(notification.TrapOid)} from {notification.Source}");
        #endregion
    }

    public static async Task ConsumeAsync(ISnmpNotificationReceiver traps, FathomContext context)
    {
        #region traps-and-informs-consume
        await foreach (SnmpNotification notification in traps)
        {
            if (notification.As(IfMib.LinkDown) is { } down)
                Console.WriteLine($"port {down.IfIndex} on {notification.Source} went down at {notification.ReceivedAt:HH:mm:ss}");
            else
                Console.WriteLine($"{context.Mib.Describe(notification.TrapOid)}: {string.Join(", ", notification.Select(v => $"{context.Mib.Describe(v.Oid)} = {v.Value}"))}");
        }
        #endregion
    }

    public static async Task<bool> InformAsync(ISnmpNotificationSender sender, Oid linkDown)
    {
        #region traps-and-informs-inform
        bool acknowledged = await SnmpNotifications.Inform(linkDown, sender)
            .Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), SnmpValue.Integer(7))
            .SendAsync();

        Console.WriteLine(acknowledged ? "the manager has it" : "the manager never answered");
        #endregion
        return acknowledged;
    }

    public static async Task EveryManagerAsync(FathomContext context, Oid linkDown)
    {
        #region traps-and-informs-every-manager
        var primary = new SnmpTarget { Name = "nms-1", EndPoint = IPEndPoint.Parse("10.0.0.20:162") };
        var secondary = new SnmpTarget { Name = "nms-2", EndPoint = IPEndPoint.Parse("10.0.0.21:162") };
        SnmpNotificationSenderCollection managers = context.Services.GetRequiredService<ISnmpNotificationSenderFactory>()
            .CreateSenders([primary, secondary]);

        IReadOnlyList<(SnmpTarget Target, bool Ok)> results = await SnmpNotifications.Inform(linkDown).SendAsync(managers);
        foreach ((SnmpTarget manager, bool ok) in results)
            Console.WriteLine($"{manager.Name}: {(ok ? "acknowledged" : "silent")}");
        #endregion
    }

    public static async Task ByTagAsync(FathomContext context, Oid linkDown, SnmpTarget[] targets)
    {
        #region traps-and-informs-by-tag
        var notify = new SnmpNotifyConfiguration()
            .AddNotify("to-nms", tag: "nms", SnmpNotifyType.Inform)
            .AddNotify("to-ops", tag: "ops")
            .AddFilter("links-only", f => f.Include("1.3.6.1.6.3.1.1.5.3").Include("1.3.6.1.6.3.1.1.5.4").Include("1.3.6.1.2.1.2"))
            .Filter("ops-pager", "links-only");
        SnmpNotificationSenderCollection senders = notify.Senders(
            context.Services.GetRequiredService<ISnmpNotificationSenderFactory>(), targets);

        await SnmpNotifications.Trap(linkDown).SendAsync(senders);
        #endregion
    }

    public static async Task ServedAsync(FathomContext context, Oid linkDown, SnmpTarget[] targets)
    {
        #region traps-and-informs-served
        var agent = new SnmpAgent(SnmpVariableSet.Empty(), writeCommunity: "private");
        var notify = new SnmpNotifyConfiguration()
            .AddNotify("to-nms", tag: "nms", SnmpNotifyType.Inform)
            .ServeOn(agent, targets);          // the rows are the agent's now, nonVolatile: a manager's SET changes them

        // Per notification: the senders the tables name as they stand.
        await SnmpNotifications.Trap(linkDown).SendAsync(
            notify.Senders(context.Services.GetRequiredService<ISnmpNotificationSenderFactory>()));
        #endregion
    }

    public static async Task V3Async(FathomContext context, Oid linkDown)
    {
        #region traps-and-informs-v3-receiver
        IUsmUserStore users = UsmUsers.Inline(u => u
            .AddUser("ops", x => x.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234")));
        var usm = new UsmEngine(SnmpEngineIdentity.FromFile("/var/lib/fathom/receiver.state", enterpriseNumber: 32473), users);

        await using var v3 = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), usm: usm);
        #endregion

        #region traps-and-informs-v3-sender
        UsmUser ops = UsmUsers.Define("ops", u => u
            .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
            .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

        ISnmpNotificationSender secure = context.Services.GetRequiredService<ISnmpNotificationSenderFactory>().Create(new SnmpTarget
        {
            Name = "manager",
            EndPoint = v3.EndPoint,
            Version = SnmpVersion.V3,
            User = ops,
        });
        await SnmpNotifications.Trap(linkDown, secure).SendAsync();
        #endregion
    }

    [ConfigurationExample("traps-and-informs-v3-configuration")]
    public static FathomConfiguration V3Configuration()
    {
        #region traps-and-informs-v3-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("ops", AuthProtocol.HmacSha256, "auth-pass-1234", PrivProtocol.Aes128, "priv-pass-1234")
            .Receiver("traps", traps =>
            {
                traps.WithBind("0.0.0.0:162");
                traps.EngineIdFile = "/var/lib/fathom/receiver.state";
            });
        #endregion
        return configuration;
    }
}
