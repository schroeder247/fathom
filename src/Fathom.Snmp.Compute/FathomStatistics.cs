// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>What a series' <see cref="FathomMoments"/> say: how many values, where they sit, how far they spread.</summary>
/// <param name="Count">How many values.</param>
/// <param name="Mean">Their mean; NaN when there are none.</param>
/// <param name="Variance">The population variance, Σ(x − mean)² / n -- the square of <c>TensorPrimitives.StdDev</c>; NaN when there are none.</param>
/// <param name="SampleVariance">The sample variance, Σ(x − mean)² / (n − 1); NaN for fewer than two values.</param>
/// <param name="Min">The smallest value; NaN when there are none.</param>
/// <param name="Max">The largest value; NaN when there are none.</param>
public readonly record struct FathomStatistics(long Count, double Mean, double Variance, double SampleVariance, double Min, double Max)
{
    /// <summary>No values: every statistic but the count is NaN.</summary>
    public static FathomStatistics Empty { get; } = new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);

    /// <summary>The population standard deviation, √<see cref="Variance"/>.</summary>
    public double StandardDeviation => Math.Sqrt(Variance);
}
