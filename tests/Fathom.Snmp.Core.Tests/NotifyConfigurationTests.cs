// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>RFC 3413's notification configuration</b>: <c>snmpNotifyTable</c> selecting targets by tag as traps or informs, filter
/// profiles holding back what a target may not see, and the whole served as SNMP-TARGET-MIB and SNMP-NOTIFICATION-MIB rows.
/// </summary>
public sealed class NotifyConfigurationTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid ColdStart = Oid.Parse("1.3.6.1.6.3.1.1.5.1");
    private static readonly Oid IfIndex = Oid.Parse("1.3.6.1.2.1.2.2.1.1.3");
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");

    private static SnmpTarget Target(string name, string address, SnmpVersion version, params string[] tags) => new()
    {
        Name = name,
        EndPoint = IPEndPoint.Parse(address),
        Version = version,
        Tags = tags.ToImmutableDictionary(tag => tag, _ => string.Empty, StringComparer.Ordinal),
    };

    /// <summary>Records what each target was sent.</summary>
    private sealed class Recording : ISnmpNotificationSenderFactory
    {
        public List<(string Target, SnmpNotification Notification)> Sent { get; } = [];

        public ISnmpNotificationSender Create(SnmpTarget target) => new Sender(target, Sent);

        public SnmpNotificationSenderCollection CreateSenders(IEnumerable<SnmpTarget> targets) => new(targets.Select(Create));

        private sealed class Sender(SnmpTarget target, List<(string, SnmpNotification)> sent) : ISnmpNotificationSender
        {
            public SnmpTarget Target => target;

            public Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
            {
                lock (sent) sent.Add((target.Name!, notification));
                return Task.FromResult(true);
            }
        }
    }

    private static SnmpTarget[] Fleet() =>
    [
        Target("nms-a", "192.0.2.1:162", SnmpVersion.V2c, "nms", "ops"),
        Target("nms-b", "192.0.2.2:162", SnmpVersion.V2c, "nms"),
        Target("legacy", "192.0.2.3:162", SnmpVersion.V1, "ops"),
        Target("lab", "192.0.2.4:162", SnmpVersion.V2c, "lab"),
    ];

    /// <summary>Each entry selects the targets carrying its tag, as its type; a v1 target gets traps, and one selected twice alike is sent once.</summary>
    [Fact]
    public async Task Entries_select_targets_by_tag_and_send_as_their_type()
    {
        var factory = new Recording();
        SnmpNotificationSenderCollection senders = new SnmpNotifyConfiguration()
            .AddNotify("to-nms", "nms")
            .AddNotify("to-nms-again", "nms")
            .AddNotify("to-ops", "ops", SnmpNotifyType.Inform)
            .Senders(factory, Fleet());

        foreach (ISnmpNotificationSender sender in senders)
            await sender.SendAsync(SnmpNotifications.Trap(LinkDown).Build(), TestContext.Current.CancellationToken);

        Assert.Equal(
            ["legacy:TrapV2", "nms-a:InformRequest", "nms-a:TrapV2", "nms-b:TrapV2"],
            factory.Sent.Select(sent => $"{sent.Target}:{sent.Notification.Kind}").Order(StringComparer.Ordinal));
    }

    /// <summary>A filtered target is sent only what its profile holds, snmpTrapOID and every object; the rest are said and answer false.</summary>
    [Fact]
    public async Task A_filter_holds_back_what_its_profile_excludes()
    {
        var factory = new Recording();
        var log = new FakeLogger();
        SnmpNotificationSenderCollection senders = new SnmpNotifyConfiguration()
            .AddNotify("to-nms", "nms")
            .AddFilter("links", f => f.Include("1.3.6.1.6.3.1.1.5.3").Include("1.3.6.1.2.1.2").Exclude("1.3.6.1.2.1.2.2.1.1.9"))
            .Filter("nms-a", "links")
            .Senders(factory, Fleet(), log);
        ISnmpNotificationSender filtered = senders.Single(sender => sender.Target.Name == "nms-a");
        ISnmpNotificationSender open = senders.Single(sender => sender.Target.Name == "nms-b");
        CancellationToken token = TestContext.Current.CancellationToken;

        Assert.True(await filtered.Trap(LinkDown).Add(IfIndex, SnmpValue.Integer(3)).SendAsync(token));
        Assert.False(await filtered.Trap(ColdStart).SendAsync(token));
        Assert.False(await filtered.Trap(LinkDown).Add(SysDescr, SnmpValue.OctetString("x")).SendAsync(token));
        Assert.False(await filtered.Trap(LinkDown).Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.9"), SnmpValue.Integer(9)).SendAsync(token));
        Assert.True(await open.Trap(ColdStart).SendAsync(token));

        Assert.Equal(["nms-a", "nms-b"], factory.Sent.Select(sent => sent.Target));
        Assert.Equal(3, log.Collector.GetSnapshot().Count(record => record.Id.Id == 1508));
        Assert.Contains("filter profile links does not hold 1.3.6.1.2.1.1.1.0", log.Collector.GetSnapshot().Select(record => record.Message).ToArray()[1], StringComparison.Ordinal);
    }

    /// <summary>The configuration freezes when it serves, and a target filtered by a profile nobody defined fails there.</summary>
    [Fact]
    public void The_configuration_freezes_and_refuses_an_undefined_profile()
    {
        var undefined = new SnmpNotifyConfiguration().AddNotify("to-nms", "nms").Filter("nms-a", "nowhere");
        Assert.Throws<InvalidOperationException>(() => undefined.Senders(new Recording(), Fleet()));

        var serving = new SnmpNotifyConfiguration().AddNotify("to-nms", "nms");
        _ = serving.Senders(new Recording(), Fleet());
        Assert.True(serving.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => serving.AddNotify("late", "lab"));
        Assert.Throws<ArgumentException>(() => new SnmpNotifyConfiguration().AddNotify("bad", "two words"));
    }

    /// <summary>
    /// Served, the configuration is SNMP-TARGET-MIB's address and parameter rows per target and SNMP-NOTIFICATION-MIB's
    /// notify, filter profile and filter rows, read-only and active, in OID order; the community is never served.
    /// </summary>
    [Fact]
    public void The_configuration_is_served_as_the_target_and_notification_mibs()
    {
        UsmUser ops = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));
        SnmpTarget[] targets =
        [
            Target("nms-a", "192.0.2.1:162", SnmpVersion.V2c, "nms", "ops") with { Timeout = TimeSpan.FromSeconds(3), Retries = 1, Community = "s3cret" },
            Target("v6", "[2001:db8::1]:10162", SnmpVersion.V3, "nms") with { User = ops },
        ];
        var configuration = new SnmpNotifyConfiguration()
            .AddNotify("to-nms", "nms", SnmpNotifyType.Inform)
            .AddFilter("links", f => f.Include("1.3.6.1.6.3.1.1.5", [0xFF, 0xC0]).Exclude("1.3.6.1.6.3.1.1.5.1"))
            .Filter("nms-a", "links");

        Varbind[] served = [.. configuration.ToVarbinds(targets)];
        SnmpValue At(string oid) => served.Single(binding => binding.Oid == Oid.Parse(oid)).Value;
        const string NmsA = "110.109.115.45.97";   // "nms-a", IMPLIED: no length first

        Assert.Equal(served.OrderBy(binding => binding.Oid), served);
        Assert.Equal(Oid.Parse("1.3.6.1.6.1.1"), (Oid)At($"1.3.6.1.6.3.12.1.2.1.2.{NmsA}"));
        Assert.Equal(new byte[] { 192, 0, 2, 1, 0, 162 }, At($"1.3.6.1.6.3.12.1.2.1.3.{NmsA}").AsBytes().ToArray());
        Assert.Equal(300, (int)At($"1.3.6.1.6.3.12.1.2.1.4.{NmsA}"));
        Assert.Equal(1, (int)At($"1.3.6.1.6.3.12.1.2.1.5.{NmsA}"));
        Assert.Equal("nms ops", (string)At($"1.3.6.1.6.3.12.1.2.1.6.{NmsA}"));
        Assert.Equal(5, (int)At($"1.3.6.1.6.3.12.1.2.1.8.{NmsA}"));
        Assert.Equal(1, (int)At($"1.3.6.1.6.3.12.1.2.1.9.{NmsA}"));
        Assert.Equal("nms-a", (string)At($"1.3.6.1.6.3.12.1.3.1.4.{NmsA}"));   // the target's name, never the community
        Assert.DoesNotContain(served, binding => binding.Value.Type is SmiType.OctetString && binding.Value.AsBytes().SequenceEqual("s3cret"u8));

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.100.1.2"), (Oid)At("1.3.6.1.6.3.12.1.2.1.2.118.54"));
        Assert.Equal(18, At("1.3.6.1.6.3.12.1.2.1.3.118.54").AsBytes().Length);
        Assert.Equal(3, (int)At("1.3.6.1.6.3.12.1.3.1.2.118.54"));     // MPModel: SNMPv3
        Assert.Equal("ops", (string)At("1.3.6.1.6.3.12.1.3.1.4.118.54"));
        Assert.Equal(2, (int)At("1.3.6.1.6.3.12.1.3.1.5.118.54"));     // authNoPriv

        Assert.Equal("nms", (string)At("1.3.6.1.6.3.13.1.1.1.2.116.111.45.110.109.115"));
        Assert.Equal(2, (int)At("1.3.6.1.6.3.13.1.1.1.3.116.111.45.110.109.115"));
        Assert.Equal("links", (string)At($"1.3.6.1.6.3.13.1.2.1.1.{NmsA}"));
        Assert.Equal(new byte[] { 0xFF, 0xC0 }, At("1.3.6.1.6.3.13.1.3.1.2.5.108.105.110.107.115.1.3.6.1.6.3.1.1.5").AsBytes().ToArray());
        Assert.Equal(2, (int)At("1.3.6.1.6.3.13.1.3.1.3.5.108.105.110.107.115.1.3.6.1.6.3.1.1.5.1"));
        Assert.DoesNotContain(served, binding => binding.Oid.StartsWith(Oid.Parse("1.3.6.1.6.3.13.1.2.1.1.118.54")));
    }
}
