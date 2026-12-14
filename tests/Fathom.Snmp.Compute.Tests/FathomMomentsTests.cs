// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Compute.Tests;

/// <summary>
/// <b>Moments are a value that adds.</b> Whatever the grouping -- two nodes, two partitions, two windows -- the
/// partials combine into what one pass over everything would have said; and at the magnitudes SNMP counters live at,
/// the spread survives.
/// </summary>
public sealed class FathomMomentsTests
{
    private static readonly double[] Series = [3, 7, 7, 19, 24, 1, 1e3, 42, 5.5, 8];

    [Fact]
    public void A_series_states_its_count_mean_spread_and_extremes()
    {
        FathomStatistics statistics = FathomMoments.Of([1, 2, 3, 4]).Result;

        Assert.Equal(4, statistics.Count);
        Assert.Equal(2.5, statistics.Mean, 1e-12);
        Assert.Equal(1.25, statistics.Variance, 1e-12);                 // the population variance, as TensorPrimitives.StdDev
        Assert.Equal(5.0 / 3.0, statistics.SampleVariance, 1e-12);
        Assert.Equal(Math.Sqrt(1.25), statistics.StandardDeviation, 1e-12);
        Assert.Equal(1, statistics.Min);
        Assert.Equal(4, statistics.Max);
    }

    [Fact]
    public void No_values_are_the_identity_and_state_nothing()
    {
        FathomMoments none = FathomMoments.Of([]);

        Assert.Equal(FathomMoments.AdditiveIdentity, none);
        Assert.Equal(0, none.Result.Count);
        Assert.True(double.IsNaN(none.Result.Mean));
        Assert.True(double.IsNaN(none.Result.Variance));
        Assert.True(double.IsNaN(none.Result.Min));
    }

    [Fact]
    public void One_value_has_no_sample_variance()
    {
        FathomStatistics statistics = FathomMoments.Of([42]).Result;

        Assert.Equal(0, statistics.Variance);
        Assert.True(double.IsNaN(statistics.SampleVariance));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(10)]
    public void Two_partials_add_to_the_whole(int split)
    {
        FathomMoments whole = FathomMoments.Of(Series);

        FathomMoments added = FathomMoments.Of(Series.AsSpan(0, split)) + FathomMoments.Of(Series.AsSpan(split));

        Close(whole.Result, added.Result);
    }

    [Fact]
    public void Adding_is_associative_and_commutative()
    {
        FathomMoments a = FathomMoments.Of(Series.AsSpan(0, 3)), b = FathomMoments.Of(Series.AsSpan(3, 4)), c = FathomMoments.Of(Series.AsSpan(7));

        Close((a + b + c).Result, (a + (b + c)).Result);
        Close((a + b).Result, (b + a).Result);
        Close(FathomMoments.Of(Series).Result, new[] { c, a, b }.Aggregate(FathomMoments.AdditiveIdentity, (sum, next) => sum + next).Result);
    }

    [Fact]
    public void The_identity_changes_nothing()
    {
        FathomMoments some = FathomMoments.Of(Series);

        Assert.Equal(some, some + FathomMoments.AdditiveIdentity);
        Assert.Equal(some, FathomMoments.AdditiveIdentity + some);
    }

    /// <summary>
    /// The textbook one-pass variance, Σx² − n·mean², returns 0 for these: every digit of the spread cancels. A
    /// Counter32 near its wrap is about 4×10⁹, and a Counter64 is anything.
    /// </summary>
    [Theory]
    [InlineData(1e9)]
    [InlineData(4e9)]
    [InlineData(1e12)]
    public void A_large_offset_keeps_its_spread(double offset)
    {
        FathomStatistics statistics = FathomMoments.Of([offset + 1, offset + 2, offset + 3, offset + 4]).Result;

        Assert.Equal(1.25, statistics.Variance, 1e-6);
    }

    /// <summary>Partials far apart -- one near 0, one near 10⁹ -- still add to the whole, and still keep their spread.</summary>
    [Fact]
    public void Partials_far_apart_still_add_to_the_whole()
    {
        double[] near = [1, 2, 3, 4], far = [1e9 + 1, 1e9 + 2, 1e9 + 3, 1e9 + 4];

        Close(FathomMoments.Of([.. near, .. far]).Result, (FathomMoments.Of(near) + FathomMoments.Of(far)).Result);
        Assert.Equal(1.25, (FathomMoments.Of(far) + FathomMoments.Of([])).Result.Variance, 1e-6);
    }

    private static void Close(FathomStatistics expected, FathomStatistics actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        Near(expected.Mean, actual.Mean);
        Near(expected.Variance, actual.Variance);
        Near(expected.Min, actual.Min);
        Near(expected.Max, actual.Max);
    }

    private static void Near(double expected, double actual)
        => Assert.True(Math.Abs(expected - actual) <= 1e-12 * Math.Max(1, Math.Abs(expected)), $"expected {expected:R}, got {actual:R}");
}
