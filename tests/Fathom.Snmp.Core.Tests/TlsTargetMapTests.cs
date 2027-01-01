// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>RFC 6353's outgoing tables</b>: <c>snmpTlstmParamsTable</c> (which certificate a session presents) and
/// <c>snmpTlstmAddrTable</c> (the target's pinned fingerprint or identity), as <see cref="SnmpTlsTargetMap"/>, read-only or
/// served writable from an agent.
/// </summary>
public sealed class TlsTargetMapTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");
    private static readonly Oid ParamsEntry = Oid.Parse("1.3.6.1.2.1.198.2.2.1.6.1");
    private static readonly Oid AddrEntry = Oid.Parse("1.3.6.1.2.1.198.2.2.1.9.1");
    private static readonly SnmpRequestContext Writer = new() { SecurityModel = 2, SecurityName = "private" };

    private static X509Certificate2 Certificate(string subject, int expiredDaysAgo = 0)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 made = new CertificateRequest(subject, key, HashAlgorithmName.SHA256).CreateSelfSigned(
            expiredDaysAgo == 0 ? DateTimeOffset.UtcNow.AddMinutes(-5) : DateTimeOffset.UtcNow.AddDays(-30 - expiredDaysAgo),
            expiredDaysAgo == 0 ? DateTimeOffset.UtcNow.AddHours(1) : DateTimeOffset.UtcNow.AddDays(-expiredDaysAgo));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private static ISnmpAgent Agent() => new SnmpAgent(SnmpVariableSet.From(
        [new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default))
        .WithVacm(new Vacm()
            .AddPrincipal(TsmCodec.SecurityModel, "ops", "ops")
            .AddView("all", "1.3.6.1")
            .Grant("ops", readView: "all", securityLevel: SnmpSecurityLevel.AuthPriv));

    private static Oid Named(string name) => MibValues.JoinIndex([SnmpValue.OctetString(name)], implied: true);

    private static async Task<(bool Read, SnmpTlsTargetMap Map)> ReadAsync(X509Certificate2 server, X509Certificate2 client, Func<SnmpTarget, SnmpTlsTargetMap> map)
    {
        await using var listener = new TlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops"));
        var target = new SnmpTarget { Name = "agent", EndPoint = listener.EndPoint, Retries = 0, Timeout = TimeSpan.FromSeconds(5) };
        SnmpTlsTargetMap tls = map(target);
        await using var exchange = new TlsSnmpExchange(tls.Options([target]));
        await using var channel = new SnmpChannel(target, exchange, new TsmCodec());
        try
        {
            SnmpVariableSet read = await channel.GetVariablesAsync([SysDescr.ToString()]);
            return (read.Get<string>(SysDescr.ToString()) == "a switch", tls);
        }
        catch (SnmpUnreachableException)
        {
            return (false, tls);
        }
    }

    /// <summary>A session presents the certificate the entry names and trusts the target its fingerprint pins; another is refused.</summary>
    [Fact]
    public async Task A_target_is_pinned_by_its_fingerprint()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 other = Certificate("CN=other-manager");
        using X509Certificate2 client = Certificate("CN=manager");
        using X509Certificate2 impostor = Certificate("CN=impostor");

        Assert.True((await ReadAsync(server, client, _ => new SnmpTlsTargetMap([other, client])
            .Add("agent", new SnmpTlsTarget(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsCertificateMap.FingerprintOf(server))))).Read);
        Assert.False((await ReadAsync(impostor, client, _ => new SnmpTlsTargetMap([client])
            .Add("agent", new SnmpTlsTarget(ServerFingerprint: SnmpTlsCertificateMap.FingerprintOf(server))))).Read);
        // An identity is held to a chain that validates, which a self-signed agent's does not.
        Assert.False((await ReadAsync(server, client, _ => new SnmpTlsTargetMap([client]).Add("agent", new SnmpTlsTarget(ServerIdentity: "agent")))).Read);
    }

    /// <summary>A target pinned by the fingerprint of a certificate that has expired is not spoken to (beta SEC-004).</summary>
    [Fact]
    public async Task An_expired_pinned_target_is_refused()
    {
        using X509Certificate2 server = Certificate("CN=agent", expiredDaysAgo: 1);
        using X509Certificate2 client = Certificate("CN=manager");

        Assert.False((await ReadAsync(server, client, _ => new SnmpTlsTargetMap([client])
            .Add("agent", new SnmpTlsTarget(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsCertificateMap.FingerprintOf(server))))).Read);
    }

    /// <summary>An entry that names a client certificate the map does not hold says so where the session is opened.</summary>
    [Fact]
    public void A_missing_client_certificate_is_refused()
    {
        using X509Certificate2 client = Certificate("CN=manager");
        var map = new SnmpTlsTargetMap([client]).Add("agent", new SnmpTlsTarget(new string('a', 64)));
        var target = new SnmpTarget { Name = "agent", EndPoint = IPEndPoint.Parse("192.0.2.1:10161") };

        Assert.Throws<InvalidOperationException>(() => map.OptionsFor(target));
        Assert.Single(new SnmpTlsTargetMap([client]).OptionsFor(target).ClientCertificates!);   // no entry: every certificate it holds
        Assert.Throws<InvalidOperationException>(() => map.Options([target])(IPEndPoint.Parse("192.0.2.2:10161")));
        Assert.Throws<ArgumentException>(() => new SnmpTlsTargetMap([]).Add("agent", new SnmpTlsTarget("0011")));
    }

    /// <summary>The map is served as the params and addr tables, by target name, with their counts, in OID order.</summary>
    [Fact]
    public void The_map_is_served_as_the_params_and_addr_tables()
    {
        string client = new('a', 64), server = new('b', 96);
        Varbind[] served = [.. new SnmpTlsTargetMap([])
            .Add("nms", new SnmpTlsTarget(client, server))
            .Add("lab", new SnmpTlsTarget(ServerIdentity: "lab.example.net"))
            .ToVarbinds()];
        SnmpValue At(Oid oid) => served.Single(binding => binding.Oid == oid).Value;

        Assert.Equal(served.OrderBy(binding => binding.Oid), served);
        Assert.Equal(1u, (uint)At(Oid.Parse("1.3.6.1.2.1.198.2.2.1.4.0")));
        Assert.Equal(2u, (uint)At(Oid.Parse("1.3.6.1.2.1.198.2.2.1.7.0")));
        Assert.Equal([0x04, .. Convert.FromHexString(client)], At(ParamsEntry.Append(1).Concat(Named("nms"))).AsBytes().ToArray());
        Assert.Equal([0x05, .. Convert.FromHexString(server)], At(AddrEntry.Append(1).Concat(Named("nms"))).AsBytes().ToArray());   // SHA-384
        Assert.Equal("lab.example.net", (string)At(AddrEntry.Append(2).Concat(Named("lab"))));
        Assert.Equal(5, (int)At(AddrEntry.Append(3).Concat(Named("lab"))));
        Assert.DoesNotContain(served, binding => binding.Oid.StartsWith(ParamsEntry.Append(1).Concat(Named("lab"))));
    }

    /// <summary>Served writable, the map reads the agent's rows: a manager pins a target with an address row, and a session follows.</summary>
    [Fact]
    public async Task A_manager_pins_a_target_by_set()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 client = Certificate("CN=manager");
        var configuring = new SnmpAgent(SnmpVariableSet.Empty(), writeCommunity: "private");

        (bool read, SnmpTlsTargetMap tls) = await ReadAsync(server, client, _ => new SnmpTlsTargetMap([client]).ServeOn(configuring));
        Assert.False(read);                                                       // no entry: the platform's validation, which a self-signed agent fails
        Assert.True(tls.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => tls.Add("agent", new SnmpTlsTarget()));

        SnmpMessage? reply = await configuring.HandleAsync(new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Community = "private",
            Pdu = new Pdu
            {
                Type = PduType.SetRequest,
                RequestId = 3,
                Varbinds =
                [
                    new(AddrEntry.Append(1).Concat(Named("agent")), SnmpValue.OctetString([4, .. server.GetCertHash(HashAlgorithmName.SHA256)])),
                    new(AddrEntry.Append(4).Concat(Named("agent")), SnmpValue.Integer(4)),
                ],
            },
        }, Writer);
        Assert.Equal(SnmpErrorStatus.NoError, reply!.Pdu.Status);
        Assert.Equal(1u, configuring.Values[Oid.Parse("1.3.6.1.2.1.198.2.2.1.7.0")].As<uint>());

        Assert.True((await ReadAsync(server, client, _ => tls)).Read);
        Assert.Equal(SnmpTlsCertificateMap.FingerprintOf(server).Replace(":", "", StringComparison.Ordinal), tls["agent"].ServerFingerprint);
    }
}
