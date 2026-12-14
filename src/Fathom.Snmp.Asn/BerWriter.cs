// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Asn;

/// <summary>
/// A back-to-front, zero-allocation BER encoder into a caller-provided <see cref="Span{Byte}"/>
/// (stack- or pool-backed). BER puts length before value, so encoding tail-first avoids a length
/// pre-pass or scratch copies: write a value's content, then its length, then its tag — the writer
/// fills the buffer from the end toward the start, and <see cref="Encoded"/> is the final slice.
///
/// Constructed types (SEQUENCE, PDUs) are wrapped by writing their children FIRST (in reverse order,
/// last child first) then calling <see cref="WriteHeader"/> with the content length. Capture
/// <see cref="Length"/> before the children and subtract to get that length.
/// </summary>
public ref struct BerWriter
{
    private readonly Span<byte> _buffer;
    private int _pos;   // next byte is written at _buffer[_pos-1]; grows the encoding toward index 0

    /// <summary>Create a writer over a scratch buffer sized for the largest message you'll encode.</summary>
    public BerWriter(Span<byte> buffer)
    {
        _buffer = buffer;
        _pos = buffer.Length;
    }

    /// <summary>The encoded bytes so far, in wire order.</summary>
    public readonly ReadOnlySpan<byte> Encoded => _buffer[_pos..];

    /// <summary>Number of bytes written so far.</summary>
    public readonly int Length => _buffer.Length - _pos;

    private void PushByte(byte value)
    {
        if (_pos == 0) throw new BerException("BER writer buffer overflow");
        _buffer[--_pos] = value;
    }

    private void PushBytes(scoped ReadOnlySpan<byte> src)
    {
        if (src.Length > _pos) throw new BerException("BER writer buffer overflow");
        _pos -= src.Length;
        src.CopyTo(_buffer[_pos..]);
    }

    /// <summary>Write a definite BER length (short form &lt; 128, else long form), tail-first.</summary>
    private void PushLength(int length)
    {
        if (length < 0)
            throw new BerException("negative length");
        if (length < 0x80)
        {
            PushByte((byte)length);
            return;
        }
        int count = 0;
        int v = length;
        Span<byte> le = stackalloc byte[4];
        while (v > 0) { le[count++] = (byte)v; v >>= 8; }   // little-endian scratch
        for (int i = 0; i < count; i++) PushByte(le[i]);    // push LSB first → MSB lands first in memory
        PushByte((byte)(0x80 | count));
    }

    /// <summary>Write a tag + length header for a value whose content is already written below it.</summary>
    public void WriteHeader(byte tag, int contentLength)
    {
        PushLength(contentLength);
        PushByte(tag);
    }

    /// <summary>Write a NULL.</summary>
    public void WriteNull(byte tag = AsnIdentifiers.Null)
    {
        PushLength(0);
        PushByte(tag);
    }

    /// <summary>Write an OCTET STRING (or any primitive carrying raw bytes, e.g. IpAddress/Opaque).</summary>
    public void WriteOctetString(scoped ReadOnlySpan<byte> content, byte tag = AsnIdentifiers.OctetString)
    {
        PushBytes(content);
        PushLength(content.Length);
        PushByte(tag);
    }

    /// <summary>Write a signed INTEGER (minimal two's-complement).</summary>
    public void WriteSignedInteger(long value, byte tag = AsnIdentifiers.Integer)
    {
        Span<byte> be = stackalloc byte[8];
        for (int i = 0; i < 8; i++) be[i] = (byte)(value >> ((7 - i) * 8));
        int start = 0;
        while (start < 7 &&
               ((be[start] == 0x00 && (be[start + 1] & 0x80) == 0) ||
                (be[start] == 0xFF && (be[start + 1] & 0x80) != 0)))
            start++;
        int count = 8 - start;
        for (int i = 7; i >= start; i--) PushByte(be[i]);   // LSB first → MSB lands first
        PushLength(count);
        PushByte(tag);
    }

    /// <summary>Write a non-negative SNMP integer (Counter32/Gauge32/TimeTicks/Counter64), padding a
    /// leading 0x00 when the high bit is set so it stays non-negative.</summary>
    public void WriteUnsignedInteger(ulong value, byte tag)
    {
        Span<byte> be = stackalloc byte[8];
        for (int i = 0; i < 8; i++) be[i] = (byte)(value >> ((7 - i) * 8));
        int start = 0;
        while (start < 7 && be[start] == 0x00) start++;     // trim leading zeros
        int count = 8 - start;
        bool pad = (be[start] & 0x80) != 0;
        for (int i = 7; i >= start; i--) PushByte(be[i]);
        if (pad) PushByte(0x00);
        PushLength(count + (pad ? 1 : 0));
        PushByte(tag);
    }

    /// <summary>Write an OBJECT IDENTIFIER from its arcs (at least 2).</summary>
    public void WriteOid(scoped ReadOnlySpan<uint> arcs)
    {
        if (arcs.Length < 2) throw new BerException("OID requires at least two arcs");
        // The reader's bound (RFC 2578 §3.5: at most 128 sub-identifiers), so the writer emits nothing the reader
        // would refuse -- and the stackalloc below is at most 128 × 5 bytes rather than sized by the caller's OID.
        if (arcs.Length > BerReader.MaxOidArcs)
            throw new BerException($"OID has {arcs.Length} arcs; at most {BerReader.MaxOidArcs} are allowed (RFC 2578 §3.5)");
        // BerLength.PackRoot enforces the X.690 first-octet rule for us, so the writer and the length
        // arithmetic accept exactly the same OIDs — a root either encodes here and sizes there, or neither.
        Span<byte> tmp = stackalloc byte[BerLength.OidContent(arcs)];
        int len = EncodeOidContent(arcs, tmp);
        PushBytes(tmp[..len]);
        PushLength(len);
        PushByte(AsnIdentifiers.ObjectIdentifier);
    }

    private static int EncodeOidContent(ReadOnlySpan<uint> arcs, Span<byte> dest)
    {
        int pos = WriteBase128(BerLength.PackRoot(arcs[0], arcs[1]), dest);
        for (int i = 2; i < arcs.Length; i++) pos += WriteBase128(arcs[i], dest[pos..]);
        return pos;
    }

    private static int WriteBase128(uint value, Span<byte> dest)
    {
        Span<byte> le = stackalloc byte[5];
        int n = 0;
        le[n++] = (byte)(value & 0x7F);
        value >>= 7;
        while (value > 0) { le[n++] = (byte)((value & 0x7F) | 0x80); value >>= 7; }
        for (int i = 0; i < n; i++) dest[i] = le[n - 1 - i];   // reverse to big-endian with continuation bits
        return n;
    }
}
