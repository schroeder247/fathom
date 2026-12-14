// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Real MIBs, at scale.</b> The LibreNMS corpus — thousands of vendor modules, as shipped — imported whole
/// through the same loader a configuration's <c>Mibs:Directories</c> uses. The corpus lives outside the repository
/// (<c>~/code/mibs/librenms/mibs</c>, or <c>FATHOM_MIB_CORPUS</c>); without it, this is skipped, not passed.
/// </summary>
public sealed class MibCorpusTests
{
    private static string? Corpus()
    {
        string path = Environment.GetEnvironmentVariable("FATHOM_MIB_CORPUS")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "code", "mibs", "librenms", "mibs");
        return Directory.Exists(path) ? path : null;
    }

    [Fact]
    public void The_librenms_corpus_imports_and_the_common_names_resolve()
    {
        string? corpus = Corpus();
        Assert.SkipWhen(corpus is null, "the LibreNMS MIB corpus is not present; clone librenms/librenms (sparse: mibs) to ~/code/mibs/librenms");

        MibImportResult imported = MibDirectoryLoader.LoadWithDiagnostics(corpus!, SnmpMib.Default);
        SnmpMib mib = SnmpMib.Default.With(imported.Nodes);

        // A corpus that size imports tens of thousands of nodes; a handful of well-known ones prove the walk reached vendors.
        Assert.True(mib.Count > 20_000, $"only {mib.Count} nodes from the corpus");
        Assert.True(mib.TryResolve("ifHCInOctets", out _));
        Assert.True(mib.TryResolve("ciscoMgmt", out _) || mib.TryResolve("cisco", out _), "Cisco's root did not resolve");
        Assert.True(mib.TryResolve("ubntMIB", out _) || mib.TryResolve("ubnt", out _), "Ubiquiti's root did not resolve");
        // What did not import says why, per module -- nothing is silently dropped.
        Assert.All(imported.Diagnostics, diagnostic => Assert.False(string.IsNullOrWhiteSpace(diagnostic.ToString())));
    }
    /// <summary>
    /// <b>Every shipped MIB module is exercised by something.</b> `EntityMib` and `BridgeMib` were generated
    /// — 45 members and 445 lines for ENTITY-MIB alone — and named by no test, no sample and no published
    /// configuration, so nothing had ever compiled against the shapes they expose.
    /// </summary>
    /// <remarks>
    /// Found by <c>UnwiredSweepTests.Every_generated_mib_module_is_used_by_a_test_or_a_configuration</c> (G17).
    /// The value of a witness is not coverage for its own sake: a generated member that no caller has ever
    /// named is a shape nobody has checked is usable, and its first user would be a stranger. These assert
    /// the two things a consumer actually depends on — that the module resolves to its registered OID, and
    /// that a column it advertises resolves under its own table.
    /// </remarks>
    [Fact]
    public void The_entity_and_bridge_modules_resolve_the_objects_they_advertise()
    {
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.47"), EntityMib.Module.Identity);          // ENTITY-MIB
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.17"), BridgeMib.Module.Identity);          // BRIDGE-MIB

        // entPhysicalDescr is a column of entPhysicalTable; dot1dBaseNumPorts is a scalar of dot1dBase.
        Assert.StartsWith(EntityMib.EntPhysicalTable.Oid.ToString(), EntityMib.EntPhysicalDescr.Oid.ToString(), StringComparison.Ordinal);
        Assert.StartsWith(BridgeMib.Module.Identity!.Value.ToString(), BridgeMib.Dot1dBaseNumPorts.Oid.ToString(), StringComparison.Ordinal);
    }

}
