// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Mib.Runtime.Tests;

/// <summary>
/// <b>A vendor's MIBs come as a set.</b> The objects hang under the vendor's SMI module, their types come from the
/// vendor's TC module, and the MIB an operator wants imports both. Compiling it finds the other two among the files
/// beside it (or the files the configuration names), places it against them, and hashes them into its manifest.
/// </summary>
[Collection(MibCaches.Collection)]
public sealed class MibImportTests
{
    private const string Smi = """
        ACME-SMI DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, enterprises FROM SNMPv2-SMI;

        acme MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Acme's registration."
            ::= { enterprises 9999 }

        acmeProducts OBJECT IDENTIFIER ::= { acme 1 }
        END
        """;

    private const string Tc = """
        ACME-TC DEFINITIONS ::= BEGIN
        IMPORTS TEXTUAL-CONVENTION FROM SNMPv2-TC;

        AcmeStatus ::= TEXTUAL-CONVENTION
            STATUS      current
            DESCRIPTION "How a part of the chassis is."
            SYNTAX      INTEGER { ok(1), degraded(2), failed(3) }
        END
        """;

    private const string Fans = """
        ACME-FAN-MIB DEFINITIONS ::= BEGIN
        IMPORTS
            MODULE-IDENTITY, OBJECT-TYPE, Integer32 FROM SNMPv2-SMI
            acmeProducts FROM ACME-SMI
            AcmeStatus FROM ACME-TC;

        acmeFanMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Acme's fans."
            ::= { acmeProducts 2 }

        acmeFanTable OBJECT-TYPE
            SYNTAX      SEQUENCE OF AcmeFanEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "The fans."
            ::= { acmeFanMIB 1 }

        acmeFanEntry OBJECT-TYPE
            SYNTAX      AcmeFanEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "One fan."
            INDEX       { acmeFanIndex }
            ::= { acmeFanTable 1 }

        AcmeFanEntry ::= SEQUENCE { acmeFanIndex Integer32, acmeFanStatus AcmeStatus }

        acmeFanIndex OBJECT-TYPE
            SYNTAX      Integer32 (1..64)
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "The fan's number."
            ::= { acmeFanEntry 1 }

        acmeFanStatus OBJECT-TYPE
            SYNTAX      AcmeStatus
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "How the fan is."
            ::= { acmeFanEntry 2 }
        END
        """;

