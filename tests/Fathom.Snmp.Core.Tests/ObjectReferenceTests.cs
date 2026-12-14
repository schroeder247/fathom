// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>One currency for "which objects": the reference, reached from the MIB the way CONVENTIONS shows it.</b>
/// <c>mib["ifInOctets"]</c> and <c>…Where(…).ToRefs()</c> are the documented call sites; they exist, they
/// throw where a name is unknown, and a reference that never resolved cannot turn into an OID by accident.
/// </summary>
public sealed class ObjectReferenceTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    [Fact]
    public void The_mib_is_indexed_by_name_and_throws_for_a_name_it_does_not_define()
    {
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.10"), Mib["ifInOctets"].Oid);
        Assert.Throws<KeyNotFoundException>(() => Mib["noSuchThing"]);
    }

    [Fact]
    public void TryGetValue_is_the_soft_path_beside_the_indexer()
    {
        Assert.True(Mib.TryGetValue("sysName", out MibNode? known));
        Assert.Equal("sysName", known.Name);
        Assert.False(Mib.TryGetValue("noSuchThing", out MibNode? unknown));
        Assert.Null(unknown);
    }

    [Fact]
    public void A_mib_selection_becomes_references_in_one_call()
    {
        SnmpObjectReference[] references = Mib.Where(node => node.Name.StartsWith("ifIn", StringComparison.Ordinal)).ToRefs();

        Assert.NotEmpty(references);
        Assert.All(references, reference => Assert.True(reference.IsResolved));
        Assert.Contains(references, reference => reference.Name == "ifInOctets");
    }

    [Fact]
    public void A_reference_that_is_only_a_name_has_no_oid_to_give()
    {
        SnmpObjectReference unresolved = "sysName.0";

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => unresolved.ToOid());

        Assert.Contains("sysName.0", refused.Message, StringComparison.Ordinal);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), Mib.Resolve(unresolved).ToOid());
    }
}
