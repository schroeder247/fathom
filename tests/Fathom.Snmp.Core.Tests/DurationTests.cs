// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>One rule for what <c>5m</c> means</b>, because the shell, a file and a directory all take durations
/// from people and all have to agree. <see cref="FathomDuration"/> had no test of its own; it was exercised
/// only through the things that call it, which is how the silence below survived.
/// </summary>
public sealed class DurationTests
{
    [Theory]
    [InlineData("30s", "00:00:30")]
    [InlineData("5m", "00:05:00")]
    [InlineData("1h", "01:00:00")]
    [InlineData("2d", "2.00:00:00")]
    [InlineData("0.5h", "00:30:00")]
    [InlineData("500ms", "00:00:00.5000000")]     // L6: a timeout under a second is written in milliseconds
    [InlineData("1500ms", "00:00:01.5000000")]
    [InlineData("00:00:30", "00:00:30")]          // the binder's own spelling passes through
    public void A_duration_written_with_a_unit_is_what_the_binder_reads(string written, string normalized)
        => Assert.Equal(normalized, FathomDuration.Normalized(written));

    /// <summary>Nothing written means nothing said, which is what lets the level above keep speaking.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_written_is_nothing_said(string? written)
        => Assert.Null(FathomDuration.Normalized(written));

    /// <summary>
    /// <b>A value that is present and unreadable is not "nothing said".</b> It comes back as written, so the
    /// binder refuses it and names the key — the same answer a mistyped <c>Version</c> has always got.
    /// </summary>
    /// <remarks>
    /// This returned <see langword="null"/> for anything unparseable, which every caller reads as "no value":
    /// a directory entry or a file saying <c>Interval: 30sec</c> silently kept whatever the level above said,
    /// and the estate polled at a cadence nobody had written. Found by feeding hostile values to the
    /// directory reader and noticing that a bad version was loud where a bad interval was silent.
    /// </remarks>
    [Theory]
    [InlineData("banana")]
    [InlineData("30sec")]                          // the plausible typo, and the reason this matters
    [InlineData("-5m")]
    [InlineData("0s")]                             // a duration must be positive; zero is not a poll interval
    [InlineData("5x")]
    [InlineData("0ms")]
    [InlineData("ms")]
    public void A_value_that_is_not_a_duration_survives_to_be_refused_by_name(string written)
    {
        Assert.Equal(written, FathomDuration.Normalized(written));
        Assert.Null(FathomDuration.TryParse(written));      // and it is still not a duration
    }

    /// <summary>
    /// A number no <see cref="TimeSpan"/> holds is no duration, on every face: refused as other text is, where
    /// <see cref="TimeSpan.FromDays(double)"/> and its kin throw. A command line's <c>--uptime 1e300</c> crashed with
    /// a stack trace, and a file's <c>Interval: 99999999999d</c> with an overflow that named no key.
    /// </summary>
    [Fact]
    public void A_duration_too_long_for_a_time_span_is_none_and_never_throws()
    {
        Assert.Null(FathomDuration.TryParse("99999999999d"));
        Assert.Null(FathomDuration.TryParse("1e300s"));
        Assert.Null(FathomDuration.FromSeconds(1e300));
        Assert.Null(FathomDuration.FromSeconds(double.PositiveInfinity));
        Assert.Null(FathomDuration.FromSeconds(double.NaN));
        Assert.Equal(TimeSpan.FromSeconds(30), FathomDuration.FromSeconds(30));
        Assert.Equal(TimeSpan.FromDays(3), FathomDuration.TryParse("3d"));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection([
                KeyValuePair.Create("Environments:lab:Interval", (string?)"99999999999d"),
                KeyValuePair.Create("Environments:lab:Targets:0:Address", (string?)"10.0.0.1")]).Build()));
        Assert.Contains("Interval", refused.Message, StringComparison.Ordinal);
    }
}
