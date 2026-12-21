// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Microsoft.Extensions.FileSystemGlobbing;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// Resolves parsed <see cref="SmiRawDefinition"/>s into <see cref="MibNode"/>s: it walks each
/// definition's parent chain to an absolute OID, using the other definitions in the same import and the
/// already-loaded base corpus as the symbol table, plus the well-known roots. A fixpoint loop handles
/// forward and cross-module references (a MIB may name a parent defined later or in another file).
/// </summary>
public static class SmiImporter
{
    /// <summary>
    /// Parse and resolve MIB text against an optional base provider. Each text is split into its information
    /// modules on every <c>DEFINITIONS ::= BEGIN … END</c> block (RFC 2578 §3 — a file may hold several) and
    /// each module is named from its own header; the pair's name is the <i>source</i> (a file name), used in
    /// diagnostics and as the module name only for a headerless fragment. The result reads as the resolved
    /// nodes and as its <see cref="MibImportResult.Modules"/>.
    /// </summary>
    /// <param name="sources">The (source-name, text) pairs to import.</param>
    /// <param name="baseProvider">An already-loaded corpus to resolve cross-module anchors against.</param>
    /// <param name="logger">An optional logger for import diagnostics; omit for no logging.</param>
    /// <param name="diagnostics">An optional sink for parse/resolve problems (the same ones the result carries); pass a list to inspect what was skipped or unresolved.</param>
    public static MibImportResult Import(IEnumerable<(string Source, string Text)> sources, SnmpMib? baseProvider = null, ILogger? logger = null, ICollection<SmiDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return Measured(() => Read(sources, baseProvider, logger ?? NullLogger.Instance, diagnostics));
    }

