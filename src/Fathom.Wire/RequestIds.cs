// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
public sealed class RandomRequestIds : IRequestIdSource
{
    /// <summary>The shared source.</summary>
    public static RandomRequestIds Shared { get; } = new();

    /// <inheritdoc/>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "a request id is a correlation token, not a secret — RFC 3416 asks only that it be unique among what is in flight, and it travels in cleartext in the PDU it identifies")]
    public int NextId() => Random.Shared.Next(1, int.MaxValue);
}
