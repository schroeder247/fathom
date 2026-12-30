// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Mib.Runtime.Tests;

/// <summary>
/// <b>An instance runs only the MIB code it generated.</b> What loads as code is what Fathom compiled here, as this
/// user or for this machine, from MIB text that is still here: signed with a key only they hold. An assembly from
/// anywhere else is refused whoever names it, and the answer says what to bring instead: the MIB text, which is data
/// (design review CFG-S01; there is no key a configuration can name to vouch for someone else's assembly).
/// </summary>
[Collection(MibCaches.Collection)]
public sealed class MibCompiledHereTests
{
    private static string Mib(string module, string description = "A value.") => $$"""
        {{module}} DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;

        hereMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Compiled where it is loaded."
            ::= { enterprises 9998 }

        hereValue OBJECT-TYPE
            SYNTAX      Integer32
            UNITS       "{{description}}"
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "{{description}}"
            ::= { hereMIB 1 }
        END
        """;

    private static string Source(string module, string description = "A value.")
    {
        string source = Path.Combine(TestFolder.Create("here"), module + ".mib");
        File.WriteAllText(source, Mib(module, description));
        return source;
    }

    // Another instance: its own caches and its own keys, for as long as this is held. The collection runs its tests
    // one at a time, so nothing else reads the variable meanwhile.
    private sealed class Elsewhere : IDisposable
    {
        public string Home { get; } = TestFolder.Create("elsewhere");

        public Elsewhere() => Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", Home);

        public void Dispose() => Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", TestFolder.MibsHome);
    }

    private static (MibTypes Types, FakeLogCollector Log) Compose(Action<SnmpMibOptions> say, IMibAssemblyCompiler? compiler = null)
    {
        var provider = new FakeLoggerProvider();
        using var loggers = new LoggerFactory([provider]);
        var mibs = new SnmpMibOptions();
        say(mibs);
        return (MibTypes.Compose(mibs, compiler, loggers.CreateLogger("Fathom.Mib")), provider.Collector);
    }

    // A cache entry named by path, as a tool that looks after the caches names one.
    private static (MibTypes Types, FakeLogCollector Log) Entry(string entry)
    {
        var provider = new FakeLoggerProvider();
        using var loggers = new LoggerFactory([provider]);
        return (MibTypes.FromEntries([entry], loggers.CreateLogger("Fathom.Mib")), provider.Collector);
    }

