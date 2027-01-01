// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
extern alias generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using MibSourceGenerator = generator::Fathom.Mib.Generator.MibSourceGenerator;

namespace Fathom.Mib.Runtime.Tests;

/// <summary>
/// <b>A column is the type its convention is</b>, whichever compiler types it: a convention another file of the folder
/// defines, and one the module imports from SNMPv2-TC that no file given defines, type the column as the wire carries it.
/// </summary>
[Collection(MibCaches.Collection)]
public sealed class MibGeneratorTypingTests
{
    private const string Conventions = """
        ACME-TYPED-TC DEFINITIONS ::= BEGIN
        IMPORTS TEXTUAL-CONVENTION FROM SNMPv2-TC Integer32 FROM SNMPv2-SMI;
        AcmeIndex ::= TEXTUAL-CONVENTION
            STATUS      current
            DESCRIPTION "An index."
            SYNTAX      Integer32 (1..100)
        AcmeState ::= TEXTUAL-CONVENTION
            STATUS      current
            DESCRIPTION "A state."
            SYNTAX      INTEGER { up(1), down(2) }
        END
        """;

    private const string Module = """
        ACME-TYPED-MIB DEFINITIONS ::= BEGIN
        IMPORTS OBJECT-TYPE, enterprises FROM SNMPv2-SMI
                RowStatus FROM SNMPv2-TC
                AcmeIndex, AcmeState FROM ACME-TYPED-TC;
        acmeTyped OBJECT IDENTIFIER ::= { enterprises 9989 }
        acmeTypedTable OBJECT-TYPE
            SYNTAX      SEQUENCE OF AcmeTypedEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "Rows."
            ::= { acmeTyped 1 }
        acmeTypedEntry OBJECT-TYPE
            SYNTAX      AcmeTypedEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "A row."
            INDEX       { acmeTypedIndex }
            ::= { acmeTypedTable 1 }
        AcmeTypedEntry ::= SEQUENCE { acmeTypedIndex AcmeIndex, acmeTypedState AcmeState, acmeTypedStatus RowStatus }
        acmeTypedIndex OBJECT-TYPE
            SYNTAX      AcmeIndex
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "The index."
            ::= { acmeTypedEntry 1 }
        acmeTypedState OBJECT-TYPE
            SYNTAX      AcmeState
            MAX-ACCESS  read-create
            STATUS      current
            DESCRIPTION "The state."
            ::= { acmeTypedEntry 2 }
        acmeTypedStatus OBJECT-TYPE
            SYNTAX      RowStatus
            MAX-ACCESS  read-create
            STATUS      current
            DESCRIPTION "The row's status."
            ::= { acmeTypedEntry 3 }
        END
        """;

