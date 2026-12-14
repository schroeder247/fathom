// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Numerics.Tensors;

namespace Fathom;

/// <summary>
/// <b>A series' count, mean, spread and extremes, as a value that adds.</b> Two partials -- two nodes, two partitions,
/// two windows -- combine with <c>+</c> into what one pass over both would have said, in any grouping and any order
/// (docs/SERVER-DESIGN.md §8).
/// </summary>
/// <remarks>
/// <para>
/// The spread is carried as the sum of squared deviations from the mean, never as a raw sum of squares. The textbook
/// one-pass variance, Σx² − n·mean², cancels away every digit at the magnitudes SNMP counters live at: for four values
/// one apart near 10⁹ it returns 0 (measured; this type's tests pin it at 10⁹, 4×10⁹ and 10¹²). Within a series the
/// spread comes from <see cref="TensorPrimitives.StdDev{T}(ReadOnlySpan{T})"/>, the population deviation, which stays
/// exact there; across partials it combines by the pairwise update of Chan, Golub and LeVeque (1979), which does too.
/// </para>
/// </remarks>
/// <param name="Count">How many values.</param>
/// <param name="Mean">Their mean; 0 when there are none.</param>
/// <param name="SumOfSquaredDeviations">Σ(x − mean)².</param>
/// <param name="Min">The smallest value; +∞ when there are none.</param>
/// <param name="Max">The largest value; −∞ when there are none.</param>
public readonly record struct FathomMoments(long Count, double Mean, double SumOfSquaredDeviations, double Min, double Max)
    : IFathomAggregate<FathomMoments, FathomStatistics>
{
    /// <summary>No values: the identity of <c>+</c>.</summary>
    public static FathomMoments AdditiveIdentity { get; } = new(0, 0, 0, double.PositiveInfinity, double.NegativeInfinity);

    /// <summary>The moments of one series.</summary>
    /// <param name="values">The series.</param>
    public static FathomMoments Of(ReadOnlySpan<double> values)
    {
        if (values.IsEmpty) return AdditiveIdentity;
        double deviation = TensorPrimitives.StdDev(values);
        return new(values.Length, TensorPrimitives.Average(values), deviation * deviation * values.Length, TensorPrimitives.Min(values), TensorPrimitives.Max(values));
    }

    /// <summary>Two partials, combined into what one pass over both would have said.</summary>
    /// <param name="left">One partial.</param>
    /// <param name="right">The other.</param>
    public static FathomMoments operator +(FathomMoments left, FathomMoments right)
    {
        if (left.Count == 0) return right;
        if (right.Count == 0) return left;
        long count = left.Count + right.Count;
        double delta = right.Mean - left.Mean;
        double share = (double)right.Count / count;
        return new(count,
            left.Mean + (delta * share),
            left.SumOfSquaredDeviations + right.SumOfSquaredDeviations + (delta * delta * left.Count * share),
            Math.Min(left.Min, right.Min),
            Math.Max(left.Max, right.Max));
    }

    // CA2225 named alternate: the operator has a method a language without operators can call.
    /// <summary>Two partials, combined: the named form of <c>+</c>.</summary>
    /// <param name="left">One partial.</param>
    /// <param name="right">The other.</param>
    public static FathomMoments Add(FathomMoments left, FathomMoments right) => left + right;

    /// <inheritdoc/>
    public FathomStatistics Result => Count == 0
        ? FathomStatistics.Empty
        : new(Count, Mean, SumOfSquaredDeviations / Count, Count > 1 ? SumOfSquaredDeviations / (Count - 1) : double.NaN, Min, Max);
}
