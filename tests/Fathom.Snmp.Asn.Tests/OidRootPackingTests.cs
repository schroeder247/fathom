// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Asn.Tests;

/// <summary>
/// X.690 §8.19.4 packs the first two arcs into one sub-identifier, so not every arc pair is encodable.
/// The pairs that are not must be <i>refused</i>: an OID that encodes without complaint and decodes as a
/// different OID is worse than one that fails, because nothing downstream can tell it happened.
/// </summary>
public class OidRootPackingTests
{
    private static uint[] RoundTrip(ReadOnlySpan<uint> arcs)
    {
        Span<byte> buffer = stackalloc byte[64];
        var writer = new BerWriter(buffer);
        writer.WriteOid(arcs);
        byte[] encoded = writer.Encoded.ToArray();

        var reader = new BerReader(encoded);
        reader.ReadTlv(out ReadOnlySpan<byte> content);
        Span<uint> decoded = stackalloc uint[16];
        int n = BerReader.DecodeOid(content, decoded);
        return decoded[..n].ToArray();
    }

    [Theory]
    [InlineData(0u, 39u)]
    [InlineData(1u, 3u)]
    [InlineData(2u, 0u)]
    [InlineData(2u, 40u)]
    [InlineData(2u, 4294967215u)]   // the largest arc1 that still packs inside 32 bits (80 + it == uint.MaxValue)
    public void Encodable_roots_round_trip(uint arc0, uint arc1)
        => Assert.Equal([arc0, arc1, 7u], RoundTrip([arc0, arc1, 7u]));

    [Theory]
    [InlineData(3u, 1u)]            // no such root
    [InlineData(1u, 40u)]           // arc1 above 39 under root 0/1 aliases onto the next root
    [InlineData(2u, 4294967216u)]   // packs to 2^32, wrapping to a different OID entirely
    [InlineData(2u, 4294967290u)]
    public void Unencodable_roots_are_refused_not_silently_aliased(uint arc0, uint arc1)
    {
        Assert.Throws<BerException>(() => RoundTrip([arc0, arc1]));
        Assert.Throws<BerException>(() => BerLength.OidContent([arc0, arc1]));
    }

    [Fact]
    public void The_length_arithmetic_accepts_exactly_what_the_writer_encodes()
    {
        // A budget that sizes an OID the writer would refuse is a budget that lies; both must agree.
        uint[] arcs = [2, 4294967215u, 1];
        Span<byte> buffer = stackalloc byte[64];
        var writer = new BerWriter(buffer);
        writer.WriteOid(arcs);
        Assert.Equal(writer.Length, BerLength.Oid(arcs));
    }
}
