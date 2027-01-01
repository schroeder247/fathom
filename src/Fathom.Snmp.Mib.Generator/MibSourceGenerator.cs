// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
// Implicit usings are on so the shared Fathom.Snmp.Core parser compiles here exactly as it does there.
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Fathom.Mib.Generator;

/// <summary>
/// The compile-time half of the MIB→types hybrid: every MIB module handed to the compiler as an
/// <c>AdditionalFiles</c> entry becomes a strongly-typed row <c>record</c> per conceptual table, bound
/// through <c>Fathom.IMibRowBound&lt;TRow&gt;</c>, plus a C# <c>enum</c> per enumerated column. These are the
/// "compiled against known modules" types; anything imported at run time still flows through the dynamic
/// service, and the two agree because they are read by the same parser.
/// </summary>
/// <remarks>
/// <para>
/// <b>The MIB module is the declaration.</b> ASN.1 describes classes and data, so the generator reads the
/// module itself — <c>SYNTAX</c>, the registering macro and the <c>::= { parent arc }</c> clause — with
/// <see cref="SmiParser"/>, the same parser <c>Fathom.Snmp.Core</c> uses at run time, compiled into this
/// assembly by source link. There is no descriptor beside the MIB, because a second model of a thing
/// always rots away from the thing (CONVENTIONS §2a): a MIB file cannot disagree with its own types.
/// </para>
/// <para>
/// Nothing here needs a resolved OID. A conceptual table's shape is entirely local — the row names the
/// table as its anchor, each column names the row — so a vendor module compiles on its own, without the
/// standard corpus and without resolving a single import.
/// </para>
/// </remarks>
[Generator]
public sealed class MibSourceGenerator : IIncrementalGenerator
{
    private const string GeneratedCode = "    [global::System.CodeDom.Compiler.GeneratedCode(\"Fathom.Snmp.Mib.Generator\", \"1.0\")]";

    private const string Category = "Fathom.Mib";

    private const string HelpLink = "https://schroeder247.github.io/fathom/articles/reference/mibs-as-types.html";

    /// <summary>FA2001 — the parser skipped a definition of a .mib file, or left a reference unresolved; the rest is generated.</summary>
    internal static readonly DiagnosticDescriptor DefinitionSkipped = new(
        id: "FA2001",
        title: "A MIB definition was skipped",
        messageFormat: "{0}: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The SMI parser could not read one definition of a module given as a .mib additional file, or could not resolve what it names. "
                     + "The module's other definitions are generated; this one is missing from its types, as it would be from the run-time import.",
        helpLinkUri: HelpLink);

    /// <summary>FA2002 — a .mib file holds no module the parser could read; nothing of it is generated.</summary>
    internal static readonly DiagnosticDescriptor ModuleUnreadable = new(
        id: "FA2002",
        title: "A MIB module could not be read",
        messageFormat: "{0}: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A .mib additional file that holds no module the SMI parser could read generates nothing; a class that asks for its module "
                     + "would be empty, so the build says why instead.",
        helpLinkUri: HelpLink);

    /// <summary>What the parser said about one file, as a value the pipeline can compare.</summary>
    private readonly record struct FileDiagnostic(SmiSeverity Severity, string Module, string Message, string Path, int Line);

