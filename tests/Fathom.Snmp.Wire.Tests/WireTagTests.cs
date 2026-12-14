// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>The bytes the RFCs actually name.</b> Every other test at this layer asserts
/// <c>Parse(Encode(x)) == x</c>, and a round trip is blind by construction: an encoder and a decoder that
/// are wrong in the <i>same</i> way agree perfectly. Mutating <c>Counter32</c> from <c>0x41</c> to
/// <c>0x51</c> and <c>TimeTicks</c> from <c>0x43</c> to <c>0x53</c> left this project and
/// <c>Fathom.Snmp.Asn.Tests</c> entirely green, while the SDK could not have spoken to a single real agent.
/// </summary>
/// <remarks>
/// <para>
/// So these assert the tag numbers against their definitions rather than against ourselves: the SMI
/// application types of RFC 2578 §7.1 (carried over from RFC 1155 §3.2.3), the PDU tags of RFC 3416 §3, and
/// the three response exception tags of RFC 3416 §4.2.1. A tag is not an implementation detail — it is the
/// one thing every peer on earth agrees on, and the one thing a round trip cannot check.
/// </para>
/// <para>
/// The companion property lives one layer down in <c>Fathom.Asn.Tests.BerCodecTests</c>, which checks every
/// primitive against <c>System.Formats.Asn1</c> as an independent oracle. This is the same idea at the SNMP
/// layer, where the BCL has nothing to compare against and the RFC's own numbers are the authority.
/// </para>
/// </remarks>
public sealed class WireTagTests
{
    private static readonly BerSnmpCodec Codec = new();

