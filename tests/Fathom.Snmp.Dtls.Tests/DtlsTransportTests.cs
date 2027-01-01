// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.Logging.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Dtls.Tests;

/// <summary>
/// <b>SNMPv3 over DTLS</b> (RFC 6353 §5): the ordinary channel reading an agent over a DTLS 1.2 session pinned by
/// fingerprint, the agent naming the client by its certificate as the TLS listener does, and every refusal said.
/// </summary>
public sealed class DtlsTransportTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");

    private static X509Certificate2 Ecdsa(string subject, bool expired = false)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 made = new CertificateRequest(subject, key, HashAlgorithmName.SHA256).CreateSelfSigned(
            expired ? DateTimeOffset.UtcNow.AddDays(-30) : DateTimeOffset.UtcNow.AddMinutes(-5),
            expired ? DateTimeOffset.UtcNow.AddDays(-1) : DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private static X509Certificate2 Rsa(string subject)
    {
        using var key = RSA.Create(2048);
        using X509Certificate2 made = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private static ISnmpAgent Agent() => new SnmpAgent(SnmpVariableSet.From(
        [new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default))
        .WithVacm(new Vacm()
            .AddPrincipal(TsmCodec.SecurityModel, "ops", "ops")
            .AddView("all", "1.3.6.1")
            .Grant("ops", readView: "all", securityLevel: SnmpSecurityLevel.AuthPriv));

    private static SnmpTlsCertificateMap Admit(X509Certificate2 client)
        => new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops");

    private static DtlsSnmpExchange Exchange(X509Certificate2 client, X509Certificate2 server, FakeLogger<DtlsSnmpExchange>? log = null)
        => new(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))), log);

    private static SnmpChannel Channel(IPEndPoint agent, DtlsSnmpExchange exchange)
        => new(new SnmpTarget { Name = "dtls", EndPoint = agent, Retries = 0, Timeout = TimeSpan.FromSeconds(15) }, exchange, new TsmCodec());

    private static ValueTask<SnmpVariableSet> ReadAsync(SnmpChannel channel)
        => channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>
    /// <b>A trusted chain says who issued a certificate, not whose it is</b> (design review TLS-01). The DTLS client
    /// judged the chain and never the name, so with no pin any certificate the host's trust store vouched for was
    /// accepted as any agent. The name is judged as the TLS transport's is: against the subjectAltName, a DNS name
    /// for a host and an address for an address, never the common name.
    /// </summary>
    [Fact]
    public void A_certificate_is_held_to_the_name_or_address_the_agent_was_reached_by()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=core-9.example", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        var names = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        names.AddDnsName("core-1.example");
        names.AddIpAddress(System.Net.IPAddress.Parse("192.0.2.1"));
        request.CertificateExtensions.Add(names.Build());
        using System.Security.Cryptography.X509Certificates.X509Certificate2 agent = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        Assert.Equal(System.Net.Security.SslPolicyErrors.None, DtlsCertificates.Named(agent, "core-1.example"));
        Assert.Equal(System.Net.Security.SslPolicyErrors.None, DtlsCertificates.Named(agent, "192.0.2.1"));
        Assert.Equal(System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch, DtlsCertificates.Named(agent, "core-2.example"));
        Assert.Equal(System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch, DtlsCertificates.Named(agent, "192.0.2.2"));
        Assert.Equal(System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch, DtlsCertificates.Named(agent, "core-9.example"));   // the common name is no name
    }

    /// <summary>A mapped manager reads twice over one kept DTLS session, and VACM sees model 4, <c>ops</c>, at authPriv.</summary>
    [Fact]
    public async Task A_mapped_client_reads_an_agent_over_dtls()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 client = Ecdsa("CN=manager");
        var log = new FakeLogger<DtlsSnmpListener>();
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client), log);
        await using DtlsSnmpExchange exchange = Exchange(client, server);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        SnmpVariableSet read = await ReadAsync(channel);
        SnmpVariableSet again = await ReadAsync(channel);

        Assert.Equal("a switch", read.Get<string>(SysDescr.ToString()));
        Assert.Equal("a switch", again.Get<string>(SysDescr.ToString()));
        Assert.Equal(1, listener.Sessions);
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1619 && record.Message.Contains("ops", StringComparison.Ordinal));
    }

    /// <summary>RSA keys sign the handshake as well as ECDSA ones, each through its own .NET key.</summary>
    [Fact]
    public async Task Rsa_certificates_work_too()
    {
        using X509Certificate2 server = Rsa("CN=agent");
        using X509Certificate2 client = Rsa("CN=manager");
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client));
        await using DtlsSnmpExchange exchange = Exchange(client, server);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        Assert.Equal("a switch", (await ReadAsync(channel)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>A client whose certificate no rule names is refused in the handshake (event 1620), and the read is unreachable.</summary>
    [Fact]
    public async Task An_unmapped_client_is_refused()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 stranger = Ecdsa("CN=stranger");
        var log = new FakeLogger<DtlsSnmpListener>();
        await using var listener = new DtlsSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(new string('A', 64), SnmpTlsMapping.Specified, "ops"), log);
        await using DtlsSnmpExchange exchange = Exchange(stranger, server);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(channel));
        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1620)));
    }

    /// <summary>
    /// A cookie proves an address, not a right to a session: each one is a thread and a signature before the client
    /// has shown a certificate. One address holds its share and the hello past it is refused (event 1620), while the
    /// session already held goes on being served.
    /// </summary>
    [Fact]
    public async Task One_address_holds_its_share_of_sessions_and_the_one_past_it_is_refused()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 client = Ecdsa("CN=manager");
        var log = new FakeLogger<DtlsSnmpListener>();
        await using var listener = new DtlsSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client), log,
            limits: new SnmpServerLimits { MaxConnectionsPerAddress = 1 });
        await using DtlsSnmpExchange first = Exchange(client, server);
        await using SnmpChannel held = Channel(listener.EndPoint, first);
        await using DtlsSnmpExchange second = Exchange(client, server);
        await using SnmpChannel past = Channel(listener.EndPoint, second);

        Assert.Equal("a switch", (await ReadAsync(held)).Get<string>(SysDescr.ToString()));
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(past));

        Assert.Equal(1, listener.Sessions);
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1620 && record.Message.Contains("the most one address may", StringComparison.Ordinal));
        Assert.Equal("a switch", (await ReadAsync(held)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>
    /// A client pinned by fingerprint whose certificate has expired is refused in the handshake and counted (beta SEC-004),
    /// where it was admitted as the name its pin gives.
    /// </summary>
    [Fact]
    public async Task An_expired_pinned_client_is_refused()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 expired = Ecdsa("CN=ops", expired: true);
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(expired));
        await using DtlsSnmpExchange exchange = Exchange(expired, server);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(channel));
        Assert.True(await Eventually.TrueAsync(() => listener.Statistics.CountOf(SnmpTlstmStatistics.SessionInvalidClientCertificates) >= 1));
    }

    private static X509Certificate2 Authority(string subject, X509Certificate2? issuer = null)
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

    private static X509Certificate2 IssuedBy(X509Certificate2 issuer, string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        using X509Certificate2 made = request.Create(issuer, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(7), RandomNumberGenerator.GetBytes(8))
            .CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>
    /// A DTLS client sends the CA certificates it is given with its own (beta PROTO-003), so a rule naming its issuing CA
    /// matches, the CA it sent being the anchor the rule pins; without the chain it is refused.
    /// </summary>
    [Fact]
    public async Task A_client_sends_its_chain_and_a_rule_naming_its_issuing_ca_matches()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 root = Authority("CN=root-ca");
        using X509Certificate2 issuing = Authority("CN=issuing-ca", root);
        // Two leaves, one per client: Windows caches a credential by its certificate, so the same leaf offered first
        // without its chain and then with it could go out as the first did, alone.
        using X509Certificate2 ops = IssuedBy(issuing, "CN=ops");
        using X509Certificate2 second = IssuedBy(issuing, "CN=ops");
        var map = new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(issuing), SnmpTlsMapping.CommonName);
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, map);
        await using var chained = new DtlsSnmpExchange(_ => SnmpTls.Client(ops, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server)), chain: [issuing, root]));
        await using SnmpChannel channel = Channel(listener.EndPoint, chained);
        await using DtlsSnmpExchange bare = Exchange(second, server);
        await using SnmpChannel alone = Channel(listener.EndPoint, bare);

        // Without the chain first: Windows keeps every intermediate it has seen in the process, so once the chain has been
        // sent the leaf alone would build to the issuing CA from that cache -- still a valid chain to the CA the rule names.
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(alone));
        Assert.Equal("a switch", (await ReadAsync(channel)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>An agent whose certificate is not the pinned one is not spoken to, and the exchange says so (event 1310).</summary>
    [Fact]
    public async Task An_agent_that_is_not_the_pinned_one_is_refused()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 impostor = Ecdsa("CN=impostor");
        using X509Certificate2 client = Ecdsa("CN=manager");
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), impostor, Admit(client));
        var log = new FakeLogger<DtlsSnmpExchange>();
        await using DtlsSnmpExchange exchange = Exchange(client, server, log);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(channel));
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1310);
    }

    /// <summary>A record that is not a TSM message is dropped and said (event 1616, naming DTLS), and the session goes on.</summary>
    [Fact]
    public async Task A_record_that_is_not_tsm_is_dropped_and_the_session_goes_on()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 client = Ecdsa("CN=manager");
        var log = new FakeLogger<DtlsSnmpListener>();
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client), log);
        await using DtlsSnmpExchange exchange = Exchange(client, server);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);
        byte[] usm = V3Codec.Encode(
            new V3Message { ScopedPdu = new ScopedPdu { Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [] } } },
            new UsmCredentials { UserName = "alice" },
            default);

        await exchange.SendAsync(usm, listener.EndPoint, TestContext.Current.CancellationToken);

        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1616 && record.Message.Contains("DTLS", StringComparison.Ordinal))));
        Assert.Equal("a switch", (await ReadAsync(channel)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>A session silent past the idle bound is closed (event 1621), and the next request opens another.</summary>
    [Fact]
    public async Task An_idle_session_is_closed_and_the_next_request_opens_another()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 client = Ecdsa("CN=manager");
        var log = new FakeLogger<DtlsSnmpListener>();
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client), log, idle: TimeSpan.FromMilliseconds(500));
        await using DtlsSnmpExchange exchange = Exchange(client, server);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await ReadAsync(channel);
        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1621)));
        Assert.True(await Eventually.TrueAsync(() => listener.Sessions == 0));

        Assert.Equal("a switch", (await ReadAsync(channel)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>
    /// The snmpTlstmSession counters over DTLS: a session opened, accepted and closed at both ends, and a client the map
    /// does not name counted by the server as an invalid client certificate and by the client as an open that failed.
    /// </summary>
    [Fact]
    public async Task Sessions_are_counted_as_the_tlstm_mib_says()
    {
        using X509Certificate2 server = Ecdsa("CN=agent");
        using X509Certificate2 client = Ecdsa("CN=manager");
        using X509Certificate2 stranger = Ecdsa("CN=stranger");
        await using var listener = new DtlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client));
        DtlsSnmpExchange exchange = Exchange(client, server);
        await using (SnmpChannel channel = Channel(listener.EndPoint, exchange))
            await ReadAsync(channel);
        await exchange.DisposeAsync();

        Assert.Equal(1, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionOpens));
        Assert.Equal(1, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionClientCloses));
        Assert.Equal(1, listener.Statistics.CountOf(SnmpTlstmStatistics.SessionAccepts));
        Assert.True(await Eventually.TrueAsync(() => listener.Statistics.CountOf(SnmpTlstmStatistics.SessionServerCloses) == 1));

        await using DtlsSnmpExchange refused = Exchange(stranger, server);
        await using (SnmpChannel channel = Channel(listener.EndPoint, refused))
            await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(channel));

        Assert.Equal(1, refused.Statistics.CountOf(SnmpTlstmStatistics.SessionOpenErrors));
        Assert.Equal(1, listener.Statistics.CountOf(SnmpTlstmStatistics.SessionInvalidClientCertificates));
    }

    [Fact]
    public void A_dtls_signer_selects_an_offered_digest_for_its_key_type()
    {
        var rsa = Org.BouncyCastle.Tls.SignatureAndHashAlgorithm.GetInstance(
            Org.BouncyCastle.Tls.HashAlgorithm.sha384, Org.BouncyCastle.Tls.SignatureAlgorithm.rsa);
        var ec = Org.BouncyCastle.Tls.SignatureAndHashAlgorithm.GetInstance(
            Org.BouncyCastle.Tls.HashAlgorithm.sha512, Org.BouncyCastle.Tls.SignatureAlgorithm.ecdsa);
        Assert.Equal(rsa, DtlsCertificates.SelectSignature([ec, rsa], Org.BouncyCastle.Tls.SignatureAlgorithm.rsa));
        Assert.Throws<Org.BouncyCastle.Tls.TlsFatalAlert>(() => DtlsCertificates.SelectSignature([rsa], Org.BouncyCastle.Tls.SignatureAlgorithm.ecdsa));
    }
}