    // One import, whichever verb asked for it: its span, and its duration beside it.
    internal static MibImportResult Measured(Func<(MibImportResult Imported, int Modules)> import)
    {
        using Activity? activity = FathomTracing.Source.StartActivity(FathomTelemetryNames.SpanMibImport);
        long started = TimeProvider.System.GetTimestamp();
        try
        {
            (MibImportResult imported, int modules) = import();
            FathomMetrics.MibImportDuration.Record(TimeProvider.System.GetElapsedTime(started).TotalSeconds);
            if (activity is { IsAllDataRequested: true })
                activity.SetTag(FathomTelemetryNames.TagMibModules, modules)
                    .SetTag(FathomTelemetryNames.TagMibObjects, imported.Count)
                    .SetTag(FathomTelemetryNames.TagMibErrors, imported.ErrorCount);
            return imported;
        }
        catch (Exception failure)
        {
            FathomMetrics.MibImportDuration.Record(TimeProvider.System.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure)));
            activity.Fail(failure);
            throw;
        }
    }

    // CA1031: one malformed module must not abort the corpus; the failure is a diagnostic AND a log line (2003).
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "One malformed module must not abort a corpus import: the failure is reported to the diagnostics sink and logged (event 2003), and every other module still resolves.")]
    internal static (MibImportResult Imported, int Modules) Read(IEnumerable<(string Source, string Text)> sources, SnmpMib? baseProvider, ILogger logger, ICollection<SmiDiagnostic>? diagnostics)
    {
        var collected = new List<SmiDiagnostic>();
        var raws = new List<SmiRawDefinition>();
        var conventions = new Dictionary<string, SmiTextualConvention>(StringComparer.Ordinal);
        int moduleCount = 0;
        foreach ((string source, string text) in sources)
        {
            try
            {
                foreach (SmiParsedModule module in SmiParser.ParseModules(text, source, collected))
                {
                    moduleCount++;
                    raws.AddRange(module.Definitions);
                    // First definition of a name wins, as for objects: a corpus with two DisplayStrings has
                    // one of them, deterministically, rather than whichever module was read last.
                    foreach (SmiTextualConvention convention in module.TextualConventions)
                        conventions.TryAdd(convention.Name, convention);
                }
            }
            catch (Exception ex)
            {
                logger.ModuleParseFailed(source, ex);
                collected.Add(new SmiDiagnostic(SmiSeverity.Error, source, $"parse failed: {ex.GetType().Name}: {ex.Message}"));
            }
        }
        IReadOnlyList<MibNode> nodes = Resolve(raws, baseProvider, logger, collected, conventions);
        logger.ModulesImported(moduleCount, nodes.Count);
        if (diagnostics is not null) foreach (SmiDiagnostic d in collected) diagnostics.Add(d);
        return (new MibImportResult(nodes, collected), moduleCount);
    }

    /// <summary>Resolve already-parsed definitions to OIDs.</summary>
    /// <param name="definitions">The parsed definitions to resolve.</param>
    /// <param name="baseProvider">An already-loaded corpus to resolve cross-module anchors against.</param>
    /// <param name="logger">An optional logger; unresolved definitions are logged as warnings.</param>
    /// <param name="diagnostics">An optional sink; each definition whose anchor never resolves is reported here.</param>
    /// <param name="conventions">The textual conventions in scope, so a SYNTAX clause naming one resolves.</param>
    public static IReadOnlyList<MibNode> Resolve(IReadOnlyList<SmiRawDefinition> definitions, SnmpMib? baseProvider = null, ILogger? logger = null, ICollection<SmiDiagnostic>? diagnostics = null, IReadOnlyDictionary<string, SmiTextualConvention>? conventions = null)
    {
        conventions ??= System.Collections.Frozen.FrozenDictionary<string, SmiTextualConvention>.Empty;
        ArgumentNullException.ThrowIfNull(definitions);
        logger ??= NullLogger.Instance;
        // A descriptor is unique within its module, not across modules (RFC 2578 §3.1): two vendors may each define
        // `products`, and each module's `{ products 1 }` means its own. So what a definition resolved to is kept by
        // (module, descriptor), and an anchor is looked for in the definition's own module first; only a descriptor
        // the module does not define falls to the first other module that resolved it, then to the base corpus.
        var resolved = new Dictionary<(string Module, string Name), (Oid Oid, MibNodeKind Kind)>();
        var resolvedOid = new Dictionary<string, Oid>(StringComparer.Ordinal);                // the first module's, by name
        var resolvedKind = new Dictionary<string, MibNodeKind>(StringComparer.Ordinal);
        var defined = definitions.Select(d => (d.Module, d.Name)).ToHashSet();
        // The anchors every module may take for granted. They come from the base MIB when there is one --
        // the corpus already defines iso, org, dod, internet, mgmt, mib-2, enterprises -- so an importer and
        // a name lookup can never disagree about where "enterprises" is.
        foreach (MibNode root in SnmpMib.WellKnownRoots) resolvedOid[root.Name] = root.Oid;

        // Fixpoint: keep resolving until no definition's OID newly resolves.
        bool progress = true;
        while (progress)
        {
            progress = false;
            foreach (SmiRawDefinition d in definitions)
            {
                if (resolved.ContainsKey((d.Module, d.Name))) continue;
                // A root restated is the root -- RFC1155-SMI's `internet ::= { iso org(3) dod(6) 1 }` -- but only where it
                // is restated from the roots. A module that hangs its own node of a root's name under its own tree is
                // defining that node (beta MIB-011: PowerNet-MIB's `experimental ::= { products 4 }`), and its
                // MODULE::name says that node, as net-snmp's does.
                if (SnmpMib.WellKnownRoots.Any(root => root.Name == d.Name)
                    && (d.Anchor.Length == 0 || SnmpMib.WellKnownRoots.Any(root => root.Name == d.Anchor)))
                {
                    resolved[(d.Module, d.Name)] = (resolvedOid[d.Name], d.Kind);           // a root restated is the root
                    continue;
                }

                Oid oid;
                if (d.Anchor.Length == 0)
                {
                    if (d.SubIds.Count < 2) continue; // not a valid absolute OID
                    oid = new Oid(d.SubIds.ToArray());
                }
                else
                {
                    // The module's own anchor, once it resolves: never another module's of the same name meanwhile.
                    Oid anchor;
                    if (defined.Contains((d.Module, d.Anchor)))
                    {
                        if (!resolved.TryGetValue((d.Module, d.Anchor), out var own)) continue;
                        anchor = own.Oid;
                    }
                    else if (!TryAnchor(d.Anchor, resolvedOid, baseProvider, out anchor)) continue;
                    oid = [.. anchor.Arcs, .. d.SubIds];   // one allocation via the CollectionBuilder (vs O(k²) Append)
                }

                resolved[(d.Module, d.Name)] = (oid, d.Kind);
                resolvedOid.TryAdd(d.Name, oid);
                resolvedKind.TryAdd(d.Name, d.Kind);
                progress = true;
            }
        }

        Unresolved(definitions, resolved, logger, diagnostics);
        var nodes = new Dictionary<(string Module, string Name), MibNode>();
        foreach (SmiRawDefinition d in definitions)
        {
            if (!resolved.TryGetValue((d.Module, d.Name), out var mine)) continue;   // said once, at the anchor it hangs from, by Unresolved
            // Each module's definition of a name is its own node, at the OID its own anchor gave it; within one
            // module the first definition wins, so a duplicate never pairs another's metadata with this OID.
            Oid oid = mine.Oid;
            MibNodeKind kind = d.Kind;
            // A scalar whose parent is a row is really a column: the parent its own module defines, else the first.
            MibNodeKind? parentKind = resolved.TryGetValue((d.Module, d.Anchor), out var parent) ? parent.Kind
                : resolvedKind.TryGetValue(d.Anchor, out MibNodeKind other) ? other : null;
            if (kind == MibNodeKind.Scalar && parentKind == MibNodeKind.Row)
                kind = MibNodeKind.Column;
            // The SYNTAX clause reduced to the base type it is. An object type that will not reduce is a
            // fact worth saying out loud: it means the module names a convention nothing in this import (or
            // the base corpus) defines, and every consumer downstream -- a SET's encoding, a template's
            // value type, a display hint -- silently loses its type. That used to be silent.
            (SmiType? syntax, string? hint, IReadOnlyList<SmiNamedNumber> labels) = Reduce(d.Syntax ?? d.SyntaxTypeName, conventions, baseProvider);
            if (syntax is null && kind is MibNodeKind.Scalar or MibNodeKind.Column && d.SyntaxTypeName is { Length: > 0 } named)
                diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, d.Module,
                    $"SYNTAX '{named}' is neither a base type of RFC 2578 §7.1 nor a TEXTUAL-CONVENTION this "
                    + "import defines, so the object has no type: import the module that defines it", d.Name));

            nodes.TryAdd((d.Module, d.Name), new MibNode   // TryAdd IS first-definition-wins, within a module
            {
                Name = d.Name,
                Oid = oid,
                Module = d.Module,
                Kind = kind,
                Syntax = syntax,
                SyntaxName = d.SyntaxTypeName,
                Access = d.Access,
                DisplayHint = hint,
                Units = d.Units,
                Description = d.Description,
                Enumeration = labels,
                Index = MibIndexCells.Index(d.Index),
                Augments = d.Augments,
                Members = MibIndexCells.Names(d.Members ?? d.MandatoryGroups),
                Refinements = d.Refinements ?? [],
            });
        }
        return nodes.Values.ToList();
    }

    // Every definition that never resolved, said once per missing anchor (beta MIB-009): a module whose root is missing
    // loses every node beneath it, and one line per descendant (201 for HP-SN-AGENT-MIB) buried the one cause. Each lost
    // definition is followed up its own chain of lost anchors to the anchor nothing defines; that anchor is said, with
    // how many definitions hang beneath it and the first few of them.
    private static void Unresolved(IReadOnlyList<SmiRawDefinition> definitions, Dictionary<(string Module, string Name), (Oid Oid, MibNodeKind Kind)> resolved, ILogger logger, ICollection<SmiDiagnostic>? diagnostics)
    {
        var lost = new Dictionary<(string Module, string Name), SmiRawDefinition>();
        foreach (SmiRawDefinition d in definitions)
            if (!resolved.ContainsKey((d.Module, d.Name))) lost.TryAdd((d.Module, d.Name), d);
        if (lost.Count == 0) return;

        var beneath = new Dictionary<(string Module, string Anchor), List<string>>();
        foreach (SmiRawDefinition d in lost.Values)
        {
            SmiRawDefinition root = d;
            var seen = new HashSet<(string, string)> { (d.Module, d.Name) };
            while (lost.TryGetValue((root.Module, root.Anchor), out SmiRawDefinition? up) && seen.Add((up.Module, up.Name))) root = up;
            (string Module, string Anchor) cause = (root.Module, root.Anchor);
            if (!beneath.TryGetValue(cause, out List<string>? names)) beneath[cause] = names = [];
            if (!names.Contains(d.Name, StringComparer.Ordinal)) names.Add(d.Name);
        }

        foreach (((string module, string anchor), List<string> names) in beneath)
        {
            if (logger.IsEnabled(LogLevel.Warning)) logger.DefinitionUnresolved(names[0], module, anchor, names.Count);
            diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, module,
                names.Count == 1
                    ? $"unresolved OID: anchor '{anchor}' is not defined in this import or the base corpus; import the module that defines it"
                    : $"unresolved OID: anchor '{anchor}' is not defined in this import or the base corpus, so the {names.Count} definitions "
                      + $"beneath it were skipped ({string.Join(", ", names.Take(5))}{(names.Count > 5 ? ", ..." : "")}); import the module that defines it",
                names.Count == 1 ? names[0] : anchor));
        }
    }

    /// <summary>
    /// Reduce a SYNTAX clause to the base type it ultimately is, following textual conventions, and pick up
    /// the display hint of the nearest one that carries a hint.
    /// </summary>
    /// <remarks>
    /// RFC 2578 §7.1: <i>"A textual convention is a newly-defined type defined as a sub-type of a base
    /// type."</i> So a convention always reduces, and the reduction always terminates in the closed
    /// <c>ObjectSyntax</c> CHOICE — a MIB never invents a type, it only names, constrains and arranges the
    /// ones the RFC already fixed. The step limit is therefore not a guess about depth but a guard against a
    /// malformed corpus in which two conventions define each other.
    /// </remarks>
    private static (SmiType? Syntax, string? DisplayHint, IReadOnlyList<SmiNamedNumber> Labels) Reduce(
        string? syntax, IReadOnlyDictionary<string, SmiTextualConvention> conventions, SnmpMib? baseProvider)
    {
        string? hint = null;
        // The nearest clause that labels its numbers: the object's own `INTEGER { up(1) … }`, or the
        // convention's it names -- `SYNTAX IpAddressOriginTC` carries the convention's labels (M9).
        IReadOnlyList<SmiNamedNumber> labels = [];
        for (int step = 0; step < MaxConventionDepth && !string.IsNullOrWhiteSpace(syntax); step++)
        {
            if (labels.Count == 0 && SmiParser.NamedNumbers(syntax) is { Count: > 0 } named) labels = named;
            if (MibIndex.ParseSyntax(syntax) is { } baseType) return (baseType, hint, labels);

            // The declared type name is the clause's head token: `DisplayString (SIZE (0..255))` is a
            // DisplayString, constrained. Constraints narrow a type; they never change which type it is.
            string head = Head(syntax);
            if (!conventions.TryGetValue(head, out SmiTextualConvention? convention))
            {
                // A convention the import names and does not define -- a vendor's `SYNTAX TruthValue`, imported
                // from SNMPv2-TC -- is the base corpus's: its objects carry what the convention reduces to.
                // Without this the object had no type, so a SET of it went out as an OCTET STRING.
                return baseProvider?.TypedBy(head) is { } typed
                    ? (typed.Syntax, hint ?? typed.DisplayHint, labels.Count > 0 ? labels : typed.Enumeration)
                    : (null, hint, labels);
            }

            hint ??= convention.DisplayHint;   // the nearest hint wins; a refinement may restate its base's
            syntax = convention.Syntax;
        }

        return (null, hint, labels);
    }

    // Two conventions that define each other would otherwise loop; the deepest real chain in the standard
    // corpus is three (InterfaceIndexOrZero -> InterfaceIndex -> Integer32).
    private const int MaxConventionDepth = 16;

    // Cached rather than rebuilt per call (CA1870): the set is fixed, and this runs once per object in a
    // corpus that can be tens of thousands of them.
    private static readonly System.Buffers.SearchValues<char> HeadEnd = System.Buffers.SearchValues.Create(" \t\r\n({");

    private static string Head(string syntax)
    {
        ReadOnlySpan<char> text = syntax.AsSpan().TrimStart();
        int end = text.IndexOfAny(HeadEnd);
        return (end < 0 ? text : text[..end]).ToString();
    }

    private static bool TryAnchor(string anchorName, Dictionary<string, Oid> resolved, SnmpMib? baseProvider, out Oid anchor)
    {
        if (resolved.TryGetValue(anchorName, out anchor)) return true;
        if (baseProvider is not null && baseProvider.TryResolve(anchorName, out anchor)) return true;
        anchor = default;
        return false;
    }
}