    /// <summary>A v2c message with one varbind, so the encoded shape is fixed and its offsets are known.</summary>
    private static byte[] Encode(PduType type, SnmpValue value)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        Codec.Encode(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu
                {
                    Type = type,
                    RequestId = 1,
                    Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), value)],
                },
            },
            buffer);
        return buffer.WrittenArray();
    }

    // ── the SMI application types (RFC 2578 §7.1) ──────────────────────────────────────────────────

    /// <summary>
    /// Each SMI type carries an APPLICATION tag the RFC fixes: IpAddress 0, Counter32 1, Gauge32 2,
    /// TimeTicks 3, Opaque 4, Counter64 6. The class bits make those <c>0x40</c>…<c>0x46</c> on the wire.
    /// The expected bytes here are the whole TLV, so a wrong length is caught with a wrong tag.
    /// </summary>
    [Theory]
    [InlineData(0x40, "IpAddress")]
    [InlineData(0x41, "Counter32")]
    [InlineData(0x42, "Gauge32")]
    [InlineData(0x43, "TimeTicks")]
    [InlineData(0x46, "Counter64")]
    [InlineData(0x02, "Integer")]      // INTEGER is universal 2, not an application type
    [InlineData(0x04, "OctetString")]  // OCTET STRING is universal 4
    [InlineData(0x05, "Null")]         // NULL is universal 5
    public void An_smi_type_carries_the_tag_its_rfc_assigns(int tag, string type)
    {
        (SnmpValue value, byte[] content) = type switch
        {
            "IpAddress" => (SnmpValue.IpAddress(System.Net.IPAddress.Parse("10.0.0.1")), new byte[] { 10, 0, 0, 1 }),
            "Counter32" => (SnmpValue.Counter32(1), [1]),
            "Gauge32" => (SnmpValue.Gauge32(2), [2]),
            "TimeTicks" => (SnmpValue.TimeTicks(42), [42]),
            "Counter64" => (SnmpValue.Counter64(3), [3]),
            "Integer" => (SnmpValue.Integer(5), [5]),
            "OctetString" => (SnmpValue.OctetString("hi"u8.ToArray()), "hi"u8.ToArray()),
            _ => (SnmpValue.Null, []),
        };

        byte[] expected = [(byte)tag, (byte)content.Length, .. content];

        Assert.True(
            Find(Encode(PduType.Response, value), expected) >= 0,
            $"{type} must encode as {Hex(expected)} (RFC 2578 §7.1); the datagram was {Hex(Encode(PduType.Response, value))}");
    }

    // ── the PDU tags (RFC 3416 §3) ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// The PDU is a context-specific constructed tag whose number RFC 3416 §3 fixes by position in the
    /// <c>PDUs</c> CHOICE: get 0, get-next 1, response 2, set 3, get-bulk 5, inform 6, trap 7, report 8.
    /// (4 is the obsolete v1 Trap-PDU, kept by RFC 3416 as "obsolete" so the numbering does not shift.)
    /// </summary>
    /// <remarks>
    /// Asserted at a known offset rather than by searching, because a single byte could occur anywhere:
    /// a v2c message with the community <c>public</c> puts the PDU tag at offset 13 — SEQUENCE, length,
    /// INTEGER version, OCTET STRING of six.
    /// </remarks>
    [Theory]
    [InlineData(PduType.GetRequest, 0xA0)]
    [InlineData(PduType.GetNextRequest, 0xA1)]
    [InlineData(PduType.Response, 0xA2)]
    [InlineData(PduType.SetRequest, 0xA3)]
    [InlineData(PduType.GetBulkRequest, 0xA5)]
    [InlineData(PduType.InformRequest, 0xA6)]
    [InlineData(PduType.TrapV2, 0xA7)]
    [InlineData(PduType.Report, 0xA8)]
    public void A_pdu_carries_the_tag_rfc_3416_assigns(PduType type, int tag)
    {
        byte[] datagram = Encode(type, SnmpValue.Null);

        Assert.Equal("public"u8.ToArray(), datagram[7..13]);   // the shape the offset depends on
        Assert.Equal((byte)tag, datagram[13]);
    }

    // ── the response exceptions (RFC 3416 §4.2.1) ──────────────────────────────────────────────────

    /// <summary>
    /// The three "there is nothing here" answers are context-specific NULLs, not values:
    /// noSuchObject 0, noSuchInstance 1, endOfMibView 2. A manager that read them as an ordinary NULL would
    /// report a missing object as a present one with no value.
    /// </summary>
    [Theory]
    [InlineData(SmiType.NoSuchObject, 0x80)]
    [InlineData(SmiType.NoSuchInstance, 0x81)]
    [InlineData(SmiType.EndOfMibView, 0x82)]
    public void A_response_exception_carries_the_tag_rfc_3416_assigns(SmiType exception, int tag)
        => Assert.True(
            Find(Encode(PduType.Response, SnmpValue.Exception(exception)), [(byte)tag, 0x00]) >= 0,
            $"{exception} must encode as {tag:X2} 00 (RFC 3416 §4.2.1)");

    // ── the message envelope ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The version integer on the wire is one less than its name: RFC 1157 sends 0 for SNMPv1, RFC 3416
    /// sends 1 for v2c, RFC 3412 sends 3 for v3. Getting this wrong is the classic off-by-one that makes an
    /// agent silently ignore every datagram.
    /// </summary>
    [Theory]
    [InlineData(SnmpVersion.V1, 0)]
    [InlineData(SnmpVersion.V2c, 1)]
    public void The_version_on_the_wire_is_the_number_the_rfc_sends(SnmpVersion version, int onTheWire)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        Codec.Encode(
            new SnmpMessage
            {
                Version = version,
                Community = "public",
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [] },
            },
            buffer);

        byte[] datagram = buffer.WrittenArray();
        Assert.Equal(0x30, datagram[0]);                                   // the message is a SEQUENCE
        Assert.Equal(new byte[] { 0x02, 0x01, (byte)onTheWire }, datagram[2..5]);
    }

    private static int Find(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle) => haystack.IndexOf(needle);

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);
}

internal static class BufferWriterExtensions
{
    internal static byte[] WrittenArray(this System.Buffers.ArrayBufferWriter<byte> buffer) => buffer.WrittenSpan.ToArray();
}