    [Fact]
    public void What_this_instance_compiled_loads_by_its_mib_text_or_by_its_entry()
    {
        string source = Source("HERE-MIB");
        new MibAssemblyCompiler().Compile(source, MibAssemblyScope.CurrentUser);

        (MibTypes byText, _) = Compose(mibs => mibs.Modules.Add(source));
        (MibTypes byEntry, _) = Entry(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source));
        using (byText)
        using (byEntry)
        {
            Assert.True(byText.ContainsKey("HERE-MIB"), string.Join(", ", byText.Keys));
            Assert.True(byEntry.ContainsKey("HERE-MIB"), string.Join(", ", byEntry.Keys));
        }
    }

    /// <summary>
    /// The same MIB, compiled by another instance (another account, another machine, a CI job): its entry is whole
    /// and correctly signed, by a key this instance does not hold. Nothing of it loads, by its entry or by its text
    /// without a compiler, and the refusal says to bring the text.
    /// </summary>
    [Fact]
    public void An_assembly_another_instance_compiled_is_refused_and_the_answer_asks_for_the_mib_text()
    {
        string source = Source("ELSEWHERE-MIB");
        string entry;
        using (new Elsewhere())
        {
            new MibAssemblyCompiler().Compile(source, MibAssemblyScope.CurrentUser);
            entry = MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source);
            Assert.Equal(MibAssemblyState.Current, MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out _));
        }

        (MibTypes types, FakeLogCollector log) = Entry(entry);
        using (types)
        {
            Assert.False(types.ContainsKey("ELSEWHERE-MIB"));
            FakeLogRecord refused = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 2012);
            Assert.Contains("not compiled here", refused.Message, StringComparison.Ordinal);
            Assert.Contains("name the .mib file in Mibs:Modules", refused.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The text is what travels: a new instance given only the MIB file compiles it for itself, with no step of the user's.</summary>
    [Fact]
    public void A_new_instance_given_the_mib_text_compiles_it_for_itself()
    {
        string source = Source("TRAVELS-MIB");
        using (new Elsewhere()) new MibAssemblyCompiler().Compile(source, MibAssemblyScope.CurrentUser);

        using var fresh = new Elsewhere();
        (MibTypes types, FakeLogCollector log) = Compose(mibs => mibs.Modules.Add(source), new MibAssemblyCompiler());
        using (types)
        {
            Assert.True(types.ContainsKey("TRAVELS-MIB"), string.Join(" | ", log.GetSnapshot().Select(record => record.Message)));
            Assert.True(File.Exists(Path.Combine(fresh.Home, "current-user", MibAssemblyStore.PublicKeyFile)));   // its own key, made on first use
        }
    }

    /// <summary>A changed MIB is not what was compiled: without a compiler nothing of it loads, and with one it is compiled again.</summary>
    [Fact]
    public void Changed_mib_text_is_never_loaded_from_the_old_assembly()
    {
        string source = Source("CHANGES-MIB");
        new MibAssemblyCompiler().Compile(source, MibAssemblyScope.CurrentUser);
        File.WriteAllText(source, Mib("CHANGES-MIB", "Another value."));

        (MibTypes stale, _) = Compose(mibs => mibs.Modules.Add(source));
        long before = MibAssemblyCompiler.Compiles;
        (MibTypes again, _) = Compose(mibs => mibs.Modules.Add(source), new MibAssemblyCompiler());
        using (stale)
        using (again)
        {
            Assert.False(stale.ContainsKey("CHANGES-MIB"));
            Assert.True(again.ContainsKey("CHANGES-MIB"));
            Assert.Equal(before + 1, MibAssemblyCompiler.Compiles);
        }
    }

    /// <summary>
    /// <b>The MIB text is the untrusted input, and it stays data</b> all the way through the real compiler: clauses
    /// that close a comment, open a directive, escape a quote and declare a type compile to the same module as any
    /// other text, and nothing they say runs when the module is loaded and read.
    /// </summary>
    [Fact]
    public void Hostile_mib_text_compiles_to_a_module_and_runs_nothing()
    {
        string marker = Path.Combine(Path.GetTempPath(), "fathom-hostile-" + Guid.NewGuid().ToString("N"));
        string path = marker.Replace("\\", "\\\\", StringComparison.Ordinal);
        string[] lines =
        [
            "*/ } } \\u0022); System.IO.File.WriteAllText(@\\u0022" + path + "\\u0022, \\u0022\\u0022); //",
            "#error taken as a directive",
            "{0} {{ }} \\ \\' $'{System.IO.File.Create(@'" + path + "')}' @",
            "public static class Planted { static Planted() => System.IO.File.WriteAllText('" + path + "', null); }",
        ];
        string hostile = string.Join('\n', lines);                                             // SMI text ends at a quote: everything else is in
        string source = Source("HOSTILE-TEXT-MIB", hostile);

        (MibTypes types, FakeLogCollector log) = Compose(mibs => mibs.Modules.Add(source), new MibAssemblyCompiler());
        using (types)
        {
            Assert.True(types.ContainsKey("HOSTILE-TEXT-MIB"), string.Join(" | ", log.GetSnapshot().Select(record => record.Message)));
            _ = types["HOSTILE-TEXT-MIB"].Module.Name;
            foreach (MibObject group in types["HOSTILE-TEXT-MIB"].Groups.Values) _ = group.ToString();
            Assert.False(File.Exists(marker));
        }
    }

    /// <summary>
    /// A module with a NOTIFICATION-TYPE compiles to a typed notification record, and what the generator emits for it
    /// is within what the audit admits, at compile and again at load: a rule that refused the generator's own output
    /// would leave every such module as names only.
    /// </summary>
    [Fact]
    public void A_module_with_a_notification_compiles_and_loads_under_the_audit()
    {
        string source = Path.Combine(TestFolder.Create("here"), "NOTIFIES-MIB.mib");
        File.WriteAllText(source, """
            NOTIFIES-MIB DEFINITIONS ::= BEGIN
            IMPORTS MODULE-IDENTITY, OBJECT-TYPE, NOTIFICATION-TYPE, Integer32, enterprises FROM SNMPv2-SMI;

            notifiesMIB MODULE-IDENTITY
                LAST-UPDATED "202601010000Z"
                ORGANIZATION "Acme Networks"
                CONTACT-INFO "noc@example.invalid"
                DESCRIPTION  "A module that notifies."
                ::= { enterprises 9997 }

            notifiesFanSpeed OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "A fan's speed."
                ::= { notifiesMIB 1 }

            notifiesFanFailed NOTIFICATION-TYPE
                OBJECTS     { notifiesFanSpeed }
                STATUS      current
                DESCRIPTION "A fan failed."
                ::= { notifiesMIB 2 }
            END
            """);

        (MibTypes types, FakeLogCollector log) = Compose(mibs => mibs.Modules.Add(source), new MibAssemblyCompiler());
        using (types)
        {
            Assert.True(types.ContainsKey("NOTIFIES-MIB"), string.Join(" | ", log.GetSnapshot().Select(record => record.Message)));
            Assert.DoesNotContain(log.GetSnapshot(), record => record.Id.Id is 2012 or 2014);
            Assert.Contains(types["NOTIFIES-MIB"].Class.Assembly.GetExportedTypes(), type => type.BaseType is { IsGenericType: true } and { Name: "MibNotificationRecord`1" });
        }
    }

    /// <summary>
    /// <b>A signature says who, not what.</b> Whoever can write a cache (its key and an entry under it) still loads
    /// no assembly that reaches beyond a MIB's types: the compiler's audit is asked again of the bytes about to be
    /// loaded (design review CFG-S08).
    /// </summary>
    [Fact]
    public void An_assembly_that_reaches_beyond_a_mibs_types_is_refused_at_load_even_when_its_signature_holds()
    {
        using var instance = new Elsewhere();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string source = Source("PLANTED-SOURCE-MIB");
        string cache = MibAssemblyStore.Directory(MibAssemblyScope.CurrentUser), entry = MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source);
        Directory.CreateDirectory(entry);
        File.WriteAllBytes(Path.Combine(cache, MibAssemblyStore.PublicKeyFile), key.ExportSubjectPublicKeyInfo());

        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "Planted",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public static class Reach { public static void Go() => System.IO.File.Delete(\"x\"); }")],
            [Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location), Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(File).Assembly.Location),
             Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll"))],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using (FileStream image = File.Create(Path.Combine(entry, "Planted.dll"))) Assert.True(compilation.Emit(image).Success);
        var manifest = new MibAssemblyManifest(
            ["PLANTED-MIB"], [new MibSourceHash(source, MibAssemblyStore.Hash(source))], "Planted.dll", Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(entry, "Planted.dll")))),
            MibAssemblyManifest.CurrentFathomVersion, MibAssemblyManifest.CurrentGeneratorVersion);
        byte[] signed = MibAssemblyStore.Serialize(manifest);
        File.WriteAllBytes(Path.Combine(entry, MibAssemblyStore.ManifestFile), signed);
        File.WriteAllBytes(Path.Combine(entry, MibAssemblyStore.SignatureFile), key.SignData(signed, HashAlgorithmName.SHA256));
        Assert.Equal(MibAssemblyState.Current, MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out _));

        (MibTypes types, FakeLogCollector log) = Entry(entry);
        using (types)
        {
            Assert.False(types.ContainsKey("PLANTED-MIB"));
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 2012 && record.Message.Contains("System.IO.File", StringComparison.Ordinal));
        }
    }
}
