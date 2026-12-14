// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The MIB is a dictionary, in both directions.</b> Names go down — <c>ifInOctets</c> becomes an OID once,
/// where the tree is built — and names come back up, so a sample reads as <c>ifInOctets.3</c> rather than as
/// thirteen digits. Everything here is one of those two directions.
/// </summary>
public class MibTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    // ── down: a name becomes a position ────────────────────────────────────────────────────────────

    [Fact]
    public void A_name_resolves_to_its_oid()
    {
        Assert.True(Mib.TryResolve("sysDescr", out Oid oid));
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.1"), oid);
    }

    [Fact]
    public void An_unknown_name_does_not_resolve()
        => Assert.False(Mib.TryResolve("thereIsNoSuchObject", out _));

    /// <summary>
    /// <c>sysDescr.0</c> is how a scalar instance is universally written, and <c>ifInOctets.3</c> how a
    /// column of one row is. Refusing the suffix would make every caller do the arithmetic themselves.
    /// </summary>
    [Theory]
    [InlineData("sysDescr.0", "1.3.6.1.2.1.1.1.0")]
    [InlineData("ifInOctets.3", "1.3.6.1.2.1.2.2.1.10.3")]
    [InlineData("ifDescr.1.2.3", "1.3.6.1.2.1.2.2.1.2.1.2.3")]
    public void A_name_may_carry_an_instance_suffix(string name, string expected)
        => Assert.Equal(Oid.Parse(expected), Mib.Reference(name).Oid);

    /// <summary>Two modules may define the same descriptor; <c>MODULE::name</c> is how the world disambiguates.</summary>
    [Fact]
    public void A_name_may_be_qualified_by_its_module()
        => Assert.Equal(Mib.Reference("ifInOctets").Oid, Mib.Reference("IF-MIB::ifInOctets").Oid);

    /// <summary>A dotted OID needs no MIB at all — the SDK must work with none loaded.</summary>
    [Fact]
    public void A_dotted_oid_resolves_without_the_mib()
    {
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.1"), SnmpMib.Empty.Reference("1.3.6.1.4.1.9999.1").Oid);
        Assert.False(SnmpMib.Empty.Reference("sysDescr").IsResolved);
    }

    /// <summary>A resolved reference keeps the name the caller wrote — that is what makes it readable later.</summary>
    [Fact]
    public void A_resolved_reference_remembers_its_name()
    {
        SnmpObjectReference reference = Mib.Reference("ifInOctets");

        Assert.True(reference.IsResolved);
        Assert.Equal("ifInOctets", reference.Name);
    }

    // ── up: a position becomes a name ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The reverse lookup is a <b>longest prefix</b> match: nothing defines <c>…1.10.3</c>, because the
    /// instance is data, not schema. The node above it is the answer.
    /// </summary>
    [Fact]
    public void An_oid_below_a_node_finds_that_node()
        => Assert.Equal("ifInOctets", Mib.Find(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3"))?.Name);

    [Theory]
    [InlineData("1.3.6.1.2.1.1.1.0", "sysDescr.0")]
    [InlineData("1.3.6.1.2.1.2.2.1.10.3", "ifInOctets.3")]
    [InlineData("1.3.6.1.2.1.1.1", "sysDescr")]
    [InlineData("1.3.6.1.4.1.99999.7", "enterprises.99999.7")]   // no module claims it, but a branch does
    [InlineData("2.99.4", "2.99.4")]                             // nothing above it at all: dotted, plainly
    public void An_oid_reads_as_its_name_and_instance(string oid, string expected)
        => Assert.Equal(expected, Mib.Describe(Oid.Parse(oid)));

    // ── the tree ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A subtree comes back in tree order, and stops at the branch's real edge. The arc-wise rule again, at
    /// corpus scale: <c>system</c> (…2.1.1) must not spill into <c>snmp</c> (…2.1.11).
    /// </summary>
    [Fact]
    public void A_subtree_is_in_tree_order_and_stops_at_its_edge()
    {
        Oid system = Oid.Parse("1.3.6.1.2.1.1");
        MibNode[] under = [.. Mib.Subtree(system)];

        Assert.NotEmpty(under);
        Assert.All(under, n => Assert.True(n.Oid.StartsWith(system), $"{n.Name} ({n.Oid}) is not under system"));
        Assert.Contains(under, n => n.Name == "sysDescr");
        Assert.DoesNotContain(under, n => n.Name == "snmpInPkts");            // 1.3.6.1.2.1.11.1
        Assert.Equal([.. under.OrderBy(n => n.Oid)], under);
    }

    [Fact]
    public void The_embedded_corpus_carries_the_standard_mibs()
    {
        Assert.True(Mib.Count > 5000, $"only {Mib.Count} nodes loaded");
        Assert.Equal(SmiType.Counter32, Mib.Find(Oid.Parse("1.3.6.1.2.1.2.2.1.10"))?.Syntax);
        Assert.Equal(SmiAccess.ReadOnly, Mib.Find(Oid.Parse("1.3.6.1.2.1.1.1"))?.Access);
        Assert.Equal(MibNodeKind.Table, Mib.Find(Oid.Parse("1.3.6.1.2.1.2.2"))?.Kind);
    }

    /// <summary>An empty MIB is a MIB, not a null — so nothing downstream ever branches on "is there one".</summary>
    [Fact]
    public void An_empty_mib_answers_everything_without_throwing()
    {
        Assert.Empty(SnmpMib.Empty);
        Assert.Null(SnmpMib.Empty.Find(Oid.Parse("1.3.6.1.2.1.1.1")));
        Assert.Equal("1.3.6.1.2.1.1.1", SnmpMib.Empty.Describe(Oid.Parse("1.3.6.1.2.1.1.1")));
        Assert.Empty(SnmpMib.Empty.Subtree(Oid.Parse("1.3.6.1")));
    }

    /// <summary>
    /// A MIB the deployment supplies is the same object as the embedded one — vendor modules are not a
    /// second mechanism. Composition is a set union, because a MIB <i>is</i> its nodes.
    /// </summary>
    [Fact]
    public void A_vendor_module_composes_with_the_standard_corpus()
    {
        SnmpMib combined = Mib.With([
            new MibNode { Name = "acmeFanRpm", Oid = Oid.Parse("1.3.6.1.4.1.9999.1.1"), Module = "ACME-MIB" }]);

        Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.1.1"), combined.Reference("acmeFanRpm").Oid);
        Assert.True(combined.TryResolve("sysDescr", out _));                 // and the standard corpus survives
        Assert.Equal("acmeFanRpm.7", combined.Describe(Oid.Parse("1.3.6.1.4.1.9999.1.1.7")));
    }
}
