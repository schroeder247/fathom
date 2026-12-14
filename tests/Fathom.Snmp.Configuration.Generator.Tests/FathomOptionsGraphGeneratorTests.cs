// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Collections.Immutable;
using Xunit;

namespace Fathom.Configuration.Generator.Tests;

/// <summary>
/// FA1002 and the section enum, driven through the generator driver: an <c>[OptionsSection]</c> type with no
/// property on the root is refused, and one with its property becomes a member of the generated enum.
/// </summary>
public sealed class FathomOptionsGraphGeneratorTests
{
    private const string Attribute = """
        namespace Fathom
        {
            public enum FathomOptionsCardinality { One, Many, Named }

            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class OptionsSectionAttribute : System.Attribute
            {
                public OptionsSectionAttribute(string key, FathomOptionsCardinality cardinality = FathomOptionsCardinality.One) { Key = key; Cardinality = cardinality; }
                public string Key { get; }
                public FathomOptionsCardinality Cardinality { get; }
                public int Order { get; set; }
            }
        }
        """;

    [Fact]
    public void A_section_type_without_a_root_property_is_refused()
    {
        (ImmutableArray<Diagnostic> diagnostics, _) = Run(Attribute + """
            namespace Fathom
            {
                public sealed partial class FathomConfiguration { }

                [OptionsSection("store")]
                public sealed class FathomStoreOptions { }
            }
            """);

        Diagnostic refusal = Assert.Single(diagnostics);
        Assert.Equal("FA1002", refusal.Id);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        Assert.Contains("'Store' property", refusal.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void A_section_with_its_root_property_becomes_a_member_of_the_section_enum()
    {
        (ImmutableArray<Diagnostic> diagnostics, string generated) = Run(Attribute + """
            namespace Fathom
            {
                public sealed partial class FathomConfiguration
                {
                    public FathomStoreOptions? Store { get; set; }
                }

                [OptionsSection("store", Order = 140)]
                public sealed class FathomStoreOptions { }
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("public enum FathomConfigurationSection", generated, StringComparison.Ordinal);
        Assert.Contains("FathomConfigurationSection.Store => \"store\"", generated, StringComparison.Ordinal);
    }

    private static (ImmutableArray<Diagnostic> Diagnostics, string Generated) Run(string source)
    {
        var compilation = CSharpCompilation.Create(
            "conformance",
            [CSharpSyntaxTree.ParseText(source)],
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("System.Runtime").Location),
            ],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new FathomOptionsGraphGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out ImmutableArray<Diagnostic> diagnostics);

        string generated = string.Concat(output.SyntaxTrees.Skip(1).Select(tree => tree.ToString()));
        return (diagnostics, generated);
    }
}
