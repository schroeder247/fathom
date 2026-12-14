// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom mib</c></b>: MIB text compiled into the caches every later run loads, the caches listed, verified and
/// pruned, and an assembly built with a key of one's own to ship. One line a module; 0 when everything held.
/// </summary>
public sealed class MibCommandTests
{
    private const string Acme = """
        ACME-MIB DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;

        acmeMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Acme private objects."
            ::= { enterprises 9999 }

        acmeTemperature OBJECT-TYPE
            SYNTAX      Integer32
            UNITS       "celsius"
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "How warm the chassis is."
            ::= { acmeMIB 1 }
        END
        """;

    private static string Folder(params (string Name, string Text)[] files)
    {
        string folder = Directory.CreateTempSubdirectory("fathom-cli-mib-").FullName;
        foreach ((string name, string text) in files) File.WriteAllText(Path.Combine(folder, name), text);
        return folder;
    }

    private static string Module(string name) => Acme.Replace("ACME-MIB", name, StringComparison.Ordinal);

    // A module of its own: its own name, object and arc, so no other test's import answers for it.
    private static string Own(string module, string probe, int arc)
        => Acme.Replace("ACME-MIB", module, StringComparison.Ordinal)
            .Replace("acmeMIB", probe + "MIB", StringComparison.Ordinal)
            .Replace("acmeTemperature", probe, StringComparison.Ordinal)
            .Replace("enterprises 9999", $"enterprises {arc}", StringComparison.Ordinal);

    /// <summary>
    /// What <c>fathom mib import</c> compiled is the command line's MIB from then on: a name it defines resolves in
    /// every later run, with no flag. Importing is how an admin teaches the tool a vendor's names once.
    /// </summary>
    [Fact]
    public async Task A_name_an_import_defines_resolves_in_every_later_run()
    {
        string file = Path.Combine(Folder(("ACME-RESOLVE-MIB.mib", Own("ACME-RESOLVE-MIB", "acmeResolvedProbe", 9997))), "ACME-RESOLVE-MIB.mib");

        Assert.Equal(2, (await Cli.RunAsync("resolve", "acmeResolvedProbe")).Code);
        Assert.Equal(0, (await Cli.RunAsync("mib", "import", file)).Code);
        (int code, string output, string error) = await Cli.RunAsync("resolve", "acmeResolvedProbe");

        Assert.True(code == 0, error);
        Assert.Equal("1.3.6.1.4.1.9997.1", output.Trim());
    }

    /// <summary>A name the configuration's <c>Mibs:</c> defines resolves when the command reads that configuration.</summary>
    [Fact]
    public async Task A_name_the_configurations_mibs_define_resolves()
    {
        string folder = Folder(("ACME-CONFIGURED-MIB.mib", Own("ACME-CONFIGURED-MIB", "acmeConfiguredProbe", 9996)));
        string configuration = Path.Combine(folder, "fathom.yaml");
        await File.WriteAllTextAsync(configuration, $"""
            Fathom:
              Mibs:
                Modules: [ '{Path.Combine(folder, "ACME-CONFIGURED-MIB.mib")}' ]
            """, TestContext.Current.CancellationToken);

        (int code, string output, string error) = await Cli.RunAsync("resolve", "acmeConfiguredProbe", "--config", configuration);

        Assert.True(code == 0, error);
        Assert.Equal("1.3.6.1.4.1.9996.1", output.Trim());
    }

