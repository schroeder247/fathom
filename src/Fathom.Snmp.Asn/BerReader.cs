// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom.Asn;

/// <summary>
/// A forward, zero-copy BER decoder over a <see cref="ReadOnlySpan{Byte}"/>. It never copies content —
/// <see cref="ReadContent"/> returns a slice of the original datagram. SNMP uses only definite lengths
/// and low-tag-number identifiers, so the DER-ish subset here is sufficient and strict (it rejects
/// indefinite length, high-tag-number form, and truncation).
/// </summary>
/// <remarks>
/// <b>Why not the BCL's <c>System.Formats.Asn1.AsnReader</c>.</b> It was weighed first, as every hand-roll is
/// (CONVENTIONS §0a), and declined for SNMP's decode path on three counts. It is a class over
/// <see cref="ReadOnlyMemory{Byte}"/>, and each constructed value it opens (<c>ReadSequence</c>) is another reader
/// object: a GETBULK response is hundreds of SEQUENCEs, so a datagram would cost hundreds of allocations, where this
/// <see langword="ref"/> <see langword="struct"/> costs none. It reads SNMP's unsigned application types — Counter32,
/// Gauge32, TimeTicks, Counter64 — through INTEGER's two's-complement rules, while agents in the field send a large
/// counter with the 0x00 sign pad or without it, and an interoperable manager reads both
/// (<see cref="DecodeUnsignedInteger"/>). And its rule sets decide strictness for a whole document, where SNMP needs
/// to be lenient about that one value encoding and strict everywhere else: definite lengths, no truncation, and an OID
/// in its one minimal encoding (<see cref="DecodeOid"/>), so a name compared as bytes is the name decoded. The BCL's
/// reader is used where it fits: as the differential oracle the codec's tests decode beside this one
/// (<c>BerCodecTests</c>).
/// </remarks>
public ref struct BerReader
{
    private ReadOnlySpan<byte> _data;

    /// <summary>Create a reader over a datagram (or a constructed value's content).</summary>
    public BerReader(ReadOnlySpan<byte> data) => _data = data;

    /// <summary>Whether the reader is exhausted.</summary>
    public readonly bool IsEmpty => _data.IsEmpty;

    /// <summary>Bytes not yet consumed.</summary>
    public readonly int BytesRemaining => _data.Length;

    /// <summary>Read one TLV header (tag + definite length), advancing past it. False only at clean EOF.</summary>
    public bool TryReadHeader(out AsnTag tag, out int length)
    {
        tag = default;
        length = 0;
        if (_data.IsEmpty) return false;

        byte id = _data[0];
        if ((id & 0x1F) == 0x1F) throw new BerException("high-tag-number form is not used in SNMP");

        int pos = 1;
        if (pos >= _data.Length) throw new BerException("truncated length");
        byte first = _data[pos++];
        if (first < 0x80)
        {
            length = first;
        }
        else
        {
            int lenBytes = first & 0x7F;
            if (lenBytes == 0) throw new BerException("indefinite length is not valid in SNMP");
            if (lenBytes == 127) throw new BerException("reserved length octet");
            if (pos + lenBytes > _data.Length) throw new BerException("truncated long-form length");
            long len = 0;
            // RFC 3417 §8 permits extra leading zeroes. Bound the value on every shift.
            for (int i = 0; i < lenBytes; i++)
            {
                len = (len << 8) | _data[pos++];
                if (len > int.MaxValue) throw new BerException("length overflow");
            }
            length = (int)len;
        }

        if ((long)pos + length > _data.Length) throw new BerException("content exceeds buffer");
        tag = new AsnTag(id);
        _data = _data[pos..];
        return true;
    }

    /// <summary>Slice out <paramref name="length"/> content bytes (zero-copy), advancing.</summary>
    public ReadOnlySpan<byte> ReadContent(int length)
    {
        if ((uint)length > (uint)_data.Length) throw new BerException("content exceeds buffer");
        ReadOnlySpan<byte> content = _data[..length];
        _data = _data[length..];
        return content;
    }

    /// <summary>Read a full TLV, returning its tag and a zero-copy content slice.</summary>
    public AsnTag ReadTlv(out ReadOnlySpan<byte> content)
    {
        if (!TryReadHeader(out AsnTag tag, out int len)) throw new BerException("expected a TLV, found end of data");
        content = ReadContent(len);
        return tag;
    }

    /// <summary>Enter a constructed value with an expected identifier (e.g. SEQUENCE), returning a reader
    /// over its content. Throws if the tag does not match.</summary>
    public BerReader ReadConstructed(byte expectedTag)
    {
        AsnTag tag = ReadTlv(out ReadOnlySpan<byte> content);
        if (tag.Value != expectedTag) throw new BerException($"expected tag 0x{expectedTag:X2}, got {tag}");
        return new BerReader(content);
    }

    // ---- value decoders (operate on a content slice) -----------------------------------------

    /// <summary>Decode a BER INTEGER (big-endian minimal two's-complement) to <see cref="long"/>.</summary>
    public static long DecodeSignedInteger(ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty) throw new BerException("empty INTEGER");
        if (content.Length > 8) throw new BerException("INTEGER exceeds Int64");
        if (content.Length > 1 && ((content[0] == 0 && content[1] < 128) || (content[0] == 255 && content[1] >= 128)))
            throw new BerException("redundant INTEGER sign octet (X.690 §8.3.2)");
        long value = (sbyte)content[0];             // sign-extend from the top byte
        for (int i = 1; i < content.Length; i++) value = (value << 8) | content[i];
        return value;
    }

    /// <summary>Decode a non-negative SNMP integer (Counter32/Gauge32/TimeTicks/Counter64) to
    /// <see cref="ulong"/>. Tolerates a single leading 0x00 sign pad.</summary>
    public static ulong DecodeUnsignedInteger(ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty) throw new BerException("empty unsigned integer");
        if (content.Length > 9 || (content.Length == 9 && content[0] != 0x00))
            throw new BerException("unsigned integer exceeds UInt64");
        if (content.Length > 1 && content[0] == 0 && content[1] < 128)
            throw new BerException("redundant unsigned sign octet");
        // Some agents omit the sign pad on full-width counters. Keep that narrow interoperability exception.
        if (content[0] >= 128 && content.Length is not (4 or 8))
            throw new BerException("negative unsigned INTEGER");
        ulong value = 0;
        foreach (byte b in content) value = (value << 8) | b;
        return value;
    }

    /// <summary>The most sub-identifiers an OBJECT IDENTIFIER may carry (RFC 2578 §3.5). It is the size a
    /// caller stackallocs for the destination of <see cref="DecodeOid"/>: a fixed, protocol-defined bound,
    /// never the attacker-controlled encoded length, so the decode can never oversize the stack.</summary>
    public const int MaxOidArcs = 128;

    /// <summary>Decode an OBJECT IDENTIFIER's content into <paramref name="arcs"/>; returns the arc count.
    /// Zero-allocation when the caller supplies the destination (e.g. <c>stackalloc uint[BerReader.MaxOidArcs]</c>).</summary>
    public static int DecodeOid(ReadOnlySpan<byte> content, Span<uint> arcs)
    {
        if (content.IsEmpty) throw new BerException("empty OID");
        int pos = 0;
        int n = 0;
        ulong first = ReadBase128(content, ref pos, uint.MaxValue + 80UL);
        uint a = first < 40 ? 0u : first < 80 ? 1u : 2u;
        if (n + 2 > arcs.Length) throw new BerException("OID has too many arcs for the destination");
        arcs[n++] = a;
        arcs[n++] = (uint)(first - a * 40);
        while (pos < content.Length)
        {
            uint sub = (uint)ReadBase128(content, ref pos, uint.MaxValue);
            if (n >= arcs.Length) throw new BerException("OID has too many arcs for the destination");
            arcs[n++] = sub;
        }
        return n;
    }

    private static ulong ReadBase128(ReadOnlySpan<byte> content, ref int pos, ulong limit)
    {
        // X.690 §8.19.2: a sub-identifier is written in the fewest octets possible, so its leading octet is
        // never 0x80 -- a leading zero in base 128. Read leniently, one OID has as many encodings as a sender
        // cares to pad, and whatever compared the bytes saw a different name than the one decoded here.
        if (pos < content.Length && content[pos] == 0x80)
            throw new BerException("OID sub-identifier is not minimally encoded (X.690 §8.19.2)");
        ulong value = 0;
        byte b;
        do
        {
            if (pos >= content.Length) throw new BerException("truncated OID sub-identifier");
            b = content[pos++];
            value = (value << 7) | (uint)(b & 0x7F);
            if (value > limit) throw new BerException("OID sub-identifier exceeds 32 bits");
        }
        while ((b & 0x80) != 0);
        return value;
    }
}
