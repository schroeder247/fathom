// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What a requester can receive is a message, and the answer is measured as one.</b> RFC 3416 §4.2.1 and
/// §4.2.3 bound "the size of the message encapsulating the Response-PDU"; RFC 3412 §6.3's <c>msgMaxSize</c>
/// is the largest <i>message</i> its sender accepts. So every size here is the encoded datagram's — header,
/// security parameters and PDU around the bindings — at v2c and at v3, never the bindings' alone.
/// </summary>
public sealed class ResponseBudgetTests
{
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x62, 0x75, 0x64, 0x67];

    /// <summary>
    /// A table longer than any budget in these tests holds. Each of its first rows encodes to thirty-two
    /// octets, so forty-six of them are 1472 octets of bindings exactly: an answer measured by its bindings
    /// alone fills the requester's maximum to the octet, and the message around them is all excess.
    /// </summary>
    private static SnmpVariableSet Table() => SnmpVariableSet.From(
        [.. Enumerable.Range(1, 400).Select(row => new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{row}"), SnmpValue.OctetString(new byte[16])))],
        SnmpMib.Default);

    private static Pdu Bulk(int requestId) => new()
    {
        Type = PduType.GetBulkRequest,
        RequestId = requestId,
        ErrorStatus = 0,                // non-repeaters
        ErrorIndex = 10_000,            // max-repetitions: more than any datagram holds, so the budget is what ends it
        Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2"), SnmpValue.Null)],
    };

    /// <summary>Send one datagram to a listener and take what comes back, as the bytes that crossed the socket.</summary>
    private static async Task<byte[]> ExchangeAsync(IPEndPoint agent, ReadOnlyMemory<byte> request)
    {
        using var manager = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };   // room for the largest datagram, on any host
        manager.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        await manager.SendToAsync(request, SocketFlags.None, agent);

        byte[] buffer = new byte[65535];
        using var patience = new CancellationTokenSource(Eventually.Patience);
        try
        {
            SocketReceiveFromResult answered = await manager.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), patience.Token);
            return buffer[..answered.ReceivedBytes];
        }
        catch (OperationCanceledException)
        {
            Assert.Fail("the agent did not answer: it built a response it could not send");
            throw;
        }
    }

    /// <summary>
    /// v1 and v2c carry no <c>msgMaxSize</c>, so the requester's maximum is RFC 3417 §3's 1472 octets, and a
    /// GETBULK that could fill any size is truncated so that the <i>datagram</i> is no larger — close under
    /// it, since RFC 3416 §4.2.3 asks for a response "approximately equal to but no greater than" the maximum.
    /// </summary>
    [Fact]
    public async Task A_v2c_getbulk_answer_is_a_datagram_no_larger_than_the_requester_can_receive()
    {
        await using var listener = new UdpSnmpListener(new SnmpAgent(Table(), community: "public"), new IPEndPoint(IPAddress.Loopback, 0));
        var request = new System.Buffers.ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(new SnmpMessage { Version = SnmpVersion.V2c, Community = "public", Pdu = Bulk(77) }, request);

        byte[] answer = await ExchangeAsync(listener.EndPoint, request.WrittenMemory);

        Assert.InRange(answer.Length, SnmpRequestContext.RecommendedMaxResponseSize - 64, SnmpRequestContext.RecommendedMaxResponseSize);
        Assert.NotEmpty(new BerSnmpCodec().Parse(answer).Pdu.Varbinds);
    }

    /// <summary>
    /// The same at v3, at every level a user can ask at and with the widest digest and both ciphers: the
    /// requester's <c>msgMaxSize</c> bounds the whole encoded message — header, USM parameters, the scoped
    /// PDU and what encrypting it adds — at 484 octets, the least a <c>msgMaxSize</c> may say (RFC 3412 §6),
    /// and at sizes above it.
    /// </summary>
    [Theory]
    [InlineData(AuthProtocol.None, PrivProtocol.None, 484)]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.None, 484)]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.Des, 484)]
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.Aes128, 484)]
    [InlineData(AuthProtocol.HmacSha512, PrivProtocol.Aes256, 484)]
    [InlineData(AuthProtocol.HmacSha512, PrivProtocol.Des, 1200)]
    [InlineData(AuthProtocol.HmacSha512, PrivProtocol.Aes256, 1472)]
    public async Task A_v3_answer_is_a_message_no_larger_than_the_msgMaxSize_it_was_asked_under(AuthProtocol auth, PrivProtocol priv, int msgMaxSize)
    {
        (UsmUser user, UsmCredentials credentials) = Operator(auth, priv);
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1);

        byte[]? answer = await engine.ProcessAsync(V3(credentials, Bulk(31), msgMaxSize), new SnmpAgent(Table()));

        Assert.NotNull(answer);
        Assert.InRange(answer!.Length, msgMaxSize - 96, msgMaxSize);
        V3Message opened = V3Codec.Decode(answer, _ => credentials, out bool authenticated, out _);
        Assert.Equal(auth != AuthProtocol.None, authenticated);
        Assert.NotEmpty(opened.ScopedPdu!.Pdu.Varbinds);
    }

    /// <summary>
    /// The bound holds at every size, not at the sizes someone thought to try. A BER length takes one octet
    /// to 127, two to 255 and three beyond, and DES pads to a block, so the octets a message spends around its
    /// bindings step as the answer grows; swept one octet at a time across those steps, under the widest
    /// envelope USM has — a 32-octet engine ID, a 32-character user and context, HMAC-SHA-512 and CBC-DES —
    /// no answer is larger than the <c>msgMaxSize</c> it was asked under, and none is far beneath it.
    /// </summary>
    [Fact]
    public async Task No_msgMaxSize_is_exceeded_at_any_size_under_the_widest_envelope()
    {
        byte[] engineId = [0x80, 0x00, 0x1f, 0x88, 0x05, .. Enumerable.Range(1, 27).Select(octet => (byte)octet)];
        string name = new('u', 32);
        const string Passphrase = "budget-pass-1234";
        byte[] secret = System.Text.Encoding.ASCII.GetBytes(Passphrase);
        var credentials = new UsmCredentials
        {
            UserName = name,
            Auth = AuthProtocol.HmacSha512,
            AuthKey = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha512, secret, engineId),
            Priv = PrivProtocol.Des,
            PrivKey = UsmCrypto.DerivePrivKey(AuthProtocol.HmacSha512, PrivProtocol.Des, secret, engineId),
        };
        var engine = new UsmEngine(
            engineId, [UsmUsers.Define(name, u => u.WithAuth(AuthProtocol.HmacSha512, Passphrase).WithPriv(PrivProtocol.Des, Passphrase))], engineBoots: 1);
        var agent = new SnmpAgent(Table());
        byte[] salt = new byte[8];

        for (int msgMaxSize = 484; msgMaxSize <= 1100; msgMaxSize++)
        {
            byte[] request = V3Codec.Encode(
                new V3Message
                {
                    MessageId = int.MaxValue,
                    MaxSize = msgMaxSize,
                    Security = new UsmSecurityParameters { EngineId = engineId, UserName = name, EngineBoots = 1, EngineTime = 5 },
                    ScopedPdu = new ScopedPdu { ContextEngineId = engineId, ContextName = new string('c', 32), Pdu = Bulk(int.MinValue) },
                },
                credentials, salt);

            byte[]? answer = await engine.ProcessAsync(request, agent);

            Assert.NotNull(answer);
            Assert.InRange(answer!.Length, msgMaxSize - 96, msgMaxSize);
        }
    }

    /// <summary>
    /// The same sweep at v2c, where what varies is the community the answer carries back: at every length from
    /// none to past where its own length field and the message's take another octet, the datagram is within
    /// RFC 3417 §3's 1472 octets.
    /// </summary>
    [Fact]
    public async Task No_community_makes_a_v2c_answer_larger_than_the_requester_can_receive()
    {
        await using var listener = new UdpSnmpListener(new SnmpAgent(Table()), new IPEndPoint(IPAddress.Loopback, 0));

        for (int length = 0; length <= 280; length++)
        {
            var request = new System.Buffers.ArrayBufferWriter<byte>();
            new BerSnmpCodec().Encode(new SnmpMessage { Version = SnmpVersion.V2c, Community = new string('c', length), Pdu = Bulk(int.MinValue) }, request);

            byte[] answer = await ExchangeAsync(listener.EndPoint, request.WrittenMemory);

            Assert.InRange(answer.Length, SnmpRequestContext.RecommendedMaxResponseSize - 64, SnmpRequestContext.RecommendedMaxResponseSize);
        }
    }

    /// <summary>
    /// A GET answers all or nothing, so the bound shows as <c>tooBig</c>: twenty objects whose values fit 484
    /// octets as bindings but not once the authPriv envelope is around them are refused whole, where an
    /// answer measured by its bindings alone was sent — larger than the requester said it could take.
    /// </summary>
    [Fact]
    public async Task A_v3_get_whose_message_would_not_fit_is_tooBig_though_its_bindings_alone_would()
    {
        Varbind[] held = [.. Enumerable.Range(1, 20).Select(row => new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{row}"), SnmpValue.OctetString(new byte[6])))];
        Assert.InRange(held.Sum(binding => binding.EncodedLength), 400, 484);
        (UsmUser user, UsmCredentials credentials) = Operator(AuthProtocol.HmacSha512, PrivProtocol.Aes256);
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1);
        var get = new Pdu { Type = PduType.GetRequest, RequestId = 32, Varbinds = [.. held.Select(binding => new Varbind(binding.Oid, SnmpValue.Null))] };

        byte[]? answer = await engine.ProcessAsync(V3(credentials, get, msgMaxSize: 484), new SnmpAgent(SnmpVariableSet.From(held, SnmpMib.Default)));

        Assert.NotNull(answer);
        Assert.InRange(answer!.Length, 1, 484);
        Pdu reply = V3Codec.Decode(answer, _ => credentials, out _, out _).ScopedPdu!.Pdu;
        Assert.Equal(SnmpErrorStatus.TooBig, reply.Status);
        Assert.Empty(reply.Varbinds);
    }

    /// <summary>
    /// A requester may say it accepts the largest datagram UDP carries, and this host may not be able to send
    /// one: macOS refuses a UDP datagram past 9,216 octets unless the socket is told otherwise. The answer is
    /// bounded by the smaller of the two (RFC 3416 §4.2.3's "local constraint"; RFC 3411's
    /// <c>snmpEngineMaxMessageSize</c>), so it is a datagram that leaves — the manager of an agent that
    /// builds one its socket refuses sees only a timeout.
    /// </summary>
    [Fact]
    public async Task An_answer_under_the_largest_msgMaxSize_is_still_a_datagram_this_host_sends()
    {
        (UsmUser user, UsmCredentials credentials) = Operator(AuthProtocol.HmacSha256, PrivProtocol.Aes128);
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1);
        SnmpVariableSet large = SnmpVariableSet.From(
            [.. Enumerable.Range(1, 4000).Select(row => new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{row}"), SnmpValue.OctetString(new byte[20])))],
            SnmpMib.Default);
        await using var listener = new UdpSnmpListener(new SnmpAgent(large), new IPEndPoint(IPAddress.Loopback, 0), usm: engine);

        byte[] answer = await ExchangeAsync(listener.EndPoint, V3(credentials, Bulk(33), msgMaxSize: 65507));

        Assert.NotEmpty(V3Codec.Decode(answer, _ => credentials, out _, out _).ScopedPdu!.Pdu.Varbinds);
    }

    /// <summary>
    /// An unauthenticated v3 message's <c>msgMaxSize</c> is the requester's word alone, and its source can be forged, so
    /// a noAuthNoPriv GETBULK is held to one MTU as a community's is: 109 octets in under a spoofed address once came
    /// back as 65,448 at someone else's (beta SEC-003). An authenticated requester still gets the size it asked for.
    /// </summary>
    [Fact]
    public async Task An_unauthenticated_v3_getbulk_is_held_to_one_mtu_whatever_msgMaxSize_it_claims()
    {
        (UsmUser open, UsmCredentials anyone) = Operator(AuthProtocol.None, PrivProtocol.None);
        (UsmUser signed, UsmCredentials trusted) = Operator(AuthProtocol.HmacSha256, PrivProtocol.Aes128);
        SnmpVariableSet large = SnmpVariableSet.From(
            [.. Enumerable.Range(1, 3000).Select(row => new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{row}"), SnmpValue.OctetString(new byte[16])))],
            SnmpMib.Default);

        byte[]? amplified = await new UsmEngine(EngineId, [open], engineBoots: 1).ProcessAsync(V3(anyone, Bulk(34), msgMaxSize: 65507), new SnmpAgent(large));
        byte[]? asked = await new UsmEngine(EngineId, [signed], engineBoots: 1).ProcessAsync(V3(trusted, Bulk(35), msgMaxSize: 8000), new SnmpAgent(large));

        Assert.InRange(amplified!.Length, SnmpRequestContext.RecommendedMaxResponseSize - 96, SnmpRequestContext.RecommendedMaxResponseSize);
        Assert.InRange(asked!.Length, 8000 - 96, 8000);
    }

    /// <summary>
    /// RFC 1157 §4.1.2: a v1 agent that cannot fit its answer sends "the GetResponse-PDU of identical form"
    /// to the request with <c>tooBig</c> — the request's bindings come back, where RFC 3416 §4.2.1 sends none.
    /// </summary>
    [Fact]
    public async Task A_v1_get_answered_tooBig_carries_the_requests_bindings_back()
    {
        Varbind[] wide = [.. Enumerable.Range(1, 20).Select(row => new Varbind(Oid.Parse($"1.3.6.1.4.1.99.{row}.0"), SnmpValue.OctetString(new byte[200])))];
        Varbind[] asked = [.. wide.Select(binding => new Varbind(binding.Oid, SnmpValue.Null))];
        var request = new SnmpMessage { Version = SnmpVersion.V1, Community = "public", Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 5, Varbinds = asked } };

        SnmpMessage? reply = await new SnmpAgent(SnmpVariableSet.From(wide, SnmpMib.Default)).HandleAsync(
            request, new SnmpRequestContext { SecurityModel = 1, SecurityName = "public", MaxResponseSize = 484 });

        Assert.Equal(SnmpErrorStatus.TooBig, reply!.Pdu.Status);
        Assert.Equal(0, reply.Pdu.ErrorIndex);
        Assert.Equal(asked, reply.Pdu.Varbinds);
    }

    /// <summary>A user of the engine at the given protocols, and the credentials a manager of it holds.</summary>
    private static (UsmUser User, UsmCredentials Credentials) Operator(AuthProtocol auth, PrivProtocol priv)
    {
        const string Passphrase = "budget-pass-1234";
        UsmUser user = UsmUsers.Define("operator", u =>
        {
            if (auth != AuthProtocol.None) u.WithAuth(auth, Passphrase);
            if (priv != PrivProtocol.None) u.WithPriv(priv, Passphrase);
        });
        byte[] secret = System.Text.Encoding.ASCII.GetBytes(Passphrase);
        return (user, new UsmCredentials
        {
            UserName = "operator",
            Auth = auth,
            AuthKey = auth == AuthProtocol.None ? [] : UsmCrypto.PasswordToKey(auth, secret, EngineId),
            Priv = priv,
            PrivKey = priv == PrivProtocol.None ? [] : UsmCrypto.DerivePrivKey(auth, priv, secret, EngineId),
        });
    }

    /// <summary>A v3 request at the credentials' level, advertising <paramref name="msgMaxSize"/> as the most its sender accepts.</summary>
    private static byte[] V3(UsmCredentials credentials, Pdu pdu, int msgMaxSize) => V3Codec.Encode(
        new V3Message
        {
            MessageId = 11,
            MaxSize = msgMaxSize,
            Security = new UsmSecurityParameters { EngineId = EngineId, UserName = credentials.UserName, EngineBoots = 1, EngineTime = 5 },
            ScopedPdu = new ScopedPdu { ContextEngineId = EngineId, Pdu = pdu },
        },
        credentials, stackalloc byte[8]);
}
