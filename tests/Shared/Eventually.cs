// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace Fathom;

/// <summary>
/// <b>Waiting for something to happen, by elapsed time.</b> Linked into every test project
/// (tests/Directory.Build.props), so there is one way to wait and one budget.
/// </summary>
/// <remarks>
/// <para>
/// The suite used to carry fifteen copies of <c>for (i = 0; i &lt; 500 &amp;&amp; !condition(); i++) await Task.Delay(10)</c>.
/// A budget counted in polls is not a budget in time: a <c>Task.Delay(10)</c> is ~15 ms on Windows and much
/// longer on a loaded CI runner, so the same loop meant five seconds on one machine and thirty on another, and
/// a test failed on the machine where it meant least. Here the budget is a duration on the stopwatch.
/// </para>
/// <para>
/// A fixed sleep followed by "it happened" is the other flake this replaces: it asserts that the machine was
/// fast enough. A fixed sleep followed by "it did not happen" is left alone where it is: under load it can only
/// pass, never fail spuriously.
/// </para>
/// </remarks>
internal static class Eventually
{
    /// <summary>How long a condition may take: generous, because a green run returns as soon as it holds.</summary>
    public static TimeSpan Patience { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether <paramref name="condition"/> came true within <paramref name="within"/> (<see cref="Patience"/> by default).</summary>
    public static async Task<bool> TrueAsync(Func<bool> condition, TimeSpan? within = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        long started = Stopwatch.GetTimestamp();
        TimeSpan budget = within ?? Patience;
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(started) >= budget) return condition();
            await Task.Delay(10);
        }

        return true;
    }

    /// <summary>
    /// Advance a fake clock by <paramref name="step"/> at a time, letting the real continuations it releases run
    /// in between, until <paramref name="condition"/> holds -- the clock moves only as fast as the code keeps up,
    /// rather than a fixed number of steps that a slow machine falls behind.
    /// </summary>
    public static async Task<bool> AdvanceUntilAsync(FakeTimeProvider clock, TimeSpan step, Func<bool> condition, TimeSpan? within = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(condition);
        long started = Stopwatch.GetTimestamp();
        TimeSpan budget = within ?? Patience;
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(started) >= budget) return condition();
            clock.Advance(step);
            await Task.Delay(50);
        }

        return true;
    }
}