/// <summary>Loads and imports MIB text files from a directory (the vendor-MIB "MIBDIRS" model). A file holds one module or several — each is named from its own header, never from the file.</summary>
public static class MibDirectoryLoader
{
    // What a directory's MIB modules are called (.mib/.txt, and the common .my/.smi spellings; none at all), in any case.
    private static readonly System.Collections.Frozen.FrozenSet<string> ModuleExtensions =
        System.Collections.Frozen.FrozenSet.ToFrozenSet([".mib", ".txt", ".my", ".smi", ""], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The files a directory word names. A plain directory is every file beneath it; a word with a wildcard
    /// (<c>mibs/cisco/**</c>, <c>mibs/**/*-MIB</c>, <c>vendors/*/</c>) is a glob, matched by the framework's
    /// matcher from the last plain segment before the wildcard.
    /// </summary>
    /// <param name="directory">The directory, or the glob.</param>
    public static IEnumerable<string> Files(string directory)
    {
        (string root, string? pattern) = Split(directory);
        if (pattern is null) return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories);

        var matcher = new Microsoft.Extensions.FileSystemGlobbing.Matcher(StringComparison.OrdinalIgnoreCase);
        matcher.AddInclude(pattern);
        return matcher.GetResultsInFullPath(root);
    }

    /// <summary>
    /// The directories net-snmp searches for MIBs, as its tools resolve them, that exist here: <c>MIBDIRS</c> (split on
    /// the platform's path separator; a leading <c>+</c> appends to the defaults rather than replacing them), else
    /// <c>~/.snmp/mibs</c>, <c>/usr/local/share/snmp/mibs</c>, <c>/usr/share/snmp/mibs</c> (on Windows, <c>C:\usr\share\snmp\mibs</c>).
    /// </summary>
    /// <param name="environment">Reads an environment variable; the process's by default.</param>
    public static IReadOnlyList<string> NetSnmpDirectories(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        string[] defaults = OperatingSystem.IsWindows()
            ? [Path.Combine(home, ".snmp", "mibs"), @"C:\usr\share\snmp\mibs"]
            : [Path.Combine(home, ".snmp", "mibs"), "/usr/local/share/snmp/mibs", "/usr/share/snmp/mibs"];
        string[] chosen = environment("MIBDIRS") is { Length: > 0 } said
            ? said is ['+', ..]
                ? [.. defaults, .. said[1..].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
                : said.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : defaults;
        return [.. chosen.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>A directory word split into the plain root to walk and the glob beneath it; no glob for a plain directory.</summary>
    /// <param name="directory">The directory, or the glob.</param>
    public static (string Root, string? Pattern) Split(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string normalized = directory.Replace('\\', '/');
        int wildcard = normalized.IndexOfAny(['*', '?']);
        if (wildcard < 0) return (directory, null);

        int cut = normalized.AsSpan(0, wildcard).LastIndexOf('/');
        string root = cut < 0 ? Directory.GetCurrentDirectory() : normalized[..cut];
        string pattern = cut < 0 ? normalized : normalized[(cut + 1)..];
        if (pattern is [.., '/']) pattern += "**";                                         // "cisco/" means everything beneath
        return (root, pattern);
    }

    /// <summary>Read every MIB file in <paramref name="directory"/>, split each into its modules, and resolve them together.</summary>
    /// <param name="directory">The directory to scan (recursively) for MIB module files.</param>
    /// <param name="baseProvider">An already-loaded corpus to resolve cross-module anchors against.</param>
    /// <param name="logger">An optional logger for load/import diagnostics; omit for no logging.</param>
    public static IReadOnlyList<MibNode> Load(string directory, SnmpMib? baseProvider = null, ILogger? logger = null)
        => LoadWithDiagnostics(directory, baseProvider, logger).Nodes;

    /// <summary>
    /// Read and resolve every MIB file in <paramref name="directory"/>, returning the resolved nodes together
    /// with a <see cref="SmiDiagnostic"/> for every module that could not be read, definition that could not be
    /// parsed, and reference that could not be resolved — so a caller can see exactly what a real-world corpus
    /// left on the floor rather than discovering silent gaps later.
    /// </summary>
    /// <param name="directory">The directory to scan (recursively) for MIB module files, or a glob beneath one (<c>vendor/**/*.mib</c>).</param>
    /// <param name="baseProvider">An already-loaded corpus to resolve cross-module anchors against.</param>
    /// <param name="logger">An optional logger for load/import diagnostics; omit for no logging.</param>
    public static MibImportResult LoadWithDiagnostics(string directory, SnmpMib? baseProvider = null, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        // A glob's directory is its plain root: `vendor/**` is there when `vendor` is (M7 -- the whole word
        // was asked for as a directory, so every documented glob was refused as missing).
        if (!Directory.Exists(Split(directory).Root))
            throw new DirectoryNotFoundException($"Mibs:Directories: '{directory}' names no directory ('{Path.GetFullPath(Split(directory).Root)}' does not exist)");
        return SmiImporter.Measured(() => Read(directory, baseProvider, logger ?? NullLogger.Instance));
    }

    private static (MibImportResult Imported, int Modules) Read(string directory, SnmpMib? baseProvider, ILogger logger)
    {
        logger.DirectoryLoading(directory);

        var diagnostics = new List<SmiDiagnostic>();
        var sources = new List<(string, string)>();
        // The documented contract is a directory of MIB modules (.mib/.txt, plus the common .my/.smi
        // spellings) — reading EVERY file turned a .git object or a README into import diagnostics for
        // files nobody meant to import.
        foreach (string file in Files(directory)
                     .Where(static f => ModuleExtensions.Contains(Path.GetExtension(f))))
        {
            string source = Path.GetFileNameWithoutExtension(file);   // names the fragment only when the text has no header
            try { sources.Add((source, File.ReadAllText(file))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)   // what ReadAllText throws for a file it cannot open
            {
                logger.ModuleFileUnreadable(file, ex);
                diagnostics.Add(new SmiDiagnostic(SmiSeverity.Error, source, $"could not read '{file}': {ex.Message}"));
            }
        }

        // The import appends its own diagnostics to the list that already holds the unreadable files.
        (MibImportResult imported, int modules) = SmiImporter.Read(sources, baseProvider, logger, diagnostics);
        return (imported with { Diagnostics = diagnostics }, modules);
    }
}
