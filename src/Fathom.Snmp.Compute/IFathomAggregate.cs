// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Numerics;

namespace Fathom;

/// <summary>
/// <b>A partial aggregate: a value that adds.</b> Two partials -- from two nodes, two partitions, two windows --
/// combine with <c>+</c>, and <see cref="IAdditiveIdentity{TSelf, TResult}.AdditiveIdentity"/> is the partial of
/// nothing; the associativity a reduce needs is stated in the BCL's generic math, so a reduce is
/// <c>partials.Aggregate(T.AdditiveIdentity, (a, b) =&gt; a + b).Result</c> wherever it runs.
/// </summary>
/// <remarks>
/// How a partial is first made is the aggregate's own: <see cref="FathomMoments.Of"/> reads one series,
/// <see cref="FathomCorrelation.Of"/> reads two. The contract is only what every reduce shares -- the monoid, and what
/// the values seen so far say.
/// </remarks>
/// <typeparam name="TSelf">The aggregate itself.</typeparam>
/// <typeparam name="TResult">What it says once the values are in.</typeparam>
public interface IFathomAggregate<TSelf, TResult> : IAdditionOperators<TSelf, TSelf, TSelf>, IAdditiveIdentity<TSelf, TSelf>
    where TSelf : IFathomAggregate<TSelf, TResult>
{
    /// <summary>What the values seen so far say.</summary>
    TResult Result { get; }
}
