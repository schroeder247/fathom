// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/snmpv3.md: a USM user on the client, an engine identity kept on disk, a v3 agent.
internal static class Snmpv3
{
    public static async Task<UsmUser> ReadWithAuthPrivAsync(ISnmpChannelFactory factory)
    {
        #region snmpv3-read
        UsmUser user = UsmUsers.Define("ops", u => u
            .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
            .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

        await using ISnmpChannel channel = factory.Create(new SnmpTarget
        {
            Name = "vault-1",
            EndPoint = IPEndPoint.Parse("10.0.0.5:161"),
            Version = SnmpVersion.V3,
            User = user,
        });

        SnmpVariableSet read = await channel.GetVariablesAsync(["sysName"]);
        Console.WriteLine(read.Get<string>("sysName"));
        #endregion
        return user;
    }

    [ConfigurationExample("snmpv3-configuration")]
    public static FathomConfig Configuration()
    {
        #region snmpv3-configuration
        FathomConfig config = new FathomConfig()
            .AddUser("ops", AuthProtocol.HmacSha256, "auth-pass-1234", PrivProtocol.Aes128, "priv-pass-1234")
            .Environment("lab", lab => lab
                .Scope("secure", secure => secure
                    .Target("vault-1", "10.0.0.5", vault => vault.WithVersion(SnmpVersion.V3).WithUser("ops"))));
        #endregion
        return config;
    }

    public static SnmpEngineIdentity EngineIdentity()
    {
        #region snmpv3-engine-identity
        SnmpEngineIdentity identity = SnmpEngineIdentity.FromFile("/var/lib/fathom/engine.state", enterpriseNumber: 32473);
        Console.WriteLine(identity);
        #endregion
        return identity;
    }

    public static async Task ServeV3Async(SnmpVariableSet values, SnmpEngineIdentity identity, UsmUser user)
    {
        #region snmpv3-serve
        await using var listener = new UdpSnmpListener(
            new SnmpAgent(values),
            new IPEndPoint(IPAddress.Any, 161),
            usm: new UsmEngine(identity.EngineId.ToArray(), [user], engineBoots: identity.Boots));
        #endregion
    }

    public static async Task OverTlsAsync(SnmpVariableSet values, X509Certificate2 agentCertificate, X509Certificate2 managerCertificate)
    {
        #region snmpv3-tls-serve
        await using var listener = new TlsSnmpListener(
            new SnmpAgent(values).WithVacm(new Vacm()
                .AddPrincipal(TsmCodec.SecurityModel, "ops", "admins")
                .AddView("all", "1.3.6.1")
                .Grant("admins", readView: "all")),
            new IPEndPoint(IPAddress.Any, SnmpTls.AgentPort),
            agentCertificate,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(managerCertificate), SnmpTlsMapping.Specified, "ops"));
        #endregion

        #region snmpv3-tls-read
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(
            managerCertificate,
            SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(agentCertificate))));
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.10"), SnmpTls.AgentPort), Version = SnmpVersion.V3 },
            exchange,
            new TsmCodec());
        SnmpVariableSet system = await channel.GetVariablesAsync(["sysDescr.0", "sysUpTime.0"]);
        #endregion
        Console.WriteLine(system.Count);
    }

    public static async Task PinByTableAsync(X509Certificate2 agentCertificate, X509Certificate2 managerCertificate, SnmpTarget[] agents)
    {
        #region snmpv3-tls-targets
        var tls = new SnmpTlsTargetMap([managerCertificate])
            .Add("core-1", new SnmpTlsTarget(ServerFingerprint: SnmpTlsCertificateMap.FingerprintOf(agentCertificate)))
            .Add("core-2", new SnmpTlsTarget(ServerIdentity: "core-2.example.net"));
        await using var exchange = new TlsSnmpExchange(tls.Options(agents));
        #endregion
        Console.WriteLine(tls.Count);
    }

    public static async Task DiscoverEngineAsync(SnmpVariableSet values, SnmpEngineIdentity identity, X509Certificate2 agentCertificate, SnmpTlsCertificateMap managers, SnmpChannel channel)
    {
        #region snmpv3-context-engine
        await using var listener = new TlsSnmpListener(
            new SnmpAgent(values).WithEngine(identity),
            new IPEndPoint(IPAddress.Any, SnmpTls.AgentPort),
            agentCertificate,
            managers);

        byte[]? engineId = await channel.ContextEngineIdAsync();
        #endregion
        Console.WriteLine(engineId?.Length);
    }

    public static async Task NotifyOverTlsAsync(X509Certificate2 agentCertificate, X509Certificate2 managerCertificate)
    {
        #region snmpv3-tls-notify
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(
            agentCertificate,
            SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(managerCertificate))));
        var sender = new SnmpNotificationSender(
            exchange,
            new TsmCodec(),
            RandomRequestIds.Shared,
            new SnmpTarget { Name = "nms", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), SnmpTls.NotificationPort), Version = SnmpVersion.V3, Retries = 0 });
        bool acknowledged = await sender.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync();
        #endregion
        Console.WriteLine(acknowledged);
    }

    public static async Task ReceiveOverTlsAsync(X509Certificate2 agentCertificate, X509Certificate2 managerCertificate)
    {
        #region snmpv3-tls-receive
        await using var receiver = new TlsSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Any, SnmpTls.NotificationPort),
            managerCertificate,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(agentCertificate), SnmpTlsMapping.CommonName));
        await foreach (SnmpNotification notification in receiver)
            Console.WriteLine($"{notification.Source}: {notification.TrapOid}");
        #endregion
    }

    public static async Task ReadOverDtlsAsync(SnmpVariableSet values, X509Certificate2 agentCertificate, X509Certificate2 managerCertificate)
    {
        #region snmpv3-dtls
        await using var listener = new DtlsSnmpListener(
            new SnmpAgent(values).WithVacm(new Vacm()
                .AddPrincipal(TsmCodec.SecurityModel, "ops", "admins")
                .AddView("all", "1.3.6.1")
                .Grant("admins", readView: "all")),
            new IPEndPoint(IPAddress.Any, SnmpTls.AgentPort),
            agentCertificate,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(managerCertificate), SnmpTlsMapping.Specified, "ops"));

        await using var exchange = new DtlsSnmpExchange(_ => SnmpTls.Client(
            managerCertificate,
            SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(agentCertificate))));
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.10"), SnmpTls.AgentPort), Version = SnmpVersion.V3 },
            exchange,
            new TsmCodec());
        SnmpVariableSet system = await channel.GetVariablesAsync(["sysDescr.0", "sysUpTime.0"]);
        #endregion
        Console.WriteLine(system.Count);
    }

    public static async Task NotifyOverDtlsAsync(X509Certificate2 agentCertificate, X509Certificate2 managerCertificate)
    {
        #region snmpv3-dtls-notify
        await using var receiver = new DtlsSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Any, SnmpTls.NotificationPort),
            managerCertificate,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(agentCertificate), SnmpTlsMapping.CommonName));

        await using var exchange = new DtlsSnmpExchange(_ => SnmpTls.Client(
            agentCertificate,
            SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(managerCertificate))));
        var sender = new SnmpNotificationSender(
            exchange,
            new TsmCodec(),
            RandomRequestIds.Shared,
            new SnmpTarget { Name = "nms", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), SnmpTls.NotificationPort), Version = SnmpVersion.V3 });
        bool acknowledged = await sender.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync();
        #endregion
        Console.WriteLine(acknowledged);
    }

    public static async Task ChangeKeysAsync(UsmUser user)
    {
        #region snmpv3-change-keys
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget
        {
            Name = "vault-1",
            EndPoint = IPEndPoint.Parse("10.0.0.5:161"),
            Version = SnmpVersion.V3,
            User = user,
        });
        UsmUser rotated = UsmUsers.Define("ops", u => u
            .WithAuth(AuthProtocol.HmacSha256, "auth-pass-5678")
            .WithPriv(PrivProtocol.Aes128, "priv-pass-5678"));
        if (channel is not V3SnmpChannel v3)
            throw new InvalidOperationException("Key changes require an SNMPv3 USM channel.");
        await v3.ChangeKeysAsync(rotated);
        #endregion
    }
}