    // A folder per test, so each compile has its own cache entries (an entry is named by its source's path).
    private static string Folder(params (string Name, string Text)[] files)
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mib-set-").FullName;
        foreach ((string name, string text) in files) File.WriteAllText(Path.Combine(folder, name), text);
        return folder;
    }

    [Fact]
    public void A_module_that_imports_its_vendors_smi_and_tc_from_files_beside_it_compiles_with_them()
    {
        string folder = Folder(("ACME-SMI.mib", Smi), ("ACME-TC.mib", Tc), ("ACME-FAN-MIB.mib", Fans));
        string fans = Path.Combine(folder, "ACME-FAN-MIB.mib");

        MibAssemblyManifest manifest = new MibAssemblyCompiler().Compile(fans);
        using FathomContext context = FathomContext.From(new FathomConfiguration().WithMibs(mibs => mibs.Modules.Add(fans)));
        MibTypes types = context.Services.GetRequiredService<MibTypes>();

        Assert.Equal(["ACME-FAN-MIB"], manifest.Modules);                                           // its own classes only
        Assert.Equal(
            ["ACME-FAN-MIB.mib", "ACME-SMI.mib", "ACME-TC.mib"],
            manifest.Sources.Select(source => Path.GetFileName(source.Path)).Order(StringComparer.Ordinal));
        Assert.True(types.TryGetTable(Oid.Parse("1.3.6.1.4.1.9999.1.2.1"), out MibObject? table));  // placed under ACME-SMI's acmeProducts
        Assert.Equal("acmeFanTable", table.Name);

        // The column typed by the vendor's convention is that convention's enum, not a bare integer.
        Type status = Assert.Single(types["ACME-FAN-MIB"].Class.GetNestedTypes(), type => type.IsEnum);
        Assert.Equal("AcmeStatus", status.Name);                                                    // named after the convention
        Assert.Equal(["ok", "degraded", "failed"], Enum.GetNames(status).Select(name => name.ToLowerInvariant()));
    }

    /// <summary>
    /// A module compiled at run time is the nodes it registers too, typed by its vendor's conventions: the same
    /// emitter, so the same object composes into a MIB however it was compiled.
    /// </summary>
    [Fact]
    public void A_module_compiled_at_run_time_is_the_nodes_it_registers()
    {
        string folder = Folder(("ACME-SMI.mib", Smi), ("ACME-TC.mib", Tc), ("ACME-FAN-MIB.mib", Fans));
        string fans = Path.Combine(folder, "ACME-FAN-MIB.mib");
        new MibAssemblyCompiler().Compile(fans);
        using FathomContext context = FathomContext.From(new FathomConfiguration().WithMibs(mibs => mibs.Modules.Add(fans)));

        MibModuleReference module = context.Services.GetRequiredService<MibTypes>()["ACME-FAN-MIB"].Module;
        MibNode status = Assert.Single(module, node => node.Name == "acmeFanStatus");

        Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.1.2.1.1.2"), status.Oid);                           // placed under ACME-SMI's acmeProducts
        Assert.Equal(Fathom.Snmp.SmiType.Integer, status.Syntax);                                  // AcmeStatus reduced, from ACME-TC
        Assert.Equal("AcmeStatus", status.SyntaxName);
        Assert.Equal(["ok", "degraded", "failed"], status.Enumeration.Select(named => named.Name));
        Assert.Equal("acmeFanStatus.3", SnmpMib.Default.With(module).Describe(status.Oid.Append(3)));
    }

    [Fact]
    public void A_change_to_a_file_it_imports_from_makes_it_stale()
    {
        string folder = Folder(("ACME-SMI.mib", Smi), ("ACME-TC.mib", Tc), ("ACME-FAN-MIB.mib", Fans));
        string fans = Path.Combine(folder, "ACME-FAN-MIB.mib");
        new MibAssemblyCompiler().Compile(fans);

        File.WriteAllText(Path.Combine(folder, "ACME-TC.mib"), Tc.Replace("failed(3)", "failed(3), absent(4)", StringComparison.Ordinal));
        MibAssemblyState state = MibAssemblyStore.Check(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, fans), MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out string reason);

        Assert.Equal(MibAssemblyState.Stale, state);
        Assert.Contains("ACME-TC.mib changed since it was compiled", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_import_no_file_defines_fails_naming_the_module_and_where_it_looked()
    {
        string folder = Folder(("ACME-TC.mib", Tc), ("ACME-FAN-MIB.mib", Fans));                  // no ACME-SMI anywhere

        MibCompileException failed = Assert.Throws<MibCompileException>(() => new MibAssemblyCompiler().Compile(Path.Combine(folder, "ACME-FAN-MIB.mib")));

        Assert.Equal("ACME-FAN-MIB", failed.Module);
        Assert.Contains("imports ACME-SMI, which no file in " + folder + " defines", failed.Message, StringComparison.Ordinal);
        Assert.Contains("acmeFanMIB", failed.Message, StringComparison.Ordinal);                    // what hangs under it
    }

    [Fact]
    public void A_configuration_s_modules_in_different_folders_find_each_other()
    {
        string smi = Path.Combine(Folder(("ACME-SMI.mib", Smi)), "ACME-SMI.mib");
        string tc = Path.Combine(Folder(("ACME-TC.mib", Tc)), "ACME-TC.mib");
        string fans = Path.Combine(Folder(("ACME-FAN-MIB.mib", Fans)), "ACME-FAN-MIB.mib");

        using FathomContext context = FathomContext.From(
            new FathomConfiguration().WithMibs(mibs => { mibs.Modules.Add(smi); mibs.Modules.Add(tc); mibs.Modules.Add(fans); }),
            services => services.AddSnmpMibCompiler());
        MibTypes types = context.Services.GetRequiredService<MibTypes>();

        Assert.True(types.TryGetTable(Oid.Parse("1.3.6.1.4.1.9999.1.2.1"), out _), string.Join(", ", types.Keys));
    }

    /// <summary>
    /// Two first compiles at once -- two shells importing -- must agree on one signing key. They used to write one's
    /// private key and the other's public key, after which every manifest was refused. Found by this class running
    /// beside the other compiler tests; then found again, failing two runs in three on macOS, because the "atomic"
    /// move-into-place it relied on is lstat-then-rename on Unix and lets two movers both win. The key is now made
    /// under a named lock.
    /// </summary>
    [Fact]
    public void Concurrent_first_compiles_into_an_empty_cache_agree_on_one_key()
    {
        string home = Environment.GetEnvironmentVariable("FATHOM_MIBS_HOME")!;
        Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", Directory.CreateTempSubdirectory("fathom-mibs-fresh-").FullName);
        try
        {
            string folder = Folder(("ACME-SMI.mib", Smi), ("ACME-TC.mib", Tc));
            string[] sources = [.. Enumerable.Range(1, 8).Select(n =>
            {
                string path = Path.Combine(folder, $"ACME-FAN-{n}-MIB.mib");
                File.WriteAllText(path, Fans.Replace("ACME-FAN-MIB", $"ACME-FAN-{n}-MIB", StringComparison.Ordinal));
                return path;
            })];

            Parallel.ForEach(sources, source => new MibAssemblyCompiler().Compile(source));

            Assert.All(sources, source => Assert.Equal(MibAssemblyState.Current,
                MibAssemblyStore.Check(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source), MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out _)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", home);
        }
    }

    /// <summary>
    /// A cache whose public key is not its private key's -- what the old race left behind -- is repaired by the next
    /// compile, so its manifests verify again instead of being refused for good.
    /// </summary>
    [Fact]
    public void A_public_key_that_is_not_the_private_key_s_is_repaired_by_the_next_compile()
    {
        string home = Environment.GetEnvironmentVariable("FATHOM_MIBS_HOME")!;
        Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", Directory.CreateTempSubdirectory("fathom-mibs-mismatched-").FullName);
        try
        {
            string folder = Folder(("ACME-SMI.mib", Smi), ("ACME-TC.mib", Tc), ("ACME-FAN-MIB.mib", Fans));
            string fans = Path.Combine(folder, "ACME-FAN-MIB.mib");
            new MibAssemblyCompiler().Compile(fans);
            using (var stranger = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256))
                File.WriteAllBytes(Path.Combine(MibAssemblyStore.Directory(MibAssemblyScope.CurrentUser), MibAssemblyStore.PublicKeyFile), stranger.ExportSubjectPublicKeyInfo());
            Assert.Equal(MibAssemblyState.Refused, MibAssemblyStore.Check(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, fans), MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out _));

            new MibAssemblyCompiler().Compile(fans);

            Assert.Equal(MibAssemblyState.Current, MibAssemblyStore.Check(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, fans), MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out _));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", home);
        }
    }
}
