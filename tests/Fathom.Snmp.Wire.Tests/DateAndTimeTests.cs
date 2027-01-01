// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

[Trait("Regression", "Standards")]
public sealed class DateAndTimeTests
{
    [Fact]
    public void TryParse_reports_a_date_outside_the_CLR_range_without_throwing()
        => Assert.False(DateAndTime.TryParse([0x27, 0x10, 1, 1, 0, 0, 0, 0], out _));

    [Fact]
    public void TryParse_reports_a_UTC_instant_before_year_one_without_throwing()
        => Assert.False(DateAndTime.TryParse([0, 1, 1, 1, 0, 0, 0, 0, (byte)'+', 1, 0], out _));

    [Fact]
    public void TryParse_reports_a_UTC_instant_beyond_year_9999_without_throwing()
        => Assert.False(DateAndTime.TryParse([0x27, 0x0F, 12, 31, 23, 59, 59, 9, (byte)'-', 0, 1], out _));

    [Theory]
    [InlineData("00010101010000002B0100", 1, 0, 60)]
    [InlineData("270F0C1F163B3B092D0100", 9999, 23, -60)]
    public void An_offset_at_the_edge_of_the_UTC_range_is_representable(string hex, int year, int utcHour, int offsetMinutes)
    {
        Assert.True(DateAndTime.TryParse(Convert.FromHexString(hex), out DateTimeOffset value));
        Assert.Equal(year, value.UtcDateTime.Year);
        Assert.Equal(utcHour, value.UtcDateTime.Hour);
        Assert.Equal(TimeSpan.FromMinutes(offsetMinutes), value.Offset);
    }
}
