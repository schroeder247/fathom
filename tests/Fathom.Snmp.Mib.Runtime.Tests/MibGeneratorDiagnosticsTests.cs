// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
extern alias generator;

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using MibSourceGenerator = generator::Fathom.Mib.Generator.MibSourceGenerator;

namespace Fathom.Mib.Runtime.Tests;

/// <summary>
/// <b>The build says what it could not read in a .mib file.</b> The source generator parsed each file with the SDK's
/// parser and dropped what the parser said, so a definition it skipped was simply missing from the types, and a file
/// that was no MIB at all generated nothing, in silence; the run-time import said the same text's problems aloud.
/// </summary>
public sealed class MibGeneratorDiagnosticsTests
{
    [Fact]
    public void A_skipped_definition_is_a_warning_and_an_unreadable_file_an_error_on_that_file()
    {
        const string Skips = """
            ACME-TRAP-MIB DEFINITIONS ::= BEGIN
            acmeLost TRAP-TYPE
                DESCRIPTION "No ENTERPRISE, so no notification."
                ::= 1
            END
            """;

        ImmutableArray<Diagnostic> said = Run(("mibs/ACME-TRAP-MIB.mib", Skips), ("mibs/README.mib", "these are the vendor's MIBs"));

        Diagnostic skipped = Assert.Single(said, d => d.Id == "FA2001");
        Assert.Equal(DiagnosticSeverity.Warning, skipped.Severity);
        Assert.Equal("mibs/ACME-TRAP-MIB.mib", skipped.Location.GetLineSpan().Path);
        Assert.Equal(1, skipped.Location.GetLineSpan().StartLinePosition.Line);                 // the trap's own line, from 0: the IDE opens it there
        Assert.Contains("acmeLost", skipped.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

        Diagnostic unreadable = Assert.Single(said, d => d.Id == "FA2002");
        Assert.Equal(DiagnosticSeverity.Error, unreadable.Severity);
        Assert.Equal("mibs/README.mib", unreadable.Location.GetLineSpan().Path);
        Assert.Contains("not a MIB module", unreadable.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_the_parser_reads_whole_says_nothing()
    {
        const string Clean = """
            ACME-CLEAN-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises FROM SNMPv2-SMI;
            acmeClean OBJECT IDENTIFIER ::= { enterprises 9996 }
            END
            """;

        Assert.DoesNotContain(Run(("ACME-CLEAN-MIB.mib", Clean)), d => d.Id.StartsWith("FA2", StringComparison.Ordinal));
    }

    private static ImmutableArray<Diagnostic> Run(params (string Path, string Text)[] files)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new MibSourceGenerator().AsSourceGenerator()],
            additionalTexts: [.. files.Select(file => (AdditionalText)new MibText(file.Path, file.Text))]);
        return driver.RunGenerators(CSharpCompilation.Create("probe"), TestContext.Current.CancellationToken).GetRunResult().Diagnostics;
    }

    private sealed class MibText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
