// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Security.Cryptography;

namespace Fathom.Snmp;

/// <summary>
/// <b>A codec's scratch goes back to the pool zeroed where it was written.</b> <see cref="ArrayPool{T}.Shared"/> is
/// the process's, so what one renter leaves another reads: an SNMP message holds a community in the clear, and a v3
/// one its scoped PDU before it is enciphered. The encoders write tail-first, so only the last <c>written</c> bytes
/// hold anything; those are cleared, not the whole 64 KB, which is what every request would otherwise pay.
/// </summary>
internal static class PooledScratch
{
    /// <summary>Zero the tail a tail-first writer filled, then return the array.</summary>
    /// <param name="rent">The rental.</param>
    /// <param name="written">How many bytes at its end were written.</param>
    public static void Return(byte[] rent, int written)
    {
        CryptographicOperations.ZeroMemory(rent.AsSpan(rent.Length - written));
        ArrayPool<byte>.Shared.Return(rent);
    }
}
