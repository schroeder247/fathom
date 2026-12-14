// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Asn;

/// <summary>
/// How many bytes a value occupies once BER-encoded, without encoding it.
/// <para>
/// This is the writer's own length arithmetic, factored out so a caller that must decide <i>whether</i> to
/// encode something — an agent honouring a requester's <c>maxMsgSize</c>, say — asks the layer that owns the
/// encoding rather than approximating them. An approximation that is ever <b>low</b> is the failure mode that
/// matters: it emits a message larger than the budget it was checked against, which is precisely what the
/// budget existed to prevent.
/// </para>
/// </summary>
public static class BerLength
{
    /// <summary>The bytes a definite BER length field itself occupies for content of this length (X.690 §8.1.3).</summary>
    /// <param name="contentLength">The length being encoded.</param>
    public static int Length(int contentLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contentLength);
        if (contentLength < 0x80) return 1;                      // short form
        int octets = 0;
        for (int v = contentLength; v > 0; v >>= 8) octets++;    // long form: 0x80|count, then count octets
        return 1 + octets;
    }

    /// <summary>The bytes a complete tag-length-value occupies, given the length of its content.</summary>
    /// <param name="contentLength">The length of the content the header describes.</param>
    public static int Tlv(int contentLength) => 1 + Length(contentLength) + contentLength;

    /// <summary>
    /// The bytes an OBJECT IDENTIFIER's <b>content</b> occupies: the first two arcs pack into one base-128
    /// value, each further arc is its own base-128 run (X.690 §8.19). A <c>uint</c> arc needs up to five
    /// octets, which is why a fixed per-arc guess understates deep or large-index OIDs.
    /// </summary>
    /// <param name="arcs">The OID's sub-identifiers (at least two).</param>
    public static int OidContent(ReadOnlySpan<uint> arcs)
    {
        if (arcs.Length < 2) throw new BerException("OID requires at least two arcs");
        int length = Base128(PackRoot(arcs[0], arcs[1]));
        for (int i = 2; i < arcs.Length; i++) length += Base128(arcs[i]);
        return length;
    }

    /// <summary>
    /// Pack the first two arcs into the single sub-identifier X.690 §8.19.4 encodes them as, rejecting the
    /// roots whose packing is not reversible: arc0 must be 0-2, arc1 must be at most 39 under roots 0 and 1,
    /// and — under root 2, where arc1 is otherwise unbounded — the sum must still fit the 32-bit
    /// sub-identifier a decoder reads back. Without the last check <c>2.4294967290</c> wraps and decodes as
    /// <c>1.34</c>: a different OID, encoded without complaint.
    /// </summary>
    internal static uint PackRoot(uint arc0, uint arc1)
    {
        if (arc0 > 2 || (arc0 < 2 && arc1 > 39))
            throw new BerException($"invalid OID root {arc0}.{arc1}: first arc must be 0-2, second <= 39 under roots 0/1");
        ulong packed = (ulong)arc0 * 40 + arc1;
        if (packed > uint.MaxValue)
            throw new BerException($"invalid OID root {arc0}.{arc1}: the packed first sub-identifier exceeds 32 bits");
        return (uint)packed;
    }

    /// <summary>The bytes a complete OBJECT IDENTIFIER TLV occupies.</summary>
    /// <param name="arcs">The OID's sub-identifiers (at least two).</param>
    public static int Oid(ReadOnlySpan<uint> arcs) => Tlv(OidContent(arcs));

    /// <summary>The bytes a signed INTEGER's content occupies, in the writer's minimal two's-complement form.</summary>
    /// <param name="value">The value being encoded.</param>
    public static int SignedIntegerContent(long value)
    {
        Span<byte> be = stackalloc byte[8];
        for (int i = 0; i < 8; i++) be[i] = (byte)(value >> ((7 - i) * 8));
        int start = 0;
        while (start < 7 &&
               ((be[start] == 0x00 && (be[start + 1] & 0x80) == 0) ||
                (be[start] == 0xFF && (be[start + 1] & 0x80) != 0)))
            start++;
        return 8 - start;
    }

    /// <summary>
    /// The bytes a non-negative SNMP integer's content occupies (Counter32/Gauge32/TimeTicks/Counter64):
    /// leading zeros trimmed, plus one 0x00 pad when the high bit would otherwise read as negative.
    /// </summary>
    /// <param name="value">The value being encoded.</param>
    public static int UnsignedIntegerContent(ulong value)
    {
        Span<byte> be = stackalloc byte[8];
        for (int i = 0; i < 8; i++) be[i] = (byte)(value >> ((7 - i) * 8));
        int start = 0;
        while (start < 7 && be[start] == 0x00) start++;
        return (8 - start) + ((be[start] & 0x80) != 0 ? 1 : 0);
    }

    private static int Base128(uint value)
    {
        int octets = 1;
        while ((value >>= 7) > 0) octets++;
        return octets;
    }
}
