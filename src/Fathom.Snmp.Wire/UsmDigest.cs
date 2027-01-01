// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Fathom.Snmp;

/// <summary>
/// <b>The hash or HMAC a USM protocol computes</b>: the BCL's <see cref="IncrementalHash"/> for every algorithm it ships,
/// and <see cref="Sha224"/> beneath RFC 2104's HMAC for the one it does not.
/// </summary>
/// <remarks>
/// RFC 7860's <c>usmHMAC128SHA224AuthProtocol</c> needs SHA-224, which .NET does not ship: there is no <c>SHA224</c>,
/// <c>HMACSHA224</c>, or <see cref="HashAlgorithmName"/> for it that <see cref="IncrementalHash"/> or
/// <see cref="CryptographicOperations.HmacData(HashAlgorithmName, ReadOnlySpan{byte}, ReadOnlySpan{byte}, Span{byte})"/>
/// accepts, on any platform. Nothing else is hand-rolled: every other algorithm goes to the platform's provider unchanged.
/// </remarks>
internal sealed class UsmDigest : IDisposable
{
    /// <summary>SHA-224's name, as <see cref="HashAlgorithmName"/> would spell it if .NET had it.</summary>
    public static readonly HashAlgorithmName Sha224Name = new("SHA224");

    private readonly IncrementalHash? _platform;
    private readonly Sha224? _inner;
    private readonly Sha224? _outer;
    private readonly byte[]? _innerPad;
    private readonly byte[]? _outerPad;

    private UsmDigest(IncrementalHash platform) => _platform = platform;

    private UsmDigest(ReadOnlySpan<byte> key, bool keyed)
    {
        _inner = new Sha224();
        if (!keyed) return;

        // RFC 2104 §2: a key longer than the block is hashed first; the key is then zero-padded to the block, and
        // XORed with 0x36 for the inner hash and 0x5C for the outer.
        Span<byte> block = stackalloc byte[Sha224.BlockSize];
        block.Clear();
        if (key.Length > Sha224.BlockSize) Sha224.HashData(key, block);
        else key.CopyTo(block);
        _innerPad = new byte[Sha224.BlockSize];
        _outerPad = new byte[Sha224.BlockSize];
        for (int i = 0; i < Sha224.BlockSize; i++) (_innerPad[i], _outerPad[i]) = ((byte)(block[i] ^ 0x36), (byte)(block[i] ^ 0x5C));
        CryptographicOperations.ZeroMemory(block);
        _outer = new Sha224();
        _inner.Append(_innerPad);
    }

    /// <summary>A hash of <paramref name="name"/>, as <see cref="IncrementalHash.CreateHash"/> makes one.</summary>
    public static UsmDigest CreateHash(HashAlgorithmName name)
        => name == Sha224Name ? new UsmDigest(default, keyed: false) : new UsmDigest(IncrementalHash.CreateHash(name));

    /// <summary>An HMAC over <paramref name="name"/>, as <see cref="IncrementalHash.CreateHMAC(HashAlgorithmName, ReadOnlySpan{byte})"/> makes one.</summary>
    public static UsmDigest CreateHMAC(HashAlgorithmName name, ReadOnlySpan<byte> key)
        => name == Sha224Name ? new UsmDigest(key, keyed: true) : new UsmDigest(IncrementalHash.CreateHMAC(name, key));

    /// <summary>The HMAC of <paramref name="data"/>, written to <paramref name="destination"/>, as <see cref="CryptographicOperations.HmacData(HashAlgorithmName, ReadOnlySpan{byte}, ReadOnlySpan{byte}, Span{byte})"/> writes it.</summary>
    public static int HmacData(HashAlgorithmName name, ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, Span<byte> destination)
    {
        if (name != Sha224Name) return CryptographicOperations.HmacData(name, key, data, destination);
        using UsmDigest hmac = CreateHMAC(name, key);
        hmac.AppendData(data);
        return hmac.GetHashAndReset(destination);
    }

    /// <summary>Append data.</summary>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        if (_platform is not null) _platform.AppendData(data);
        else _inner!.Append(data);
    }

    /// <summary>The hash or HMAC of everything appended, which starts the digest over.</summary>
    public byte[] GetHashAndReset()
    {
        if (_platform is not null) return _platform.GetHashAndReset();
        byte[] hash = new byte[Sha224.HashSize];
        GetHashAndReset(hash);
        return hash;
    }

    /// <summary>The hash or HMAC of everything appended, written to <paramref name="destination"/>; the digest starts over.</summary>
    public int GetHashAndReset(Span<byte> destination)
    {
        if (_platform is not null) return _platform.GetHashAndReset(destination);
        _inner!.Finish(destination);
        if (_outer is not null)
        {
            _outer.Append(_outerPad);
            _outer.Append(destination[..Sha224.HashSize]);
            _outer.Finish(destination);
            _inner.Append(_innerPad);
        }

        return Sha224.HashSize;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _platform?.Dispose();
        _inner?.Clear();
        _outer?.Clear();
        if (_innerPad is not null) CryptographicOperations.ZeroMemory(_innerPad);
        if (_outerPad is not null) CryptographicOperations.ZeroMemory(_outerPad);
    }
}

