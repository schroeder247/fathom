// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>SNMPv3 over TLS</b> (RFC 6353) under the Transport Security Model (RFC 5591): the TSM envelope, the
/// certificate-to-name map an agent admits a client by, and the ordinary channel reading an agent over a TLS
/// session pinned by fingerprint — every certificate made here by the BCL's <see cref="CertificateRequest"/>.
/// </summary>
public sealed class TlsTransportTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");

    private static X509Certificate2 Certificate(string subject, Action<SubjectAlternativeNameBuilder>? san = null)
        => Certificate(subject, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1), san);

    private static X509Certificate2 Certificate(string subject, DateTimeOffset notBefore, DateTimeOffset notAfter, Action<SubjectAlternativeNameBuilder>? san = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        if (san is not null)
        {
            var names = new SubjectAlternativeNameBuilder();
            san(names);
            request.CertificateExtensions.Add(names.Build());
        }

        using X509Certificate2 made = request.CreateSelfSigned(notBefore, notAfter);
        // Through PKCS#12, so the private key is one every platform's TLS stack will use.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>The TSM envelope is model 4 with empty security parameters, and it round-trips its level, context and PDU.</summary>
    [Fact]
    public void The_tsm_envelope_round_trips()
    {
        var message = new V3Message
        {
            MessageId = 42,
            SecurityLevel = SnmpSecurityLevel.AuthPriv,
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = TsmCodec.LocalEngineId,
                ContextName = "tenant-a",
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 42, Varbinds = [new Varbind(SysDescr, SnmpValue.Null)] },
            },
        };

        V3Message read = TsmCodec.Decode(TsmCodec.Encode(message));

        Assert.Equal(42, read.MessageId);
        Assert.Equal(SnmpSecurityLevel.AuthPriv, read.SecurityLevel);
        Assert.True(read.Reportable);
        Assert.Equal("tenant-a", read.ScopedPdu!.ContextName);
        Assert.Equal(SysDescr, Assert.Single(read.ScopedPdu.Pdu.Varbinds).Oid);
    }

    /// <summary>A USM message is not a TSM one: the decode refuses another security model (RFC 3412 §7.2 step 5).</summary>
    [Fact]
    public void A_usm_message_is_refused_by_the_tsm_decode()
    {
        byte[] usm = V3Codec.Encode(
            new V3Message { ScopedPdu = new ScopedPdu { Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [] } } },
            new UsmCredentials { UserName = "alice" },
            default);

        Assert.Throws<FormatException>(() => TsmCodec.Decode(usm));
    }

    /// <summary>
    /// <b>A rule reads the field it names, and no neighbour</b> (design review TLS-02). The platform's name lookup
    /// answers "e-mail name" from the subject's <c>emailAddress</c> when the subjectAltName has none, and "simple
    /// name" from the organizational unit, the organization or the e-mail when there is no common name. Under a
    /// rule that trusts a CA, whoever fills those fields in a certificate request chose their securityName.
    /// </summary>
    [Fact]
    public void A_mapping_rule_takes_its_name_from_the_field_it_names_only()
    {
        // No rfc822Name in the SAN: the subject's emailAddress is not one, whatever it says.
        using X509Certificate2 subjectMail = Certificate("E=admin@example.net, CN=router-7", names => names.AddDnsName("router-7.lab.example"));
        string mailPrint = SnmpTlsCertificateMap.FingerprintOf(subjectMail);
        Assert.Null(new SnmpTlsCertificateMap().Add(mailPrint, SnmpTlsMapping.SanRfc822Name).NameOf(subjectMail));
        Assert.Equal("router-7.lab.example", new SnmpTlsCertificateMap().Add(mailPrint, SnmpTlsMapping.SanAny).NameOf(subjectMail));

        // An rfc822Name in the SAN is the name, though the subject says another.
        using X509Certificate2 sanMail = Certificate("E=admin@example.net, CN=router-7", names => names.AddEmailAddress("ops@example.net"));
        Assert.Equal("ops@example.net", new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(sanMail), SnmpTlsMapping.SanRfc822Name).NameOf(sanMail));

        // No common name: the organizational unit is not one.
        using X509Certificate2 unit = Certificate("OU=admin, O=Example");
        Assert.Null(new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(unit), SnmpTlsMapping.CommonName).NameOf(unit));
    }

    /// <summary>
    /// <b>An agent that accepts and never shakes hands does not hold its manager</b> (design review TLS-05). A session
    /// is opened once and every request to the agent waits on it, so a connect or handshake with no deadline held
    /// them all, and every later one. The open has ten seconds; then it fails as unreachable and the next request
    /// opens anew.
    /// </summary>
    [Fact]
    public async Task A_session_that_never_finishes_its_handshake_is_given_up()
    {
        var silent = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        try
        {
            var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
            using X509Certificate2 client = Certificate("CN=manager");
            await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client), clock: clock);

            Task<ReadOnlyMemory<byte>> asked = exchange.ExchangeAsync(
                new byte[] { 0x30, 0x00 }, 1, (IPEndPoint)silent.LocalEndpoint, TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken).AsTask();

            Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(1), () => asked.IsCompleted));
            SnmpUnreachableException given = await Assert.ThrowsAsync<SnmpUnreachableException>(() => asked);
            Assert.Contains("within 10 s", given.Message, StringComparison.Ordinal);
        }
        finally
        {
            silent.Stop();
        }
    }

    /// <summary>The map names a certificate by the first rule that fingerprints it and yields a name, in RFC 6353's mapping types.</summary>
    [Fact]
    public void The_certificate_map_names_by_the_first_rule_that_yields_a_name()
    {
        using X509Certificate2 device = Certificate("CN=Router-7", names => names.AddDnsName("Router-7.Lab.Example"));
        string fingerprint = SnmpTlsCertificateMap.FingerprintOf(device);

        Assert.Equal("router-7.lab.example", new SnmpTlsCertificateMap().Add(fingerprint, SnmpTlsMapping.SanRfc822Name).Add(fingerprint, SnmpTlsMapping.SanDnsName).NameOf(device));
        Assert.Equal("Router-7", new SnmpTlsCertificateMap().Add(fingerprint, SnmpTlsMapping.CommonName).NameOf(device));
        Assert.Equal("ops", new SnmpTlsCertificateMap().Add(fingerprint, SnmpTlsMapping.Specified, "ops").NameOf(device));
        Assert.Null(new SnmpTlsCertificateMap().Add(new string('0', 64), SnmpTlsMapping.Specified, "ops").NameOf(device));
    }

    /// <summary>
    /// A pin replaces the trust anchor, not the certificate's dates (beta SEC-004): an expired or not-yet-valid certificate
    /// is named by no rule, and <see cref="SnmpTls.Expect(string)"/> does not trust it either.
    /// </summary>
    [Fact]
    public void A_certificate_outside_its_validity_is_named_by_no_pin()
    {
        using X509Certificate2 expired = Certificate("CN=ops", DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        using X509Certificate2 early = Certificate("CN=ops", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(30));

        foreach (X509Certificate2 dated in new[] { expired, early })
        {
            string fingerprint = SnmpTlsCertificateMap.FingerprintOf(dated);
            Assert.Null(new SnmpTlsCertificateMap().Add(fingerprint, SnmpTlsMapping.Specified, "ops").NameOf(dated));
            Assert.Null(new SnmpTlsCertificateMap().Add(fingerprint, SnmpTlsMapping.CommonName).NameOf(dated));
            Assert.False(SnmpTls.Expect(fingerprint)(this, dated, null, System.Net.Security.SslPolicyErrors.None));
        }
    }

    /// <summary>The map is served as RFC 6353's snmpTlstmCertToTSNTable: a row per rule, in order, read-only and active.</summary>
    [Fact]
    public void The_certificate_map_is_served_as_the_cert_to_tsn_table()
    {
        string fingerprint = new string('a', 64);
        var map = new SnmpTlsCertificateMap()
            .Add(fingerprint, SnmpTlsMapping.Specified, "ops")
            .Add(new string('b', 64), SnmpTlsMapping.SanDnsName);

        Varbind[] served = [.. map.ToVarbinds()];
        SnmpValue At(string oid) => served.Single(binding => binding.Oid == Oid.Parse(oid)).Value;

        Assert.Equal(12, served.Length);
        Assert.Equal(SnmpValue.TimeTicks(0), At("1.3.6.1.2.1.198.2.2.1.2.0"));
        Assert.Equal(served.OrderBy(binding => binding.Oid), served);
        Assert.Equal(2u, (uint)At("1.3.6.1.2.1.198.2.2.1.1.0"));
        Assert.Equal([0x04, .. Convert.FromHexString(fingerprint)], At("1.3.6.1.2.1.198.2.2.1.3.1.2.1").AsBytes().ToArray());
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.198.1.1.1"), (Oid)At("1.3.6.1.2.1.198.2.2.1.3.1.3.1"));
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.198.1.1.3"), (Oid)At("1.3.6.1.2.1.198.2.2.1.3.1.3.2"));
        Assert.Equal("ops", (string)At("1.3.6.1.2.1.198.2.2.1.3.1.4.1"));
        Assert.Equal("", (string)At("1.3.6.1.2.1.198.2.2.1.3.1.4.2"));
        Assert.Equal(5, (int)At("1.3.6.1.2.1.198.2.2.1.3.1.5.2"));
        Assert.Equal(1, (int)At("1.3.6.1.2.1.198.2.2.1.3.1.6.2"));
    }

    private static ISnmpAgent Agent() => new SnmpAgent(SnmpVariableSet.From(
        [new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default))
        .WithVacm(new Vacm()
            .AddPrincipal(TsmCodec.SecurityModel, "ops", "ops")
            .AddView("all", "1.3.6.1")
            .Grant("ops", readView: "all", securityLevel: SnmpSecurityLevel.AuthPriv));

    private static SnmpChannel Channel(IPEndPoint agent, TlsSnmpExchange exchange)
        => new(new SnmpTarget { Name = "tls", EndPoint = agent, Retries = 0, Timeout = TimeSpan.FromSeconds(5) }, exchange, new TsmCodec());

    /// <summary>
    /// A manager whose certificate the agent maps to <c>ops</c> reads over TLS through the ordinary channel, and access
    /// control sees model 4, <c>ops</c>, at <c>authPriv</c>.
    /// </summary>
    [Fact]
    public async Task A_mapped_client_reads_an_agent_over_tls()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 client = Certificate("CN=manager");
        await using var listener = new TlsSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops"));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        SnmpVariableSet read = await channel.GetVariablesAsync([SysDescr.ToString()]);
        await using var engine = new SnmpEngine(exchange, new TsmCodec());
        await using ISnmpChannel minted = engine.CreateChannel(channel.Target with { Version = SnmpVersion.V3 });
        SnmpVariableSet again = await minted.GetVariablesAsync([SysDescr.ToString()]);   // the same session, kept

        Assert.Equal("a switch", read.Get<string>(SysDescr.ToString()));
        Assert.Equal("a switch", again.Get<string>(SysDescr.ToString()));
    }

    /// <summary>A client whose certificate no rule names is refused in the handshake, and the read fails as unreachable.</summary>
    [Fact]
    public async Task An_unmapped_client_is_refused()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 client = Certificate("CN=stranger");
        var log = new FakeLogger<TlsSnmpListener>();
        await using var listener = new TlsSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(new string('A', 64), SnmpTlsMapping.Specified, "ops"), log);
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetVariablesAsync([SysDescr.ToString()]));
        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1615)));
    }

    /// <summary>An agent whose certificate is not the one the manager pinned is not spoken to.</summary>
    [Fact]
    public async Task An_agent_that_is_not_the_pinned_one_is_refused()
    {
        using X509Certificate2 server = Certificate("CN=impostor");
        using X509Certificate2 pinned = Certificate("CN=agent");
        using X509Certificate2 client = Certificate("CN=manager");
        await using var listener = new TlsSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops"));
        var log = new FakeLogger<TlsSnmpExchange>();
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(pinned))), log);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetVariablesAsync([SysDescr.ToString()]));
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1308);
    }

    /// <summary>
    /// A client pinned by fingerprint whose certificate has expired is refused in the handshake and counted as an invalid
    /// client certificate (beta SEC-004), where it was admitted as the name its pin gives.
    /// </summary>
    [Fact]
    public async Task An_expired_pinned_client_is_refused()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 expired = Certificate("CN=ops", DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        await using var listener = new TlsSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(expired), SnmpTlsMapping.Specified, "ops"));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(expired, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetVariablesAsync([SysDescr.ToString()]));
        Assert.True(await Eventually.TrueAsync(() => listener.Statistics.CountOf(SnmpTlstmStatistics.SessionInvalidClientCertificates) >= 1));
    }

    /// <summary>An agent pinned by fingerprint whose certificate has expired is not spoken to (beta SEC-004).</summary>
    [Fact]
    public async Task An_expired_pinned_agent_is_refused()
    {
        using X509Certificate2 server = Certificate("CN=agent", DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        using X509Certificate2 client = Certificate("CN=manager");
        await using var listener = new TlsSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops"));
        var log = new FakeLogger<TlsSnmpExchange>();
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))), log);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetVariablesAsync([SysDescr.ToString()]));
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1308);
    }

    /// <summary>A CA certificate, self-signed or issued by <paramref name="issuer"/>, with its key.</summary>
    internal static X509Certificate2 Authority(string subject, X509Certificate2? issuer = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        DateTimeOffset from = DateTimeOffset.UtcNow.AddDays(-1), to = DateTimeOffset.UtcNow.AddDays(issuer is null ? 30 : 20);   // inside the issuer's validity, which a later clock read would pass
        using X509Certificate2 made = issuer is null
            ? request.CreateSelfSigned(from, to)
            : request.Create(issuer, from, to, RandomNumberGenerator.GetBytes(8)).CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>An end-entity certificate <paramref name="issuer"/> signed, with its key.</summary>
    internal static X509Certificate2 IssuedBy(X509Certificate2 issuer, string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        using X509Certificate2 made = request.Create(issuer, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(7), RandomNumberGenerator.GetBytes(8))
            .CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private static async Task<bool> ReadsAsync(SnmpTlsCertificateMap map, X509Certificate2 client, X509Certificate2Collection? chain = null)
    {
        using X509Certificate2 server = Certificate("CN=agent");
        await using var listener = new TlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, map);
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server)), chain: chain));
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);
        try
        {
            return (await channel.GetVariablesAsync([SysDescr.ToString()])).Get<string>(SysDescr.ToString()) == "a switch";
        }
        catch (SnmpUnreachableException)
        {
            return false;
        }
    }

    /// <summary>
    /// A rule that names a private CA admits what it issued without the CA being trusted by the host (beta SEC-009): the CA
    /// is the anchor its fingerprint pins, held in <see cref="SnmpTlsCertificateMap.Anchors"/> when the client does not send it.
    /// What another CA issued is still refused.
    /// </summary>
    [Fact]
    public async Task A_rule_naming_a_private_ca_admits_what_it_issued()
    {
        using X509Certificate2 lab = Authority("CN=lab-ca");
        using X509Certificate2 other = Authority("CN=other-ca");
        using X509Certificate2 ops = IssuedBy(lab, "CN=ops");
        using X509Certificate2 stranger = IssuedBy(other, "CN=ops");
        SnmpTlsCertificateMap Map() => new SnmpTlsCertificateMap { Anchors = { lab } }.Add(SnmpTlsCertificateMap.FingerprintOf(lab), SnmpTlsMapping.CommonName);

        Assert.True(await ReadsAsync(Map(), ops));
        Assert.False(await ReadsAsync(Map(), stranger));
        Assert.False(await ReadsAsync(new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(lab), SnmpTlsMapping.CommonName), ops));
    }

    /// <summary>
    /// A client sends the CA certificates it is given with its own (beta PROTO-003), so a rule naming its issuing CA matches
    /// with nothing held by the agent; the CA it sent is the anchor the rule's fingerprint pins.
    /// </summary>
    [Fact]
    public async Task A_client_sends_its_chain_and_a_rule_naming_its_issuing_ca_matches()
    {
        // SChannel sends a client's CA certificates only from the Windows certificate stores, never from the options
        // (learn.microsoft.com/dotnet/core/extensions/sslstream-troubleshooting#intermediate-certificates-are-not-sent);
        // what reaches the agent there depends on what the stores and the process's chain cache hold.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows sends a client's chain from its certificate stores, not from the options");
        using X509Certificate2 root = Authority("CN=root-ca");
        using X509Certificate2 issuing = Authority("CN=issuing-ca", root);
        // Two leaves, one per client: Windows caches a TLS credential by its certificate, so the same leaf offered first
        // without its chain and then with it could go out as the first did, alone.
        using X509Certificate2 alone = IssuedBy(issuing, "CN=ops");
        using X509Certificate2 chained = IssuedBy(issuing, "CN=ops");
        SnmpTlsCertificateMap Map() => new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(issuing), SnmpTlsMapping.CommonName);

        // Without the chain first: Windows keeps every intermediate it has seen in the process, so once the chain has been
        // sent the leaf alone would build to the issuing CA from that cache -- still a valid chain to the CA the rule names.
        Assert.False(await ReadsAsync(Map(), alone));
        Assert.True(await ReadsAsync(Map(), chained, [issuing, root]));
    }

    private sealed class Faulting : ISnmpAgent
    {
        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("the agent's own defect");
    }

    /// <summary>
    /// What a session carries that is not a TSM message is dropped and said (1616), and an agent that fails is said
    /// (1617) without ending the session: the request after each is still answered.
    /// </summary>
    [Fact]
    public async Task An_undecodable_message_and_a_failing_agent_are_said_and_the_session_goes_on()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 client = Certificate("CN=manager");
        var map = new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops");
        var log = new FakeLogger<TlsSnmpListener>();
        await using var listener = new TlsSnmpListener(new Faulting(), new IPEndPoint(IPAddress.Loopback, 0), server, map, log);
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));

        byte[] usm = V3Codec.Encode(
            new V3Message { ScopedPdu = new ScopedPdu { Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [] } } },
            new UsmCredentials { UserName = "alice" },
            default);
        await exchange.SendAsync(usm, listener.EndPoint, TestContext.Current.CancellationToken);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        new TsmCodec().Encode(
            new SnmpMessage { Version = SnmpVersion.V3, Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 2, Varbinds = [new Varbind(SysDescr, SnmpValue.Null)] } },
            buffer);
        await exchange.SendAsync(buffer.WrittenMemory, listener.EndPoint, TestContext.Current.CancellationToken);

        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1616)));
        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1617)));
    }

    /// <summary>
    /// A connection that never starts its handshake is closed at the admission deadline (event 1618), where it once held
    /// a descriptor for ever: twenty thousand of them took the agent down (beta SEC-001).
    /// </summary>
    [Fact]
    public async Task A_connection_that_never_shakes_hands_is_closed_at_the_admission_deadline()
    {
        using X509Certificate2 agentCertificate = Certificate("CN=agent");
        var clock = new FakeTimeProvider();
        var log = new FakeLogger<TlsSnmpListener>();
        await using var listener = new TlsSnmpListener(
            new SnmpAgent(SnmpVariableSet.From([new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default)),
            new IPEndPoint(IPAddress.Loopback, 0),
            agentCertificate,
            new SnmpTlsCertificateMap(),
            log,
            clock);
        using var idle = new TcpClient();
        await idle.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
#pragma warning disable CA2025 // awaited below, before the client is disposed
        Task<bool> closed = TcpTransportTests.ClosedByPeerAsync(idle);
#pragma warning restore CA2025

        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(1), () => closed.IsCompleted));
        Assert.True(await closed);
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1618);
    }

    [Fact]
    public void Certificate_mappings_respect_san_order_domain_case_and_principal_size()
    {
        using X509Certificate2 mixed = Certificate("CN=agent", names =>
        {
            names.AddDnsName("Router.LAB");
            names.AddEmailAddress("Ops@Example.NET");
        });
        string pin = SnmpTlsCertificateMap.FingerprintOf(mixed);
        Assert.Equal("router.lab", new SnmpTlsCertificateMap().Add(pin, SnmpTlsMapping.SanAny).NameOf(mixed));
        Assert.Equal("Ops@example.net", new SnmpTlsCertificateMap().Add(pin, SnmpTlsMapping.SanRfc822Name).NameOf(mixed));
        Assert.Equal("ok", new SnmpTlsCertificateMap().Add(pin, SnmpTlsMapping.Specified, new string('é', 17))
            .Add(pin, SnmpTlsMapping.Specified, "ok").NameOf(mixed));
    }

    [Fact]
    public void Fingerprints_select_their_hash_and_a_wildcard_requires_a_pin()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        Assert.Throws<ArgumentException>(() => new SnmpTlsTargetMap([]).Add("agent", new SnmpTlsTarget(ServerIdentity: "*")));
        Assert.Throws<ArgumentException>(() => SnmpTls.Expect(new string('0', 40)));
        foreach (HashAlgorithmName algorithm in new[] { HashAlgorithmName.SHA256, HashAlgorithmName.SHA384, HashAlgorithmName.SHA512 })
        {
            string pin = Convert.ToHexString(server.GetCertHash(algorithm));
            Assert.True(SnmpTls.Expect(pin)(this, server, null, System.Net.Security.SslPolicyErrors.None));
        }
    }
}
