// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.Logging.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Traps and informs over TLS</b> (RFC 6353): the ordinary sender over the TLS exchange and the TSM codec, and a
/// receiver that admits a sender by its certificate and acknowledges an inform on the session it came in on.
/// </summary>
public sealed class TlsNotificationTests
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

    private static SnmpNotificationSender Sender(TlsSnmpExchange exchange, IPEndPoint receiver)
        => new(exchange, new TsmCodec(), RandomRequestIds.Shared,
            new SnmpTarget { Name = "nms", EndPoint = receiver, Version = SnmpVersion.V3, Retries = 0, Timeout = TimeSpan.FromSeconds(5) });

    private static async Task<SnmpNotification> NextAsync(TlsSnmpNotificationReceiver receiver)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (SnmpNotification notification in receiver.WithCancellation(timeout.Token))
            return notification;
        throw new InvalidOperationException("the receiver completed without a notification");
    }

    /// <summary>A trap sent through the ordinary sender over TLS arrives as a v3 notification with its preamble and payload.</summary>
    [Fact]
    public async Task A_trap_arrives_over_tls()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        using X509Certificate2 agent = Certificate("CN=agent-7");
        await using var receiver = new TlsSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), nms, Admit(agent));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(agent, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(nms))));

        Assert.True(await SnmpNotifications.Trap(LinkDown, Sender(exchange, receiver.EndPoint))
            .WithUptime(TimeSpan.FromSeconds(42)).Add(IfIndex, SnmpValue.Integer(7)).SendAsync(TestContext.Current.CancellationToken));
        SnmpNotification received = await NextAsync(receiver);

        Assert.Equal(SnmpVersion.V3, received.Version);
        Assert.Equal(PduType.TrapV2, received.Kind);
        Assert.Equal(LinkDown, received.TrapOid);
        Assert.Equal(TimeSpan.FromSeconds(42), received.Uptime);
        Assert.Equal(IfIndex, Assert.Single(received).Oid);
        Assert.True(received.Community.IsEmpty);
    }

    /// <summary>An inform is acknowledged on the session it came in on, and the sender's send says so.</summary>
    [Fact]
    public async Task An_inform_is_acknowledged_over_tls()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        using X509Certificate2 agent = Certificate("CN=agent-7");
        await using var receiver = new TlsSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), nms, Admit(agent));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(agent, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(nms))));
        SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint);

        bool first = await SnmpNotifications.Inform(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken);
        bool second = await SnmpNotifications.Inform(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken);   // the same session

        Assert.True(first);
        Assert.True(second);
        Assert.True((await NextAsync(receiver)).IsInform);
    }

    /// <summary>A sender whose certificate the map does not name is refused in the handshake, and nothing it sends arrives.</summary>
    [Fact]
    public async Task An_unmapped_sender_is_refused()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        using X509Certificate2 stranger = Certificate("CN=stranger");
        var log = new FakeLogger<TlsSnmpNotificationReceiver>();
        await using var receiver = new TlsSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Loopback, 0), nms, new SnmpTlsCertificateMap().Add(new string('A', 64), SnmpTlsMapping.Specified, "agent-7"), logger: log);
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(stranger, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(nms))));

        bool acknowledged;
        try { acknowledged = await SnmpNotifications.Inform(LinkDown, Sender(exchange, receiver.EndPoint)).SendAsync(TestContext.Current.CancellationToken); }
        catch (SnmpUnreachableException) { acknowledged = false; }

        Assert.False(acknowledged);
        Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1615)));
    }

    /// <summary>One stream out: a second reader is refused when it asks, and the claim returns when the first lets go.</summary>
    [Fact]
    public async Task A_second_reader_is_refused()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        await using var receiver = new TlsSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), nms, new SnmpTlsCertificateMap());

        IAsyncEnumerator<SnmpNotification> first = receiver.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => receiver.GetAsyncEnumerator(TestContext.Current.CancellationToken));
        await first.DisposeAsync();
        await receiver.GetAsyncEnumerator(TestContext.Current.CancellationToken).DisposeAsync();
    }

    /// <summary>A drop policy discards past its capacity, counts each discard and says so (event 1505), and still acknowledges.</summary>
    [Fact]
    public async Task A_full_buffer_under_a_drop_policy_counts_what_it_drops()
    {
        using X509Certificate2 nms = Certificate("CN=nms");
        using X509Certificate2 agent = Certificate("CN=agent-7");
        var log = new FakeLogger<TlsSnmpNotificationReceiver>();
        await using var receiver = new TlsSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Loopback, 0), nms, Admit(agent), FathomStreamPolicy.DropOldest(1), logger: log);
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(agent, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(nms))));
        SnmpNotificationSender sender = Sender(exchange, receiver.EndPoint);

        for (int i = 0; i < 3; i++)
            Assert.True(await SnmpNotifications.Inform(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken));

        Assert.Equal(2, receiver.DroppedCount);
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1505);
    }
}
