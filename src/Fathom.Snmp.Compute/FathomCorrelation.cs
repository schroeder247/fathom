// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Numerics.Tensors;

namespace Fathom;

/// <summary>
/// <b>How two series move together, as a value that adds.</b> Partials over any split of the pairs combine with
/// <c>+</c> into the correlation of all of them (docs/SERVER-DESIGN.md §8: historically over the rollups, live along a
/// topology edge).
/// </summary>
/// <remarks>
/// <para>
/// Carried as centred co-moments -- each mean, each sum of squared deviations, and Σ(x − x̄)(y − ȳ) -- never as the
/// raw sums n, Σx, Σy, Σxy, Σx², Σy². Pearson's r from raw sums is the one-pass variance twice over: at counter
/// magnitudes the differences cancel to nothing and r comes out as noise (this type's tests pin r at 10⁹, 4×10⁹ and
/// 10¹²). Within a series the deviations are computed exactly with <see cref="TensorPrimitives"/>; across partials the
/// co-moments combine by the pairwise update of Chan, Golub and LeVeque (1979), extended to the co-moment.
/// </para>
/// </remarks>
/// <param name="Count">How many pairs.</param>
/// <param name="MeanX">The first series' mean.</param>
/// <param name="MeanY">The second series' mean.</param>
/// <param name="SumOfSquaredDeviationsX">Σ(x − x̄)².</param>
/// <param name="SumOfSquaredDeviationsY">Σ(y − ȳ)².</param>
/// <param name="CoMoment">Σ(x − x̄)(y − ȳ).</param>
public readonly record struct FathomCorrelation(long Count, double MeanX, double MeanY, double SumOfSquaredDeviationsX, double SumOfSquaredDeviationsY, double CoMoment)
    : IFathomAggregate<FathomCorrelation, double>
{
    /// <summary>No pairs: the identity of <c>+</c>.</summary>
    public static FathomCorrelation AdditiveIdentity { get; }

    /// <summary>The correlation of two series, paired value by value.</summary>
    /// <param name="x">The first series.</param>
    /// <param name="y">The second, as long as the first.</param>
    /// <exception cref="ArgumentException">The series differ in length.</exception>
    public static FathomCorrelation Of(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        if (x.Length != y.Length) throw new ArgumentException($"the series differ in length ({x.Length} and {y.Length}); a correlation pairs one value of each", nameof(y));
        if (x.IsEmpty) return AdditiveIdentity;
        int n = x.Length;
        double meanX = TensorPrimitives.Average(x), meanY = TensorPrimitives.Average(y);
        // The co-moment needs the deviations themselves; TensorPrimitives has no covariance kernel to hand them over.
        double[] deviations = ArrayPool<double>.Shared.Rent(2 * n);
        try
        {
            Span<double> dx = deviations.AsSpan(0, n), dy = deviations.AsSpan(n, n);
            TensorPrimitives.Subtract(x, meanX, dx);
            TensorPrimitives.Subtract(y, meanY, dy);
            return new(n, meanX, meanY, TensorPrimitives.SumOfSquares<double>(dx), TensorPrimitives.SumOfSquares<double>(dy), TensorPrimitives.Dot<double>(dx, dy));
        }
        finally
        {
            ArrayPool<double>.Shared.Return(deviations);
        }
    }

    /// <summary>Two partials, combined into what one pass over all the pairs would have said.</summary>
    /// <param name="left">One partial.</param>
    /// <param name="right">The other.</param>
    public static FathomCorrelation operator +(FathomCorrelation left, FathomCorrelation right)
    {
        if (left.Count == 0) return right;
        if (right.Count == 0) return left;
        long count = left.Count + right.Count;
        double share = (double)right.Count / count;
        double deltaX = right.MeanX - left.MeanX, deltaY = right.MeanY - left.MeanY;
        double weight = left.Count * share;
        return new(count,
            left.MeanX + (deltaX * share),
            left.MeanY + (deltaY * share),
            left.SumOfSquaredDeviationsX + right.SumOfSquaredDeviationsX + (deltaX * deltaX * weight),
            left.SumOfSquaredDeviationsY + right.SumOfSquaredDeviationsY + (deltaY * deltaY * weight),
            left.CoMoment + right.CoMoment + (deltaX * deltaY * weight));
    }

    // CA2225 named alternate: the operator has a method a language without operators can call.
    /// <summary>Two partials, combined: the named form of <c>+</c>.</summary>
    /// <param name="left">One partial.</param>
    /// <param name="right">The other.</param>
    public static FathomCorrelation Add(FathomCorrelation left, FathomCorrelation right) => left + right;

    /// <summary>The population covariance, Σ(x − x̄)(y − ȳ) / n; NaN with no pairs.</summary>
    public double Covariance => Count == 0 ? double.NaN : CoMoment / Count;

    /// <summary>Pearson's correlation coefficient, from −1 to 1; NaN when either series is constant or there are no pairs.</summary>
    public double Result => Math.Clamp(CoMoment / Math.Sqrt(SumOfSquaredDeviationsX * SumOfSquaredDeviationsY), -1, 1);
}
