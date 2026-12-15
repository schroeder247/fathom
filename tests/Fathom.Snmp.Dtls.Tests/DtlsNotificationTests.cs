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
/// <b>Traps and informs over DTLS</b> (RFC 6353 §5): the ordinary sender over the DTLS exchange and the TSM codec, and
/// a receiver that admits a sender by its certificate and acknowledges an inform on its session.
/// </summary>
public sealed class DtlsNotificationTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid IfIndex = Oid.Parse("1.3.6.1.2.1.2.2.1.1.7");

    private static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 made = new CertificateRequest(subject, key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private static SnmpTlsCertificateMap Admit(X509Certificate2 sender)
        => new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(sender), SnmpTlsMapping.Specified, "agent-7");

    private static DtlsSnmpExchange Exchange(X509Certificate2 sender, X509Certificate2 receiver)
        => new(_ => SnmpTls.Client(sender, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(receiver))));

    private static SnmpNotificationSender Sender(DtlsSnmpExchange exchange, IPEndPoint receiver)
        => new(exchange, new TsmCodec(), RandomRequestIds.Shared,
            new SnmpTarget { Name = "nms", EndPoint = receiver, Version = SnmpVersion.V3, Retries = 0, Timeout = TimeSpan.FromSeconds(15) });

    private static async Task<SnmpNotification> NextAsync(DtlsSnmpNotificationReceiver receiver)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await foreach (SnmpNotification notification in receiver.WithCancellation(timeout.Token))
            return notification;
        throw new InvalidOperationException("the receiver completed without a notification");
    }

    /// <summary>A trap sent through the ordinary sender over DTLS arrives as a v3 notification with its preamble and payload.</summary>
    [Fact]
    public async Task A_trap_arrives_over_dtls()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        using X509Certificate2 agent = Certificate("CN=agent-7");
        await using var receiver = new DtlsSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), nms, Admit(agent));
        await using DtlsSnmpExchange exchange = Exchange(agent, nms);

        Assert.True(await SnmpNotifications.Trap(LinkDown, Sender(exchange, receiver.EndPoint))
            .WithUptime(TimeSpan.FromSeconds(42)).Add(IfIndex, SnmpValue.Integer(7)).SendAsync(TestContext.Current.CancellationToken));
        SnmpNotification received = await NextAsync(receiver);

        Assert.Equal(SnmpVersion.V3, received.Version);
        Assert.Equal(PduType.TrapV2, received.Kind);
        Assert.Equal(LinkDown, received.TrapOid);
        Assert.Equal(TimeSpan.FromSeconds(42), received.Uptime);
        Assert.Equal(IfIndex, Assert.Single(received).Oid);
    }

    /// <summary>An inform is acknowledged on the session it came in on, twice over the one session.</summary>
    [Fact]
    public async Task An_inform_is_acknowledged_over_dtls()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        using X509Certificate2 agent = Certificate("CN=agent-7");
        await using var receiver = new DtlsSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), nms, Admit(agent));
        await using DtlsSnmpExchange exchange = Exchange(agent, nms);
        SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint);

        Assert.True(await SnmpNotifications.Inform(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken));
        Assert.True(await SnmpNotifications.Inform(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken));
        Assert.True((await NextAsync(receiver)).IsInform);
    }

    /// <summary>A sender the map does not name is refused in the handshake (1620), and its inform goes unacknowledged.</summary>
    [Fact]
    public async Task An_unmapped_sender_is_refused()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        using X509Certificate2 agent = Certificate("CN=agent-7");
        using X509Certificate2 stranger = Certificate("CN=stranger");
        var log = new FakeLogger<DtlsSnmpNotificationReceiver>();
        await using var receiver = new DtlsSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), nms, Admit(agent), logger: log);
        await using DtlsSnmpExchange exchange = Exchange(stranger, nms);

        Assert.False(await SnmpNotifications.Inform(LinkDown, Sender(exchange, receiver.EndPoint)).SendAsync(TestContext.Current.CancellationToken));
        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1620)));
        Assert.Equal(0, receiver.DroppedCount);
    }
}
