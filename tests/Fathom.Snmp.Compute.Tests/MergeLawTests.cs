// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using System.Numerics.Tensors;
using CsCheck;
using Xunit;

namespace Fathom.Compute.Tests;

/// <summary>
/// <b>The laws a reduce leans on, over partitions nobody chose.</b> A cluster's partials arrive cut anywhere, in any
/// order, and are added in whatever grouping the network delivers them in. So each case cuts a series at random points
/// (empty pieces included: a node with nothing to say is the identity), shuffles the pieces, and adds them neighbour to
/// neighbour in a random grouping -- commutativity and associativity at once -- and the sum must state what one pass
/// over the whole states, to within rounding.
/// <para>
/// <b>Within rounding, of the data's own scale.</b> Floating-point addition is not associative, so the laws hold to the
/// last few bits, and the bound is stated against the series rather than the answer: a mean is off by ulps of the
/// largest value, a sum of squared deviations by ulps of n times its square. A wrong merge is off by the spread itself.
/// </para>
/// <para>
/// <b>On seeds.</b> These run unseeded, like <c>SnmpDecodeFuzzTests</c>: CsCheck prints the seed and the shrunk partition
/// on failure, and a failure it finds is pinned as a fixed case beside the split theories in the aggregate's own tests.
/// </para>
/// </summary>
public sealed class MergeLawTests
{
    /// <summary>Two series that move together, where they are cut, the order the pieces arrive in, and which neighbours add first.</summary>
    private static readonly Gen<(double[] X, double[] Y, int[] Cuts, int[] Order, int[] Grouping)> Reductions =
        from x in Gen.Double[-1e3, 1e3].Array[2, 300]
        from slope in Gen.Double[-3, 3]
        from noise in Gen.Double[-50, 50].Array[x.Length]
        from cuts in Gen.Int[0, x.Length].Array[0, 12]
        from order in Gen.Shuffle(Enumerable.Range(0, cuts.Length + 1).ToArray())
        from grouping in Gen.Int[0, 1_000].Array[cuts.Length]
        select (x, x.Select((value, i) => (slope * value) + noise[i]).ToArray(), cuts, order, grouping);

    [Fact]
    public void Moments_add_up_from_any_partition_in_any_order_and_grouping()
        => Reductions.Sample(reduction =>
        {
            FathomMoments whole = FathomMoments.Of(reduction.X);
            FathomMoments added = AddBack(reduction, piece => FathomMoments.Of(reduction.X.AsSpan(piece)));
            double scale = Scale(reduction.X);

            Assert.Equal(whole.Count, added.Count);
            Assert.Equal(whole.Min, added.Min);
            Assert.Equal(whole.Max, added.Max);
            Within(whole.Mean, added.Mean, scale);
            Within(whole.SumOfSquaredDeviations, added.SumOfSquaredDeviations, whole.Count * scale * scale);
        }, iter: 2_000);

    [Fact]
    public void Correlations_add_up_from_any_partition_in_any_order_and_grouping()
        => Reductions.Sample(reduction =>
        {
            FathomCorrelation whole = FathomCorrelation.Of(reduction.X, reduction.Y);
            FathomCorrelation added = AddBack(reduction, piece => FathomCorrelation.Of(reduction.X.AsSpan(piece), reduction.Y.AsSpan(piece)));
            double scaleX = Scale(reduction.X), scaleY = Scale(reduction.Y);

            Assert.Equal(whole.Count, added.Count);
            Within(whole.MeanX, added.MeanX, scaleX);
            Within(whole.MeanY, added.MeanY, scaleY);
            Within(whole.SumOfSquaredDeviationsX, added.SumOfSquaredDeviationsX, whole.Count * scaleX * scaleX);
            Within(whole.SumOfSquaredDeviationsY, added.SumOfSquaredDeviationsY, whole.Count * scaleY * scaleY);
            Within(whole.CoMoment, added.CoMoment, whole.Count * scaleX * scaleY);
        }, iter: 2_000);

    /// <summary>
    /// The pieces, made in the order they arrive and added neighbour to neighbour as the grouping picks: the only law
    /// this leans on is the BCL's <see cref="IAdditionOperators{TSelf, TOther, TResult}"/>, which is all a reduce knows.
    /// </summary>
    private static T AddBack<T>((double[] X, double[] Y, int[] Cuts, int[] Order, int[] Grouping) reduction, Func<Range, T> of)
        where T : IAdditionOperators<T, T, T>
    {
        int[] bounds = [0, .. reduction.Cuts.Order(), reduction.X.Length];
        List<T> pending = [.. reduction.Order.Select(piece => of(bounds[piece]..bounds[piece + 1]))];
        foreach (int pick in reduction.Grouping)
        {
            int at = pick % (pending.Count - 1);
            pending[at] += pending[at + 1];
            pending.RemoveAt(at + 1);
        }

        return Assert.Single(pending);
    }

    private static double Scale(double[] values) => Math.Abs(TensorPrimitives.MaxMagnitude<double>(values));

    private static void Within(double expected, double actual, double scale)
        => Assert.True(Math.Abs(expected - actual) <= 1e-12 * scale, $"expected {expected:R}, got {actual:R}: more than 1e-12 of {scale:R} apart");
}
