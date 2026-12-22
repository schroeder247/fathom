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
/// <b>The snmpTlstmSession counters</b> (SNMP-TLS-TM-MIB, RFC 6353 §10): what a TLS exchange and listener count as
/// sessions open, close and fail, and the group as an agent serves it.
/// </summary>
public sealed class TlstmStatisticsTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");

    private static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 made = new CertificateRequest(subject, key, HashAlgorithmName.SHA256)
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

    private static SnmpChannel Channel(IPEndPoint agent, TlsSnmpExchange exchange)
        => new(new SnmpTarget { Name = "tls", EndPoint = agent, Retries = 0, Timeout = TimeSpan.FromSeconds(5) }, exchange, new TsmCodec());

    private static ValueTask<SnmpVariableSet> ReadAsync(SnmpChannel channel)
        => channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>One session, read twice: the client opened one and closes it on dispose, and the server accepted one and saw it end.</summary>
    [Fact]
    public async Task A_session_is_counted_open_and_closed_at_both_ends()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 client = Certificate("CN=manager");
        await using var listener = new TlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client));
        var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));
        await using (SnmpChannel channel = Channel(listener.EndPoint, exchange))
        {
            await ReadAsync(channel);
            await ReadAsync(channel);
        }

        Assert.Equal(1, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionOpens));
        Assert.Equal(0, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionOpenErrors));
        Assert.Equal(1, listener.Statistics.CountOf(SnmpTlstmStatistics.SessionAccepts));
        await exchange.DisposeAsync();
        Assert.Equal(1, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionClientCloses));
        Assert.True(await Eventually.TrueAsync(() => listener.Statistics.CountOf(SnmpTlstmStatistics.SessionServerCloses) == 1));
    }

    /// <summary>
    /// A client the map does not name is counted by the server as an invalid client certificate. The client counts an open
    /// either way: under TLS 1.3 its handshake ends before the server judges its certificate, so its read fails, not its open.
    /// </summary>
    [Fact]
    public async Task An_unmapped_client_is_an_invalid_client_certificate()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 stranger = Certificate("CN=stranger");
        using X509Certificate2 known = Certificate("CN=manager");
        await using var listener = new TlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(known));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(stranger, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(channel));

        Assert.True(await Eventually.TrueAsync(() => listener.Statistics.CountOf(SnmpTlstmStatistics.SessionInvalidClientCertificates) == 1));
        Assert.Equal(0, listener.Statistics.CountOf(SnmpTlstmStatistics.SessionAccepts));
        Assert.Equal(1, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionOpens));
    }

    /// <summary>
    /// An agent whose certificate is not the pinned one, and does not validate either (it is self-signed), is counted as
    /// an invalid server certificate, once per attempt: the wrapper the exchange puts on the options does not stack.
    /// </summary>
    [Fact]
    public async Task An_untrusted_agent_is_an_invalid_server_certificate()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 other = Certificate("CN=other");
        using X509Certificate2 client = Certificate("CN=manager");
        await using var listener = new TlsSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), server, Admit(client));
        var options = SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(other)));   // one instance, handed out twice
        await using var exchange = new TlsSnmpExchange(_ => options);
        await using SnmpChannel channel = Channel(listener.EndPoint, exchange);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(channel));
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await ReadAsync(channel));

        Assert.Equal(2, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionInvalidServerCertificates));
        Assert.Equal(0, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionUnknownServerCertificate));
        Assert.Equal(2, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionOpens));
        Assert.Equal(2, exchange.Statistics.CountOf(SnmpTlstmStatistics.SessionOpenErrors));
    }

    /// <summary>The group as an agent serves it: all ten counters, Counter32, in OID order, zero where nothing was counted.</summary>
    [Fact]
    public void The_group_is_served_as_ten_counters_in_order()
    {
        var statistics = new SnmpTlstmStatistics();

        Varbind[] served = [.. statistics.ToVarbinds()];

        Assert.Equal(10, served.Length);
        Assert.Equal(served.Select(varbind => varbind.Oid).Order(), served.Select(varbind => varbind.Oid));
        Assert.All(served, varbind => Assert.Equal(SnmpValue.Counter32(0), varbind.Value));
        Assert.Equal("snmpTlstmSessionOpens", SnmpTlstmStatistics.NameOf(served[0].Oid));
        Assert.Equal("snmpTlstmSessionInvalidCaches", SnmpTlstmStatistics.NameOf(served[^1].Oid));
        Assert.All(served, varbind => Assert.True(
            SnmpMib.Default.TryResolve(SnmpTlstmStatistics.NameOf(varbind.Oid) + ".0", out Oid resolved) && resolved == varbind.Oid,
            $"{varbind.Oid} is the MIB's own instance of its name"));
    }
}
