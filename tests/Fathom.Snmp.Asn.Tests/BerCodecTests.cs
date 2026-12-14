// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Formats.Asn1;
using System.Numerics;
using Xunit;

namespace Fathom.Asn.Tests;

/// <summary>
/// The zero-copy BER codec, pinned two ways: (1) our writer→reader round-trips, and (2) a DIFFERENTIAL
/// oracle against the BCL <c>System.Formats.Asn1</c> — our encoding must be byte-identical to the BCL's,
/// and each must decode the other's. That oracle is how we trust a hand-rolled codec.
/// </summary>
public class BerCodecTests
{
    private static byte[] Buf() => new byte[512];

    // ---- signed INTEGER ----
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(127)]
    [InlineData(128)]        // needs a 0x00 sign pad
    [InlineData(-128)]
    [InlineData(-129)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void SignedInteger_roundtrips_and_matches_the_BCL_oracle(long value)
    {
        // our round-trip
        var w = new BerWriter(Buf());
        w.WriteSignedInteger(value);
        byte[] mine = w.Encoded.ToArray();

        var r = new BerReader(mine);
        AsnTag tag = r.ReadTlv(out ReadOnlySpan<byte> content);
        Assert.Equal(AsnIdentifiers.Integer, tag.Value);
        Assert.Equal(value, BerReader.DecodeSignedInteger(content));
        Assert.True(r.IsEmpty);

        // byte-identical to the BCL, and the BCL decodes ours
        var aw = new AsnWriter(AsnEncodingRules.BER);
        aw.WriteInteger(value);
        Assert.Equal(aw.Encode(), mine);
        Assert.Equal(value, (long)new AsnReader(mine, AsnEncodingRules.BER).ReadInteger());
    }

    // ---- unsigned SNMP integers (Counter/Gauge/TimeTicks/Counter64) ----
    [Theory]
    [InlineData(0UL, AsnIdentifiers.Counter32)]
    [InlineData(255UL, AsnIdentifiers.Gauge32)]
    [InlineData(256UL, AsnIdentifiers.TimeTicks)]
    [InlineData(0x80UL, AsnIdentifiers.Counter32)]           // high bit → 0x00 pad
    [InlineData(0xFFFFFFFFUL, AsnIdentifiers.Gauge32)]       // uint32 max → 5-byte encoding
    [InlineData(0x8000000000000000UL, AsnIdentifiers.Counter64)]
    [InlineData(ulong.MaxValue, AsnIdentifiers.Counter64)]   // 9-byte encoding
    public void UnsignedInteger_roundtrips_and_stays_non_negative(ulong value, byte tag)
    {
        var w = new BerWriter(Buf());
        w.WriteUnsignedInteger(value, tag);
        byte[] mine = w.Encoded.ToArray();

        var r = new BerReader(mine);
        AsnTag t = r.ReadTlv(out ReadOnlySpan<byte> content);
        Assert.Equal(tag, t.Value);
        Assert.Equal(value, BerReader.DecodeUnsignedInteger(content));
        Assert.False((content[0] & 0x80) != 0 && content.Length > 1 && content[0] != 0x00); // never spuriously negative

        // the BCL, treating it as an INTEGER, reads back the same magnitude
        var ar = new AsnReader(mine.Length > 0 ? Retag(mine, AsnIdentifiers.Integer) : mine, AsnEncodingRules.BER);
        Assert.Equal(new BigInteger(value), ar.ReadInteger());
    }

    // ---- OCTET STRING (zero-copy slice) ----
    [Fact]
    public void OctetString_roundtrips_as_a_zero_copy_slice()
    {
        byte[] payload = "public"u8.ToArray();
        var w = new BerWriter(Buf());
        w.WriteOctetString(payload);
        byte[] mine = w.Encoded.ToArray();

        var r = new BerReader(mine);
        AsnTag tag = r.ReadTlv(out ReadOnlySpan<byte> content);
        Assert.Equal(AsnIdentifiers.OctetString, tag.Value);
        Assert.True(content.SequenceEqual(payload));

        var aw = new AsnWriter(AsnEncodingRules.BER);
        aw.WriteOctetString(payload);
        Assert.Equal(aw.Encode(), mine);
    }

    // ---- OBJECT IDENTIFIER (incl. multi-byte base-128 sub-identifiers) ----
    [Theory]
    [InlineData("1.3.6.1.2.1.1.1.0")]           // sysDescr.0
    [InlineData("1.3.6.1.2.1.2.2.1.10.2")]      // ifInOctets.2
    [InlineData("1.3.6.1.4.1.99999")]           // sub-id 99999 → 3 base-128 bytes
    [InlineData("1.3.6.1.4.1.8072.3.2.10")]     // net-snmp enterprise
    [InlineData("0.0")]                         // minimal
    [InlineData("2.999.1")]                     // first arc = 2
    public void Oid_roundtrips_and_matches_the_BCL_oracle(string oidText)
    {
        uint[] arcs = oidText.Split('.').Select(uint.Parse).ToArray();

        var w = new BerWriter(Buf());
        w.WriteOid(arcs);
        byte[] mine = w.Encoded.ToArray();

        var r = new BerReader(mine);
        AsnTag tag = r.ReadTlv(out ReadOnlySpan<byte> content);
        Assert.Equal(AsnIdentifiers.ObjectIdentifier, tag.Value);
        Span<uint> decoded = stackalloc uint[128];
        int n = BerReader.DecodeOid(content, decoded);
        Assert.Equal(arcs, decoded[..n].ToArray());

        var aw = new AsnWriter(AsnEncodingRules.BER);
        aw.WriteObjectIdentifier(oidText);
        Assert.Equal(aw.Encode(), mine);
        Assert.Equal(oidText, new AsnReader(mine, AsnEncodingRules.BER).ReadObjectIdentifier());
    }

    // ---- NULL + long-form length + nested SEQUENCE ----
    [Fact]
    public void Sequence_wraps_children_written_tail_first()
    {
        // Build:  SEQUENCE { OID sysDescr.0, NULL }   — a varbind shape.
        uint[] sysDescr = [1, 3, 6, 1, 2, 1, 1, 1, 0];
        var w = new BerWriter(Buf());
        int mark = w.Length;
        w.WriteNull();                 // children in REVERSE order: NULL last → written first
        w.WriteOid(sysDescr);          // then the OID
        w.WriteHeader(AsnIdentifiers.Sequence, w.Length - mark);
        byte[] mine = w.Encoded.ToArray();

        // decode it back
        var outer = new BerReader(mine);
        BerReader seq = outer.ReadConstructed(AsnIdentifiers.Sequence);
        AsnTag oidTag = seq.ReadTlv(out ReadOnlySpan<byte> oidContent);
        Assert.Equal(AsnIdentifiers.ObjectIdentifier, oidTag.Value);
        Span<uint> arcs = stackalloc uint[16];
        Assert.Equal(sysDescr, arcs[..BerReader.DecodeOid(oidContent, arcs)].ToArray());
        AsnTag nullTag = seq.ReadTlv(out ReadOnlySpan<byte> nullContent);
        Assert.Equal(AsnIdentifiers.Null, nullTag.Value);
        Assert.True(nullContent.IsEmpty);
        Assert.True(seq.IsEmpty);

        // oracle
        var aw = new AsnWriter(AsnEncodingRules.BER);
        using (aw.PushSequence())
        {
            aw.WriteObjectIdentifier("1.3.6.1.2.1.1.1.0");
            aw.WriteNull();
        }
        Assert.Equal(aw.Encode(), mine);
    }

    [Fact]
    public void Long_form_length_roundtrips()
    {
        byte[] payload = new byte[300];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)i;
        var w = new BerWriter(new byte[512]);
        w.WriteOctetString(payload);
        byte[] mine = w.Encoded.ToArray();
        Assert.Equal(0x82, mine[1]);   // long form, 2 length bytes
        var r = new BerReader(mine);
        r.ReadTlv(out ReadOnlySpan<byte> content);
        Assert.True(content.SequenceEqual(payload));
    }

    // ---- strictness: malformed input is rejected ----
    [Theory]
    [InlineData(new byte[] { 0x02 })]                 // truncated (no length)
    [InlineData(new byte[] { 0x02, 0x05, 0x00 })]     // content shorter than length
    [InlineData(new byte[] { 0x02, 0x80 })]           // indefinite length
    [InlineData(new byte[] { 0x1F, 0x01, 0x00 })]     // high-tag-number form
    [InlineData(new byte[] { 0x02, 0x84, 0x00 })]     // four length octets promised, one present
    // A long-form length names at most four octets, because more cannot fit the Int32 the length becomes and
    // the field's width is chosen by the sender. This case is deliberately well-formed apart from that: five
    // length octets encoding the value 1, followed by exactly one content octet. Every guard downstream is
    // satisfied, so ONLY the four-octet cap can reject it.
    //
    // Found undefended by mutation -- widening the cap from 4 to 40 broke no test. The first three cases
    // written for it did not discriminate either: each was caught by a later guard that throws the same
    // BerException, so the theory went green with the cap removed. Asserting the exception type is not the
    // same as asserting which rule fired.
    [InlineData(new byte[] { 0x02, 0x85, 0x00, 0x00, 0x00, 0x00, 0x01, 0xAA })]
    public void Malformed_ber_throws(byte[] bytes)
    {
        Assert.Throws<BerException>(() =>
        {
            var r = new BerReader(bytes);
            r.ReadTlv(out _);
        });
    }

    /// <summary>
    /// X.690 §8.19.2: a sub-identifier is written in the fewest octets possible, so its leading octet is never
    /// 0x80 — that octet is a leading zero in base 128. Accepting it gives one OID many encodings, which is what
    /// lets a sender slip a name past anything that compares the bytes. The BCL's reader is the oracle: what it
    /// refuses, this reader refuses.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0x2B, 0x80, 0x01 })]                // 1.3.1, the last arc padded
    [InlineData(new byte[] { 0x80, 0x2B, 0x06 })]                // 1.3.6, the packed root padded
    [InlineData(new byte[] { 0x2B, 0x06, 0x80, 0x80, 0x01 })]    // 1.3.6.1, padded twice
    [InlineData(new byte[] { 0x2B, 0x80, 0x00 })]                // 1.3.0, a zero written in two octets
    public void A_sub_identifier_padded_with_a_leading_0x80_is_refused_as_the_BCL_refuses_it(byte[] content)
    {
        Assert.Throws<BerException>(() =>
        {
            Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];
            BerReader.DecodeOid(content, arcs);
        });

        byte[] tlv = [AsnIdentifiers.ObjectIdentifier, (byte)content.Length, .. content];
        Assert.Throws<AsnContentException>(() => new AsnReader(tlv, AsnEncodingRules.BER).ReadObjectIdentifier());
    }

    /// <summary>And 0x80 anywhere but first is a digit like any other: 16384 is 0x81 0x80 0x00.</summary>
    [Fact]
    public void A_0x80_octet_inside_a_sub_identifier_is_still_read()
    {
        Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];

        int count = BerReader.DecodeOid([0x2B, 0x81, 0x80, 0x00], arcs);

        Assert.Equal([1u, 3u, 16384u], arcs[..count].ToArray());
        Assert.Equal("1.3.16384", new AsnReader(new byte[] { 0x06, 0x04, 0x2B, 0x81, 0x80, 0x00 }, AsnEncodingRules.BER).ReadObjectIdentifier());
    }

    // Re-tag helper: copy bytes and swap the identifier octet (to feed SNMP app-typed ints to the BCL INTEGER reader).
    private static byte[] Retag(byte[] tlv, byte newTag)
    {
        byte[] copy = (byte[])tlv.Clone();
        copy[0] = newTag;
        return copy;
    }
}
