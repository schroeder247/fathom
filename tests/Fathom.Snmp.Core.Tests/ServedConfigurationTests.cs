// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Configuration a manager changes over SNMP</b>: the SNMP-TARGET-MIB, SNMP-NOTIFICATION-MIB and SNMP-TLS-TM-MIB tables
/// served writable from an agent (RFC 3413 §4, §6; RFC 6353 §7), and the configuration reading the rows the agent then
/// holds — so a SET is who the next notification goes to, and who the next TLS session is.
/// </summary>
public sealed class ServedConfigurationTests
{
    private static readonly SnmpRequestContext Writer = new() { SecurityModel = 2, SecurityName = "private" };
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");

    private static readonly Oid AddrEntry = Oid.Parse("1.3.6.1.6.3.12.1.2.1");
    private static readonly Oid ParamsEntry = Oid.Parse("1.3.6.1.6.3.12.1.3.1");
    private static readonly Oid NotifyEntry = Oid.Parse("1.3.6.1.6.3.13.1.1.1");
    private static readonly Oid ProfileEntry = Oid.Parse("1.3.6.1.6.3.13.1.2.1");
    private static readonly Oid FilterEntry = Oid.Parse("1.3.6.1.6.3.13.1.3.1");
    private static readonly Oid CertToTsnEntry = Oid.Parse("1.3.6.1.2.1.198.2.2.1.3.1");
    private static readonly Oid CertToTsnCount = Oid.Parse("1.3.6.1.2.1.198.2.2.1.1.0");

    private static SnmpAgent Agent() => new(SnmpVariableSet.Empty(), writeCommunity: "private");

    private static SnmpTarget Target(string name, string address, SnmpVersion version, params string[] tags) => new()
    {
        Name = name,
        EndPoint = IPEndPoint.Parse(address),
        Version = version,
        Community = "s3cret",
        Tags = tags.ToImmutableDictionary(tag => tag, _ => "kept", StringComparer.Ordinal),
    };

    private static Oid Named(string name) => MibValues.JoinIndex([SnmpValue.OctetString(name)], implied: true);

    private static Varbind Text(Oid entry, uint column, Oid row, string text) => new(entry.Append(column).Concat(row), SnmpValue.OctetString(text));

    private static Varbind Number(Oid entry, uint column, Oid row, long value) => new(entry.Append(column).Concat(row), SnmpValue.Integer(value));

