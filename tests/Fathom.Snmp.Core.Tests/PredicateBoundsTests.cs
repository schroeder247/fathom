// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The author of a predicate does not choose how deep the parser goes.</b> Predicate text arrives from a query
/// string, a configuration file and a policy; the parser descends once per bracket, and a stack that overflows
/// cannot be caught. Text too long or too deeply nested is refused before it is parsed (design review CFG-S05).
/// </summary>
public sealed class PredicateBoundsTests
{
    [Fact]
    public void A_predicate_nested_deeper_than_the_bound_is_refused_unparsed()
    {
        string within = new string('(', FathomPredicates.MaxTextDepth) + "Value > 1" + new string(')', FathomPredicates.MaxTextDepth);
        string over = "(" + within + ")";

        Assert.NotNull(FathomPredicates.Parse(within));
        ArgumentException refused = Assert.Throws<ArgumentException>(() => FathomPredicates.Parse(over));

        Assert.Contains("nests its brackets 33 deep", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_predicate_or_projection_longer_than_the_bound_is_refused_unparsed()
    {
        string over = "Value > 1" + string.Concat(Enumerable.Repeat(" && Value > 1", 200));

        Assert.True(over.Length > FathomPredicates.MaxTextLength);
        Assert.Contains("characters", Assert.Throws<ArgumentException>(() => FathomPredicates.Parse(over)).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => FathomPredicates.Project(new string('x', FathomPredicates.MaxTextLength + 1)));
    }
}