    /// <summary>
    /// The build (beta MIB-002, MIB-003): a convention from the folder's other file and SNMPv2-TC's RowStatus type the
    /// columns -- an int, and enums -- where every such column was a string.
    /// </summary>
    [Fact]
    public void The_build_types_a_column_by_a_convention_another_file_or_snmpv2_tc_defines()
    {
        string generated = Generate(("mibs/ACME-TYPED-TC.mib", Conventions), ("mibs/ACME-TYPED-MIB.mib", Module));

        Assert.Contains("MibColumn<AcmeTypedEntry, int> AcmeTypedIndex", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("MibColumn<AcmeTypedEntry, string> AcmeTypedState", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("MibColumn<AcmeTypedEntry, string> AcmeTypedStatus", generated, StringComparison.Ordinal);
        Assert.Contains("RowStatus", generated[generated.IndexOf("AcmeTypedStatus {", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    /// <summary>The run-time compiler (beta MIB-002): a RowStatus column is the RowStatus enum, not a string holding its number.</summary>
    [Fact]
    public void The_run_time_compile_types_a_row_status_column_as_its_enum()
    {
        string folder = TestFolder.Create("mib-typed");
        File.WriteAllText(Path.Combine(folder, "ACME-TYPED-TC.mib"), Conventions);
        string source = Path.Combine(folder, "ACME-TYPED-MIB.mib");
        File.WriteAllText(source, Module);

        MibAssemblyManifest manifest = new MibAssemblyCompiler().Compile(source);
        using MibTypes types = MibTypes.FromEntries([MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source)]);

        Type row = types["ACME-TYPED-MIB"].Class.Assembly.GetExportedTypes().Single(type => type.Name == "AcmeTypedEntry");
        Assert.Equal(["ACME-TYPED-MIB"], manifest.Modules);
        Assert.True(IsEnum(row.GetProperty("AcmeTypedStatus")!.PropertyType), row.GetProperty("AcmeTypedStatus")!.PropertyType.Name);
        Assert.True(IsEnum(row.GetProperty("AcmeTypedState")!.PropertyType), row.GetProperty("AcmeTypedState")!.PropertyType.Name);
    }

    private static bool IsEnum(Type type) => (Nullable.GetUnderlyingType(type) ?? type).IsEnum;

    /// <summary>A .mib file is its own declaration: with no attribute and no class, its modules are classes beside the standard ones.</summary>
    [Fact]
    public void A_mib_file_is_all_a_module_takes()
    {
        string generated = Generate("", ("mibs/ACME-TYPED-TC.mib", Conventions), ("mibs/ACME-TYPED-MIB.mib", Module));

        Assert.Contains("namespace Fathom.Mibs", generated, StringComparison.Ordinal);
        Assert.Contains("class AcmeTypedMib", generated, StringComparison.Ordinal);
    }

    /// <summary>A module a class declares is that class's, whatever its name, and is not made a second time.</summary>
    [Fact]
    public void A_class_that_declares_a_module_keeps_it()
    {
        string generated = Generate("namespace Mine; [Fathom.MibModule(\"ACME-TYPED-MIB\")] public static partial class Typed;", ("ACME-TYPED-MIB.mib", Module));

        Assert.Contains("partial class Typed", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("class AcmeTypedMib", generated, StringComparison.Ordinal);
    }

    /// <summary>The standard modules a vendor's folder carries for its imports are Fathom.Mibs' already, and are not made twice.</summary>
    [Fact]
    public void A_standard_module_beside_the_vendors_is_not_compiled_twice()
    {
        string standard = Module.Replace("ACME-TYPED-MIB", "IF-MIB", StringComparison.Ordinal);

        Assert.DoesNotContain("class IfMib", Generate("", ("IF-MIB.mib", standard)), StringComparison.Ordinal);
        Assert.Contains("class IfMib", Generate("[assembly: Fathom.MibModules(Namespace = \"Mine\")]", ("IF-MIB.mib", standard)), StringComparison.Ordinal);
    }

    /// <summary>
    /// The modules a program was built with are one list: a project's own, and those a referenced project compiled, which
    /// declares them on its assembly.
    /// </summary>
    [Fact]
    public void Compiled_modules_are_one_list_a_references_included()
    {
        CSharpCompilation library = Compilation("vendor", "[assembly: Fathom.MibCompiled(typeof(Vendor.DoorMib))] namespace Vendor { public static class DoorMib { public static Fathom.MibModuleReference Module { get; } = null!; } }");

        string generated = Generate(Compilation("app", "", library.ToMetadataReference()), ("ACME-TYPED-MIB.mib", Module));

        Assert.Contains("[assembly: global::Fathom.MibCompiled(typeof(global::Fathom.Mibs.AcmeTypedMib))]", generated, StringComparison.Ordinal);
        Assert.Contains("global::Fathom.Mibs.AcmeTypedMib.Module,", generated, StringComparison.Ordinal);
        Assert.Contains("global::Vendor.DoorMib.Module,", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("typeof(global::Vendor.DoorMib)", generated, StringComparison.Ordinal);       // the library's to declare
        Assert.DoesNotContain("CompiledMibs", Generate(Compilation("plain", "")), StringComparison.Ordinal);
    }

    private static string Generate(params (string Path, string Text)[] files) => Generate("[assembly: Fathom.MibModules(Namespace = \"Vendor\")]", files);

    private static string Generate(string source, params (string Path, string Text)[] files) => Generate(Compilation("probe", source), files);

    private static CSharpCompilation Compilation(string name, string source, params MetadataReference[] references)
        => CSharpCompilation.Create(name,
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            // The facade too: Fathom's attributes derive from System.Runtime's Attribute, and unbound they carry no arguments.
            [.. new[] { typeof(object).Assembly, System.Reflection.Assembly.Load("System.Runtime"), typeof(MibModulesAttribute).Assembly }
                .Select(assembly => MetadataReference.CreateFromFile(assembly.Location)), .. references]);

    private static string Generate(CSharpCompilation compilation, params (string Path, string Text)[] files)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new MibSourceGenerator().AsSourceGenerator()],
            additionalTexts: [.. files.Select(file => (AdditionalText)new MibText(file.Path, file.Text))]);
        GeneratorDriverRunResult run = driver.RunGenerators(compilation, TestContext.Current.CancellationToken).GetRunResult();
        Assert.Empty(run.Results.Select(result => result.Exception).OfType<Exception>());
        return string.Concat(run.GeneratedTrees.Select(tree => tree.ToString()));
    }

    private sealed class MibText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    [Fact]
    public void Binary_octet_keys_preserve_structural_equality_and_fixed_size()
    {
        string binary = Conventions.Replace("Integer32 (1..100)", "OCTET STRING (SIZE (5..5))", StringComparison.Ordinal);
        string generated = Generate(("ACME-TYPED-MIB.mib", Module), ("ACME-TYPED-TC.mib", binary));
        Assert.Contains("Key(global::Fathom.Snmp.SnmpValue ", generated, StringComparison.Ordinal);
        Assert.Contains("SmiType.OctetString, 5)", generated, StringComparison.Ordinal);
    }
}
