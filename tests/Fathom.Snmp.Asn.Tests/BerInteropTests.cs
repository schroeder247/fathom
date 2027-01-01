// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Formats.Asn1;
using Xunit;

namespace Fathom.Asn.Tests;

[Trait("Regression", "Standards")]
public sealed class BerInteropTests
{
    [Theory]
    [InlineData("1.3.6.1.4.1.4294967295")]
    [InlineData("2.4294967215.1")]
    [InlineData("2.4294967216.1")]
    [InlineData("2.4294967295.1")]
    public void Oid_encoding_matches_the_framework(string dotted)
    {
        var reference = new AsnWriter(AsnEncodingRules.BER);
        reference.WriteObjectIdentifier(dotted);
        var writer = new BerWriter(stackalloc byte[32]);
        writer.WriteOid(Array.ConvertAll(dotted.Split('.'), arc => uint.Parse(arc, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(reference.Encode(), writer.Encoded.ToArray());
    }

    [Fact]
    public void A_large_second_arc_decodes_independently_of_the_writer()
    {
        const string Dotted = "2.4294967295.1";
        var reference = new AsnWriter(AsnEncodingRules.BER);
        reference.WriteObjectIdentifier(Dotted);
        var reader = new BerReader(reference.Encode());
        reader.ReadTlv(out ReadOnlySpan<byte> content);
        Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];
        int count = BerReader.DecodeOid(content, arcs);
        Assert.Equal(new uint[] { 2, uint.MaxValue, 1 }, arcs[..count].ToArray());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void A_definite_long_length_can_have_leading_zeroes(int width)
    {
        byte[] encoded = new byte[width + 3];
        encoded[0] = 4;
        encoded[1] = (byte)(0x80 | width);
        encoded[^2] = 1;
        encoded[^1] = 42;
        var reference = new AsnReader(encoded, AsnEncodingRules.BER);
        var reader = new BerReader(encoded);
        Assert.Equal(new byte[] { 42 }, reference.ReadOctetString());
        reader.ReadTlv(out ReadOnlySpan<byte> content);
        Assert.Equal(new byte[] { 42 }, content.ToArray());
    }
}
