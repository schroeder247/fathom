// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The notify view governs what a target is told</b> (RFC 3413 §3.3 step 3): a notification goes to a target
/// only when its <c>snmpTrapOID</c> and every varbind lie in the notify view the target's principal holds.
/// </summary>
public sealed class VacmNotifyViewTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid IfIndex3 = Oid.Parse("1.3.6.1.2.1.2.2.1.1.3");
    private static readonly Oid SysContact = Oid.Parse("1.3.6.1.2.1.1.4.0");

    private sealed class Recorder(SnmpTarget target) : ISnmpNotificationSender
    {
        public List<SnmpNotification> Sent { get; } = [];

        public SnmpTarget Target { get; } = target;

        public Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
        {
            Sent.Add(notification);
            return Task.FromResult(true);
        }
    }

    private static SnmpTarget Manager(UsmUser? user = null) => new()
    {
        Name = "nms",
        EndPoint = new IPEndPoint(IPAddress.Loopback, 162),
        Community = "traps",
        User = user,
    };

    private static SnmpNotification Trap(params Varbind[] varbinds)
        => new(null, null, PduType.TrapV2, LinkDown, TimeSpan.FromSeconds(5), varbinds);

    private static Vacm Interfaces() => new Vacm()
        .AddCommunity("traps", "nms")
        .AddView("events", "1.3.6.1.6.3.1.1.5", "1.3.6.1.2.1.2")
        .Grant("nms", notifyView: "events");

    /// <summary>A notification the view holds whole is sent.</summary>
    [Fact]
    public async Task A_notification_inside_the_notify_view_is_sent()
    {
        var recorder = new Recorder(Manager());

        bool sent = await recorder.WithVacm(Interfaces()).SendAsync(Trap(new Varbind(IfIndex3, SnmpValue.Integer(3))));

        Assert.True(sent);
        Assert.Single(recorder.Sent);
    }

    /// <summary>One varbind outside the view keeps the whole notification from that target.</summary>
    [Fact]
    public async Task A_varbind_outside_the_notify_view_withholds_the_notification()
    {
        var recorder = new Recorder(Manager());

        bool sent = await recorder.WithVacm(Interfaces()).SendAsync(
            Trap(new Varbind(IfIndex3, SnmpValue.Integer(3)), new Varbind(SysContact, SnmpValue.OctetString("ops"u8.ToArray()))));

        Assert.False(sent);
        Assert.Empty(recorder.Sent);
    }

    /// <summary>The notification's identity is judged too: a trap OID outside the view is not sent.</summary>
    [Fact]
    public async Task A_trap_oid_outside_the_notify_view_withholds_the_notification()
    {
        var recorder = new Recorder(Manager());
        Vacm vacm = new Vacm().AddCommunity("traps", "nms").AddView("ifOnly", "1.3.6.1.2.1.2").Grant("nms", notifyView: "ifOnly");

        bool sent = await recorder.WithVacm(vacm).SendAsync(Trap(new Varbind(IfIndex3, SnmpValue.Integer(3))));

        Assert.False(sent);
    }

    /// <summary>A group granted reads but no notify view is told nothing.</summary>
    [Fact]
    public async Task A_group_with_no_notify_view_is_told_nothing()
    {
        var recorder = new Recorder(Manager());
        Vacm vacm = new Vacm().AddCommunity("traps", "nms").AddView("all", "1.3.6.1").Grant("nms", readView: "all");

        Assert.False(await recorder.WithVacm(vacm).SendAsync(Trap()));
    }

    /// <summary>A v3 target is judged by its user at the level its keys give: a notify view granted at authPriv is not an authNoPriv user's.</summary>
    [Fact]
    public async Task A_v3_target_is_judged_at_the_level_its_user_holds()
    {
        Vacm vacm = new Vacm()
            .AddUser("nms", "nms")
            .AddView("events", "1.3.6.1.6.3.1.1.5")
            .Grant("nms", notifyView: "events", securityLevel: SnmpSecurityLevel.AuthPriv);
        var signedOnly = new Recorder(Manager(new UsmUser { UserName = "nms", Auth = AuthProtocol.HmacSha1, AuthPassword = "authpass1" }));
        var sealedToo = new Recorder(Manager(new UsmUser { UserName = "nms", Auth = AuthProtocol.HmacSha1, AuthPassword = "authpass1", Priv = PrivProtocol.Aes128, PrivPassword = "privpass1" }));

        Assert.False(await signedOnly.WithVacm(vacm).SendAsync(Trap()));
        Assert.True(await sealedToo.WithVacm(vacm).SendAsync(Trap()));
    }
}
