// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

// Eventually is linked into every suite. Exercise its contract once, without timing the scheduler.
public sealed class EventuallyTests
{
    [Fact]
    public async Task An_expired_wait_does_not_consume_a_second_observation()
    {
        var observations = new Queue<bool>([false, true]);

        Assert.False(await Eventually.TrueAsync(observations.Dequeue, TimeSpan.Zero));
        Assert.True(Assert.Single(observations));
    }

    [Fact]
    public async Task A_ready_condition_does_not_move_the_fake_clock()
    {
        var clock = new FakeTimeProvider();
        DateTimeOffset start = clock.GetUtcNow();

        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(1), () => clock.GetUtcNow() >= start, TimeSpan.Zero));
        Assert.Equal(start, clock.GetUtcNow());
    }
}