    [Fact]
    public async Task Import_compiles_a_file_and_list_and_verify_say_it_holds()
    {
        string file = Path.Combine(Folder(("ACME-IMPORT-MIB.mib", Module("ACME-IMPORT-MIB"))), "ACME-IMPORT-MIB.mib");

        (int imported, string importOut, string importError) = await Cli.RunAsync("mib", "import", file);
        (int listed, string listOut, string listError) = await Cli.RunAsync("mib", "list");
        (int verified, string verifyOut, string verifyError) = await Cli.RunAsync("mib", "verify");

        Assert.True(imported == 0, importError);
        Assert.StartsWith("ACME-IMPORT-MIB\tcurrent-user\t", importOut, StringComparison.Ordinal);
        Assert.True(listed == 0, listError);
        Assert.Contains($"ACME-IMPORT-MIB\tcurrent-user\tcurrent\t{file}", listOut, StringComparison.Ordinal);
        Assert.True(verified == 0, $"{verifyError}\n{verifyOut}");
        Assert.Contains(" hold", verifyOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directory_imports_every_file_and_one_that_does_not_compile_is_said_and_fails_the_run()
    {
        string folder = Folder(("ACME-DIR-MIB.mib", Module("ACME-DIR-MIB")), ("BROKEN.mib", "BROKEN DEFINITIONS ::= BEGIN this is not a MIB END"));

        (int code, string output, string error) = await Cli.RunAsync("mib", "import", folder);

        Assert.Equal(1, code);
        Assert.Contains("ACME-DIR-MIB\tcurrent-user", output, StringComparison.Ordinal);
        Assert.Contains("fathom: BROKEN.mib:", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tampered_assembly_fails_verify_and_remove_takes_it_away_only_when_told()
    {
        string file = Path.Combine(Folder(("ACME-TAMPER-MIB.mib", Module("ACME-TAMPER-MIB"))), "ACME-TAMPER-MIB.mib");
        (_, string imported, _) = await Cli.RunAsync("mib", "import", file);
        File.AppendAllText(imported.Split('\t')[2].Trim(), "planted");

        (int verified, _, string verifyError) = await Cli.RunAsync("mib", "verify");
        (int unasked, _, string unaskedError) = await Cli.RunAsync("mib", "remove", "ACME-TAMPER-MIB");

        Assert.Equal(1, verified);
        Assert.Contains("refused", verifyError, StringComparison.Ordinal);
        Assert.Equal(2, unasked);                                                                  // a script cannot answer, so it is told to say --yes
        Assert.Contains("--yes", unaskedError, StringComparison.Ordinal);

        // A refused entry's manifest does not verify, so it is not a module remove can name; re-import replaces it.
        (int reimported, _, string reimportError) = await Cli.RunAsync("mib", "import", file);
        (int removed, string removedOut, string removedError) = await Cli.RunAsync("mib", "remove", "ACME-TAMPER-MIB", "--yes");
        (_, string after, _) = await Cli.RunAsync("mib", "list");

        // What the command said goes with its code: on Windows, under a full run's load, remove once exited 1 with the
        // reason discarded (2026-12, the Windows pass), and the reason is the diagnosis.
        Assert.True(reimported == 0, $"mib import exited {reimported}: {reimportError}");
        Assert.True(removed == 0, $"mib remove exited {removed}: {removedError}");
        Assert.StartsWith("removed ACME-TAMPER-MIB", removedOut, StringComparison.Ordinal);
        Assert.DoesNotContain("ACME-TAMPER-MIB", after, StringComparison.Ordinal);
    }

    // On Windows a file another process has open without sharing deletion cannot be deleted: an antivirus scan of an
    // assembly just compiled, the indexer, another Fathom reading the entry. Such a hold is brief, and remove waits it
    // out rather than failing. Held here as a scanner holds it, for long enough that the first delete meets the hold
    // and well inside the 3.1 s the retry waits; on Linux and macOS a delete does not care who has the file open, and
    // this passes as it always would. (Held 1.5 s against a jittered wait, this failed 5 of 8 full runs on Windows.)
    [Fact]
    public async Task Remove_waits_out_another_process_holding_the_assembly_for_a_moment()
    {
        string file = Path.Combine(Folder(("ACME-HELD-MIB.mib", Module("ACME-HELD-MIB"))), "ACME-HELD-MIB.mib");
        (_, string imported, _) = await Cli.RunAsync("mib", "import", file);
        var scan = new FileStream(imported.Split('\t')[2].Trim(), FileMode.Open, FileAccess.Read, FileShare.Read);
        Task letGo = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(0.4));
            await scan.DisposeAsync();
        });

        (int removed, string removedOut, string removedError) = await Cli.RunAsync("mib", "remove", "ACME-HELD-MIB", "--yes");
        await letGo;
        (_, string after, _) = await Cli.RunAsync("mib", "list");

        Assert.True(removed == 0, $"mib remove exited {removed}: {removedError}");
        Assert.StartsWith("removed ACME-HELD-MIB", removedOut, StringComparison.Ordinal);
        Assert.DoesNotContain("ACME-HELD-MIB", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_and_a_build_make_an_assembly_that_verifies_under_the_printed_public_key()
    {
        string folder = Folder(("ACME-SHIP-MIB.mib", Module("ACME-SHIP-MIB")));
        string key = Path.Combine(folder, "signing.pem");
        string dist = Path.Combine(folder, "dist");

        (int made, string publicPem, _) = await Cli.RunAsync("mib", "key", "--out", key);
        (int again, _, string againError) = await Cli.RunAsync("mib", "key", "--out", key);
        (int built, string builtOut, _) = await Cli.RunAsync("mib", "build", Path.Combine(folder, "ACME-SHIP-MIB.mib"), "--out", dist, "--key", key);

        Assert.Equal(0, made);
        Assert.StartsWith("-----BEGIN PUBLIC KEY-----", publicPem, StringComparison.Ordinal);
        Assert.Equal(2, again);                                                                    // a signing key is never overwritten
        Assert.Contains("never overwritten", againError, StringComparison.Ordinal);
        Assert.Equal(0, built);
        Assert.StartsWith("ACME-SHIP-MIB\t", builtOut, StringComparison.Ordinal);

        IReadOnlyList<ECDsa> trusted = MibAssemblyStore.TrustedKeys([publicPem]);
        Assert.Equal(MibAssemblyState.Current, MibAssemblyStore.Check(dist, [], trusted, out _, out _, out _));
    }

    /// <summary>A vendor's set: its TC module has no objects, compiles to nothing and is said so, and the module importing it compiles with its enum.</summary>
    [Fact]
    public async Task A_vendor_set_with_a_conventions_only_module_imports_cleanly()
    {
        const string Tc = """
            ACME-SET-TC DEFINITIONS ::= BEGIN
            IMPORTS TEXTUAL-CONVENTION FROM SNMPv2-TC;
            AcmeState ::= TEXTUAL-CONVENTION
                STATUS      current
                DESCRIPTION "A state."
                SYNTAX      INTEGER { up(1), down(2) }
            END
            """;
        string module = Module("ACME-SET-MIB")
            .Replace("enterprises FROM SNMPv2-SMI;", "enterprises FROM SNMPv2-SMI\n    AcmeState FROM ACME-SET-TC;", StringComparison.Ordinal)
            .Replace("SYNTAX      Integer32", "SYNTAX      AcmeState", StringComparison.Ordinal);
        string folder = Folder(("ACME-SET-TC.mib", Tc), ("ACME-SET-MIB.mib", module));

        (int code, string output, string error) = await Cli.RunAsync("mib", "import", folder);

        Assert.Equal(0, code);
        Assert.Contains("ACME-SET-MIB\tcurrent-user", output, StringComparison.Ordinal);
        Assert.Contains("ACME-SET-TC.mib: textual conventions only", error, StringComparison.Ordinal);
    }
}
