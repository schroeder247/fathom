// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// Not assertions about Fathom — assertions about the clock, written to settle a question the poll's
/// offset test kept losing. Two guesses about why an offset target never polled were both wrong; these
/// isolate the primitive so the next person does not guess a third time.
/// </summary>
public class ClockProbeTests
{
    private static async Task Settle() { for (int i = 0; i < 20; i++) await Task.Yield(); await Task.Delay(20); }

    [Fact]
    public async Task A_delay_on_the_fake_clock_completes_when_it_is_advanced()
    {
        var clock = new FakeTimeProvider();
        Task delay = Task.Delay(TimeSpan.FromSeconds(30), clock);

        clock.Advance(TimeSpan.FromSeconds(30));
        await Settle();

        Assert.True(delay.IsCompleted, "Task.Delay on a FakeTimeProvider should complete when advanced past it");
    }

    /// <summary>
    /// The question that matters for the offset: a timer created <b>after</b> a delay has resolved. If its
    /// first tick needs the clock to move again after creation, then any test that advances once and expects
    /// a tick is testing its own ordering rather than the code.
    /// </summary>
    [Fact]
    public async Task A_timer_created_after_a_delay_ticks_on_a_later_advance()
    {
        var clock = new FakeTimeProvider();
        var ticked = new TaskCompletionSource();

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), clock);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), clock);
            if (await timer.WaitForNextTickAsync()) ticked.TrySetResult();
        });

        await Settle();
        clock.Advance(TimeSpan.FromSeconds(30));      // resolves the delay; the timer does not exist yet
        await Settle();
        Assert.False(ticked.Task.IsCompleted, "the timer cannot have ticked before it was created");

        clock.Advance(TimeSpan.FromSeconds(10));      // now it exists, and this is its first interval
        await Settle();

        Assert.True(ticked.Task.IsCompleted, "a timer created after a delay ticks on the NEXT advance");
    }
}
