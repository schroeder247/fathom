// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Asn.Tests;

/// <summary>
/// <b>The arc bound is load-bearing, so it is asserted rather than assumed.</b>
/// <see cref="BerReader.MaxOidArcs"/> is what every caller stackallocs for, and its own doc says why: "a
/// fixed, protocol-defined bound, never the attacker-controlled encoded length, so the decode can never
/// oversize the stack". A datagram carrying an OID with more sub-identifiers than that must be refused.
/// <para>
/// Found by mutation: raising the constant from 128 to 4096 — sixteen kilobytes of stack per decode, from a
/// value an unauthenticated sender chooses the length of — broke no test in the suite. The bound was correct
/// and undefended, which is one edit away from not being correct. Defect id H11 (September 2026 review).
/// </para>
/// </summary>
public class OidArcBoundTests
{
    /// <summary>An OID content block of <paramref name="arcs"/> single-byte sub-identifiers.</summary>
    private static byte[] Content(int arcs) => [.. Enumerable.Repeat((byte)0x2A, arcs)];

    /// <summary>
    /// An OID longer than the destination is refused, not truncated and not written past the destination.
    /// RFC 2578 §3.5 caps a registered OID at 128 sub-identifiers, which is why that is the bound.
    /// </summary>
    [Fact]
    public void An_oid_with_more_arcs_than_the_destination_is_refused()
    {
        Span<uint> destination = stackalloc uint[BerReader.MaxOidArcs];
        byte[] tooMany = Content(BerReader.MaxOidArcs + 1);

        try
        {
            BerReader.DecodeOid(tooMany, destination);
            Assert.Fail("an OID past the destination's capacity was accepted");
        }
        catch (BerException)
        {
            // the refusal this test exists for
        }
    }

    /// <summary>
    /// The bound is the protocol's, not the caller's convenience. Pinning the value means a change to it is
    /// a deliberate edit to a test that explains the consequence, rather than a silent widening of how much
    /// stack an anonymous datagram can ask for.
    /// </summary>
    [Fact]
    public void The_arc_bound_is_the_one_RFC_2578_states()
    {
        Assert.Equal(128, BerReader.MaxOidArcs);
    }

    /// <summary>An OID exactly at the bound is still valid: the refusal is off-by-one-free.</summary>
    [Fact]
    public void An_oid_exactly_at_the_bound_is_accepted()
    {
        Span<uint> destination = stackalloc uint[BerReader.MaxOidArcs];

        // The first byte yields two arcs, so MaxOidArcs-1 bytes produce exactly MaxOidArcs arcs.
        int decoded = BerReader.DecodeOid(Content(BerReader.MaxOidArcs - 1), destination);

        Assert.Equal(BerReader.MaxOidArcs, decoded);
    }

    /// <summary>
    /// The writer holds the same bound. It stackallocs the encoded content, so without it an OID from a
    /// configuration file or a command line -- tens of thousands of arcs -- sized the stack frame.
    /// </summary>
    [Fact]
    public void The_writer_refuses_an_oid_the_reader_would_refuse()
    {
        uint[] tooMany = [1, 3, .. Enumerable.Repeat(1u, BerReader.MaxOidArcs - 1)];
        byte[] buffer = new byte[4096];

        try
        {
            var writer = new BerWriter(buffer);
            writer.WriteOid(tooMany);
            Assert.Fail("an OID past the protocol's bound was written");
        }
        catch (BerException)
        {
            // the refusal this test exists for
        }
    }

    /// <summary>And an OID exactly at the bound still writes, and reads back whole.</summary>
    [Fact]
    public void The_writer_accepts_an_oid_exactly_at_the_bound()
    {
        uint[] atBound = [1, 3, .. Enumerable.Repeat(1u, BerReader.MaxOidArcs - 2)];
        byte[] buffer = new byte[4096];
        var writer = new BerWriter(buffer);
        writer.WriteOid(atBound);

        var reader = new BerReader(writer.Encoded.ToArray());
        reader.ReadTlv(out ReadOnlySpan<byte> content);
        Span<uint> decoded = stackalloc uint[BerReader.MaxOidArcs];

        Assert.Equal(BerReader.MaxOidArcs, BerReader.DecodeOid(content, decoded));
    }
}
