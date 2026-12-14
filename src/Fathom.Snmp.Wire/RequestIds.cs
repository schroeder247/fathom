// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Snmp;

/// <summary>
/// Where a request id comes from. Ids must be unique across everything in flight, because a reply is matched
/// to its question by nothing else.
/// </summary>
public interface IRequestIdSource
{
    /// <summary>The next id.</summary>
    int NextId();
}

/// <summary>
/// Random request ids. Unique across everything in flight is the requirement — a reply is matched to its
/// question by nothing else — and random also means a reply to someone else's long-dead request cannot be
/// mistaken for ours.
/// </summary>
/// <remarks>
/// Drawn from <see cref="System.Security.Cryptography.RandomNumberGenerator"/>, not <see cref="Random"/>: RFC 3413
/// wants request-ids that are hard to guess, because on v1 and v2c the id is all that stands between a reply and a
/// forged one from someone who cannot see the request. <see cref="Random.Shared"/> is a fast generator whose state
/// can be recovered from what it has produced; the cryptographic one costs nothing a round trip would notice.
/// </remarks>
public sealed class RandomRequestIds : IRequestIdSource
{
    /// <summary>The shared source.</summary>
    public static RandomRequestIds Shared { get; } = new();

    /// <inheritdoc/>
    public int NextId() => System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue);
}
