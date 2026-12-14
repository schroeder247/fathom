// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;

namespace Fathom.Snmp;

/// <summary>
/// An <see cref="IBufferWriter{T}"/> over an <see cref="ArrayPool{T}"/> rental — what every per-request
/// encode writes into.
/// <para>
/// <see cref="ArrayBufferWriter{T}"/> allocates its array (and grows it by doubling, copying each time), so
/// one per request meant a managed allocation and, for anything past its initial capacity, a copy per
/// doubling — on the path that runs for every GET. This rents instead, returns on <see cref="Dispose"/>, and
/// clears what it returns because an SNMP datagram carries a community string. It is the *destination* half
/// of the encode; the codecs' own scratch is the source half and stays where it is, because a tail-first
/// writer has to know where its buffer ends and asking an arbitrary <see cref="IBufferWriter{T}"/> for a
/// 64 KB span would make every caller pay for one.
/// </para>
/// </summary>
internal sealed class PooledBufferWriter : IBufferWriter<byte>, IDisposable
{
    private byte[]? _buffer;
    private int _written;

    /// <summary>Create the writer; the rental happens on the first <see cref="GetSpan"/>, sized to what is asked for.</summary>
    /// <param name="initialCapacity">Rent this much up front (0 = rent lazily).</param>
    public PooledBufferWriter(int initialCapacity = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);
        if (initialCapacity > 0) _buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
    }

    /// <summary>What has been written so far — valid until <see cref="Dispose"/> returns the rental.</summary>
    public ReadOnlyMemory<byte> WrittenMemory => _buffer is null ? ReadOnlyMemory<byte>.Empty : _buffer.AsMemory(0, _written);

    /// <inheritdoc/>
    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, (_buffer?.Length ?? 0) - _written);
        _written += count;
    }

    /// <inheritdoc/>
    public Memory<byte> GetMemory(int sizeHint = 0) => Ensure(sizeHint).AsMemory(_written);

    /// <inheritdoc/>
    public Span<byte> GetSpan(int sizeHint = 0) => Ensure(sizeHint).AsSpan(_written);

    private byte[] Ensure(int sizeHint)
    {
        int needed = _written + Math.Max(sizeHint, 1);
        if (_buffer is { } current && current.Length >= needed) return current;
        byte[] grown = ArrayPool<byte>.Shared.Rent(Math.Max(needed, 256));
        if (_buffer is { } previous)
        {
            previous.AsSpan(0, _written).CopyTo(grown);
            ArrayPool<byte>.Shared.Return(previous, clearArray: true);
        }
        _buffer = grown;
        return grown;
    }

    /// <summary>Write again from the start, keeping the rental: a request re-encoded under a fresh request id.</summary>
    public void ResetWrittenCount() => _written = 0;

    /// <summary>Return the rental. Cleared: an encoded message carries the community string.</summary>
    public void Dispose()
    {
        if (_buffer is not { } buffer) return;
        _buffer = null;
        _written = 0;
        ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
    }
}
