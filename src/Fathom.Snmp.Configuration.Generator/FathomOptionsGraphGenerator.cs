// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Fathom.Configuration.Generator;

/// <summary>
/// <b>The one config object, generated from the classes.</b> Every options type carrying
/// <c>[OptionsSection("targets", …)]</c> becomes a property of <c>FathomConfiguration</c> and a member of
/// the <c>FathomConfigurationSection</c> enum. Nothing lists the sections: the set of types carrying the
/// attribute IS the list, and it is read at compile time.
/// <para>
/// Two artifacts, doing two jobs. The <b>partial class</b> means a section type that exists has a key — you
/// cannot declare one and forget the property. The <b>enum</b> means a section that exists must be composed:
/// the composition root switches over it exhaustively, so a new member stops the file-composition path
/// compiling until somebody says what builds it. Between them, "a configurable thing with no configuration
/// key" and "a configuration key nothing composes" are both unrepresentable rather than checkable.
/// </para>
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class FathomOptionsGraphGenerator : IIncrementalGenerator
{
    internal const string AttributeName = "Fathom.OptionsSectionAttribute";
    internal const string RootName = "Fathom.FathomConfiguration";

    /// <summary>
    /// A section type exists but the root has no property for it, so nothing can bind or compose it.
    /// </summary>
    /// <remarks>
    /// A diagnostic rather than an emitted property because source generators cannot see one another's
    /// output: a property emitted here would be invisible to the framework's configuration binding
    /// generator, and the key would exist in the type system while binding to nothing at all.
    /// </remarks>
    private static readonly DiagnosticDescriptor MissingSection = new(
        id: "FA1002",
        title: "An [OptionsSection] type needs a property on the options graph",
        messageFormat: "'{0}' declares itself a configuration section, but FathomConfiguration has no '{1}' property, so nothing can bind or compose it. Add the property to FathomConfiguration.",
        category: "Fathom.Configuration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: "https://schroeder247.github.io/fathom/articles/reference/conventions.html");

    /// <summary>Wire the pipeline: every <c>[OptionsSection]</c> type, folded into the root and the enum.</summary>
    /// <param name="context">The generator initialization context.</param>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<Section?> sections = context.SyntaxProvider
            .ForAttributeWithMetadataName(AttributeName, static (_, _) => true, static (ctx, _) => Read(ctx));

        IncrementalValueProvider<(ImmutableArray<Section?> Sections, RootShape Root)> collected =
            sections.Collect().Combine(context.CompilationProvider.Select(static (c, _) => ReadRoot(c)));

        context.RegisterSourceOutput(collected, static (spc, input) =>
        {
            // Only the assembly that DECLARES the root grows it. A downstream assembly sees the same
            // attributes through metadata but must not emit a second, conflicting half of the partial.
            if (!input.Root.Owned) return;
            // The sections declared here, and those a lower layer declares: a part's own options (the MIB corpus, the
            // resilience pipelines) carry the attribute where they are declared, beneath the assembly that owns the root.
            List<Section> all = input.Sections.Where(s => s != null).Select(s => s!).Concat(input.Root.Referenced).ToList();
            all.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Key, b.Key));
            if (all.Count == 0) return;
            // The root's section PROPERTIES are not emitted, and cannot be: source generators all run
            // against the same input compilation, so the framework's configuration binding generator would
            // never see a property emitted here -- the key would exist in the type system and bind to
            // nothing at all, silently. The property is written by hand and FA1002 refuses the build when
            // one is missing, so a section still cannot be forgotten.
            foreach (Section section in all)
                if (!input.Root.Properties.Contains(section.Property))
                    spc.ReportDiagnostic(Diagnostic.Create(MissingSection, section.Location, section.Bare, section.Property));

            spc.AddSource("FathomConfigurationSection.g.cs", SourceText.From(Sections(all), Encoding.UTF8));
        });
    }

    /// <summary>Whether this assembly declares the root, and which section properties it already has.</summary>
    private static RootShape ReadRoot(Compilation compilation)
    {
        INamedTypeSymbol? root = compilation.Assembly.GetTypeByMetadataName(RootName);
        if (root == null) return new RootShape(false, ImmutableHashSet<string>.Empty, ImmutableArray<Section>.Empty);

        ImmutableArray<Section>.Builder referenced = ImmutableArray.CreateBuilder<Section>();
        foreach (IAssemblySymbol assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            if (assembly.Name.StartsWith("Fathom.", StringComparison.Ordinal))
                Collect(assembly.GlobalNamespace, referenced);

        return new RootShape(
            true,
            root.GetMembers().OfType<IPropertySymbol>().Select(p => p.Name).ToImmutableHashSet(StringComparer.Ordinal),
            referenced.ToImmutable());
    }

    // Every type a referenced Fathom assembly declares with the attribute, read as the syntax provider reads one here.
    private static void Collect(INamespaceSymbol space, ImmutableArray<Section>.Builder sections)
    {
        foreach (INamespaceOrTypeSymbol member in space.GetMembers())
        {
            if (member is INamespaceSymbol inner) Collect(inner, sections);
            else if (member is INamedTypeSymbol type
                && type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == AttributeName) is { } attribute
                && Read(type, attribute) is { } section)
                sections.Add(section);
        }
    }

    private readonly struct RootShape
    {
        public RootShape(bool owned, ImmutableHashSet<string> properties, ImmutableArray<Section> referenced)
        {
            Owned = owned;
            Properties = properties;
            Referenced = referenced;
        }

        public bool Owned { get; }

        public ImmutableHashSet<string> Properties { get; }

        public ImmutableArray<Section> Referenced { get; }
    }

    private static Section? Read(GeneratorAttributeSyntaxContext context)
        => context.TargetSymbol is INamedTypeSymbol type && context.Attributes.FirstOrDefault() is { } attribute ? Read(type, attribute) : null;

    private static Section? Read(INamedTypeSymbol type, AttributeData attribute)
    {
        if (attribute.ConstructorArguments.Length == 0) return null;
        if (attribute.ConstructorArguments[0].Value is not string key || key.Length == 0) return null;

        int cardinality = attribute.ConstructorArguments.Length > 1 && attribute.ConstructorArguments[1].Value is int c ? c : 0;
        int order = 0;
        foreach (KeyValuePair<string, TypedConstant> named in attribute.NamedArguments)
            if (named.Key == "Order" && named.Value.Value is int o) order = o;

        string qualified = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return new Section(key, qualified, Pascal(key), cardinality, order, type.Locations.FirstOrDefault());
    }

    private static string Sections(List<Section> sections)
    {
        var text = new StringBuilder();
        text.AppendLine(Header);
        text.AppendLine("namespace Fathom;");
        text.AppendLine();
        text.AppendLine("/// <summary>");
        text.AppendLine("/// Every section of the one options graph, in composition order — the compile-time statement of");
        text.AppendLine("/// \"everything that is configurable\". Generated from the <c>[OptionsSection]</c> types, so a section");
        text.AppendLine("/// that exists is a member here, and a composition root switching over this exhaustively cannot");
        text.AppendLine("/// silently skip one: adding a section stops it compiling until somebody says what builds it.");
        text.AppendLine("/// </summary>");
        text.AppendLine("public enum FathomConfigurationSection");
        text.AppendLine("{");
        foreach (Section section in sections)
        {
            text.AppendLine("    /// <summary>The <c>" + section.Key + ":</c> section — <see cref=\"" + section.Bare + "\"/>.</summary>");
            text.AppendLine("    " + section.Property + ",");
        }
        text.AppendLine("}");
        text.AppendLine();
        text.AppendLine("/// <summary>The sections as data: their order, their file keys, and the type each one binds.</summary>");
        text.AppendLine("public static class FathomConfigurationSections");
        text.AppendLine("{");
        text.AppendLine("    /// <summary>Every section, in the order the composition root applies them.</summary>");
        text.AppendLine("    public static global::System.Collections.Generic.IReadOnlyList<FathomConfigurationSection> InOrder { get; } = new[]");
        text.AppendLine("    {");
        foreach (Section section in sections)
            text.AppendLine("        FathomConfigurationSection." + section.Property + ",");
        text.AppendLine("    };");
        text.AppendLine();
        text.AppendLine("    /// <summary>The section's key inside the <c>snmp</c> section of a config file.</summary>");
        text.AppendLine("    /// <param name=\"section\">The section.</param>");
        text.AppendLine("    /// <returns>The file key.</returns>");
        text.AppendLine("    public static string Key(FathomConfigurationSection section) => section switch");
        text.AppendLine("    {");
        foreach (Section section in sections)
            text.AppendLine("        FathomConfigurationSection." + section.Property + " => \"" + section.Key + "\",");
        text.AppendLine("        _ => throw new global::System.ComponentModel.InvalidEnumArgumentException(nameof(section), (int)section, typeof(FathomConfigurationSection)),");
        text.AppendLine("    };");
        text.AppendLine();
        text.AppendLine("    /// <summary>The options type the section binds — the class the shape is declared on.</summary>");
        text.AppendLine("    /// <param name=\"section\">The section.</param>");
        text.AppendLine("    /// <returns>The options type.</returns>");
        text.AppendLine("    public static global::System.Type OptionsType(FathomConfigurationSection section) => section switch");
        text.AppendLine("    {");
        foreach (Section section in sections)
            text.AppendLine("        FathomConfigurationSection." + section.Property + " => typeof(" + section.Type + "),");
        text.AppendLine("        _ => throw new global::System.ComponentModel.InvalidEnumArgumentException(nameof(section), (int)section, typeof(FathomConfigurationSection)),");
        text.AppendLine("    };");
        text.AppendLine("}");
        return text.ToString();
    }

    private const string Header =
        "// <auto-generated/>\n"
        + "// Generated by Fathom.Snmp.Configuration.Generator from the [OptionsSection] types. Do not edit: the\n"
        + "// sections are declared on the options types themselves, which is the one place they live.\n"
        + "#nullable enable\n";

    // targets -> Targets; security -> Security. A ROOT key is a single word by construction — a nested
    // section's key is its property path, which needs no declaration — so this is the whole rule.
    private static string Pascal(string key)
        => key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key.Substring(1);

    private sealed class Section
    {
        public Section(string key, string type, string property, int cardinality, int order, Location? location = null)
        {
            Location = location;
            Key = key;
            Type = type;
            Bare = type.StartsWith("global::", StringComparison.Ordinal) ? type.Substring("global::".Length) : type;
            Property = property;
            Cardinality = cardinality;
            Order = order;
        }

        public Location? Location { get; }
        public string Key { get; }
        public string Type { get; }
        public string Bare { get; }
        public string Property { get; }
        public int Cardinality { get; }
        public int Order { get; }

        public override bool Equals(object? obj)
            => obj is Section other && Key == other.Key && Type == other.Type
               && Cardinality == other.Cardinality && Order == other.Order;

        public override int GetHashCode() => Key.GetHashCode() ^ Type.GetHashCode() ^ Cardinality ^ Order;
    }
}
