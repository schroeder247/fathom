// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

[Trait("Regression", "Standards")]
[Trait("Category", "Integration")]
public sealed class SnmpMessageSizeTests
{
    private static readonly Oid Name = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid Location = Oid.Parse("1.3.6.1.2.1.1.6.0");

    private static Varbind Text(Oid oid, string value) => new(oid, SnmpValue.OctetString(value));

    private static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 made = request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(32, 32)]
    public async Task A_TSM_reply_fits_the_advertised_message_sizeAsync(int engineLength, int nameLength)
    {
        using X509Certificate2 client = Certificate("CN=manager");
        using X509Certificate2 server = Certificate("CN=agent");
        var agent = new SnmpAgent(SnmpVariableSet.From(
            [Text(Name, new string('n', 190)), Text(Location, new string('z', 190))], SnmpMib.Default));
        byte[] engine = new byte[engineLength];
        engine[0] = 0x80;
        engine[3] = 1;
        engine[4] = 5;
        await using var listener = new TlsSnmpListener(
            agent.WithEngine(new SnmpEngineIdentity(engine, 1)), new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops"));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));
        var request = new V3Message
        {
            MessageId = 42,
            SecurityLevel = SnmpSecurityLevel.AuthPriv,
            MaxSize = 484,
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = engine,
                ContextName = new string('c', nameLength),
                Pdu = new Pdu
                {
                    Type = PduType.GetRequest,
                    RequestId = 17,
                    Varbinds = [new Varbind(Name, SnmpValue.Null), new Varbind(Location, SnmpValue.Null)],
                },
            },
        };
        ReadOnlyMemory<byte> reply = await exchange.ExchangeAsync(TsmCodec.Encode(request), request.MessageId,
            listener.EndPoint, TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
        V3Message decoded = TsmCodec.Decode(reply);
        Assert.Equal(request.MessageId, decoded.MessageId);
        Pdu pdu = decoded.ScopedPdu!.Pdu;
        Assert.Equal(PduType.Response, pdu.Type);
        Assert.Equal(request.ScopedPdu.Pdu.RequestId, pdu.RequestId);
        Assert.InRange(reply.Length, 1, request.MaxSize);
        Assert.Equal(nameLength == 0 ? SnmpErrorStatus.NoError : SnmpErrorStatus.TooBig, pdu.Status);
        Assert.Equal(nameLength == 0 ? 2 : 0, pdu.Varbinds.Count);
    }

    private static readonly byte[] ReceiverId = Convert.FromHexString("80001F8880AABBCCDD01020304");
    private static readonly UsmUser Sender = new() { UserName = "fixture" };

    private static UdpSnmpNotificationReceiver Receiver()
        => new(new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(ReceiverId, [Sender], engineBoots: 3));

    private static async Task<(int Length, Pdu Response)> InformAsync(UdpSnmpNotificationReceiver receiver,
        UdpSnmpExchange exchange, int id, int limit, Oid notification, CancellationToken token)
    {
        var request = new V3Message
        {
            MessageId = id,
            MaxSize = limit,
            Security = new UsmSecurityParameters { EngineId = ReceiverId, EngineBoots = 3, UserName = Sender.UserName },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = Convert.FromHexString("80001F8880597CD91E858F036B"),
                Pdu = new Pdu
                {
                    Type = PduType.InformRequest,
                    RequestId = id + 100,
                    Varbinds =
                    [
                        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(60)),
                        new Varbind(Oid.Parse("1.3.6.1.6.3.1.1.4.1.0"), SnmpValue.ObjectIdentifier(notification)),
                        Text(Name, new string('n', 200)), Text(Location, new string('z', 200)),
                    ],
                },
            },
        };
        byte[] bytes = V3Codec.Encode(request, new UsmCredentials { UserName = Sender.UserName }, default);
        ReadOnlyMemory<byte> answer = await exchange.ExchangeAsync(bytes, id, receiver.EndPoint, TimeSpan.FromSeconds(5), token);
        Pdu response = V3Codec.Decode(answer, static _ => null, out _, out _).ScopedPdu!.Pdu;
        Assert.Equal(PduType.Response, response.Type);
        Assert.Equal(request.ScopedPdu.Pdu.RequestId, response.RequestId);
        return (answer.Length, response);
    }

    [Theory]
    [InlineData(484)]
    [InlineData(1472)]
    public async Task An_inform_acknowledgement_respects_the_originators_limitAsync(int limit)
    {
        await using var receiver = Receiver();
        await using var exchange = new UdpSnmpExchange();
        (int length, Pdu reply) = await InformAsync(receiver, exchange, 42, limit,
            Oid.Parse("1.3.6.1.6.3.1.1.5.1"), TestContext.Current.CancellationToken);
        Assert.InRange(length, 1, limit);
        Assert.Equal(limit == 484 ? SnmpErrorStatus.TooBig : SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(limit == 484 ? 0 : 4, reply.Varbinds.Count);
    }

    [Fact]
    public async Task An_inform_too_large_to_acknowledge_is_not_deliveredAsync()
    {
        await using var receiver = Receiver();
        await using var exchange = new UdpSnmpExchange();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(12));
        Oid cold = Oid.Parse("1.3.6.1.6.3.1.1.5.1");
        Oid warm = Oid.Parse("1.3.6.1.6.3.1.1.5.2");
        _ = await InformAsync(receiver, exchange, 42, 484, cold, stop.Token);
        _ = await InformAsync(receiver, exchange, 43, 1472, warm, stop.Token);
        Assert.Equal(warm, (await receiver.FirstAsync(stop.Token)).TrapOid);
    }
}
