// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Compute.Tests;

/// <summary>
/// <b>How two series move together, as a value that adds.</b> Partials over any split of the pairs combine into the
/// correlation of all of them, and two counters a billion high correlate as exactly as two near zero.
/// </summary>
public sealed class FathomCorrelationTests
{
    // The textbook pair: deviations (-2,-1,0,1,2) and (-2,0,1,0,1), so Σdxdy = 6, Σdx² = 10, Σdy² = 6 and r = 6/√60.
    private static readonly double[] X = [1, 2, 3, 4, 5], Y = [2, 4, 5, 4, 5];
    private static readonly double R = 6 / Math.Sqrt(60);

    [Fact]
    public void Two_series_state_their_correlation_and_covariance()
    {
        FathomCorrelation correlation = FathomCorrelation.Of(X, Y);

        Assert.Equal(5, correlation.Count);
        Assert.Equal(R, correlation.Result, 1e-12);
        Assert.Equal(6.0 / 5, correlation.Covariance, 1e-12);          // population, Σ(x−x̄)(y−ȳ)/n
    }

    [Fact]
    public void A_line_correlates_perfectly_either_way()
    {
        Assert.Equal(1, FathomCorrelation.Of(X, [.. X.Select(x => (2 * x) + 1)]).Result, 1e-12);
        Assert.Equal(-1, FathomCorrelation.Of(X, [.. X.Select(x => -3 * x)]).Result, 1e-12);
    }

    [Fact]
    public void A_constant_series_has_no_correlation()
        => Assert.True(double.IsNaN(FathomCorrelation.Of(X, [7, 7, 7, 7, 7]).Result));

    [Fact]
    public void No_pairs_are_the_identity_and_state_nothing()
    {
        FathomCorrelation none = FathomCorrelation.Of([], []);

        Assert.Equal(FathomCorrelation.AdditiveIdentity, none);
        Assert.True(double.IsNaN(none.Result));
        Assert.True(double.IsNaN(none.Covariance));
    }

    [Fact]
    public void Series_of_different_lengths_are_refused()
        => Assert.Throws<ArgumentException>(() => FathomCorrelation.Of(X, [1, 2]));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    public void Two_partials_add_to_the_whole(int split)
    {
        FathomCorrelation added = FathomCorrelation.Of(X.AsSpan(0, split), Y.AsSpan(0, split)) + FathomCorrelation.Of(X.AsSpan(split), Y.AsSpan(split));

        Assert.Equal(R, added.Result, 1e-12);
        Assert.Equal(6.0 / 5, added.Covariance, 1e-12);
    }

    [Fact]
    public void The_identity_changes_nothing()
    {
        FathomCorrelation some = FathomCorrelation.Of(X, Y);

        Assert.Equal(some, some + FathomCorrelation.AdditiveIdentity);
        Assert.Equal(some, FathomCorrelation.AdditiveIdentity + some);
    }

    /// <summary>
    /// The raw-sums form (n, Σx, Σy, Σxy, Σx², Σy²) cancels to nothing here, as the one-pass variance does: two
    /// counters a billion high are where an NMS correlates.
    /// </summary>
    [Theory]
    [InlineData(1e9)]
    [InlineData(4e9)]
    [InlineData(1e12)]
    public void A_large_offset_keeps_its_correlation(double offset)
    {
        FathomCorrelation shifted = FathomCorrelation.Of([.. X.Select(x => x + offset)], [.. Y.Select(y => y + offset)]);

        Assert.Equal(R, shifted.Result, 1e-9);
    }

    [Fact]
    public void Partials_far_apart_still_add_to_the_whole()
    {
        double[] x = [.. X, .. X.Select(v => v + 1e9)], y = [.. Y, .. Y.Select(v => v + 1e9)];

        FathomCorrelation added = FathomCorrelation.Of(x.AsSpan(0, 5), y.AsSpan(0, 5)) + FathomCorrelation.Of(x.AsSpan(5), y.AsSpan(5));

        Assert.Equal(FathomCorrelation.Of(x, y).Result, added.Result, 1e-12);
    }
}
