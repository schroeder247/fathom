// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Fathom.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>M1: SNMPv3 notifications are received.</b> A <see cref="UsmEngine"/> beside the receiver makes it
/// speak v3, as one beside a listener makes an agent speak it. RFC 3412 §6.4 splits the two notifications by
/// who is authoritative: a <b>trap's sender</b> is, so its keys are localized to the engine ID the datagram
/// itself names (net-snmp's <c>createUser -e</c>, without the declaration); an <b>inform's receiver</b> is,
/// so it answers discovery with its own engine ID, boots and time and acknowledges with a v3 Response.
/// Whatever USM refuses is counted in <see cref="UsmEngine.Stats"/>, logged, and never delivered.
/// </summary>
public sealed class V3NotificationReceiverTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid IfIndex7 = Oid.Parse("1.3.6.1.2.1.2.2.1.1.7");

    private static UsmUser Operator(string auth = "auth-pass-2026", string priv = "priv-pass-2026") => UsmUsers.Define("operator", u => u
        .WithAuth(AuthProtocol.HmacSha256, auth)
        .WithPriv(PrivProtocol.Aes128, priv));

    private static UsmUser Signer(string auth = "auth-pass-2026") => UsmUsers.Define("signer", u => u
        .WithAuth(AuthProtocol.HmacSha1, auth));

    private static UsmEngine Engine(params UsmUser[] users) => new(SnmpEngineIdentity.Create(99999), new InMemoryUsmUserStore(users));

    private static UdpSnmpNotificationReceiver Receiver(UsmEngine usm, ILogger? logger = null)
        => new(new IPEndPoint(IPAddress.Loopback, 0), usm: usm, logger: logger);

    private static V3SnmpNotificationSender Sender(UdpSnmpExchange exchange, IPEndPoint to, UsmUser user, SnmpEngineIdentity? identity = null)
        => new(exchange, RandomRequestIds.Shared, new CounterSaltSource(), identity ?? SnmpEngineIdentity.Create(32473), new SnmpTarget
        {
            Name = "manager",
            EndPoint = to,
            Version = SnmpVersion.V3,
            User = user,
            Timeout = TimeSpan.FromSeconds(2),
            Retries = 1,
        });

    private static async Task<SnmpNotification> FirstAsync(ISnmpNotificationReceiver receiver)
    {
        using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await foreach (SnmpNotification notification in receiver.WithCancellation(giveUp.Token))
            return notification;
        throw new TimeoutException("nothing arrived");
    }

    /// <summary>
    /// A trap signed and encrypted under the sender's engine: keys the receiver never saw localized are
    /// derived for that engine ID from the user it knows, and the notification arrives in clear, at v3.
    /// </summary>
    [Fact]
    public async Task An_authPriv_trap_localized_to_the_senders_engine_arrives()
    {
        UsmEngine usm = Engine(Operator());
        await using UdpSnmpNotificationReceiver receiver = Receiver(usm);
        await using var exchange = new UdpSnmpExchange();
        await using V3SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint, Operator());

        await SnmpNotifications.Trap(LinkDown, sender).Add(IfIndex7, SnmpValue.Integer(7)).SendAsync();
        SnmpNotification trap = await FirstAsync(receiver);

        Assert.Equal(SnmpVersion.V3, trap.Version);
        Assert.Equal(PduType.TrapV2, trap.Kind);
        Assert.Equal(LinkDown, trap.TrapOid);
        Assert.Equal(7, Assert.Single(trap).Value.As<int>());
        Assert.Null(trap.Community);
    }

    /// <summary>
    /// Two senders, two engines, one user: each trap authenticates under its own sender's engine, which is
    /// what a receiver that localized once (to its own engine, or to the first sender's) gets wrong.
    /// </summary>
    [Fact]
    public async Task One_user_is_received_from_every_senders_engine()
    {
        await using UdpSnmpNotificationReceiver receiver = Receiver(Engine(Signer()));
        await using var exchange = new UdpSnmpExchange();
        await using V3SnmpNotificationSender first = Sender(exchange, receiver.EndPoint, Signer(), SnmpEngineIdentity.Create(1111));
        await using V3SnmpNotificationSender second = Sender(exchange, receiver.EndPoint, Signer(), SnmpEngineIdentity.Create(2222));

        await SnmpNotifications.Trap(LinkDown, first).Add(IfIndex7, SnmpValue.Integer(1)).SendAsync();
        await SnmpNotifications.Trap(LinkDown, second).Add(IfIndex7, SnmpValue.Integer(2)).SendAsync();

        var seen = new List<int>();
        using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await foreach (SnmpNotification trap in receiver.WithCancellation(giveUp.Token))
        {
            seen.Add(trap[0].Value.As<int>());
            if (seen.Count == 2) break;
        }

        Assert.Equal([1, 2], seen);
    }

    /// <summary>
    /// An inform's receiver is authoritative: the sender discovers this engine (a Report carrying its id,
    /// boots and time), then sends the inform under keys localized to it, and is acknowledged by a v3
    /// Response — the sender's <c>true</c> is that acknowledgement, verified.
    /// </summary>
    [Fact]
    public async Task A_v3_inform_is_discovered_received_and_acknowledged()
    {
        UsmEngine usm = Engine(Operator());
        await using UdpSnmpNotificationReceiver receiver = Receiver(usm);
        await using var exchange = new UdpSnmpExchange();
        await using V3SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint, Operator());

        bool acknowledged = await SnmpNotifications.Inform(LinkDown, sender).Add(IfIndex7, SnmpValue.Integer(7)).SendAsync();
        SnmpNotification inform = await FirstAsync(receiver);

        Assert.True(acknowledged);
        Assert.Equal(PduType.InformRequest, inform.Kind);
        Assert.Equal(SnmpVersion.V3, inform.Version);
        Assert.Equal(1, usm.Stats[UsmStats.UnknownEngineIds]);    // the discovery, and nothing else refused
    }

    /// <summary>
    /// A trap under the wrong passphrase is counted (usmStatsWrongDigests), logged, and not delivered: the
    /// first thing the reader sees is the good trap sent after it.
    /// </summary>
    [Fact]
    public async Task A_trap_with_a_wrong_digest_is_counted_logged_and_not_delivered()
    {
        var logger = new FakeLogger();
        UsmEngine usm = Engine(Operator());
        await using UdpSnmpNotificationReceiver receiver = Receiver(usm, logger);
        await using var exchange = new UdpSnmpExchange();
        await using V3SnmpNotificationSender forger = Sender(exchange, receiver.EndPoint, Operator(auth: "not-the-passphrase"));
        await using V3SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint, Operator());

        await SnmpNotifications.Trap(LinkDown, forger).Add(IfIndex7, SnmpValue.Integer(666)).SendAsync();
        await SnmpNotifications.Trap(LinkDown, sender).Add(IfIndex7, SnmpValue.Integer(7)).SendAsync();
        SnmpNotification first = await FirstAsync(receiver);

        Assert.Equal(7, first[0].Value.As<int>());
        Assert.Equal(1, usm.Stats[UsmStats.WrongDigests]);
        Assert.Contains(logger.Collector.GetSnapshot(), r => r.Id.Id == 1506 && r.Message.Contains("usmStatsWrongDigests", StringComparison.Ordinal));
    }

    /// <summary>A user the receiver does not know is counted (usmStatsUnknownUserNames) and not delivered.</summary>
    [Fact]
    public async Task A_trap_from_an_unknown_user_is_counted_and_not_delivered()
    {
        UsmEngine usm = Engine(Operator());
        await using UdpSnmpNotificationReceiver receiver = Receiver(usm);
        await using var exchange = new UdpSnmpExchange();
        await using V3SnmpNotificationSender stranger = Sender(exchange, receiver.EndPoint, Signer());
        await using V3SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint, Operator());

        await SnmpNotifications.Trap(LinkDown, stranger).Add(IfIndex7, SnmpValue.Integer(666)).SendAsync();
        await SnmpNotifications.Trap(LinkDown, sender).Add(IfIndex7, SnmpValue.Integer(7)).SendAsync();

        Assert.Equal(7, (await FirstAsync(receiver))[0].Value.As<int>());
        Assert.Equal(1, usm.Stats[UsmStats.UnknownUserNames]);
    }

    /// <summary>
    /// A user provisioned for authPriv is received at authPriv only: the same user signing without
    /// encrypting is a downgrade, and what an operator configured as encrypted is not accepted in clear.
    /// </summary>
    [Fact]
    public async Task A_trap_below_the_users_level_is_not_delivered()
    {
        var logger = new FakeLogger();
        await using UdpSnmpNotificationReceiver receiver = Receiver(Engine(Operator()), logger);
        await using var exchange = new UdpSnmpExchange();
        UsmUser downgraded = UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-2026"));
        await using V3SnmpNotificationSender clear = Sender(exchange, receiver.EndPoint, downgraded);
        await using V3SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint, Operator());

        await SnmpNotifications.Trap(LinkDown, clear).Add(IfIndex7, SnmpValue.Integer(666)).SendAsync();
        await SnmpNotifications.Trap(LinkDown, sender).Add(IfIndex7, SnmpValue.Integer(7)).SendAsync();

        Assert.Equal(7, (await FirstAsync(receiver))[0].Value.As<int>());
        Assert.Contains(logger.Collector.GetSnapshot(), r => r.Id.Id == 1506);
    }

    /// <summary>
    /// A trap's timeliness is judged against what the receiver has learned of the sender's clock (RFC 3414
    /// §3.2 step 7b): once boots 5 has been seen, a trap claiming boots 4 is a replay — counted
    /// (usmStatsNotInTimeWindows) and not delivered.
    /// </summary>
    [Fact]
    public async Task A_trap_older_than_the_senders_clock_is_a_replay_and_not_delivered()
    {
        UsmEngine usm = Engine(Signer());
        await using UdpSnmpNotificationReceiver receiver = Receiver(usm);
        byte[] engine = SnmpEngineIdentity.Create(4444).EngineId.ToArray();
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        await socket.SendToAsync(SignedTrap(engine, boots: 5, time: 100, value: 1), receiver.EndPoint);
        await socket.SendToAsync(SignedTrap(engine, boots: 4, time: 900, value: 666), receiver.EndPoint);
        await socket.SendToAsync(SignedTrap(engine, boots: 5, time: 101, value: 2), receiver.EndPoint);

        var seen = new List<int>();
        using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await foreach (SnmpNotification trap in receiver.WithCancellation(giveUp.Token))
        {
            seen.Add(trap[0].Value.As<int>());
            if (seen.Count == 2) break;
        }

        Assert.Equal([1, 2], seen);
        Assert.Equal(1, usm.Stats[UsmStats.NotInTimeWindows]);
    }

    /// <summary>
    /// <b>A response names the request's context engine, not the responder's</b> (RFC 3412 §7.1 step 3). Net-SNMP's
    /// <c>snmpinform</c> sends an inform whose contextEngineID is its own engine — an inform's context is the
    /// sender's — and drops an acknowledgement naming the receiver's, so it timed out against an inform it had
    /// delivered. Found by the interop run, pinned here without it.
    /// </summary>
    [Fact]
    public async Task A_response_echoes_the_requests_context_engine()
    {
        byte[] engineId = Convert.FromHexString("80001F8880AABBCCDD01020304");
        byte[] senders = Convert.FromHexString("80001F8880597CD91E858F036B");
        UsmUser user = Signer();
        var usm = new UsmEngine(engineId, [user], engineBoots: 3);
        var credentials = new UsmCredentials { UserName = user.UserName, Auth = user.Auth, AuthKey = user.LocalizedAuthKey(engineId) };
        var request = new V3Message
        {
            MessageId = 7,
            Security = new UsmSecurityParameters { EngineId = engineId, EngineBoots = 3, EngineTime = usm.EngineTime, UserName = user.UserName },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = senders,
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 7, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)] },
            },
        };

        byte[]? answer = await usm.ProcessAsync(V3Codec.Encode(request, credentials, default), new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default)));
        V3Message response = V3Codec.Decode(answer!, _ => credentials, out bool authenticated, out _);

        Assert.True(authenticated);
        Assert.Equal(senders, response.ScopedPdu!.ContextEngineId.ToArray());
    }

    private static byte[] SignedTrap(byte[] engineId, int boots, int time, int value)
    {
        UsmUser user = Signer();
        var message = new V3Message
        {
            MessageId = value,
            Reportable = false,
            Security = new UsmSecurityParameters { EngineId = engineId, EngineBoots = boots, EngineTime = time, UserName = user.UserName },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = engineId,
                Pdu = new Pdu
                {
                    Type = PduType.TrapV2,
                    RequestId = value,
                    Varbinds =
                    [
                        new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(1)),
                        new Varbind(SnmpNotifications.SnmpTrapOid0, SnmpValue.ObjectIdentifier(LinkDown)),
                        new Varbind(IfIndex7, SnmpValue.Integer(value)),
                    ],
                },
            },
        };
        var credentials = new UsmCredentials { UserName = user.UserName, Auth = user.Auth, AuthKey = user.LocalizedAuthKey(engineId) };
        return V3Codec.Encode(message, credentials, default);
    }

    /// <summary>
    /// The configuration's way: a receiver declared under <c>Receivers:</c> receives v3 under the users the
    /// configuration's <c>Security</c> section declares, as an agent serves them.
    /// </summary>
    [Fact]
    public async Task A_receiver_from_the_configuration_receives_v3_under_the_configurations_users()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
            [
                new("Fathom:Receivers:traps:Bind", "127.0.0.1:0"),
                new("Fathom:Security:Users:0:Name", "operator"),
                new("Fathom:Security:Users:0:Auth", "HmacSha256"),
                new("Fathom:Security:Users:0:AuthPassword", "auth-pass-2026"),
                new("Fathom:Security:Users:0:Priv", "Aes128"),
                new("Fathom:Security:Users:0:PrivPassword", "priv-pass-2026"),
            ]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            ISnmpNotificationReceiver receiver = services.GetRequiredService<ISnmpNotificationReceiverFactory>().Create("traps");
            await using var exchange = new UdpSnmpExchange();
            await using V3SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint, Operator());

            bool acknowledged = await SnmpNotifications.Inform(LinkDown, sender).Add(IfIndex7, SnmpValue.Integer(7)).SendAsync();

            Assert.True(acknowledged);
            Assert.Equal(PduType.InformRequest, (await FirstAsync(receiver)).Kind);
        }
    }
}
