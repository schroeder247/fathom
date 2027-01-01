// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// The wire carried across from the archived SDK, re-pinned here. Not a re-test of BER — Fathom.Snmp.Asn's own
/// suite does that — but proof that the encoding this project exposes survives the move intact, so the
/// rebuild above it starts from a known-good foundation rather than an assumed one.
/// </summary>
public class RoundTripTests
{
    private static readonly BerSnmpCodec Codec = new();

    /// <summary>Encode into a pooled writer and read the bytes back, which is how the transport uses it.</summary>
    private static SnmpMessage RoundTrip(SnmpMessage message)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Codec.Encode(message, buffer);
        return Codec.Parse(buffer.WrittenMemory);
    }

    private static SnmpMessage Message(PduType type, params Varbind[] varbinds) => new()
    {
        Version = SnmpVersion.V2c,
        Community = "public",
        Pdu = new Pdu { Type = type, RequestId = 424242, Varbinds = varbinds },
    };

    [Fact]
    public void A_get_request_survives_the_round_trip()
    {
        SnmpMessage sent = Message(PduType.GetRequest, new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null));

        SnmpMessage back = RoundTrip(sent);

        Assert.Equal(SnmpVersion.V2c, back.Version);
        Assert.Equal("public", back.Community);
        Assert.Equal(PduType.GetRequest, back.Pdu.Type);
        Assert.Equal(424242, back.Pdu.RequestId);
        Assert.Equal("1.3.6.1.2.1.1.5.0", Assert.Single(back.Pdu.Varbinds).Oid.ToString());
    }

    /// <summary>Every SMI type an agent can answer with, through the encoder and back unchanged.</summary>
    [Theory]
    [InlineData(SmiType.Integer)]
    [InlineData(SmiType.OctetString)]
    [InlineData(SmiType.Counter32)]
    [InlineData(SmiType.Gauge32)]
    [InlineData(SmiType.TimeTicks)]
    [InlineData(SmiType.Counter64)]
    [InlineData(SmiType.IpAddress)]
    [InlineData(SmiType.ObjectIdentifier)]
    public void Every_smi_type_survives_the_round_trip(SmiType type)
    {
        SnmpValue value = type switch
        {
            SmiType.Integer => SnmpValue.Integer(-42),
            SmiType.OctetString => SnmpValue.OctetString("core-1"u8.ToArray()),
            SmiType.Counter32 => SnmpValue.Counter32(4_000_000_000),
            SmiType.Gauge32 => SnmpValue.Gauge32(65_535),
            SmiType.TimeTicks => SnmpValue.TimeTicks(123_456),
            SmiType.Counter64 => SnmpValue.Counter64(18_000_000_000_000_000_000),
            SmiType.IpAddress => SnmpValue.IpAddress(System.Net.IPAddress.Parse("10.0.0.7")),
            _ => SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.9")),
        };

        SnmpMessage back = RoundTrip(Message(PduType.Response, new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), value)));

        Varbind returned = Assert.Single(back.Pdu.Varbinds);
        Assert.Equal(type, returned.Value.Type);
        Assert.Equal(value, returned.Value);
    }

    /// <summary>The exception values a walk ends on — absent from v1, and the reason a v1 walk terminates differently.</summary>
    [Theory]
    [InlineData(SmiType.NoSuchObject)]
    [InlineData(SmiType.NoSuchInstance)]
    [InlineData(SmiType.EndOfMibView)]
    public void The_exception_values_survive_the_round_trip(SmiType type)
    {
        SnmpMessage back = RoundTrip(Message(PduType.Response,
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.Exception(type))));

        Assert.True(Assert.Single(back.Pdu.Varbinds).Value.IsException);
        Assert.Equal(type, back.Pdu.Varbinds[0].Value.Type);
    }

    /// <summary>A PDU conceptually IS its varbinds — the Collection Audit, and it still holds after the move.</summary>
    [Fact]
    public void A_pdu_is_its_varbinds()
    {
        Pdu pdu = Message(PduType.Response,
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Integer(2))).Pdu;

        Assert.Equal(2, pdu.Count);
        Assert.Equal("1.3.6.1.2.1.1.5.0", pdu[1].Oid.ToString());
        Assert.Equal(2, pdu.Select(v => v.Oid).Distinct().Count());
    }

    /// <summary>
    /// <b>A DISPLAY-HINT is a format string, so every way .NET formats honours it.</b> RFC 2579 says how an
    /// object's value should read; .NET already has a mechanism for "render this value that way". Wiring the
    /// hint to <see cref="IFormattable"/> rather than to a method beside it closed a trap: the same hint used
    /// to work as <c>value.ToString("1x:")</c> and be silently dropped by <c>$"{value:1x:}"</c>.
    /// </summary>
    [Fact]
    public void A_display_hint_is_the_format_string_on_every_path()
    {
        SnmpValue mac = SnmpValue.OctetString([0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF]);
        SnmpValue hundredths = SnmpValue.Integer(1234);

        Assert.Equal("AA:BB:CC:DD:EE:FF", mac.ToString("1x:"));                             // the method
        Assert.Equal("AA:BB:CC:DD:EE:FF", $"{mac:1x:}");                                    // interpolation
        Assert.Equal("12.34", string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:d-2}", hundredths));

        Span<char> buffer = stackalloc char[32];                                            // and into a span
        Assert.True(((ISpanFormattable)mac).TryFormat(buffer, out int written, "1x:", null));
        Assert.Equal("AA:BB:CC:DD:EE:FF", buffer[..written].ToString());

        Assert.Equal(mac.ToString(), $"{mac}");                                             // no hint: the plain rendering
    }
    /// <summary>
    /// <b>A v1 trap's community is a secret, wherever it is carried</b> (M12). RFC 3584 §3.1(4) appends
    /// <c>snmpTrapCommunity.0</c> so nothing the v1 header said is lost; the community itself already travels
    /// on the message, guarded, so the varbind keeps the RFC's shape and carries the redaction, never the string
    /// — a varbind is data, rendered in every view, serialised by every exporter, logged at trace.
    /// </summary>
    [Fact]
    public void A_v1_traps_community_varbind_keeps_its_shape_and_never_the_community()
    {
        Oid snmpTrapCommunity0 = Oid.Parse("1.3.6.1.6.3.18.1.4.0");
        var trap = new SnmpMessage
        {
            Version = SnmpVersion.V1,
            Community = "s3cret-community",
            Pdu = new Pdu
            {
                Type = PduType.TrapV2,
                Varbinds =
                [
                    new Varbind(SnmpNotificationPreamble.SysUpTime0, SnmpValue.TimeTicks(4242)),
                    new Varbind(SnmpNotificationPreamble.SnmpTrapOid0, SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.6.3.1.1.5.3"))),
                ],
            },
        };

        SnmpMessage back = RoundTrip(trap);

        Varbind community = Assert.Single(back.Pdu.Varbinds, v => v.Oid.Equals(snmpTrapCommunity0));
        Assert.Equal(SmiType.OctetString, community.Value.Type);                 // the RFC 3584 shape
        Assert.DoesNotContain("s3cret", community.Value.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(back.Pdu.Varbinds, v => v.ToString()!.Contains("s3cret", StringComparison.Ordinal));
        Assert.Equal("s3cret-community", back.Community);                         // still carried, where it is guarded
    }

    /// <summary>
    /// <b>The encoder's scratch goes back to the pool without the community.</b> The pool is the process's, and the
    /// next renter of the same size on this thread is handed the array the encode just returned: it holds nothing of
    /// the message.
    /// </summary>
    [Fact]
    public void The_encoders_scratch_goes_back_to_the_pool_without_the_community()
    {
        var sink = new ArrayBufferWriter<byte>();
        Codec.Encode(new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Community = "pooled-s3cret",
            Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 7, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)] },
        }, sink);
        Assert.True(sink.WrittenSpan.IndexOf("pooled-s3cret"u8) >= 0);              // the message itself carries it

        byte[] next = ArrayPool<byte>.Shared.Rent(65507);
        try
        {
            Assert.Equal(-1, next.AsSpan().IndexOf("pooled-s3cret"u8));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(next);
        }
    }

    /// <summary>Agents that write every integer at a fixed width, which X.690 §8.3.2 does not allow, are answered all the same.</summary>
    [Fact]
    [Trait("Regression", "Standards")]
    public void A_response_with_padded_integers_is_read()
    {
        // version 1, "public", a Response: request-id, error-status and error-index padded, and sysUpTime.0 = 100 in four octets.
        SnmpMessage back = Codec.Parse(Convert.FromHexString(
            "302F020101" + "04067075626C6963" + "A222" + "020400000005" + "02020000" + "02020000"
            + "30123010" + "06082B06010201010300" + "430400000064"));

        Assert.Equal((5, 0, 0), (back.Pdu.RequestId, back.Pdu.ErrorStatus, back.Pdu.ErrorIndex));
        Assert.Equal(SnmpValue.TimeTicks(100), Assert.Single(back.Pdu.Varbinds).Value);
    }
}
