// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Asn;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>A value is the size its syntax says.</b> BER will carry an INTEGER of any width and an OCTET STRING of
/// any length; the SMI will not. RFC 2578 §7.1 bounds each syntax, and the decoder is where a peer's bytes
/// meet those bounds: a value outside them is a decode error there, so nothing above the codec — a rendering,
/// a typed read, a recording — ever holds one.
/// </summary>
public sealed class VarbindCodecTests
{
    /// <summary>A varbind for <c>1.3.6.1.2.1.1.3.0</c> whose value is the given tag and content, as bytes.</summary>
    private static byte[] Binding(byte tag, params byte[] content)
    {
        byte[] name = [0x06, 0x08, 0x2B, 0x06, 0x01, 0x02, 0x01, 0x01, 0x03, 0x00];
        return [0x30, (byte)(name.Length + 2 + content.Length), .. name, tag, (byte)content.Length, .. content];
    }

    // ── INTEGER is Integer32 (RFC 3416 §3; RFC 2578 §7.1.1) ────────────────────────────────────────

    /// <summary>
    /// RFC 3416 §3 gives a value's INTEGER the range -2147483648..2147483647. A wider one is not a number an
    /// SNMP object can hold, and reading it into 64 bits to narrow it later reports a value the agent never
    /// had.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0x00, 0x80, 0x00, 0x00, 0x00 })]                      // 2147483648: one past the top
    [InlineData(new byte[] { 0xFF, 0x7F, 0xFF, 0xFF, 0xFF })]                      // -2147483649: one past the bottom
    [InlineData(new byte[] { 0x01, 0x2A, 0x05, 0xF2, 0x00 })]                      // 5000000000
    [InlineData(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF })]    // Int64.MaxValue
    public void An_integer_wider_than_Integer32_is_a_decode_error(byte[] content)
    {
        BerException refused = Assert.Throws<BerException>(() => VarbindCodec.Decode(Binding(AsnIdentifiers.Integer, content)));

        Assert.Contains("Integer32", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The bound is inclusive at both ends: the refusal is off-by-one-free.</summary>
    [Theory]
    [InlineData(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF }, int.MaxValue)]
    [InlineData(new byte[] { 0x80, 0x00, 0x00, 0x00 }, int.MinValue)]
    public void An_integer_at_the_edge_of_Integer32_is_read(byte[] content, int expected)
        => Assert.Equal(SnmpValue.Integer(expected), VarbindCodec.Decode(Binding(AsnIdentifiers.Integer, content)).Value);

    /// <summary>
    /// And the encoder writes nothing the decoder refuses: an INTEGER outside Integer32 is not put on the wire
    /// in five octets for a peer to drop.
    /// </summary>
    [Theory]
    [InlineData(5_000_000_000L)]
    [InlineData(int.MaxValue + 1L)]
    [InlineData(int.MinValue - 1L)]
    public void An_integer_outside_Integer32_is_not_encoded(long value)
    {
        byte[] buffer = new byte[64];

        BerException refused = Assert.Throws<BerException>(() =>
        {
            var writer = new BerWriter(buffer);
            VarbindCodec.Encode(ref writer, new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.Integer(value)));
        });

        Assert.Contains("Integer32", refused.Message, StringComparison.Ordinal);
    }

    // ── IpAddress is four octets (RFC 2578 §7.1.5) ─────────────────────────────────────────────────

    /// <summary>
    /// RFC 2578 §7.1.5: an IpAddress is an OCTET STRING of exactly four octets. Lifted as sent, one of another
    /// length made every reader above the codec a place to throw: the canonical text of its varbind, a typed
    /// read, a recording.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(16)]
    public void An_ip_address_that_is_not_four_octets_is_a_decode_error(int octets)
    {
        BerException refused = Assert.Throws<BerException>(() => VarbindCodec.Decode(Binding(AsnIdentifiers.IpAddress, new byte[octets])));

        Assert.Contains("IpAddress", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Four octets are an address, and every reader above the codec can hold it.</summary>
    [Fact]
    public void An_ip_address_of_four_octets_is_read_and_renders()
    {
        Varbind binding = VarbindCodec.Decode(Binding(AsnIdentifiers.IpAddress, 10, 0, 0, 1));

        Assert.Equal(System.Net.IPAddress.Parse("10.0.0.1"), binding.Value.Read<IpAddress>().ToIPAddress());
        Assert.Equal("1.3.6.1.2.1.1.3.0 = IpAddress: 10.0.0.1", binding.ToString());
    }

    /// <summary>
    /// A value built in code is not the decoder's to refuse, and its text still may not throw: an address of
    /// another length renders as its octets, as <see cref="SnmpValue.ToString()"/> renders it.
    /// </summary>
    [Fact]
    public void A_hand_built_ip_address_of_another_length_still_renders()
    {
        var binding = new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.IpAddress([10, 0, 0, 1, 9]));

        Assert.Equal("1.3.6.1.2.1.1.3.0 = IpAddress: 0A00000109", binding.ToString());
    }

    // ── NULL and the exception values carry nothing (X.690 §8.8.2; RFC 3416 §3) ────────────────────

    /// <summary>
    /// X.690 §8.8.2: a NULL has no contents octets, and RFC 3416 §3 makes the three exception values IMPLICIT
    /// NULLs. One with content is not the encoding of anything.
    /// </summary>
    [Theory]
    [InlineData(AsnIdentifiers.Null)]
    [InlineData(AsnIdentifiers.NoSuchObject)]
    [InlineData(AsnIdentifiers.NoSuchInstance)]
    [InlineData(AsnIdentifiers.EndOfMibView)]
    public void A_null_with_content_is_a_decode_error(byte tag)
        => Assert.Throws<BerException>(() => VarbindCodec.Decode(Binding(tag, 0x00)));

    /// <summary>
    /// <b>A binding is equal by OID and value, and has no order of its own.</b> Ordered by OID alone, two bindings of
    /// one OID with different values were neither less nor greater yet unequal, and a sorted set kept one. Tree order
    /// is the OID's.
    /// </summary>
    [Fact]
    public void A_binding_is_its_pair_and_sorts_by_its_oid()
    {
        Varbind up = new(Oid.Parse("1.3.6.1.2.1.2.2.1.8.2"), SnmpValue.Integer(1));
        Varbind down = up with { Value = SnmpValue.Integer(2) };
        Varbind first = new(Oid.Parse("1.3.6.1.2.1.2.2.1.8.1"), SnmpValue.Integer(1));

        Assert.NotEqual(up, down);
        Assert.Equal(2, new HashSet<Varbind> { up, down }.Count);
        Assert.False(typeof(IComparable<Varbind>).IsAssignableFrom(typeof(Varbind)));
        Assert.Equal([first, up, down], new[] { up, first, down }.OrderBy(v => v.Oid));
    }
}
