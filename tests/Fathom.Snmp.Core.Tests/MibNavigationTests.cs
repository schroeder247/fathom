// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The MIB is a tree you can walk, and every rung is its collection.</b> A subtree enumerates its nodes,
/// indexes them by descriptor, and narrows into another subtree — so LINQ runs over the schema the same way
/// it runs over everything else.
/// </summary>
/// <remarks>
/// <c>Subtree</c> is the OID axis's own verb and it is not <c>Where</c>. A tree narrowed by an arbitrary
/// predicate has no single root and no contiguity; a subtree is a contiguous slice of preorder, which is the
/// one narrowing the wire itself can evaluate — walks, VACM views and subtree confinement are all prefix
/// based. An agent can walk a subtree; it cannot <c>Where</c>.
/// </remarks>
public class MibNavigationTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    // ── a subtree is its nodes ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_subtree_is_the_collection_of_what_is_beneath_it()
    {
        MibSubtree system = Mib.Subtree("system");

        Assert.Equal("system", system.Node?.Name);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1"), system.Root);
        Assert.Contains(system, node => node.Name == "sysDescr");
        Assert.DoesNotContain(system, node => node.Name == "snmpInPkts");     // 1.3.6.1.2.1.11, a sibling
        Assert.True(system.Count > 5);
    }

    [Fact]
    public void A_subtree_indexes_its_objects_by_descriptor()
    {
        MibSubtree system = Mib.Subtree("system");

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5"), system["sysName"].Oid);
        Assert.Throws<KeyNotFoundException>(() => system["ifInOctets"]);      // real, but not under system
    }

    /// <summary>Narrowing preserves the type, so the verbs are still there at the next level down.</summary>
    [Fact]
    public void A_subtree_narrows_into_a_subtree()
    {
        MibSubtree table = Mib.Subtree("ifTable");

        MibSubtree entry = table.Subtree("ifEntry");

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1"), entry.Root);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.10"), entry["ifInOctets"].Oid);
        Assert.Contains(entry.Subtree("ifInOctets"), n => n.Name == "ifInOctets");
    }

    /// <summary>The immediate children, so a browser can descend one level at a time.</summary>
    [Fact]
    public void A_subtree_offers_its_immediate_children()
    {
        MibSubtree mib2 = Mib.Subtree("1.3.6.1.2.1");

        string[] branches = [.. mib2.Children.Select(child => child.Node?.Name).OfType<string>()];

        Assert.Contains("system", branches);
        Assert.Contains("interfaces", branches);
        Assert.DoesNotContain("sysDescr", branches);          // a grandchild, not a child
    }

    /// <summary>LINQ over the schema — which objects on this branch can actually be written?</summary>
    [Fact]
    public void Linq_runs_over_the_schema()
    {
        string[] writable =
        [
            .. Mib.Subtree("system")
                .Where(node => node.Access is SmiAccess.ReadWrite)
                .Select(node => node.Name)
                .Order(),
        ];

        Assert.Contains("sysContact", writable);
        Assert.Contains("sysName", writable);
        Assert.DoesNotContain("sysDescr", writable);          // read-only
    }

    /// <summary>A branch nothing defines is an empty subtree, not a null and not a throw.</summary>
    [Fact]
    public void An_unknown_branch_is_an_empty_subtree()
    {
        MibSubtree nothing = Mib.Subtree(Oid.Parse("1.3.6.1.4.1.99999"));

        Assert.Empty(nothing);
        Assert.Null(nothing.Node);
    }

    // ── modules ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A module is an RFC 2578 §3 information module: the nodes it registers, addressed by name. The corpus
    /// records which modules define each node, so the ladder provider → module → node is navigable.
    /// </summary>
    [Fact]
    public void A_module_is_the_collection_of_what_it_defines()
    {
        MibModule ifMib = Mib.Modules["IF-MIB"];

        Assert.Equal("IF-MIB", ifMib.Name);
        Assert.Contains(ifMib, node => node.Name == "ifInOctets");
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.10"), ifMib["ifInOctets"].Oid);
        Assert.Null(ifMib.Find("sysDescr"));                  // SNMPv2-MIB's, not IF-MIB's
    }

    [Fact]
    public void The_corpus_carries_the_standard_modules()
    {
        Assert.Contains("IF-MIB", Mib.Modules.Keys);
        Assert.Contains("SNMPv2-MIB", Mib.Modules.Keys);
        Assert.True(Mib.Modules.Count > 20, $"only {Mib.Modules.Count} modules");
    }

    /// <summary>A node is a reference, so a MIB query drops straight into a read.</summary>
    [Fact]
    public void Nodes_convert_to_object_references_for_a_read()
    {
        SnmpObjectReference[] counters =
        [
            .. Mib.Subtree("ifEntry")
                .Where(node => node.Syntax is SmiType.Counter32)
                .Select(node => node.ToSnmpObjectReference()),
        ];

        Assert.NotEmpty(counters);
        Assert.All(counters, reference => Assert.True(reference.IsResolved));
    }
}
