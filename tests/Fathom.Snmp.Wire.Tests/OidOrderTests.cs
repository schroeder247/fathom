// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>Lexicographic order is what makes GETNEXT a traversal.</b> An agent answers "the next object after
/// this one", and every walk, every table shape and every view boundary is that ordering applied. It is not
/// numeric order on a string, and it is not order by depth: it compares arc by arc, and a prefix sorts
/// before anything it is a prefix of (RFC 3416 §4.2.2, RFC 2578 §3.5).
/// <para>
/// Found undefended by mutation: replacing the arc-by-arc comparison with a comparison of arc <i>counts</i>
/// left the whole suite green. The reason it survived is worth stating — the agent test that checks walk
/// order asserts <c>seen</c> equals <c>seen.Order()</c>, and <c>Order()</c> sorts with the very comparer
/// under test. Both sides of that oracle move together, so no mutation of the comparer can fail it.
/// </para>
/// <para>Defect id H19 (September 2026 review).</para>
/// </summary>
public class OidOrderTests
{
    private static int Compare(string left, string right) => Math.Sign(Oid.Parse(left).CompareTo(Oid.Parse(right)));

    /// <summary>
    /// Orderings that are true of SNMP regardless of how Fathom computes them. Each pair is written so the
    /// left OID comes first in a walk.
    /// </summary>
    [Theory]
    // A prefix comes before anything it prefixes -- the rule that makes a subtree walk terminate.
    [InlineData("1.3.6.1", "1.3.6.1.1")]
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1.1.1.0")]
    // Arc by arc, at the first arc that differs.
    [InlineData("1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.2.0")]
    [InlineData("1.3.6.1.2.1.2", "1.3.6.1.2.2")]
    // Arcs are numbers, not text: 9 comes before 10.
    [InlineData("1.3.6.1.2.1.9", "1.3.6.1.2.1.10")]
    [InlineData("1.3.6.1.2.1.2.2.1.2", "1.3.6.1.2.1.2.2.1.10")]
    // A shorter OID can still come LAST, when it differs earlier on a larger arc. This is the case a
    // comparison by depth gets exactly backwards, and the one a walk of a wide table hits constantly.
    [InlineData("1.3.6.1.2.1.1.9.0", "1.3.6.1.2.2")]
    [InlineData("1.3.6.1.2.1.2.2.1.1.1", "1.3.6.1.2.1.3")]
    // Full-width arcs sort by value, not by encoded length.
    [InlineData("1.3.6.1.4.1.9", "1.3.6.1.4.1.4294967295")]
    public void The_left_oid_comes_first(string first, string second)
    {
        Assert.Equal(-1, Compare(first, second));
        Assert.Equal(1, Compare(second, first));        // and the order is antisymmetric
    }

    [Fact]
    public void An_oid_equals_itself()
    {
        Assert.Equal(0, Compare("1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.1.0"));
    }

    /// <summary>
    /// A walk's whole contract in one assertion: sorting the system group must produce the order an agent
    /// answers it in. The expected sequence is written out by hand rather than computed, so it cannot move
    /// when the comparer does.
    /// </summary>
    [Fact]
    public void The_system_group_sorts_into_the_order_a_walk_returns_it()
    {
        string[] shuffled =
        [
            "1.3.6.1.2.1.1.10.0",   // a two-digit arc, to catch text ordering
            "1.3.6.1.2.1.1.2.0",
            "1.3.6.1.2.1.1.1.0",
            "1.3.6.1.2.1.1",        // the group itself: a prefix, so first
            "1.3.6.1.2.1.1.9.0",
        ];
        string[] expected =
        [
            "1.3.6.1.2.1.1",
            "1.3.6.1.2.1.1.1.0",
            "1.3.6.1.2.1.1.2.0",
            "1.3.6.1.2.1.1.9.0",
            "1.3.6.1.2.1.1.10.0",
        ];

        Oid[] sorted = [.. shuffled.Select(Oid.Parse).Order()];

        Assert.Equal(expected, sorted.Select(o => o.ToString()));
    }
}