    /// <summary>
    /// One parsed assignment, reduced to what emission needs. Every member is a string, an enum or a
    /// <see cref="uint"/>, so the struct's value equality is real value equality — which is exactly what
    /// the incremental pipeline's per-node cache compares. (<see cref="SmiRawDefinition"/> itself carries an
    /// <c>IReadOnlyList</c>, whose record equality is by reference, so it would defeat that cache.)
    /// </summary>
    private readonly struct Definition : IEquatable<Definition>
    {
        public Definition(SmiRawDefinition raw, bool octets = false)
        {
            Name = raw.Name;
            Module = raw.Module;
            Anchor = raw.Anchor;
            Kind = raw.Kind;
            Syntax = raw.Syntax ?? string.Empty;
            Octets = octets;
            // `::= { ifEntry 1 }` registers a direct child of ifEntry at arc 1. Anything else — an absolute
            // `{ iso org(3) dod(6) … }`, or a deeper relative path — is not a child of the name it cites,
            // so it gets an arc that sorts last and never claims a parent it does not have.
            Arc = raw.Anchor.Length > 0 && raw.SubIds.Count == 1 ? raw.SubIds[0] : uint.MaxValue;
        }

        /// <summary>The object descriptor, as the module spells it.</summary>
        public string Name { get; }

        /// <summary>The information module that registered it.</summary>
        public string Module { get; }

        /// <summary>The name it is registered under: the <c>ifEntry</c> of <c>::= { ifEntry 1 }</c>.</summary>
        public string Anchor { get; }

        /// <summary>The SMI macro that registered it — the parser calls every syntax-bearing object a scalar.</summary>
        public MibNodeKind Kind { get; }

        /// <summary>The SYNTAX clause verbatim, enumeration braces and all.</summary>
        public string Syntax { get; }

        /// <summary>Whether it is an OCTET STRING the module does not call text, so a <c>byte[]</c>.</summary>
        public bool Octets { get; }

        /// <summary>Its own sub-identifier under <see cref="Anchor"/>, or <see cref="uint.MaxValue"/> when it has none.</summary>
        public uint Arc { get; }

        public bool Equals(Definition other)
            => Name == other.Name && Module == other.Module && Anchor == other.Anchor
            && Kind == other.Kind && Syntax == other.Syntax && Octets == other.Octets && Arc == other.Arc;
        public override bool Equals(object? obj) => obj is Definition other && Equals(other);
        public override int GetHashCode() => (Name, Anchor).GetHashCode();
    }

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Parsing happens in the Select stage so the pipeline's per-node memoization applies: an unedited
        // module keeps its cached definitions, and only the module that changed is re-parsed. Emission then
        // runs over the whole collected set, because a table's columns can arrive from any of them.
        IncrementalValuesProvider<ImmutableArray<Definition>> modules = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".mib", StringComparison.OrdinalIgnoreCase))
            .Select(static (file, cancellationToken) => Read(file, cancellationToken));

        // What the parser said about each file, said by the build against that file: a definition it skipped (FA2001),
        // a file it could not read at all (FA2002). The run-time importer says the same of the same text.
        IncrementalValuesProvider<ImmutableArray<FileDiagnostic>> said = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".mib", StringComparison.OrdinalIgnoreCase))
            .Select(static (file, cancellationToken) => Diagnose(file, cancellationToken));
        context.RegisterSourceOutput(said, static (production, diagnostics) =>
        {
            foreach (FileDiagnostic diagnostic in diagnostics)
                production.ReportDiagnostic(Diagnostic.Create(
                    diagnostic.Severity is SmiSeverity.Error ? ModuleUnreadable : DefinitionSkipped,
                    // At the line the parser found it on, so the IDE opens the MIB there; the top of the file when it has none.
                    Location.Create(diagnostic.Path, default, new LinePositionSpan(new LinePosition(diagnostic.Line, 0), new LinePosition(diagnostic.Line, 0))),
                    diagnostic.Module,
                    diagnostic.Message));
        });

        // The classes an author declared for filling: [MibTree] and [MibTable] are shapes a caller chose, so they appear
        // only where a partial type asks. A module's own class needs no asking: see Asked, below.
        IncrementalValuesProvider<Hook> hooks = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Fathom.MibTreeAttribute",
            static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
            static (context, _) => Declared(context));

        context.RegisterSourceOutput(hooks.Collect().Combine(modules.Collect()), static (production, both) =>
        {
            (ImmutableArray<Hook> declared, ImmutableArray<ImmutableArray<Definition>> parsed) = both;
            if (declared.Length == 0) return;

            List<Definition> definitions = [.. parsed.SelectMany(static module => module)];
            foreach (Hook hook in declared)
                production.AddSource(
                    $"{(hook.Namespace.Length == 0 ? "" : hook.Namespace + ".")}{hook.Name}.MibModule.g.cs",
                    SourceText.From(Fill(hook, definitions), Encoding.UTF8));
        });

        // A whole module, the same way: a class the author declared with [MibModule("X")], filled with every
        // object X defines -- from the shipped corpus index and from the .mib files given to the compiler.
        IncrementalValuesProvider<Parsed> raw = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".mib", StringComparison.OrdinalIgnoreCase))
            .Select(static (file, cancellationToken) => new Parsed(file.Path, ReadRaw(file, cancellationToken)));
        // The conventions each file defines, so a column typed by one another file defines is its type (beta MIB-003: FnIndex
        // in FORTINET-CORE-MIB, used by FORTINET-FORTIGATE-MIB, made every such column a string).
        IncrementalValuesProvider<ImmutableArray<SmiTextualConvention>> defined = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".mib", StringComparison.OrdinalIgnoreCase))
            .Select(static (file, cancellationToken) => Conventions(file, cancellationToken));
        IncrementalValuesProvider<MibModuleEmitter.ModuleHook> moduleHooks = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Fathom.MibModuleAttribute",
            static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
            static (context, _) => DeclaredModule(context));

        // Every module in the .mib files is a class, declared by the generator itself: the file in the project is the
        // declaration, as a .proto or a .razor file is, and nothing else has to be said. [assembly: MibModules] chooses the
        // namespace or a part of the files; a [MibModule] class keeps its module for itself.
        IncrementalValueProvider<Directory?> compileAll = context.CompilationProvider.Select(static (compilation, _) => Asked(compilation));

        context.RegisterSourceOutput(moduleHooks.Collect().Combine(raw.Collect()).Combine(compileAll).Combine(defined.Collect()), static (production, all4) =>
        {
            (((ImmutableArray<MibModuleEmitter.ModuleHook> declared, ImmutableArray<Parsed> parsed), Directory? asked), ImmutableArray<ImmutableArray<SmiTextualConvention>> files) = all4;

            // The modules the files hold that no class declares.
            List<MibModuleEmitter.ModuleHook> hooks = [.. declared];
            if (asked is { } directory)
            {
                string[] compiled = directory.Compiled.Split('\n');
                var taken = new HashSet<string>(declared.Select(static hook => hook.Module), StringComparer.Ordinal);
                // Two modules may differ only in case or punctuation (AH-TRAP-MIB, Ah-Trap-MIB) and so want one class
                // name; the later in sorted order takes a numbered one, which is stable while the directory is.
                // Case-insensitively: CISCO-VSIMASTER-MIB and CISCO-VSI-MASTER-MIB are CiscoVsimasterMib and CiscoVsiMasterMib,
                // two legal classes, but the compiler compares generated file names ignoring case.
                var names = new HashSet<string>(declared.Select(static hook => $"{hook.Namespace}.{hook.Name}"), StringComparer.OrdinalIgnoreCase);
                foreach (string module in parsed.SelectMany(static file => file.Definitions).Select(static d => d.Module).Distinct(StringComparer.Ordinal).OrderBy(static m => m, StringComparer.Ordinal))
                {
                    if (!MibModuleEmitter.Matches(module, directory.Include) || !taken.Add(module)) continue;
                    string name = MibModuleEmitter.ClassOf(module);
                    // A vendor's folder carries the standard modules it imports: IF-MIB is Fathom.Mibs.IfMib already, and a
                    // second one would only be ambiguous. The same for a module a referenced project compiled.
                    if (compiled.Contains(name, StringComparer.Ordinal)) continue;
                    for (int n = 2; !names.Add($"{directory.Namespace}.{name}"); n++) name = MibModuleEmitter.ClassOf(module) + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    hooks.Add(new MibModuleEmitter.ModuleHook(directory.Namespace, name, module, Declare: true));
                }
            }

            if (asked is { Shipping: false } known) AddList(production, hooks, known.Referenced);
            if (hooks.Count == 0) return;

            ImmutableArray<MibModuleEmitter.Entry> shipped = MibModuleEmitter.Shipped;
            var conventions = new Dictionary<string, SmiTextualConvention>(StringComparer.Ordinal);
            foreach (SmiTextualConvention convention in files.SelectMany(static file => file)) conventions.TryAdd(convention.Name, convention);
            var lost = new List<SmiRawDefinition>();
            List<MibModuleEmitter.Entry> all = [.. MibModuleEmitter.Placed(parsed.SelectMany(static file => file.Definitions), shipped, conventions, lost), .. shipped];
            SayMissing(production, lost, hooks, parsed);
            var corpus = new MibModuleEmitter.CorpusIndex(all);                // indexed once, not once per module
            foreach (MibModuleEmitter.ModuleHook hook in hooks)
            {
                production.CancellationToken.ThrowIfCancellationRequested();
                production.AddSource(
                    $"{(hook.Namespace.Length == 0 ? "" : hook.Namespace + ".")}{hook.Name}.MibModule.g.cs",
                    SourceText.From(MibModuleEmitter.Fill(hook, corpus), Encoding.UTF8));
            }
        });

        // Rows, the same way: a record the author declared, filled with the table's columns.
        IncrementalValuesProvider<RowHook> rows = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Fathom.MibTableAttribute",
            static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax,
            static (context, _) => DeclaredRow(context));

        context.RegisterSourceOutput(rows.Collect().Combine(modules.Collect()), static (production, both) =>
        {
            (ImmutableArray<RowHook> declared, ImmutableArray<ImmutableArray<Definition>> parsed) = both;
            if (declared.Length == 0) return;

            List<Definition> definitions = [.. parsed.SelectMany(static module => module)];
            foreach (RowHook hook in declared)
                production.AddSource(
                    $"{(hook.Namespace.Length == 0 ? "" : hook.Namespace + ".")}{hook.Name}.MibTable.g.cs",
                    SourceText.From(FillRow(hook, definitions), Encoding.UTF8));
        });
    }

    /// <summary>One .mib file and the definitions it holds.</summary>
    private readonly record struct Parsed(string Path, ImmutableArray<SmiRawDefinition> Definitions);

    // What a module lost because its parent is in a file the project lacks (FA2001), as the run-time import says it: the class
    // came out empty, and only the first use of it failed, with a missing member (beta DEV-010). Of the modules compiled
    // here; another's is not this project's to mend.
    private static void SayMissing(SourceProductionContext production, List<SmiRawDefinition> lost, List<MibModuleEmitter.ModuleHook> hooks, ImmutableArray<Parsed> files)
    {
        var compiled = new HashSet<string>(hooks.Select(static hook => hook.Module), StringComparer.Ordinal);
        foreach (SmiMissingAnchor missing in SmiMissingAnchor.Of(lost.Where(d => compiled.Contains(d.Module))))
        {
            SmiDiagnostic said = missing.Diagnostic;
            string path = files.First(file => file.Definitions.Any(d => d.Module == missing.Module)).Path;
            production.ReportDiagnostic(Diagnostic.Create(DefinitionSkipped, Location.Create(path, default, default), said.Module, $"{said.Symbol}: {said.Message}"));
        }
    }

    /// <summary>
    /// Where the modules' classes go, which modules, the classes the references already hold there, one per line, and every
    /// module class a reference compiled, one per line. <paramref name="Shipping"/> is Fathom's own build, whose modules are the corpus.
    /// </summary>
    private readonly record struct Directory(string Namespace, string Include, string Compiled, string Referenced, bool Shipping);

    // The modules this program was built with, its own and its references', as the one list a MIB is given: composing them
    // stays a line the program writes (§5.9u), and never one per module. Its own are declared on the assembly too, for the
    // project that references this one.
    private static void AddList(SourceProductionContext production, List<MibModuleEmitter.ModuleHook> hooks, string referenced)
    {
        string[] own = [.. hooks.Select(static hook => $"global::{(hook.Namespace.Length == 0 ? "" : hook.Namespace + ".")}{hook.Name}").Distinct(StringComparer.Ordinal)];
        string[] all = [.. own, .. referenced.Split(['\n'], StringSplitOptions.RemoveEmptyEntries)];
        if (all.Length == 0) return;

        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        text.AppendLine("#nullable enable");
        foreach (string module in own) text.AppendLine(CultureInfo.InvariantCulture, $"[assembly: global::Fathom.MibCompiled(typeof({module}))]");
        text.AppendLine();
        text.AppendLine($"namespace {MibModuleEmitter.Namespace}");
        text.AppendLine("{");
        text.AppendLine("    /// <summary>The MIB modules this project was built with: its own, and those of the projects it references.</summary>");
        text.AppendLine(GeneratedCode);
        text.AppendLine("    internal static class CompiledMibs");
        text.AppendLine("    {");
        text.AppendLine("        /// <summary>Every one, for the MIB that should know their names: <c>services.AddSnmpMib(mib => mib.With(CompiledMibs.All))</c>.</summary>");
        text.AppendLine("        public static global::System.Collections.Generic.IReadOnlyList<global::Fathom.MibModuleReference> All =>");
        text.AppendLine("        [");
        foreach (string module in all) text.AppendLine(CultureInfo.InvariantCulture, $"            {module}.Module,");
        text.AppendLine("        ];");
        text.AppendLine("    }");
        text.AppendLine("}");
        production.AddSource($"{MibModuleEmitter.Namespace}.CompiledMibs.g.cs", SourceText.From(text.ToString(), Encoding.UTF8));
    }

    // What the references declared they compiled, that this project can name.
    private static string Referenced(Compilation compilation) => string.Join("\n", compilation.SourceModule.ReferencedAssemblySymbols
        .SelectMany(static assembly => assembly.GetAttributes())
        .Where(static attribute => attribute.AttributeClass?.ToDisplayString() == "Fathom.MibCompiledAttribute" && attribute.ConstructorArguments.Length == 1)
        .Select(static attribute => attribute.ConstructorArguments[0].Value as INamedTypeSymbol)
        .Where(static module => module is { DeclaredAccessibility: Accessibility.Public })
        .Select(static module => module!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
        .OrderBy(static name => name, StringComparer.Ordinal));

    // Null when the compilation has no Fathom to compile against: a project that has the generator but not the library.
    private static Directory? Asked(Compilation compilation)
    {
        if (compilation.GetTypeByMetadataName("Fathom.MibModuleAttribute") is not { } marker) return null;
        AttributeData? asked = compilation.Assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Fathom.MibModulesAttribute");
        string? named = asked?.NamedArguments.FirstOrDefault(n => n.Key == "Namespace").Value.Value as string;
        string? include = asked?.NamedArguments.FirstOrDefault(n => n.Key == "Include").Value.Value as string;

        string ns = named ?? MibModuleEmitter.Namespace;
        INamespaceSymbol? space = compilation.GlobalNamespace;
        foreach (string part in ns.Split(['.'], StringSplitOptions.RemoveEmptyEntries))
            space = space?.GetNamespaceMembers().FirstOrDefault(member => member.Name == part);
        IEnumerable<string> compiled = space is null ? [] : space.GetTypeMembers()
            .Where(type => type.DeclaredAccessibility is Accessibility.Public && !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
            .Select(static type => type.Name);
        return new Directory(ns, include ?? "*", string.Join("\n", compiled.OrderBy(static name => name, StringComparer.Ordinal)),
            Referenced(compilation), SymbolEqualityComparer.Default.Equals(marker.ContainingAssembly, compilation.Assembly));
    }

    private static ImmutableArray<Definition> Read(AdditionalText file, CancellationToken cancellationToken)
    {
        string text = file.GetText(cancellationToken)?.ToString() ?? string.Empty;

        // One configuration can hold several modules (RFC 3413 holds three) and each names itself, so the file
        // name is only the fallback for a headerless fragment.
        //
        // The parser's diagnostics are the build's, reported by their own stage (Diagnose, FA2001/FA2002).
        //
        // A column typed by a convention the file defines (`SYNTAX AcmeHealth`, an enumerated INTEGER) is that
        // convention's type: the SYNTAX is reduced through the file's own conventions before the type is chosen,
        // as the runtime compiler and the module emitter do, so the column is the enum and not a string.
        IReadOnlyList<SmiParsedModule> modules = SmiParser.ParseModules(text, Source(file.Path));
        var conventions = new Dictionary<string, SmiTextualConvention>(StringComparer.Ordinal);
        foreach (SmiTextualConvention convention in modules.SelectMany(static module => module.TextualConventions)) conventions.TryAdd(convention.Name, convention);
        return Reduced(modules).Select(raw => new Definition(raw, IsOctets(raw, conventions))).ToImmutableArray();
    }

    private static readonly Lazy<Dictionary<string, MibModuleEmitter.Entry>> ShippedConventions = new(static () => MibModuleEmitter.TypedBy(MibModuleEmitter.Shipped));

    private static bool IsOctets(SmiRawDefinition raw, Dictionary<string, SmiTextualConvention> conventions)
    {
        string tc = raw.SyntaxTypeName ?? string.Empty;
        (string syntax, string hint, _, bool text, _) = MibModuleEmitter.Convention(tc, raw.Syntax ?? string.Empty, conventions, ShippedConventions.Value);
        return Starts(syntax, "OCTET STRING") && !MibModuleEmitter.IsText(syntax, tc, hint, text);
    }

    // Every definition of a file, each SYNTAX reduced through the conventions the file defines.
    private static IEnumerable<SmiRawDefinition> Reduced(IReadOnlyList<SmiParsedModule> modules)
    {
        var conventions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SmiTextualConvention convention in modules.SelectMany(static module => module.TextualConventions))
            if (!conventions.ContainsKey(convention.Name)) conventions[convention.Name] = convention.Syntax;
        return modules.SelectMany(static module => module.Definitions).Select(raw => raw with { Syntax = Reduced(raw.Syntax, conventions) });
    }

    // A SYNTAX followed through the conventions that name it, to the type they are -- a guarded loop, since two
    // conventions in a malformed file may name each other. One the file does not define stays as written.
    private static string? Reduced(string? syntax, Dictionary<string, string> conventions)
    {
        for (int step = 0; step < 16 && syntax is not null; step++)
        {
            string head = syntax.TrimStart().Split([' ', '\t', '\r', '\n', '(', '{'], 2)[0];
            if (!conventions.TryGetValue(head, out string? reduced)) return syntax;
            syntax = reduced;
        }

        return syntax;
    }

    private static ImmutableArray<FileDiagnostic> Diagnose(AdditionalText file, CancellationToken cancellationToken)
    {
        string text = file.GetText(cancellationToken)?.ToString() ?? string.Empty;
        var diagnostics = new List<SmiDiagnostic>();
        _ = SmiParser.ParseModules(text, Source(file.Path), diagnostics);
        return diagnostics.Select(diagnostic => new FileDiagnostic(
            diagnostic.Severity,
            diagnostic.Module,
            diagnostic.Symbol is null ? diagnostic.Message : $"{diagnostic.Symbol}: {diagnostic.Message}",
            file.Path,
            diagnostic.Line is int line ? line - 1 : 0)).ToImmutableArray();
    }

    private static ImmutableArray<SmiTextualConvention> Conventions(AdditionalText file, CancellationToken cancellationToken)
    {
        string text = file.GetText(cancellationToken)?.ToString() ?? string.Empty;
        return SmiParser.ParseModules(text, Source(file.Path)).SelectMany(static module => module.TextualConventions).ToImmutableArray();
    }

    private static ImmutableArray<SmiRawDefinition> ReadRaw(AdditionalText file, CancellationToken cancellationToken)
    {
        string text = file.GetText(cancellationToken)?.ToString() ?? string.Empty;
        return Reduced(SmiParser.ParseModules(text, Source(file.Path))).ToImmutableArray();
    }

    private static MibModuleEmitter.ModuleHook DeclaredModule(GeneratorAttributeSyntaxContext context)
    {
        INamedTypeSymbol declared = (INamedTypeSymbol)context.TargetSymbol;
        string module = context.Attributes
            .SelectMany(attribute => attribute.ConstructorArguments)
            .Select(argument => argument.Value as string)
            .FirstOrDefault(value => value is not null) ?? string.Empty;
        return new MibModuleEmitter.ModuleHook(
            declared.ContainingNamespace.IsGlobalNamespace ? string.Empty : declared.ContainingNamespace.ToDisplayString(),
            declared.Name,
            module);
    }

    // The file name, which SmiParser uses only to name a fragment carrying no module header of its own.
    // RS1035 bans a compiler extension from File, Directory, Environment and Path.GetTempPath -- but not the
    // rest of Path, which is pure string work. Verified by building against each: the four are errors here
    // and GetFileNameWithoutExtension is not. So this is the framework's own call, not a hand-roll.
    private static string Source(string path) => Path.GetFileNameWithoutExtension(path);

    /// <summary>
    /// A class the author declared with <c>[MibTree]</c> for the build to fill. Strings only, so the
    /// incremental pipeline's per-node cache compares by value.
    /// </summary>
    private readonly struct Hook : IEquatable<Hook>
    {
        public Hook(string ns, string name, string modules)
        {
            Namespace = ns;
            Name = name;
            Modules = modules;
        }

        public string Namespace { get; }
        public string Name { get; }

        /// <summary>The modules it asked for, tab-separated; empty means every module compiled.</summary>
        public string Modules { get; }

        public bool Equals(Hook other) => Namespace == other.Namespace && Name == other.Name && Modules == other.Modules;
        public override bool Equals(object? obj) => obj is Hook other && Equals(other);
        public override int GetHashCode() => (Namespace, Name, Modules).GetHashCode();
    }

    private static Hook Declared(GeneratorAttributeSyntaxContext context)
    {
        INamedTypeSymbol declared = (INamedTypeSymbol)context.TargetSymbol;

        // No module named means every module the compiler was given: a module is where a definition was
        // written down, not part of what the object is, and RFC 2578 §3.5 registers them all into one tree.
        var modules = new List<string>();
        foreach (AttributeData attribute in context.Attributes)
            foreach (TypedConstant argument in attribute.ConstructorArguments)
                foreach (TypedConstant named in argument.Kind == TypedConstantKind.Array ? argument.Values : ImmutableArray.Create(argument))
                    if (named.Value is string module) modules.Add(module);

        return new Hook(
            declared.ContainingNamespace.IsGlobalNamespace ? string.Empty : declared.ContainingNamespace.ToDisplayString(),
            declared.Name,
            string.Join("\t", modules));
    }

    /// <summary>
    /// Fill one declared class with a typed OID for every readable object, flat and again by structure.
    /// </summary>
    /// <remarks>
    /// <b>Both, because they answer different questions.</b> The flat name is what you write when you know
    /// it — every SNMP tool calls the object <c>ifInOctets</c>, never its path. The tree is what you walk
    /// when you do not, which practitioner surveys put at the top of every list of SNMP difficulties and no
    /// command-line tool could ever offer. One parse, and neither costs the other.
    /// </remarks>
    private static string Fill(Hook hook, List<Definition> definitions)
    {
        string[] wanted = hook.Modules.Length == 0 ? [] : hook.Modules.Split('\t');
        Dictionary<string, Definition> byName = [];
        foreach (Definition definition in definitions) byName[definition.Name] = definition;

        // Readable objects only: a table and a row are structure, not-accessible by definition
        // (RFC 2578 §7.1.12), so an OID for one could never be read and would only invite the attempt.
        List<Placed> placed = [];
        foreach (Definition definition in definitions)
        {
            if (wanted.Length > 0 && !wanted.Contains(definition.Module, StringComparer.Ordinal)) continue;
            if (definition.Kind is not (MibNodeKind.Scalar or MibNodeKind.Column)) continue;
            if (Locate(definition, byName) is { } found) placed.Add(found);
        }

        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        text.AppendLine("// Generated by Fathom.Snmp.Mib.Generator into the class that asked for it. Do not edit.");
        text.AppendLine("#nullable enable");
        text.AppendLine();
        if (hook.Namespace.Length > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"namespace {hook.Namespace}");
            text.AppendLine("{");
        }

        string pad = hook.Namespace.Length > 0 ? "    " : "";
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}partial class {hook.Name}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}{{");

        if (placed.Count == 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    // No readable object was found among the MIB modules given to the compiler.");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    // Add the .mib file as an <AdditionalFiles> item.");
        }

        // Where each root sits is a corpus fact, resolved once on first use: RFC 2578 §3.5 lets another
        // module extend the registration tree, and requiring the build to hold every imported module would
        // mean a vendor MIB no longer compiles on its own.
        foreach (string root in placed.Select(p => p.Root).Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary>Where <c>{root}</c> sits, read from the corpus once.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    private static readonly global::Fathom.Snmp.Oid {RootField(root)} =");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}        global::Fathom.SnmpMib.Default.Resolve(\"{root}\").Oid;");
            text.AppendLine();
        }

        // A descriptor two modules register at DIFFERENT positions cannot be two properties of one name, so
        // the flat form takes one -- deterministically, the lower OID -- and says so. The path form reaches
        // both, which is the one thing a flat name never could.
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (Placed p in placed
            .OrderBy(p => p.Property, StringComparer.Ordinal)
            .ThenBy(p => string.Join(".", p.Arcs), StringComparer.Ordinal))
        {
            if (!taken.Add(p.Property))
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    // {p.Name} is also registered by {p.Module} at another position;");
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    //   reach that one by its path, which is what tells them apart.");
                continue;
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary><c>{p.Name}</c> — {p.Syntax} ({p.Module}).</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    public static global::Fathom.Snmp.Oid<{p.Clr}> {p.Property}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}        => new({RootField(p.Root)}{string.Concat(p.Arcs.Select(a => $".Append({a}u)"))});");
            text.AppendLine();
        }

        // Only what has structure nests. A scalar has no table and no row, so it IS a top-level name and
        // the flat property above is already it -- nesting it again would be the same member twice.
        List<Placed> structured = [.. placed.Where(one => one.Path.Length > 1)];
        if (structured.Count > 0) Nest(text, structured, [], pad + "    ", hook.Name);

        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}}}");
        if (hook.Namespace.Length > 0) text.AppendLine("}");
        return text.ToString();
    }

    /// <summary>An object, with where it sits and what it reads as.</summary>
    private readonly record struct Placed(string Name, string Property, string Module, string Syntax, string Clr, string Root, uint[] Arcs, string[] Path);

    // The chain from the object up to the first anchor no compiled module defines: that anchor is the root
    // the corpus has to place, and everything below it the build knows for certain.
    private static Placed? Locate(Definition definition, Dictionary<string, Definition> byName)
    {
        var arcs = new List<uint>();
        var path = new List<string> { definition.Name };
        Definition current = definition;
        bool first = true;

        for (int step = 0; step < 64; step++)
        {
            if (current.Arc == uint.MaxValue) return null;   // registered absolutely, or deeper than one arc
            arcs.Insert(0, current.Arc);

            // Only the levels SMI itself calls structure become levels here: a conceptual table and its row
            // (RFC 2578 §7.1.12). A plain OBJECT IDENTIFIER registration -- `interfaces`, `mib-2` -- is a
            // GROUP, an artefact of how OIDs were handed out, and naming it adds nothing a caller wanted.
            if (!first && current.Kind is MibNodeKind.Table or MibNodeKind.Row) path.Insert(0, current.Name);
            first = false;

            if (!byName.TryGetValue(current.Anchor, out Definition parent))
                return new Placed(
                    definition.Name,
                    Pascal(definition.Name),
                    definition.Module,
                    Readable(definition.Syntax),
                    // The BASE type, never the generated enum: that enum is nested in a declared row and a
                    // typed OID must not depend on whether a row was declared at all.
                    TypeOf(definition.Syntax),
                    current.Anchor,
                    [.. arcs],
                    [.. path]);

            current = parent;
        }

        return null;   // a cycle: two definitions anchored on each other
    }

    // The same objects, nested by the structure they sit in, so an editor can walk down to one whose name
    // nobody knew. Interior levels are static classes because a child OID sits INSIDE its parent -- it is
    // not a kind of it, and inheritance would say that it was.
    private static void Nest(StringBuilder text, List<Placed> placed, string[] prefix, string pad, string owner)
    {
        foreach (IGrouping<string, Placed> level in placed
            .Where(p => p.Path.Length > prefix.Length && p.Path.Take(prefix.Length).SequenceEqual(prefix, StringComparer.Ordinal))
            .GroupBy(p => p.Path[prefix.Length], StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string[] here = [.. prefix, level.Key];
            Placed[] leaf = [.. level.Where(p => p.Path.Length == here.Length)];
            bool deeper = level.Any(p => p.Path.Length > here.Length);

            if (leaf.Length > 0 && !deeper)
            {
                Placed one = leaf[0];
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}/// <summary><c>{one.Name}</c> — {one.Syntax} ({one.Module}).</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}public static global::Fathom.Snmp.Oid<{one.Clr}> {Pascal(level.Key)} => {owner}.{one.Property};");
                continue;
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}/// <summary>What is registered under <c>{level.Key}</c>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}public static class {Pascal(level.Key)}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}{{");
            Nest(text, placed, here, pad + "    ", owner);
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}}}");
        }
    }

    private static string RootField(string root) => "_at" + Pascal(root);

    // The SYNTAX clause on one line for a doc comment: an enumeration runs over several and would otherwise
    // be cut mid-brace.
    private static string Readable(string syntax)
    {
        if (syntax.Length == 0) return "no syntax";
        string flat = string.Join(" ", syntax.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 48 ? flat : flat[..47] + "…";
    }


    /// <summary>A record the author declared with <c>[MibTable("…")]</c>, and the table it asked for.</summary>
    private readonly struct RowHook : IEquatable<RowHook>
    {
        public RowHook(string ns, string name, string keyword, string table)
        {
            Namespace = ns;
            Name = name;
            Keyword = keyword;
            Table = table;
        }

        public string Namespace { get; }
        public string Name { get; }

        /// <summary>How it was declared, so the generated half matches: <c>record</c>, <c>record struct</c>, <c>class</c>.</summary>
        public string Keyword { get; }

        public string Table { get; }

        public bool Equals(RowHook other)
            => Namespace == other.Namespace && Name == other.Name && Keyword == other.Keyword && Table == other.Table;
        public override bool Equals(object? obj) => obj is RowHook other && Equals(other);
        public override int GetHashCode() => (Namespace, Name, Keyword, Table).GetHashCode();
    }

    private static RowHook DeclaredRow(GeneratorAttributeSyntaxContext context)
    {
        INamedTypeSymbol declared = (INamedTypeSymbol)context.TargetSymbol;
        string table = context.Attributes
            .SelectMany(attribute => attribute.ConstructorArguments)
            .Select(argument => argument.Value as string)
            .FirstOrDefault(value => value is not null) ?? string.Empty;

        return new RowHook(
            declared.ContainingNamespace.IsGlobalNamespace ? string.Empty : declared.ContainingNamespace.ToDisplayString(),
            declared.Name,
            declared.IsRecord ? (declared.IsValueType ? "record struct" : "record") : (declared.IsValueType ? "struct" : "class"),
            table);
    }

    /// <summary>Fill one declared record with a table's columns, and with the binding a read needs.</summary>
    private static string FillRow(RowHook hook, List<Definition> definitions)
    {
        Dictionary<string, Definition> byName = [];
        foreach (Definition definition in definitions) byName[definition.Name] = definition;

        // The conceptual row is the SEQUENCE registered under the table, and the columns are registered
        // under that row (RFC 2578 §7.1.12).
        Definition? entry = definitions
            .Where(d => d.Kind == MibNodeKind.Row && byName.TryGetValue(d.Anchor, out Definition table) && Same(table.Name, hook.Table))
            .Select(d => (Definition?)d)
            .FirstOrDefault();

        List<Definition> columns = entry is null ? [] : [.. definitions
            .Where(d => d.Kind == MibNodeKind.Scalar && Same(d.Anchor, entry.Value.Name))
            .GroupBy(static d => d.Name, StringComparer.Ordinal)
            .Select(static same => same.First())
            .OrderBy(static d => d.Arc)
            .ThenBy(static d => d.Name, StringComparer.Ordinal)];

        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        text.AppendLine("// Generated by Fathom.Snmp.Mib.Generator into the record that asked for it. Do not edit.");
        text.AppendLine("#nullable enable");
        text.AppendLine();
        if (hook.Namespace.Length > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"namespace {hook.Namespace}");
            text.AppendLine("{");
        }

        string pad = hook.Namespace.Length > 0 ? "    " : "";
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}partial {hook.Keyword} {hook.Name} : global::Fathom.IMibRowBound<{hook.Name}>");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}{{");

        if (columns.Count == 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    // No table called '{hook.Table}' was found among the MIB modules given to the");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    // compiler, or it declares no columns. Add the .mib file as an <AdditionalFiles> item.");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary>The table these rows come from.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    public static string Table => \"{hook.Table}\";");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary>Bind one row.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    public static {hook.Name} Bind(global::Fathom.SnmpRow row) => new();");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}}}");
            if (hook.Namespace.Length > 0) text.AppendLine("}");
            return text.ToString();
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary>The table these rows come from.</summary>");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    public static string Table => \"{hook.Table}\";");
        text.AppendLine();

        // An enumerated INTEGER is a C# enum written in another language, so it becomes one -- nested in the
        // record the author declared rather than loose in a namespace nobody chose. It cannot take the
        // column's own name, which the property already has, so it is the column's name plus Value.
        foreach (Definition column in columns.Where(IsEnumerated))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary>What <c>{column.Name}</c> can be ({column.Module}).</summary>");
            text.AppendLine(GeneratedCode.Replace("    [", pad + "    [", StringComparison.Ordinal));
            // BITS names bit positions, any number set at once: a [Flags] enum whose member n is 1 << n.
            bool flags = IsFlags(column);
            if (flags) text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    [global::System.Flags]");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    public enum {EnumName(column)}{(flags ? " : ulong" : "")}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    {{");
            List<(string Label, long Value, string Member)> members = [.. Members(column)];
            if (flags && !members.Any(m => m.Member == "None"))
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}        /// <summary>No bit set.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}        None = 0,");
            }
            foreach ((string label, long value, string member) in members)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}        /// <summary>The module's <c>{label}({value})</c>{(flags ? $": bit {value}" : "")}.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{pad}        {member} = {(flags ? $"1UL << {value}" : value.ToString(System.Globalization.CultureInfo.InvariantCulture))},");
            }
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    }}");
            text.AppendLine();
        }

        // A column the agent did not report is ABSENT, and null is how absence is spelled: a default would make "no
        // description" and "an empty one", or "not reported" and "zero", the same reading.
        foreach (Definition column in columns)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary><c>{column.Name}</c> — {Readable(column.Syntax)} ({column.Module}).</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    public {PropertyType(column)}? {Pascal(column.Name)} {{ get; init; }}");
        }

        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    /// <summary>Bind one row. A column the agent did not report is null.</summary>");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    public static {hook.Name} Bind(global::Fathom.SnmpRow row) => new()");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    {{");
        int at = 0;
        foreach (Definition column in columns)
        {
            string local = $"cell{(at++).ToString(CultureInfo.InvariantCulture)}";
            // A sparse row is normal: an agent reports the columns it implements, and the others are null.
            string read = $"row.TryGetValue(\"{column.Name}\", out var {local}) && !{local}.IsException ? {local}.As<{PropertyType(column)}>() : null";
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}        {Pascal(column.Name)} = {read},");
        }
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}    }};");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}}}");
        if (hook.Namespace.Length > 0) text.AppendLine("}");
        return text.ToString();
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.Ordinal);

    // Hand-rolled because the BCL has no Pascal-case policy: TextInfo.ToTitleCase is culture-sensitive
    // (and InvariantGlobalization is on repo-wide) and also lower-cases the tail, which would turn
    // ifInOctets into Ifinoctets; JsonNamingPolicy ships camel, kebab and snake, never Pascal.
    private static string Pascal(string name)
    {
        var text = new StringBuilder(name.Length);
        bool upper = true;
        foreach (char c in name)
        {
            if (c == '-' || c == '_') { upper = true; continue; }
            text.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }
        return text.Length == 0 ? "_" : text.ToString();
    }

    // The C# type for a MIB syntax — real SMI structs and BCL types, so the generated code reads like
    // native declarations (Counter32, System.TimeSpan, System.Net.IPAddress, …). One generic reader
    // (SnmpTable.Value<T>) covers all of them via SnmpValue.As<T>. SMIv1 spells two of them without their
    // width (Counter, Gauge), which is why these match on a prefix rather than on the whole word.
    private static string TypeOf(string syntax) => syntax switch
    {
        _ when Starts(syntax, "Counter64") => "global::Fathom.Snmp.Counter64",
        _ when Starts(syntax, "Counter") => "global::Fathom.Snmp.Counter32",
        _ when Starts(syntax, "TimeTicks") => "global::System.TimeSpan",
        _ when Starts(syntax, "Gauge") || Starts(syntax, "Unsigned") => "uint",
        _ when Starts(syntax, "IpAddress") => "global::System.Net.IPAddress",
        _ when Starts(syntax, "OBJECT IDENTIFIER") => "global::Fathom.Snmp.Oid",
        _ when Starts(syntax, "Opaque") => "byte[]",
        _ when Starts(syntax, "BITS") => "byte[]",
        _ when Starts(syntax, "OCTET STRING") || Starts(syntax, "DisplayString") => "string",
        _ when Starts(syntax, "INTEGER") || Starts(syntax, "Integer") => "int",
        _ => "string",
    };

    // An enumerated INTEGER object becomes a generated enum; its property/column uses that enum type. BITS
    // names bit positions in an OCTET STRING, any number set at once, so it becomes a [Flags] enum (SnmpValue.As
    // reads member n as bit n, RFC 3417 §8(3)) -- unless it names a bit past 63, when it stays its octets.
    private static bool IsEnumerated(Definition definition)
        => ((Starts(definition.Syntax, "INTEGER") || Starts(definition.Syntax, "Integer")) && SmiParser.NamedNumbers(definition.Syntax).Count > 0)
        || IsFlags(definition);

    private static bool IsFlags(Definition definition)
        => Starts(definition.Syntax, "BITS") && SmiParser.NamedNumbers(definition.Syntax) is { Count: > 0 } bits && bits.All(bit => bit.Value is >= 0 and < 64);

    private static string PropertyType(Definition definition)
        => IsEnumerated(definition) ? EnumName(definition) : definition.Octets ? "byte[]" : TypeOf(definition.Syntax);

    private static string EnumName(Definition definition) => Pascal(definition.Name) + "Value";

    // The module's own labels, made into member names. A label that survives as nothing (a name of pure
    // punctuation) and a collision after Pascal-casing both still have to produce a compilable enum.
    private static IEnumerable<(string Label, long Value, string Member)> Members(Definition column)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (SmiNamedNumber number in SmiParser.NamedNumbers(column.Syntax))
        {
            string member = EnumMember(number.Name);
            if (member.Length == 0) member = "_" + number.Value;
            while (!used.Add(member)) member += "_";
            yield return (number.Name, number.Value, member);
        }
    }

    private static string EnumMember(string name)
    {
        var text = new StringBuilder();
        bool upper = true;
        foreach (char c in name.Trim())
        {
            if (char.IsLetterOrDigit(c)) { text.Append(upper ? char.ToUpperInvariant(c) : c); upper = false; }
            else upper = true;
        }
        if (text.Length > 0 && char.IsDigit(text[0])) text.Insert(0, '_');
        return text.ToString();
    }

    private static bool Starts(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);
}
