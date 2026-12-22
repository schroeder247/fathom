// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// How many times in a row a node's reads have failed, so the first failure is said at Warning, the rest at Debug and
/// the recovery once (beta PERF-004): a rack that goes dark is one line per node, not one per node per tick.
/// </summary>
internal sealed class FathomFailureStreak
{
    private long _failures;

    /// <summary>Count a failure; the count it makes, 1 for the first of a streak.</summary>
    public long Failed() => Interlocked.Increment(ref _failures);

    /// <summary>End the streak; how many failures it held, 0 when there was none.</summary>
    public long Answered() => Volatile.Read(ref _failures) == 0 ? 0 : Interlocked.Exchange(ref _failures, 0);
}
