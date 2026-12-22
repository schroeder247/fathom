// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Core.Tests.Compiled;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A NOTIFICATION-TYPE is a class, as a table is</b>: what the MIB says a trap carries is what C# sends and what it
/// receives, over the real wire, whichever version carried it.
/// </summary>
public sealed class TypedNotificationTests
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    private static SnmpNotificationSender To(IPEndPoint manager, ISnmpExchange exchange, SnmpVersion version = SnmpVersion.V2c) => new(
        exchange, new BerSnmpCodec(), RandomRequestIds.Shared, new SnmpTarget { Name = "manager", EndPoint = manager, Version = version, Retries = 0 });

    /// <summary>The row comes from the notification's own <c>ifIndex</c>: nobody writes an OID, sending or receiving. Version 1 too (RFC 3584).</summary>
    [Theory]
    [InlineData(SnmpVersion.V1)]
    [InlineData(SnmpVersion.V2c)]
    public async Task A_link_down_is_sent_and_received_as_its_mib_type(SnmpVersion version)
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();
        SnmpNotificationSender sender = To(receiver.EndPoint, exchange, version);

        await sender.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.1")).SendAsync(Cancelled);       // a coldStart, which is not one
        await sender.Trap(new IfMib.LinkDownNotification { IfIndex = 3, IfAdminStatus = IfMib.IfAdminStatusValue.Up, IfOperStatus = IfMib.IfOperStatusValue.Down }).SendAsync(Cancelled);

        SnmpNotificationSample<IfMib.LinkDownNotification> down = await receiver.OfType(IfMib.LinkDown).FirstAsync(Cancelled).AsTask().WaitAsync(Eventually.Patience, Cancelled);
        Assert.Equal(3, down.Value.IfIndex);
        Assert.Equal(IfMib.IfAdminStatusValue.Up, down.Value.IfAdminStatus);
        Assert.Equal(IfMib.IfOperStatusValue.Down, down.Value.IfOperStatus);
        Assert.Equal(Oid.Parse("3"), down.Value.Index);
        Assert.Equal(version, down.Received.Version);
        Assert.Equal(IPAddress.Loopback, down.Received.Source!.Address);
    }

    /// <summary>An inform is acknowledged, and is the same type.</summary>
    [Fact]
    public async Task An_inform_carries_the_same_type()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();

        Assert.True(await To(receiver.EndPoint, exchange).Inform(new IfMib.LinkUpNotification { IfIndex = 7 }).SendAsync(Cancelled));

        SnmpNotificationSample<IfMib.LinkUpNotification> up = await receiver.OfType(IfMib.LinkUp).FirstAsync(Cancelled).AsTask().WaitAsync(Eventually.Patience, Cancelled);
        Assert.Equal(7, up.Value.IfIndex);
        Assert.True(up.Received.IsInform);
    }

    /// <summary>A project's own <c>.mib</c> gives the same, and a row the payload does not name is said.</summary>
    [Fact]
    public void A_projects_own_notification_says_its_row()
    {
        var failed = new AcmeFanMib.AcmeFanFailedNotification { Index = AcmeFanMib.AcmeFanEntry.Key(2, 5).Index, AcmeFanHealthy = AcmeFanMib.AcmeFanHealthyValue.Failing };

        SnmpNotification built = SnmpNotifications.Trap(failed).Build();

        Assert.Equal(AcmeFanMib.AcmeFanFailed.Oid, built.TrapOid);
        Assert.Equal(new Varbind(AcmeFanMib.AcmeFanHealthy.Oid.Concat(Oid.Parse("2.5")), SnmpValue.Integer(2)), Assert.Single(built));
        Assert.Equal(failed, built.As(AcmeFanMib.AcmeFanFailed));
        Assert.Null(built.As(IfMib.LinkDown));
    }

    /// <summary>Without the row, a column has no instance to be sent as, and the message says what to set.</summary>
    [Fact]
    public void A_notification_whose_row_is_unknown_says_so()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => SnmpNotifications.Trap(new AcmeFanMib.AcmeFanFailedNotification()));
        Assert.Contains("set Index", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>An agent that reorders, adds or leaves out a varbind still sends the rest: each is known by its OID, never by its place.</summary>
    [Fact]
    public void What_an_agent_reorders_or_leaves_out_costs_only_that_object()
    {
        Oid row = Oid.Parse("9");
        SnmpNotification odd = SnmpNotifications.Trap(IfMib.LinkDown.Oid)
            .Add(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.Integer(1))
            .Add(IfMib.IfOperStatus.Oid.Concat(row), SnmpValue.Integer(2))
            .Add(IfMib.IfIndex.Oid.Concat(row), SnmpValue.Integer(9))
            .Build();

        IfMib.LinkDownNotification down = Assert.IsType<IfMib.LinkDownNotification>(odd.As(IfMib.LinkDown));

        Assert.Equal(IfMib.IfOperStatusValue.Down, down.IfOperStatus);
        Assert.Equal(9, down.IfIndex);
        Assert.Equal(default, down.IfAdminStatus);
        Assert.Equal(row, down.Index);
    }
}
