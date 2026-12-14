// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
    [Fact]
    public async Task A_delay_on_the_fake_clock_completes_when_it_is_advanced()
    {
        var clock = new FakeTimeProvider();
        Task delay = Task.Delay(TimeSpan.FromSeconds(30), clock);

        clock.Advance(TimeSpan.FromSeconds(30));

        await delay.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);   // completes, or the wait says it did not
    }

    /// <summary>
    /// The question that matters for the offset: a timer created <b>after</b> a delay has resolved. If its
    /// first tick needs the clock to move again after creation, then any test that advances once and expects
    /// a tick is testing its own ordering rather than the code.
    /// </summary>
    /// <remarks>
    /// Each step waits on what it needs rather than on a sleep: the delay is registered on this thread before
    /// the clock moves, and the timer says when it exists. The earlier form slept 20 ms and assumed the
    /// continuation had run, which a loaded runner disproved one night in five (the Repeat workflow, Ubuntu).
    /// </remarks>
    [Fact]
    public async Task A_timer_created_after_a_delay_ticks_on_a_later_advance()
    {
        var clock = new FakeTimeProvider();
        var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ticked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task delay = Task.Delay(TimeSpan.FromSeconds(30), clock);       // registered here, so the advance below cannot outrun it

        Task probe = Task.Run(async () =>
        {
            await delay;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), clock);
            created.SetResult();
            if (await timer.WaitForNextTickAsync()) ticked.TrySetResult();
        }, TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromSeconds(30));      // resolves the delay; the timer does not exist yet
        await created.Task.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);
        Assert.False(ticked.Task.IsCompleted, "the timer cannot have ticked before its first interval");

        clock.Advance(TimeSpan.FromSeconds(10));      // now it exists, and this is its first interval

        await ticked.Task.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);   // a timer created after a delay ticks on the NEXT advance
        await probe;
    }
}
