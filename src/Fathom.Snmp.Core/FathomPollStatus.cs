// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>What a poll knows about itself, readable at any time</b> — and, folded, what a merge of polls knows
/// about everything beneath it. A leaf's status is its own counters; a monitor over several is their sum,
/// with the latest tick and the latest failure among them. So a plane, an environment's observation, a
/// context all answer the same question the same way: <see cref="FathomMonitor.Status"/> composes up the
/// tree exactly as <see cref="FathomMonitor.Current"/> does. The meter's instruments are this, exported; this
/// is the state itself, in process, with nothing subscribed.
/// </summary>
/// <param name="Polls">How many polls are running beneath.</param>
/// <param name="Answering">How many of them succeeded on their last tick.</param>
/// <param name="Broken">How many of them poll a target whose breaker is open right now — left alone until the break passes.</param>
/// <param name="Ticks">Ticks taken, in total.</param>
/// <param name="Failures">Ticks that failed, in total.</param>
/// <param name="LastTickAt">When the most recent successful tick finished.</param>
/// <param name="LastDuration">How long the most recent successful tick took; the longest among several.</param>
/// <param name="LastFailureAt">When the most recent failure happened.</param>
/// <param name="LastFailure">What it was — the exception's type and message.</param>
public sealed record FathomPollStatus(
    int Polls,
    int Answering,
    int Broken,
    long Ticks,
    long Failures,
    DateTimeOffset? LastTickAt,
    TimeSpan? LastDuration,
    DateTimeOffset? LastFailureAt,
    string? LastFailure)
{
    /// <summary>No polls at all.</summary>
    public static FathomPollStatus None { get; } = new(0, 0, 0, 0, 0, null, null, null, null);

    /// <summary>The status of several polls together.</summary>
    /// <param name="parts">Their statuses.</param>
    public static FathomPollStatus Fold(IEnumerable<FathomPollStatus> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        FathomPollStatus whole = None;
        foreach (FathomPollStatus part in parts)
        {
            bool laterFailure = part.LastFailureAt is { } failedAt && (whole.LastFailureAt is null || failedAt > whole.LastFailureAt);
            whole = new FathomPollStatus(
                whole.Polls + part.Polls,
                whole.Answering + part.Answering,
                whole.Broken + part.Broken,
                whole.Ticks + part.Ticks,
                whole.Failures + part.Failures,
                Later(whole.LastTickAt, part.LastTickAt),
                whole.LastDuration is { } a && part.LastDuration is { } b ? (a > b ? a : b) : whole.LastDuration ?? part.LastDuration,
                laterFailure ? part.LastFailureAt : whole.LastFailureAt,
                laterFailure ? part.LastFailure : whole.LastFailure);
        }

        return whole;
    }

    private static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a > b ? a : b;
}