    private static async Task<Pdu> SetAsync(SnmpAgent agent, params Varbind[] writes)
    {
        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage { Version = SnmpVersion.V2c, Community = "private", Pdu = new Pdu { Type = PduType.SetRequest, RequestId = 9, Varbinds = writes } },
            Writer);
        Assert.NotNull(reply);
        return reply!.Pdu;
    }

    /// <summary>A manager's new destination: an address row tagged for an entry and the parameters row it names, both <c>createAndGo</c>.</summary>
    private static Varbind[] Destination(string name, byte[] address, string tags, int mpModel, string securityName, int level = 1) =>
    [
        new(AddrEntry.Append(2).Concat(Named(name)), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.6.1.1"))),
        new(AddrEntry.Append(3).Concat(Named(name)), SnmpValue.OctetString(address)),
        Text(AddrEntry, 6, Named(name), tags),
        Text(AddrEntry, 7, Named(name), name),
        Number(AddrEntry, 9, Named(name), 4),
        Number(ParamsEntry, 2, Named(name), mpModel),
        Number(ParamsEntry, 3, Named(name), mpModel == 3 ? 3 : mpModel + 1),
        Text(ParamsEntry, 4, Named(name), securityName),
        Number(ParamsEntry, 5, Named(name), level),
        Number(ParamsEntry, 7, Named(name), 4),
    ];

    /// <summary>Records what each target was sent, and as which PDU.</summary>
    private sealed class Recording : ISnmpNotificationSenderFactory
    {
        public List<(SnmpTarget Target, SnmpNotification Notification)> Sent { get; } = [];

        public ISnmpNotificationSender Create(SnmpTarget target) => new Sender(target, Sent);

        public SnmpNotificationSenderCollection CreateSenders(IEnumerable<SnmpTarget> targets) => new(targets.Select(Create));

        private sealed class Sender(SnmpTarget target, List<(SnmpTarget, SnmpNotification)> sent) : ISnmpNotificationSender
        {
            public SnmpTarget Target => target;

            public Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
            {
                lock (sent) sent.Add((target, notification));
                return Task.FromResult(true);
            }
        }
    }

    private static async Task<List<(SnmpTarget Target, SnmpNotification Notification)>> RaiseAsync(SnmpNotifyConfiguration notify, params Varbind[] objects)
    {
        var factory = new Recording();
        await SnmpNotifications.Trap(LinkDown).Add(objects).SendAsync(notify.Senders(factory), TestContext.Current.CancellationToken);
        return factory.Sent;
    }

    /// <summary>
    /// Served writable, the configuration is the rows the agent holds: a target a manager adds by SET is sent to, with the
    /// security name as its community, and a configured target keeps its community and the tag values no row carries.
    /// </summary>
    [Fact]
    public async Task A_destination_a_manager_adds_is_sent_to()
    {
        SnmpAgent agent = Agent();
        var notify = new SnmpNotifyConfiguration().AddNotify("to-nms", "nms").ServeOn(agent, [Target("nms-a", "192.0.2.1:162", SnmpVersion.V2c, "nms")]);
        Assert.True(notify.IsReadOnly);
        Assert.Equal(0, agent.Values[Oid.Parse("1.3.6.1.6.3.12.1.1.0")].As<long>());   // snmpTargetSpinLock, for managers that take it

        Pdu reply = await SetAsync(agent, Destination("nms-b", [192, 0, 2, 2, 0, 162], "nms lab", mpModel: 1, securityName: "public"));
        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);

        Assert.Equal(["nms-a", "nms-b"], notify.Targets.Select(target => target.Name));
        List<(SnmpTarget Target, SnmpNotification Notification)> sent = await RaiseAsync(notify);
        Assert.Equal(["nms-a", "nms-b"], sent.Select(each => each.Target.Name).Order(StringComparer.Ordinal));
        SnmpTarget added = sent.Single(each => each.Target.Name == "nms-b").Target;
        Assert.Equal(IPEndPoint.Parse("192.0.2.2:162"), added.ResolvedEndPoint);
        Assert.Equal("public", added.Community.Reveal());
        Assert.Equal(SnmpVersion.V2c, added.Version);
        Assert.Equal(TimeSpan.FromSeconds(15), added.Timeout);                       // snmpTargetAddrTimeout's DEFVAL, 1500 centiseconds
        Assert.Equal(["lab", "nms"], added.Tags.Keys.Order(StringComparer.Ordinal));
        SnmpTarget configured = sent.Single(each => each.Target.Name == "nms-a").Target;
        Assert.Equal("s3cret", configured.Community.Reveal());                      // named by its own security name, which is its name
        Assert.Equal("kept", configured.Tags["nms"]);
    }

    /// <summary>A SET of <c>snmpNotifyType</c> makes traps informs; destroying a configured target's row stops its notifications.</summary>
    [Fact]
    public async Task A_manager_changes_the_type_and_retires_a_target()
    {
        SnmpAgent agent = Agent();
        var notify = new SnmpNotifyConfiguration().AddNotify("to-nms", "nms").ServeOn(agent,
            [Target("nms-a", "192.0.2.1:162", SnmpVersion.V2c, "nms"), Target("nms-b", "192.0.2.2:162", SnmpVersion.V2c, "nms")]);

        Assert.Equal(SnmpErrorStatus.NoError, (await SetAsync(agent, Number(NotifyEntry, 3, Named("to-nms"), 2))).Status);
        Assert.Equal(SnmpNotifyType.Inform, notify.Entries["to-nms"].Type);
        Assert.Equal(SnmpErrorStatus.NoError, (await SetAsync(agent, Number(AddrEntry, 9, Named("nms-b"), 6))).Status);

        List<(SnmpTarget Target, SnmpNotification Notification)> sent = await RaiseAsync(notify);
        (SnmpTarget target, SnmpNotification notification) = Assert.Single(sent);
        Assert.Equal("nms-a", target.Name);
        Assert.Equal(PduType.InformRequest, notification.Kind);

        // notInService takes an entry out of service without destroying it.
        Assert.Equal(SnmpErrorStatus.NoError, (await SetAsync(agent, Number(NotifyEntry, 5, Named("to-nms"), 2))).Status);
        Assert.Empty(await RaiseAsync(notify));
    }

    /// <summary>A manager filters a target by giving its parameters a profile and the profile its families (RFC 3413 §6).</summary>
    [Fact]
    public async Task A_manager_filters_a_target()
    {
        SnmpAgent agent = Agent();
        var notify = new SnmpNotifyConfiguration().AddNotify("to-nms", "nms").ServeOn(agent, [Target("nms-a", "192.0.2.1:162", SnmpVersion.V2c, "nms")]);
        Oid family = MibValues.JoinIndex([SnmpValue.OctetString("links"), SnmpValue.ObjectIdentifier(LinkDown)], implied: true);

        Pdu reply = await SetAsync(agent,
            Text(ProfileEntry, 1, Named("nms-a"), "links"), Number(ProfileEntry, 3, Named("nms-a"), 4),
            Number(FilterEntry, 3, family, 1), Number(FilterEntry, 5, family, 4));
        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);

        Assert.Equal("links", notify.Filters["nms-a"]);
        Assert.Single(await RaiseAsync(notify));                                      // the trap OID alone is in the profile
        Assert.Empty(await RaiseAsync(notify, new Varbind(SysDescr, SnmpValue.OctetString("x"))));   // sysDescr is not
    }

    /// <summary>A v3 row names a user of the store it was served with, held to the row's level; an unknown user names no target.</summary>
    [Fact]
    public async Task A_v3_destination_takes_its_user_from_the_store()
    {
        SnmpAgent agent = Agent();
        IUsmUserStore users = UsmUsers.Inline(u => u.AddUser("ops", x => x.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234")));
        var notify = new SnmpNotifyConfiguration().AddNotify("to-nms", "nms").ServeOn(agent, [], users: users);

        await SetAsync(agent, Destination("v3-nms", [192, 0, 2, 9, 0, 162], "nms", mpModel: 3, securityName: "ops", level: 2));
        await SetAsync(agent, Destination("stranger", [192, 0, 2, 10, 0, 162], "nms", mpModel: 3, securityName: "nobody", level: 2));

        SnmpTarget target = Assert.Single(notify.Targets);
        Assert.Equal("v3-nms", target.Name);
        Assert.Equal(SnmpVersion.V3, target.Version);
        Assert.Equal(AuthProtocol.HmacSha256, target.User!.Auth);
        Assert.Equal(PrivProtocol.None, target.User.Priv);                            // authNoPriv, as the row says
    }

    /// <summary>Rows served <c>readOnly</c> are the configuration's alone: a manager's SET of one is <c>notWritable</c>.</summary>
    [Fact]
    public async Task Rows_served_read_only_refuse_a_manager()
    {
        SnmpAgent agent = Agent();
        new SnmpNotifyConfiguration().AddNotify("to-nms", "nms").ServeOn(agent, [Target("nms-a", "192.0.2.1:162", SnmpVersion.V2c, "nms")], SnmpStorageType.ReadOnly);

        Pdu reply = await SetAsync(agent, Number(NotifyEntry, 3, Named("to-nms"), 2));

        Assert.Equal(SnmpErrorStatus.NotWritable, reply.Status);
        Assert.Throws<InvalidOperationException>(() => new SnmpNotifyConfiguration().Senders(new Recording()));
    }

    private static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest(subject, key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }

    /// <summary>
    /// Served writable, the certificate map is <c>snmpTlstmCertToTSNTable</c> as the agent holds it: a row a manager makes names
    /// the next certificate, one taken out of service names no one, and the count follows every SET.
    /// </summary>
    [Fact]
    public async Task A_rule_a_manager_adds_names_the_next_session()
    {
        using X509Certificate2 device = Certificate("CN=router-7");
        SnmpAgent agent = Agent();
        var map = new SnmpTlsCertificateMap().Add(new string('a', 64), SnmpTlsMapping.CommonName).ServeOn(agent);
        Assert.Null(map.NameOf(device));
        Assert.Throws<InvalidOperationException>(() => map.Add(SnmpTlsCertificateMap.FingerprintOf(device), SnmpTlsMapping.CommonName));

        Oid row = Oid.Parse("7");
        Pdu reply = await SetAsync(agent,
            new Varbind(CertToTsnEntry.Append(2).Concat(row), SnmpValue.OctetString([4, .. device.GetCertHash(HashAlgorithmName.SHA256)])),
            new Varbind(CertToTsnEntry.Append(3).Concat(row), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.2.1.198.1.1.1"))),
            Text(CertToTsnEntry, 4, row, "ops"),
            Number(CertToTsnEntry, 6, row, 4));
        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);

        Assert.Equal("ops", map.NameOf(device));
        Assert.Equal(2, map.Count);
        Assert.Equal(SnmpTlsMapping.Specified, map[1].Mapping);
        Assert.Equal(2u, agent.Values[CertToTsnCount].As<uint>());

        Assert.Equal(SnmpErrorStatus.NoError, (await SetAsync(agent, Number(CertToTsnEntry, 6, row, 2))).Status);
        Assert.Null(map.NameOf(device));
        Assert.Equal(SnmpErrorStatus.NoError, (await SetAsync(agent, Number(CertToTsnEntry, 6, Oid.Parse("1"), 6))).Status);
        Assert.Equal(1u, agent.Values[CertToTsnCount].As<uint>());
    }

    /// <summary>A fingerprint may be SHA-256, SHA-384 or SHA-512, told apart by its length, and is served with its algorithm's octet.</summary>
    [Fact]
    public void A_fingerprint_names_its_algorithm_by_length()
    {
        using X509Certificate2 device = Certificate("CN=router-8");
        var map = new SnmpTlsCertificateMap()
            .Add(Convert.ToHexString(device.GetCertHash(HashAlgorithmName.SHA384)), SnmpTlsMapping.Specified, "by-sha384")
            .Add(Convert.ToHexString(device.GetCertHash(HashAlgorithmName.SHA512)), SnmpTlsMapping.Specified, "by-sha512");

        Assert.Equal("by-sha384", map.NameOf(device));
        Assert.Equal([5, 6], map.ToVarbinds().Where(binding => binding.Oid.StartsWith(CertToTsnEntry.Append(2))).Select(binding => (int)binding.Value.AsBytes()[0]));
        Assert.Throws<ArgumentException>(() => new SnmpTlsCertificateMap().Add(new string('0', 40), SnmpTlsMapping.CommonName));
        Assert.Throws<ArgumentException>(() => new SnmpTlsCertificateMap().Add("0011", SnmpTlsMapping.CommonName));
    }

    [Fact]
    public void A_zoned_ipv6_target_round_trips_the_zone_before_the_port()
    {
        SnmpTarget target = Target("zoned", "[fe80::1%7]:162", SnmpVersion.V2c, "alarms");
        SnmpNotifyConfiguration configuration = new SnmpNotifyConfiguration().ServeOn(Agent(), [target]);
        Assert.Equal(target.EndPoint, Assert.Single(configuration.Targets).EndPoint);
    }

    [Fact]
    public async Task Active_certificate_rows_preserve_their_mapping_and_only_committed_writes_stamp_the_table()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var agent = new SnmpAgent(SnmpTwin.From(SnmpVariableSet.Empty(), clock: time), writeCommunity: "private");
        var map = new SnmpTlsCertificateMap().Add(new string('a', 64), SnmpTlsMapping.CommonName).ServeOn(agent);
        Oid index = Oid.Parse("1");
        Oid changed = Oid.Parse("1.3.6.1.2.1.198.2.2.1.2.0");
        time.Advance(TimeSpan.FromSeconds(5));
        Pdu refused = await SetAsync(agent, Text(CertToTsnEntry, 4, index, "other"));
        Assert.Equal(SnmpErrorStatus.InconsistentValue, refused.Status);
        Assert.Equal(SnmpValue.TimeTicks(0), agent.Values[changed]);
        Assert.Equal(SnmpErrorStatus.NoError, (await SetAsync(agent, Number(CertToTsnEntry, 6, index, 6))).Status);
        Assert.Equal(SnmpValue.TimeTicks(500), agent.Values[changed]);
        Assert.Contains(map.ToVarbinds(), binding => binding.Oid == changed && binding.Value == SnmpValue.TimeTicks(500));
    }
}