/// <summary>
/// SHA-224 (FIPS 180-4 §6.3): SHA-256's compression function from SHA-224's initial hash value, the digest its first
/// 28 octets. Here only because .NET ships no SHA-224 (see <see cref="UsmDigest"/>); verified against FIPS 180-4's examples
/// and RFC 4231's HMAC-SHA-224 vectors.
/// </summary>
internal sealed class Sha224
{
    public const int BlockSize = 64;
    public const int HashSize = 28;

    private static ReadOnlySpan<uint> Initial =>
    [
        0xc1059ed8, 0x367cd507, 0x3070dd17, 0xf70e5939, 0xffc00b31, 0x68581511, 0x64f98fa7, 0xbefa4fa4,
    ];

    private static ReadOnlySpan<uint> K =>
    [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ];

    private readonly uint[] _state = new uint[8];
    private readonly byte[] _buffer = new byte[BlockSize];
    private int _buffered;
    private ulong _length;

    public Sha224() => Initial.CopyTo(_state);

    /// <summary>The SHA-224 of <paramref name="data"/>, written to <paramref name="destination"/>.</summary>
    public static void HashData(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        var sha = new Sha224();
        sha.Append(data);
        sha.Finish(destination);
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        _length += (ulong)data.Length;
        if (_buffered > 0)
        {
            int take = Math.Min(BlockSize - _buffered, data.Length);
            data[..take].CopyTo(_buffer.AsSpan(_buffered));
            _buffered += take;
            data = data[take..];
            if (_buffered < BlockSize) return;
            Compress(_buffer);
            _buffered = 0;
        }

        for (; data.Length >= BlockSize; data = data[BlockSize..]) Compress(data);
        data.CopyTo(_buffer);
        _buffered = data.Length;
    }

    /// <summary>Pad (FIPS 180-4 §5.1.1), write the digest, and start over.</summary>
    public void Finish(Span<byte> destination)
    {
        ulong bits = _length * 8;
        Span<byte> pad = stackalloc byte[BlockSize * 2];
        pad.Clear();
        pad[0] = 0x80;
        int padding = (_buffered < 56 ? 56 : 120) - _buffered;
        BinaryPrimitives.WriteUInt64BigEndian(pad[padding..], bits);
        Append(pad[..(padding + 8)]);
        for (int i = 0; i < 7; i++) BinaryPrimitives.WriteUInt32BigEndian(destination[(i * 4)..], _state[i]);
        Clear();
    }

    /// <summary>Back to the initial hash value, with nothing of what was appended kept.</summary>
    public void Clear()
    {
        Initial.CopyTo(_state);
        CryptographicOperations.ZeroMemory(_buffer);
        _buffered = 0;
        _length = 0;
    }

    private void Compress(ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[64];
        for (int t = 0; t < 16; t++) w[t] = BinaryPrimitives.ReadUInt32BigEndian(block[(t * 4)..]);
        for (int t = 16; t < 64; t++)
        {
            uint s0 = BitOperations.RotateRight(w[t - 15], 7) ^ BitOperations.RotateRight(w[t - 15], 18) ^ (w[t - 15] >> 3);
            uint s1 = BitOperations.RotateRight(w[t - 2], 17) ^ BitOperations.RotateRight(w[t - 2], 19) ^ (w[t - 2] >> 10);
            w[t] = w[t - 16] + s0 + w[t - 7] + s1;
        }

        uint a = _state[0], b = _state[1], c = _state[2], d = _state[3], e = _state[4], f = _state[5], g = _state[6], h = _state[7];
        for (int t = 0; t < 64; t++)
        {
            uint t1 = h + (BitOperations.RotateRight(e, 6) ^ BitOperations.RotateRight(e, 11) ^ BitOperations.RotateRight(e, 25)) + ((e & f) ^ (~e & g)) + K[t] + w[t];
            uint t2 = (BitOperations.RotateRight(a, 2) ^ BitOperations.RotateRight(a, 13) ^ BitOperations.RotateRight(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
            (h, g, f, e, d, c, b, a) = (g, f, e, d + t1, c, b, a, t1 + t2);
        }

        _state[0] += a; _state[1] += b; _state[2] += c; _state[3] += d;
        _state[4] += e; _state[5] += f; _state[6] += g; _state[7] += h;
        w.Clear();
    }
}
