// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Xunit;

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
/// Prefer a completion signal when one exists. For polling, observe the condition once per attempt,
/// including one immediate check for a zero budget. Runner cancellation interrupts either wait.
/// </para>
/// </remarks>
internal static class Eventually
{
    /// <summary>How long a condition may take: generous, because a green run returns as soon as it holds.</summary>
    public static TimeSpan Patience { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether <paramref name="condition"/> came true within <paramref name="within"/> (<see cref="Patience"/> by default).</summary>
    public static Task<bool> TrueAsync(Func<bool> condition, TimeSpan? within = null)
        => WaitAsync(condition, within, TimeSpan.FromMilliseconds(10));

    /// <summary>
    /// Advance a fake clock by <paramref name="step"/> at a time, letting the real continuations it releases run
    /// in between, until <paramref name="condition"/> holds -- the clock moves only as fast as the code keeps up,
    /// rather than a fixed number of steps that a slow machine falls behind.
    /// </summary>
    public static Task<bool> AdvanceUntilAsync(FakeTimeProvider clock, TimeSpan step, Func<bool> condition, TimeSpan? within = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return WaitAsync(condition, within, TimeSpan.FromMilliseconds(50), () => clock.Advance(step));
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, TimeSpan? within, TimeSpan interval, Action? advance = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        CancellationToken stop = TestContext.Current.CancellationToken;
        long started = Stopwatch.GetTimestamp();
        TimeSpan budget = within ?? Patience;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            if (condition()) return true;
            TimeSpan remaining = budget - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) return false;
            advance?.Invoke();
            await Task.Delay(remaining < interval ? remaining : interval, stop);
        }
    }
}
