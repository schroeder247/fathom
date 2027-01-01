// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Fathom.Mib.Generator;

/// <summary>
/// <b>A whole module as types.</b> For every <c>[MibModule("X")] partial class</c>, the objects module X
/// defines — from the corpus index the SDK ships, and from any <c>.mib</c> file given to the compiler — become
/// a <c>MibScalar&lt;T&gt;</c> per scalar, a <c>MibTable&lt;TRow&gt;</c> with a row record and a
/// <c>MibColumn&lt;TRow,T&gt;</c> per column, a <c>MibGroup&lt;TGroup&gt;</c> with a record per group of
/// scalars, and an <c>enum</c> per enumerated INTEGER.
/// </summary>
internal static class MibModuleEmitter
{
    private const string GeneratedCode = "[global::System.CodeDom.Compiler.GeneratedCode(\"Fathom.Snmp.Mib.Generator\", \"1.0\")]";

    /// <summary>One object of the corpus, reduced to what emission needs: strings and enums only, so the incremental cache compares by value.</summary>
    /// <summary>The INDEX clause's column names, and whether its last entry is <c>IMPLIED</c> (RFC 2578 §7.7).</summary>
    /// <param name="table">The conceptual row's entry.</param>
    private static (string[] Names, bool Implied) IndexClause(Entry table)
    {
        if (string.IsNullOrEmpty(table.Index)) return ([], false);
        string[] parts = table.Index.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool implied = parts.Length > 0 && parts[^1].StartsWith("IMPLIED ", StringComparison.Ordinal);
        return ([.. parts.Select(e => e.StartsWith("IMPLIED ", StringComparison.Ordinal) ? e["IMPLIED ".Length..].Trim() : e)], implied);
    }

    internal readonly record struct Entry(
        string Name, string Oid, string Modules, string Kind, string Syntax, string Tc, string Enums, string Access, string Units, string Hint, string Index, string Augments, string Objects = "",
        bool Text = false, string? Constraint = null, string? Conditional = null, IReadOnlyList<SmiRefinement>? Refinements = null, string? DefaultValue = null)
    {
        public bool IsScalar => Kind == "scalar";
        public bool IsColumn => Kind == "column";
        public bool IsTable => Kind == "table";
        public bool IsRow => Kind == "row";
        public bool IsIdentity => Kind == "identity";
        public bool IsConformance => Kind is "group" or "notification-group" or "compliance";
        public bool Accessible => Access is "read-only" or "read-write" or "read-create";
        public string Parent => Oid.AsSpan().LastIndexOf('.') is var dot and > 0 ? Oid[..dot] : string.Empty;
        public uint Arc => uint.TryParse(Oid[(Oid.AsSpan().LastIndexOf('.') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out uint arc) ? arc : uint.MaxValue;
        public bool In(string module) => Modules.Split(',').Any(m => string.Equals(m.Trim(), module, StringComparison.Ordinal));
    }

    /// <summary>
    /// A class the author declared with <c>[MibModule]</c> — or, when <paramref name="Declare"/> is set, one the
    /// project's <c>.mib</c> files hold, which the generator declares itself.
    /// </summary>
    internal readonly record struct ModuleHook(string Namespace, string Name, string Module, bool Declare = false);

    /// <summary>Where a module's class goes when nothing says otherwise: beside the standard modules, built or loaded at run time.</summary>
    internal const string Namespace = "Fathom.Mibs";

    private static readonly Lazy<ImmutableArray<Entry>> Corpus = new(ReadCorpus);

    /// <summary>The shipped corpus index, read once per compilation host.</summary>
    internal static ImmutableArray<Entry> Shipped => Corpus.Value;

    private static ImmutableArray<Entry> ReadCorpus()
    {
        Assembly assembly = typeof(MibModuleEmitter).Assembly;
        string? resource = assembly.GetManifestResourceNames().FirstOrDefault(name => name.EndsWith("mib-index.tsv", StringComparison.Ordinal));
        if (resource is null) return ImmutableArray<Entry>.Empty;
        using Stream stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var entries = ImmutableArray.CreateBuilder<Entry>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string[] f = line.Split('\t');
            if (f.Length < 5 || f[0].Length == 0) continue;
            entries.Add(new Entry(f[0], f[1], f[2], f[3], f[4], At(f, 5), At(f, 6), At(f, 7), At(f, 8), At(f, 9), At(f, 10), At(f, 11), At(f, 12), Constraint: MibIndexCells.Constraint(f[4]), DefaultValue: At(f, 13)));
        }

        return entries.ToImmutable();

        static string At(string[] fields, int index) => index < fields.Length ? fields[index] : string.Empty;
    }

    /// <summary>
    /// Parsed <c>.mib</c> definitions as corpus entries, their OIDs made absolute through the anchors the
    /// corpus (or the file itself) places. A definition anchored on nothing known is left out.
    /// </summary>
    /// <param name="parsed">The definitions to place.</param>
    /// <param name="corpus">What is already placed: the anchors they may hang under.</param>
    /// <param name="conventions">
    /// Textual conventions in scope, by name: an object typed by one takes its named numbers, so a column declared
    /// <c>SYNTAX AcmeStatus</c> is the convention's enum rather than a bare integer, and its DISPLAY-HINT.
    /// </param>
    /// <param name="lost">Given the definitions that hang under a name nothing defines, once every entry has been read.</param>
    internal static IEnumerable<Entry> Placed(IEnumerable<SmiRawDefinition> parsed, ImmutableArray<Entry> corpus, IReadOnlyDictionary<string, SmiTextualConvention>? conventions = null, ICollection<SmiRawDefinition>? lost = null)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Entry entry in corpus) known[entry.Name] = entry.Oid;
        // A convention the module imports and nothing given defines -- SNMPv2-TC's RowStatus, StorageType, INET-ADDRESS-MIB's
        // InetAddressType -- is what the shipped corpus's own objects typed by it are (beta MIB-002), as the run-time
        // importer reads it (SnmpMib.TypedBy): its syntax and its named numbers. Without it the column was a string.
        Dictionary<string, Entry> typedBy = TypedBy(corpus);
        // The anchors every module may take for granted (RFC 1155 §5), in case the corpus is absent.
        foreach ((string name, string oid) in new[] { ("iso", "1"), ("org", "1.3"), ("dod", "1.3.6"), ("internet", "1.3.6.1"), ("mgmt", "1.3.6.1.2"), ("mib-2", "1.3.6.1.2.1"), ("transmission", "1.3.6.1.2.1.10"), ("experimental", "1.3.6.1.3"), ("private", "1.3.6.1.4"), ("enterprises", "1.3.6.1.4.1"), ("snmpV2", "1.3.6.1.6") })
            known.TryAdd(name, oid);

        List<SmiRawDefinition> pending = [.. parsed];
        var declared = new HashSet<(string, string)>(pending.Select(raw => (raw.Module, raw.Name)));
        var qualified = new Dictionary<(string, string), string>();
        // Fixed point: each pass places what is anchored on something already placed. Each pass builds the
        // list of what is still pending rather than removing from it: RemoveAt on a corpus of hundreds of
        // thousands shifts the tail on every placement, which made placing a large directory quadratic.
        var placed = new List<(SmiRawDefinition Raw, string Oid)>();
        while (pending.Count > 0)
        {
            var still = new List<SmiRawDefinition>();
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                SmiRawDefinition raw = pending[i];
                var parent = (raw.AnchorModule ?? raw.Module, raw.Anchor);
                if (!(declared.Contains(parent) ? qualified.TryGetValue(parent, out string? anchor) : known.TryGetValue(raw.Anchor, out anchor)))
                {
                    still.Add(raw);
                    continue;
                }
                string oid = raw.SubIds.Count == 0 ? anchor : anchor + "." + string.Join(".", raw.SubIds.Select(s => s.ToString(CultureInfo.InvariantCulture)));
                qualified[(raw.Module, raw.Name)] = oid;
                known[raw.Name] = oid;
                placed.Add((raw, oid));
            }

            if (still.Count == pending.Count)                         // nothing placed this pass: the rest anchor on nothing known
            {
                foreach (SmiRawDefinition raw in pending) lost?.Add(raw);
                break;
            }

            still.Reverse();                                         // keep the order the passes walk it in
            pending = still;
        }

        // A column is a scalar registered under a row: the parser calls every syntax-bearing object a scalar
        // and leaves the promotion to whoever knows the tree, which here is this.
        var rows = new HashSet<string>(placed.Where(p => p.Raw.Kind == MibNodeKind.Row).Select(p => p.Raw.Name), StringComparer.Ordinal);
        foreach ((SmiRawDefinition raw, string oid) in placed)
        {
            // Every macro the parser read keeps its word, in the index's own vocabulary (MibIndexCells.Kind reads
            // it back): a compiled module's nodes say NOTIFICATION-TYPE where the module did, as an import does.
            string kind = raw.Kind switch
            {
                MibNodeKind.Scalar => rows.Contains(raw.Anchor) ? "column" : "scalar",
                MibNodeKind.Table => "table",
                MibNodeKind.Row => "row",
                MibNodeKind.ModuleIdentity => "identity",
                MibNodeKind.Notification => "notification",
                MibNodeKind.ObjectIdentity => "object-identity",
                MibNodeKind.ObjectGroup => "group",
                MibNodeKind.NotificationGroup => "notification-group",
                MibNodeKind.ModuleCompliance => "compliance",
                MibNodeKind.AgentCapabilities => "agent-capabilities",
                _ => "node",
            };
            string syntax = raw.Syntax ?? string.Empty;
            // A convention is one descriptor; anything else the parser kept there is not one.
            string tc = raw.SyntaxTypeName is { } name && !IsBaseSyntax(name) && IsDescriptor(name) ? name : string.Empty;
            var numbers = SmiParser.NamedNumbers(syntax);
            string enums = string.Empty, hint = string.Empty;
            bool text = false;
            string? constraint = MibIndexCells.Constraint(syntax);
            // Typed by a convention in scope: the object IS the convention's syntax (an INTEGER with its named numbers,
            // an OCTET STRING), under the convention's name -- so every later step sees what the wire carries. A convention
            // defined over another (FnIndex ::= Integer32 in one file, used in the next) is followed to its base.
            if (numbers.Count == 0 && tc.Length > 0)
            {
                (syntax, hint, enums, text, constraint) = Convention(tc, syntax, conventions, typedBy);
                numbers = SmiParser.NamedNumbers(syntax);
            }

            if (enums.Length == 0) enums = string.Join(",", numbers.Select(n => $"{n.Value.ToString(CultureInfo.InvariantCulture)}={n.Name}"));
            yield return new Entry(raw.Name, oid, raw.Module, kind, syntax, tc, enums, Access(raw.Access), raw.Units ?? string.Empty, hint, raw.Index ?? string.Empty, raw.Augments ?? string.Empty,
                raw.Members ?? raw.MandatoryGroups ?? string.Empty, text, constraint, raw.ConditionalGroups, raw.Refinements, raw.DefaultValue);
        }

        static string Access(SmiAccess access) => access switch
        {
            SmiAccess.ReadOnly => "read-only",
            SmiAccess.ReadWrite => "read-write",
            SmiAccess.ReadCreate => "read-create",
            SmiAccess.AccessibleForNotify => "accessible-for-notify",
            _ => "not-accessible",
        };
    }

    /// <summary>What the corpus's own objects say each convention is, preferring one that carries its DISPLAY-HINT.</summary>
    internal static Dictionary<string, Entry> TypedBy(ImmutableArray<Entry> corpus)
    {
        var typedBy = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (Entry entry in corpus)
        {
            if (entry.Tc.Length == 0 || entry.Syntax.Length == 0) continue;
            if (!typedBy.TryGetValue(entry.Tc, out Entry known) || (known.Hint.Length == 0 && entry.Hint.Length > 0)) typedBy[entry.Tc] = entry;
        }

        return typedBy;
    }

    /// <summary>
    /// What a convention is: its base syntax, the nearest DISPLAY-HINT on the way there (as <c>SmiImporter.Reduce</c>
    /// takes it), the named numbers the corpus gives it, and whether it is text.
    /// </summary>
    internal static (string Syntax, string Hint, string Enums, bool Text, string? Constraint) Convention(
        string tc, string syntax, IReadOnlyDictionary<string, SmiTextualConvention>? conventions, Dictionary<string, Entry> typedBy)
    {
        string head = tc, hint = string.Empty;
        string? constraint = MibIndexCells.Constraint(syntax);
        bool text = false;
        for (int step = 0; step < 16 && conventions is not null && conventions.TryGetValue(head, out SmiTextualConvention? convention); step++)
        {
            text |= TextConventions.Contains(head);
            syntax = convention.Syntax;
            constraint ??= MibIndexCells.Constraint(syntax);
            if (hint.Length == 0) hint = convention.DisplayHint ?? string.Empty;
            if (SmiParser.NamedNumbers(syntax).Count > 0) return (syntax, hint, string.Empty, text, constraint);
            head = Head(syntax);
            if (IsBaseSyntax(head)) return (syntax, hint, string.Empty, text, constraint);
        }

        if (IsBaseSyntax(head) || !typedBy.TryGetValue(head, out Entry shipped)) return (syntax, hint, string.Empty, text, constraint);
        return (shipped.Syntax, hint.Length > 0 ? hint : shipped.Hint, shipped.Enums, text || TextConventions.Contains(head), constraint ?? MibIndexCells.ConventionConstraint(head));
    }

    // The conventions that are text though they carry no DISPLAY-HINT, or the corpus records none.
    private static readonly HashSet<string> TextConventions = new(StringComparer.Ordinal)
    {
        "DisplayString", "SnmpAdminString", "Utf8String", "LongUtf8String", "OwnerString", "ControlString", "InternationalDisplayString",
        "PrtLocalizedDescriptionStringTC", "PrtConsoleDescriptionStringTC", "MplsL3VpnName", "URLString", "DistinguishedName",
    };

    /// <summary>
    /// Whether an OCTET STRING is text, by what the module says: a text DISPLAY-HINT (<c>255a</c>, <c>255t</c>, RFC 2579
    /// §3.1) or a convention that is text. Anything else is octets, which a string cannot hold and give back.
    /// </summary>
    internal static bool IsText(string syntax, string tc, string hint, bool text)
        => text || Starts(syntax, "DisplayString") || TextConventions.Contains(tc)
        || (hint.Length > 1 && hint[^1] is 'a' or 't' && hint.Take(hint.Length - 1).All(char.IsDigit));

    // The type a clause names: its head token, before any constraint or enumeration.
    private static string Head(string syntax) => syntax.TrimStart().Split([' ', '\t', '\r', '\n', '(', '{'], 2)[0];

    private static bool IsDescriptor(string name)
        => name.Length > 0 && char.IsLetter(name[0]) && name.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '-'));

    private static bool IsBaseSyntax(string name)
        => name is "INTEGER" or "Integer32" or "OCTET" or "OBJECT" or "BITS" or "Counter32" or "Counter64" or "Counter" or "Gauge32" or "Gauge"
            or "Unsigned32" or "TimeTicks" or "IpAddress" or "NetworkAddress" or "Opaque" or "NULL";

    // ── emission ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Fill one declared class with its module.</summary>
    internal static string Fill(ModuleHook hook, IReadOnlyList<Entry> all) => Fill(hook, new CorpusIndex(all));

    /// <summary>
    /// <b>The corpus, indexed once for every module filled from it.</b> Filling a module needs that module's
    /// entries and every column by name (an INDEX may name another table's column). Scanning the whole corpus
    /// for each module made a directory of thousands quadratic -- 7,465 modules scanned some hundreds of
    /// thousands of entries three times each, splitting a string per entry per pass -- so the slices are
    /// built once here and every module takes its own.
    /// </summary>
    internal sealed class CorpusIndex
    {
        public CorpusIndex(IReadOnlyList<Entry> all)
        {
            foreach (Entry entry in all)
            {
                foreach (string module in entry.Modules.Split(','))
                {
                    string name = module.Trim();
                    if (!ByModule.TryGetValue(name, out List<Entry>? entries)) ByModule[name] = entries = [];
                    entries.Add(entry);
                }

                if (entry.IsRow) Rows.TryAdd(entry.Oid, entry);
                if (entry.IsColumn || entry.IsRow) Columns.TryAdd(entry.Name, entry);
                else if (entry.IsScalar) Scalars.TryAdd(entry.Name, entry);
            }
        }

        /// <summary>Every entry, by each module that registers it.</summary>
        public Dictionary<string, List<Entry>> ByModule { get; } = new(StringComparer.Ordinal);

        /// <summary>Every column and row, by name; the first the corpus lists wins.</summary>
        public Dictionary<string, Entry> Columns { get; } = new(StringComparer.Ordinal);

        /// <summary>Every scalar, by name; the first the corpus lists wins. A notification may carry another module's.</summary>
        public Dictionary<string, Entry> Scalars { get; } = new(StringComparer.Ordinal);

        /// <summary>Every row, by where it is registered: a column's parent.</summary>
        public Dictionary<string, Entry> Rows { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Fill one declared class with its module, from a corpus indexed once.</summary>
    internal static string Fill(ModuleHook hook, CorpusIndex corpus)
    {
        List<Entry> mine = [.. (corpus.ByModule.TryGetValue(hook.Module, out List<Entry>? own) ? own : []).GroupBy(e => e.Oid, StringComparer.Ordinal).Select(g => g.First()).OrderBy(e => e.Oid, OidOrder.Instance)];

        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        text.AppendLine(CultureInfo.InvariantCulture, $"// Generated by Fathom.Snmp.Mib.Generator from {Doc(hook.Module)} into the class that asked for it. Do not edit.");
        text.AppendLine("#nullable enable");
        text.AppendLine();
        if (hook.Namespace.Length > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"namespace {hook.Namespace}");
            text.AppendLine("{");
        }

        string pad = hook.Namespace.Length > 0 ? "    " : "";
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}/// <summary>The objects <c>{Doc(hook.Module)}</c> defines, as types.</summary>");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}{GeneratedCode}");
        text.AppendLine(hook.Declare ? $"{pad}public static partial class {hook.Name}" : $"{pad}partial class {hook.Name}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}{{");
        string inner = pad + "    ";

        if (mine.Count == 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}// No object of module '{Doc(hook.Module)}' was found in the shipped corpus or among the .mib files given to the compiler.");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary>The module, as declared.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public static global::Fathom.MibModuleReference Module {{ get; }} = new({Lit(hook.Module)}, null);");
            text.AppendLine(CultureInfo.InvariantCulture, $"{pad}}}");
            if (hook.Namespace.Length > 0) text.AppendLine("}");
            return text.ToString();
        }

        var taken = new HashSet<string>(StringComparer.Ordinal) { hook.Name, "Module", "Snapshot", "Client" };
        Entry? identity = mine.Where(e => e.IsIdentity).Select(e => (Entry?)e).FirstOrDefault();

        // Enums first, so a property can name one. A textual convention with named numbers is one enum, named
        // after the convention and shared by every column that uses it; an INTEGER enumerated in place is the
        // object's own, named after the object.
        var enumOf = new Dictionary<string, string>(StringComparer.Ordinal);   // object name -> enum type name
        var conventionEnum = new Dictionary<string, string>(StringComparer.Ordinal);   // convention -> enum type name
        foreach (Entry e in mine.Where(e => (e.IsScalar || e.IsColumn) && e.Enums.Length > 0 && ClrOf(e) is null && (Starts(e.Syntax, "INTEGER") || Starts(e.Syntax, "Integer") || IsFlags(e))))
        {
            if (e.Tc.Length > 0 && conventionEnum.TryGetValue(e.Tc, out string? shared)) { enumOf[e.Name] = shared; continue; }
            string name = Unique(e.Tc.Length > 0 ? Pascal(e.Tc) : Pascal(e.Name) + "Value", taken);
            enumOf[e.Name] = name;
            if (e.Tc.Length > 0) conventionEnum[e.Tc] = name;
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary>What {(e.Tc.Length > 0 ? $"a <c>{e.Tc}</c>" : $"<c>{Doc(e.Name)}</c>")} can be ({Doc(hook.Module)}).</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{GeneratedCode}");
            if (IsFlags(e))
            {
                // BITS (RFC 2578 §7.1.4) names bit positions in an OCTET STRING, any number of them set at once: the
                // C# for a set of named bits is a [Flags] enum, member n being 1 << n (SnmpValue.As reads it so).
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}[global::System.Flags]");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public enum {name} : ulong");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
                List<(string Label, long Value, string Member)> bits = [.. Members(e.Enums)];
                if (!bits.Any(bit => bit.Member == "None"))
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>No bit set.</summary>");
                    text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    None = 0,");
                }
                foreach ((string label, long value, string member) in bits)
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary><c>{Doc(label)}({value})</c>: bit {value}.</summary>");
                    text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    {member} = 1UL << {value},");
                }
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
                text.AppendLine();
                continue;
            }
            // INTEGER is 32 bits (RFC 2578 §7.1.1), but vendor modules enumerate past it; such an enum is a long.
            bool wide = Members(e.Enums).Any(m => m.Value is > int.MaxValue or < int.MinValue);
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public enum {name}{(wide ? " : long" : "")}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            foreach ((string label, long value, string member) in Members(e.Enums))
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary><c>{Doc(label)}({value})</c>.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    {member} = {value},");
            }
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
            text.AppendLine();
        }

        // Scalars, flat: a handle each.
        var propertyOf = new Dictionary<string, string>(StringComparer.Ordinal);   // object name -> property name
        foreach (Entry e in mine.Where(e => e.IsScalar))
        {
            string property = Unique(Pascal(e.Name), taken);
            propertyOf[e.Name] = property;
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><c>{Doc(e.Name)}</c> — {Readable(e.Syntax, e.Tc)}{Units(e)}.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public static global::Fathom.MibScalar<{TypeOf(e, enumOf)}> {property} {{ get; }} = new({Lit(e.Name)}, {OidExpr(e.Oid)}, {Lit(hook.Module)}, {SyntaxExpr(e)}, {Str(e.Units)}, {Str(e.Hint)});");
        }
        text.AppendLine();

        // Every column and row the corpus knows, by name: an INDEX may name a column of another table, and an
        // AUGMENTS row borrows another row's clause, so a key is resolved against all of them.
        // This module's own first, then the corpus's: the same name in two modules means this one's here.
        var ownColumns = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (Entry e in mine.Where(e => e.IsColumn || e.IsRow)) ownColumns[e.Name] = e;
        bool Column(string name, out Entry found) => ownColumns.TryGetValue(name, out found) || corpus.Columns.TryGetValue(name, out found);

        // What the module's Snapshot holds of each table: its property, its row type, and -- when the INDEX can
        // be a dictionary key (every part a value-equal type) -- the key's type.
        var snapshotTables = new List<(string Property, string RowType, string? KeyType)>();

        // What the module's Client reads of each table and group: the handle, the shape, and for an indexed row the
        // INDEX as typed parameters, so a row is asked for as GetUserTodosAsync(userId) asks for its rows.
        var clientTables = new List<(string Property, string RowType, string? KeyType, string? Parameters, string? Arguments, string[] ParameterDocs)>();
        var clientGroups = new List<(string Property, string GroupType)>();

        // Tables: the columns' handles, the table's (which carries the metadata a row is bound from), and the
        // row's shape -- properties and nothing else.
        foreach (Entry table in mine.Where(e => e.IsTable))
        {
            Entry? row = mine.Where(e => e.IsRow && e.Parent == table.Oid).Select(e => (Entry?)e).FirstOrDefault();
            if (row is null) continue;
            List<Entry> columns = [.. mine.Where(e => e.IsColumn && e.Parent == row.Value.Oid).OrderBy(e => e.Arc)];
            if (columns.Count == 0) continue;

            string tableProperty = Unique(Pascal(table.Name), taken);
            string rowType = Unique(Pascal(row.Value.Name), taken);
            propertyOf[table.Name] = tableProperty;

            var columnProperty = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Entry c in columns)
            {
                string property = Unique(Pascal(c.Name), taken);
                columnProperty[c.Name] = property;
                propertyOf[c.Name] = property;
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><c>{Doc(c.Name)}</c> — {Readable(c.Syntax, c.Tc)}, a column of <c>{Doc(table.Name)}</c>{Units(c)}.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public static global::Fathom.MibColumn<{rowType}, {TypeOf(c, enumOf)}> {property} {{ get; }} = new({Lit(c.Name)}, {OidExpr(c.Oid)}, {Lit(hook.Module)}, {SyntaxExpr(c)}, {Str(c.Units)}, {Str(c.Hint)});");
            }

            // The INDEX: the row's own clause or -- for a row that AUGMENTS another -- the augmented row's (RFC 2578
            // §7.8: the two share it). Its parts are columns wherever the corpus defines them: ifRcvAddressTable is
            // indexed by ifIndex, a column of ifTable. Every part must resolve to a column with a known syntax --
            // §7.7's encoding depends on it -- or the table has no INDEX the build can use, rather than a guessed one.
            (string[] keyNames, bool implied) = IndexClause(row.Value);
            if (keyNames.Length == 0 && row.Value.Augments.Length > 0 && Column(row.Value.Augments, out Entry augmented))
                (keyNames, implied) = IndexClause(augmented);
            Entry[] keyed = [.. keyNames.Select(n => Column(n, out Entry c) ? c : default).Where(c => c.Name is not null && SyntaxExpr(c) != "null")];
            bool indexed = keyed.Length == keyNames.Length && keyed.Length > 0;
            string parts = indexed ? string.Join(", ", keyed.Select(c => $"new({Lit(c.Name)}, {SyntaxExpr(c)}, {FixedLength(c).ToString(CultureInfo.InvariantCulture)})")) : "";

            // A byte[] compares by reference, and a ValueTuple past seven parts nests: such a table is a list.
            bool keyable = indexed && keyed.Length <= 7 && keyed.All(c => KeyTypeOf(c, enumOf) != "byte[]");
            string? keyType = !keyable ? null
                : keyed.Length == 1 ? KeyTypeOf(keyed[0], enumOf)
                : "(" + string.Join(", ", keyed.Select(c => KeyTypeOf(c, enumOf))) + ")";
            string handle = keyType is null ? $"global::Fathom.MibTable<{rowType}>" : $"global::Fathom.MibTable<{rowType}, {keyType}>";

            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><c>{Doc(table.Name)}</c> — a conceptual table of <see cref=\"{rowType}\"/>{(keyType is null ? ", read as a list in index order" : ", read as its rows by INDEX")}.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public static {handle} {tableProperty} {{ get; }} = new({Lit(table.Name)}, {OidExpr(table.Oid)}, {Lit(hook.Module)}, {OidExpr(row.Value.Oid)})");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    Columns = [{string.Join(", ", columns.Where(c => c.Accessible).Select(c => columnProperty[c.Name]))}],");
            if (indexed) text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    Index = [{parts}],");
            if (indexed && implied) text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    Implied = true,");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}};");
            text.AppendLine();

            var members = new HashSet<string>(StringComparer.Ordinal) { rowType, "Index", "Key", "KeyOf", "Table", "Definition", "Columns", "Bind", "ToVarbinds", "Unreadable", "Equals", "GetHashCode", "ToString", "EqualityContract", "PrintMembers", "Deconstruct" };
            var memberOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Entry c in columns) memberOf[c.Name] = Unique(Pascal(c.Name), members);

            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary>One row of <c>{Doc(table.Name)}</c>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{GeneratedCode}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public sealed partial record {rowType} : global::Fathom.MibRow<{rowType}>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The table these rows are of.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public static global::Fathom.MibTable<{rowType}> Definition => {hook.Name}.{tableProperty};");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Printed from the plan, not a literal per property: see <c>PrintCells</c>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    protected override bool PrintMembers(global::System.Text.StringBuilder builder) => PrintCells(builder);");
            foreach (Entry c in columns)
            {
                // Every row has its INDEX, decoded from its arcs; every other column is null until the agent reports it.
                bool part = indexed && keyed.Any(k => k.Name == c.Name);
                string type = part ? c.Accessible ? TypeOf(c, enumOf) : KeyTypeOf(c, enumOf) : TypeOf(c, enumOf);
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary><c>{Doc(c.Name)}</c> — {Readable(c.Syntax, c.Tc)}{(part ? "; part of the INDEX" : "")}.</summary>");
                if (Descriptor(memberOf[c.Name]) != c.Name) text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    [global::Fathom.MibName({Lit(c.Name)})]");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public {(part ? Nullable(type) : type + "?")} {memberOf[c.Name]} {{ get; init; }}");
            }

            // The row an operator means, named by its INDEX values -- typed and named as the clause names them.
            string KeyName(Entry c) => memberOf.TryGetValue(c.Name, out string? own) ? own : Pascal(c.Name);
            string? keyParameters = null, keyArguments = null;
            string[] keyDocs = [];
            if (indexed)
            {
                var parameters = new HashSet<string>(StringComparer.Ordinal);
                string[] names = [.. keyed.Select(c => Unique(Camel(KeyName(c)), parameters))];
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The row these INDEX values name: <c>{Doc(string.Join(", ", keyNames))}</c>.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public static global::Fathom.MibRowKey<{rowType}> Key({string.Join(", ", keyed.Select((c, i) => $"{KeyTypeOf(c, enumOf)} {names[i]}"))}) => KeyOf({string.Join(", ", names)});");
                keyParameters = string.Join(", ", keyed.Select((c, i) => $"{Qualified(KeyTypeOf(c, enumOf))} {names[i]}"));
                keyArguments = string.Join(", ", names);
                keyDocs = [.. keyed.Select((c, i) => $"/// <param name=\"{names[i].TrimStart('@')}\"><c>{Doc(c.Name)}</c>, part of the INDEX.</param>")];
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
            text.AppendLine();

            snapshotTables.Add((tableProperty, rowType, keyType));
            clientTables.Add((tableProperty, rowType,
                keyType is null ? null : keyed.Length == 1 ? Qualified(KeyTypeOf(keyed[0], enumOf)) : "(" + string.Join(", ", keyed.Select(c => Qualified(KeyTypeOf(c, enumOf)))) + ")",
                keyParameters, keyArguments, keyDocs));
        }

        // Groups: a plain node with scalars directly beneath it is a set of scalars read together -- an OBJECT-IDENTITY
        // registration is one too, a plain node that also says what it is.
        foreach (Entry node in mine.Where(e => e.Kind is "node" or "object-identity" || e.IsIdentity))
        {
            List<Entry> scalars = [.. mine.Where(e => e.IsScalar && e.Parent == node.Oid).OrderBy(e => e.Arc)];
            if (scalars.Count == 0) continue;
            string groupProperty = Unique(Pascal(node.Name), taken);
            string groupType = Unique(Pascal(node.Name) + "Group", taken);
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><c>{Doc(node.Name)}</c> — the scalars beneath it, read together as one <see cref=\"{groupType}\"/>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public static global::Fathom.MibGroup<{groupType}> {groupProperty} {{ get; }} = new({Lit(node.Name)}, {OidExpr(node.Oid)}, {Lit(hook.Module)}) {{ Objects = [{string.Join(", ", scalars.Where(s => s.Accessible).Select(s => propertyOf[s.Name]))}] }};");
            clientGroups.Add((groupProperty, groupType));
            text.AppendLine();

            var members = new HashSet<string>(StringComparer.Ordinal) { groupType, "Definition", "Objects", "Bind", "ToVarbinds", "Unreadable", "Equals", "GetHashCode", "ToString", "EqualityContract", "PrintMembers", "Deconstruct" };
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary>The scalars of <c>{Doc(node.Name)}</c>, as one GET fills them.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{GeneratedCode}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public sealed partial record {groupType} : global::Fathom.MibGroupRecord<{groupType}>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The group this is the shape of.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public static global::Fathom.MibGroup<{groupType}> Definition => {hook.Name}.{groupProperty};");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Printed from the plan, not a literal per property: see <c>PrintCells</c>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    protected override bool PrintMembers(global::System.Text.StringBuilder builder) => PrintCells(builder);");
            foreach (Entry s in scalars) Property(s, Unique(Pascal(s.Name), members));
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
            text.AppendLine();
        }

        // Notifications: a NOTIFICATION-TYPE is a class whose properties are the objects its OBJECTS clause lists (RFC 2578
        // §8.1), this module's or another's. A column is sent with the INDEX of the row the event is about, so the definition
        // carries that INDEX when every column shares it.
        foreach (Entry node in mine.Where(e => e.Kind == "notification"))
        {
            var carried = new List<Entry>();
            foreach (string name in node.Objects.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal))
            {
                Entry? ownObject = mine.Where(e => e.Name == name && (e.IsScalar || e.IsColumn)).Select(e => (Entry?)e).FirstOrDefault();
                if (ownObject is { } here) carried.Add(here);
                else if (corpus.Columns.TryGetValue(name, out Entry column) && column.IsColumn) carried.Add(column);
                else if (corpus.Scalars.TryGetValue(name, out Entry scalar)) carried.Add(scalar);
            }

            string property = Unique(Pascal(node.Name), taken);
            string type = Unique(Pascal(node.Name) + "Notification", taken);
            (string Parts, bool Implied)? index = SharedIndex(carried);
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><c>{Doc(node.Name)}</c> — a notification, read and sent as a <see cref=\"{type}\"/>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public static global::Fathom.MibNotification<{type}> {property} {{ get; }} = new({Lit(node.Name)}, {OidExpr(node.Oid)}, {Lit(hook.Module)})");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    Objects = [{string.Join(", ", carried.Select(o => $"new({Lit(o.Name)}, {OidExpr(o.Oid)}, {SyntaxExpr(o)}, {(o.IsColumn ? "true" : "false")})"))}],");
            if (index is { } shared) text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    Index = [{shared.Parts}],{(shared.Implied ? " Implied = true," : "")}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}};");
            text.AppendLine();

            var members = new HashSet<string>(StringComparer.Ordinal) { type, "Index", "Definition", "Bind", "ToVarbinds", "Unreadable", "Equals", "GetHashCode", "ToString", "EqualityContract", "PrintMembers", "Deconstruct" };
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary>What <c>{Doc(node.Name)}</c> says happened: the objects it carries.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{GeneratedCode}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public sealed partial record {type} : global::Fathom.MibNotificationRecord<{type}>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The notification this is the shape of.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public static global::Fathom.MibNotification<{type}> Definition => {hook.Name}.{property};");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Printed from the plan, not a literal per property: see <c>PrintCells</c>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    protected override bool PrintMembers(global::System.Text.StringBuilder builder) => PrintCells(builder);");
            foreach (Entry o in carried) Property(o, Unique(Pascal(o.Name), members));
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
            text.AppendLine();
        }

        // The INDEX every column of a notification shares, as the handle's parts; none when they are of differently indexed rows.
        (string Parts, bool Implied)? SharedIndex(List<Entry> carried)
        {
            (string[] Names, bool Implied)? clause = null;
            foreach (Entry column in carried.Where(o => o.IsColumn))
            {
                Entry? row = mine.Where(e => e.IsRow && e.Oid == column.Parent).Select(e => (Entry?)e).FirstOrDefault()
                    ?? (corpus.Rows.TryGetValue(column.Parent, out Entry other) ? other : null);
                if (row is not { } of) return null;
                (string[] Names, bool Implied) its = IndexClause(of);
                if (its.Names.Length == 0 && of.Augments.Length > 0 && Column(of.Augments, out Entry augmented)) its = IndexClause(augmented);
                if (its.Names.Length == 0 || (clause is { } first && !(first.Implied == its.Implied && first.Names.SequenceEqual(its.Names)))) return null;
                clause = its;
            }

            if (clause is not { } agreed) return null;
            var parts = new List<string>();
            foreach (string name in agreed.Names)
            {
                if (!Column(name, out Entry part) || SyntaxExpr(part) == "null") return null;
                parts.Add($"new({Lit(part.Name)}, {SyntaxExpr(part)}, {FixedLength(part).ToString(CultureInfo.InvariantCulture)})");
            }

            return (string.Join(", ", parts), agreed.Implied);
        }

        // The module, compiled into an object: every scalar a property, every table a dictionary keyed by its
        // typed INDEX. One explicit GetAsync fills it; from there it is plain objects.
        {
            var members = new HashSet<string>(StringComparer.Ordinal) { "Snapshot", "Definition", "Scalars", "Tables", "Bind", "Equals", "GetHashCode", "ToString", "EqualityContract", "PrintMembers", "Deconstruct" };
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><b>{Doc(hook.Module)}, as one device holds it</b>: every scalar a property, every table a dictionary keyed by its typed INDEX.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{GeneratedCode}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public sealed partial record Snapshot : global::Fathom.MibSnapshot<Snapshot>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The module this is the shape of.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public static global::Fathom.MibModuleReference Definition => {hook.Name}.Module;");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Printed from the plan, not a literal per property: see <c>PrintCells</c>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    protected override bool PrintMembers(global::System.Text.StringBuilder builder) => PrintCells(builder);");
            foreach (Entry scalar in mine.Where(e => e.IsScalar)) Property(scalar, Unique(propertyOf[scalar.Name], members));
            foreach ((string property, string rowType, string? keyType) in snapshotTables)
            {
                string member = Unique(property, members);
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The rows of <see cref=\"{hook.Name}.{property}\"/>{(keyType is null ? ", in walk order" : ", by INDEX")}.</summary>");
                text.AppendLine(keyType is null
                    ? $"{inner}    public global::System.Collections.Generic.IReadOnlyList<{rowType}> {member} {{ get; init; }} = new global::Fathom.MibTableRows<{rowType}>();"
                    : $"{inner}    public global::System.Collections.Generic.IReadOnlyDictionary<{keyType}, {rowType}> {member} {{ get; init; }} = new global::Fathom.MibTableRows<{keyType}, {rowType}>();");
            }
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
            text.AppendLine();
        }

        // RFC 2580: a group is what an implementation answers for, a compliance the groups it must. Each is an interface
        // the Client implements, its members the Client's own reads of the group's objects, so a device read through the
        // client IS what it implements, and a selection names the interface. Named here, before the client lists them.
        List<(Entry Node, string Type)> conformance = [.. mine.Where(e => e.IsConformance).Select(e => (e, Unique("I" + Pascal(e.Name), taken)))];
        var contract = new Dictionary<string, List<string>>(StringComparer.Ordinal);   // object or table name -> the client's reads of it
        void Contract(string name, string signature)
        {
            if (!contract.TryGetValue(name, out List<string>? reads)) contract[name] = reads = [];
            reads.Add(signature);
        }

        // The module as a client, as a gRPC service compiles to its client: one target's channel, the module's objects
        // read as methods, and what arrives named by the module. It holds a channel and reads as one (MibClient is an
        // ISnmpQueryable), so the methods below are conveniences over the typed reads every source already has.
        {
            const string Ct = "global::System.Threading.CancellationToken cancellationToken = default";
            var members = new HashSet<string>(StringComparer.Ordinal)
            {
                "Client", "Definition", "Create", "Channel", "GetAsync", "WalkAsync", "GetSnapshotAsync", "Equals", "GetHashCode", "GetType", "ToString", "MemberwiseClone", "Finalize",
            };
            string Method(string name) { string method = $"Get{name}Async"; while (!members.Add(method)) method = $"Get{name = name + "_"}Async"; return method; }

            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><b>{Doc(hook.Module)} as a client</b>: one target's channel, the module's objects read as methods, and what arrives named by the module.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{GeneratedCode}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public sealed partial class Client : global::Fathom.MibClient, global::Fathom.IMibClient<Client>{string.Concat(conformance.Select(c => $", {hook.Name}.{c.Type}"))}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>A client over <paramref name=\"channel\"/>, which then names what arrives with this module as well as with whatever it named with before.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <param name=\"channel\">The target's channel, which stays whoever made it's to dispose.</param>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public Client(global::Fathom.ISnmpChannel channel) : base(channel, {hook.Name}.Module) {{ }}");
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The module this client reads.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public static global::Fathom.MibModuleReference Definition => {hook.Name}.Module;");
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>A client over <paramref name=\"channel\"/>.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <param name=\"channel\">The target's channel, which stays whoever made it's to dispose.</param>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public static Client Create(global::Fathom.ISnmpChannel channel) => new(channel);");
            foreach (Entry e in mine.Where(e => e.IsScalar && e.Accessible))
            {
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Read <c>{Doc(e.Name)}</c> — {Readable(e.Syntax, e.Tc)}{Units(e)}.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <param name=\"cancellationToken\">A cancellation token, which reaches the socket.</param>");
                string read = $"global::System.Threading.Tasks.ValueTask<{Qualified(TypeOf(e, enumOf))}> {Method(propertyOf[e.Name])}({Ct})";
                Contract(e.Name, read);
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public {read}");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}        => global::Fathom.SnmpTypedObjects.GetAsync(this, {hook.Name}.{propertyOf[e.Name]}, cancellationToken);");
            }
            foreach ((string property, string groupType) in clientGroups)
            {
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Read the scalars of <see cref=\"{hook.Name}.{property}\"/> together, as one GET.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <param name=\"cancellationToken\">A cancellation token, which reaches the socket.</param>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public global::System.Threading.Tasks.ValueTask<{hook.Name}.{groupType}> {Method(property)}({Ct})");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}        => global::Fathom.SnmpTypedObjects.GetAsync(this, {hook.Name}.{property}, cancellationToken);");
            }
            var tableNamed = mine.Where(e => e.IsTable && propertyOf.ContainsKey(e.Name)).ToDictionary(e => propertyOf[e.Name], e => e.Name, StringComparer.Ordinal);
            foreach ((string property, string rowType, string? keyType, string? parameters, string? arguments, string[] parameterDocs) in clientTables)
            {
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Read <see cref=\"{hook.Name}.{property}\"/>{(keyType is null ? ", its rows in index order" : ", its rows by INDEX")}.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <param name=\"cancellationToken\">A cancellation token, which reaches the socket.</param>");
                string readTable = keyType is null
                    ? $"global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<{hook.Name}.{rowType}>> {Method(property)}({Ct})"
                    : $"global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyDictionary<{keyType}, {hook.Name}.{rowType}>> {Method(property)}({Ct})";
                string? tableName = tableNamed.TryGetValue(property, out string? named) ? named : null;
                if (tableName is not null) Contract(tableName, readTable);
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public {readTable}");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}        => global::Fathom.SnmpTypedObjects.GetAsync(this, {hook.Name}.{property}, cancellationToken);");
                if (parameters is null) continue;
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Read one row of <see cref=\"{hook.Name}.{property}\"/>, by its INDEX.</summary>");
                foreach (string doc in parameterDocs) text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    {doc}");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <param name=\"cancellationToken\">A cancellation token, which reaches the socket.</param>");
                string readRow = $"global::System.Threading.Tasks.ValueTask<{hook.Name}.{rowType}> {Method(rowType)}({parameters}, {Ct})";
                if (tableName is not null) Contract(tableName, readRow);
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public {readRow}");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}        => global::Fathom.SnmpTypedObjects.GetAsync(this, {hook.Name}.{rowType}.Key({arguments}), cancellationToken);");
            }
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>Read the whole module into its <see cref=\"{hook.Name}.Snapshot\"/>: one GET for the scalars, a walk per table.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <param name=\"cancellationToken\">A cancellation token, which reaches the socket.</param>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public global::System.Threading.Tasks.ValueTask<{hook.Name}.Snapshot> GetSnapshotAsync({Ct})");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}        => global::Fathom.SnmpSnapshot.GetAsync<{hook.Name}.Snapshot>(this, cancellationToken);");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
            text.AppendLine();
        }

        // The conformance interfaces themselves. A group lists the client's reads of what it collects (a column read
        // through its table, once); a compliance inherits the groups of this module it mandates.
        foreach ((Entry node, string type) in conformance)
        {
            string[] named = [.. node.Objects.Split(',').Select(name => name.Trim()).Where(name => name.Length > 0)];
            var bases = new List<string> { "global::Fathom.IMibConformance" };
            var reads = new List<string>();
            if (node.Kind == "compliance")
            {
                bases.AddRange(named.Select(name => conformance.FirstOrDefault(c => c.Node.Kind != "compliance" && c.Node.Name == name).Type).Where(t => t is not null));
            }
            else
            {
                foreach (string name in named)
                    if (ReadThrough(name) is { } key && contract.TryGetValue(key, out List<string>? found))
                        foreach (string read in found) if (!reads.Contains(read)) reads.Add(read);
            }

            string what = node.Kind switch { "compliance" => "MODULE-COMPLIANCE", "notification-group" => "NOTIFICATION-GROUP", _ => "OBJECT-GROUP" };
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary><c>{Doc(node.Name)}</c> ({what}, RFC 2580): {(node.Kind == "compliance" ? "the groups an implementation must have" : "what an implementation answers for")}, as the client reads it.</summary>");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{GeneratedCode}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}[global::Fathom.MibConformance({Lit(node.Name)}, {Lit(node.Oid)}, {Lit(hook.Module)}, typeof({hook.Name}.Client){string.Concat(named.Select(name => ", " + Lit(name)))})]");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public interface {type} : {string.Join(", ", bases)}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}{{");
            foreach (string read in reads)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary>The client's read, as <see cref=\"{hook.Name}.Client\"/> declares it.</summary>");
                text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    {read};");
            }
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}}}");
            text.AppendLine();
        }

        // What a group member is read through: a scalar itself, a column or a row its table.
        string? ReadThrough(string name)
        {
            Entry? found = mine.Where(e => e.Name == name).Select(e => (Entry?)e).FirstOrDefault();
            if (found is not { } entry) return null;
            if (entry.IsScalar || entry.IsTable) return entry.Name;
            string rowOid = entry.IsRow ? entry.Oid : entry.IsColumn ? entry.Parent : string.Empty;
            Entry? row = mine.Where(e => e.IsRow && e.Oid == rowOid).Select(e => (Entry?)e).FirstOrDefault();
            return row is { } r ? mine.Where(e => e.IsTable && e.Oid == r.Parent).Select(e => e.Name).FirstOrDefault() : null;
        }

        // Last, so the handles it lists are initialised before it. The nodes are a lambda, so they are built when a MIB
        // first folds the module in, never by a typed read that touches a handle.
        text.AppendLine(CultureInfo.InvariantCulture, $"{inner}/// <summary>The module: what a device's <c>sysORTable</c> names when it implements it, and the nodes it registers.</summary>");
        text.AppendLine(CultureInfo.InvariantCulture, $"{inner}public static global::Fathom.MibModuleReference Module {{ get; }} = new({Lit(hook.Module)}, {(identity is { } id ? OidExpr(id.Oid) : "null")}, static () =>");
        text.AppendLine(CultureInfo.InvariantCulture, $"{inner}[");
        foreach (Entry e in mine) text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    {NodeExpr(e)},");
        text.AppendLine(CultureInfo.InvariantCulture, $"{inner}]) {{ Scalars = [{string.Join(", ", mine.Where(e => e.IsScalar && e.Accessible).Select(e => propertyOf[e.Name]))}] }};");

        text.AppendLine(CultureInfo.InvariantCulture, $"{pad}}}");
        if (hook.Namespace.Length > 0) text.AppendLine("}");
        return text.ToString();

        // A type as the Client names it: a generated one through its module class, since inside the client an
        // inherited member (Target, Circuit) would otherwise be found first; a BCL one as it is.
        string Qualified(string type)
            => type.StartsWith("global::", StringComparison.Ordinal) || type is "int" or "uint" or "long" or "string" or "byte[]" or "bool"
                ? type
                : $"{hook.Name}.{type}";

        // One property of a shape: its summary, its [MibName] when the convention does not round-trip, its type --
        // nullable, since an agent may not report the object, and nothing is not zero.
        void Property(Entry e, string member)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    /// <summary><c>{Doc(e.Name)}</c> — {Readable(e.Syntax, e.Tc)}.</summary>");
            if (Descriptor(member) != e.Name) text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    [global::Fathom.MibName({Lit(e.Name)})]");
            text.AppendLine(CultureInfo.InvariantCulture, $"{inner}    public {TypeOf(e, enumOf)}? {member} {{ get; init; }}");
        }
    }

    // ── the node a row is ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>One entry as the <c>MibNode</c> the run time would read from the same row</b>: the cells read by
    /// <see cref="MibIndexCells"/>, the reader <c>MibIndex</c> uses, and the base syntax reduced as the handles' is.
    /// Only what the row says is written, so a node is as long as what is known about it.
    /// </summary>
    private static string NodeExpr(Entry e)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"new() {{ Name = {Lit(e.Name)}, Oid = {OidExpr(e.Oid)}, Module = {Lit(e.Modules)}");
        MibNodeKind kind = MibIndexCells.Kind(e.Kind);
        if (kind != MibNodeKind.Node) text.Append(CultureInfo.InvariantCulture, $", Kind = global::Fathom.MibNodeKind.{kind}");
        if (SyntaxExpr(e) is var syntax && syntax != "null") text.Append(CultureInfo.InvariantCulture, $", Syntax = {syntax}");
        if (e.Constraint is { } range)
            text.Append(CultureInfo.InvariantCulture, $", Constraint = {Lit(range)}");
        if (e.Tc.Length > 0) text.Append(CultureInfo.InvariantCulture, $", SyntaxName = {Lit(e.Tc)}");
        SmiAccess access = MibIndexCells.Access(e.Access);
        if (access != SmiAccess.NotAccessible) text.Append(CultureInfo.InvariantCulture, $", Access = global::Fathom.SmiAccess.{access}");
        if (e.Units.Length > 0) text.Append(CultureInfo.InvariantCulture, $", Units = {Lit(e.Units)}");
        if (e.Hint.Length > 0) text.Append(CultureInfo.InvariantCulture, $", DisplayHint = {Lit(e.Hint)}");
        if (e.DefaultValue is { Length: > 0 } initial) text.Append(CultureInfo.InvariantCulture, $", DefaultValue = {Lit(initial)}");
        if (FixedLength(e) is var octets and > 0) text.Append(CultureInfo.InvariantCulture, $", FixedLength = {octets}");
        if (MibIndexCells.Enumeration(e.Enums) is { Count: > 0 } named)
            text.Append(CultureInfo.InvariantCulture, $", Enumeration = [{string.Join(", ", named.Select(n => $"new({Lit(n.Name)}, {n.Value.ToString(CultureInfo.InvariantCulture)})"))}]");
        if (MibIndexCells.Index(e.Index) is { Count: > 0 } index)
            text.Append(CultureInfo.InvariantCulture, $", Index = [{string.Join(", ", index.Select(i => i.Implied ? $"new({Lit(i.Name)}, Implied: true)" : $"new({Lit(i.Name)})"))}]");
        if (e.Augments.Length > 0) text.Append(CultureInfo.InvariantCulture, $", Augments = {Lit(e.Augments)}");
        // A group's objects, a compliance's mandatory groups (beta MIB-004/005): the module's own nodes then say what a device
        // implements, without the context's MIB having been given the module.
        if (e.Objects.Split(',').Select(name => name.Trim()).Where(name => name.Length > 0).ToArray() is { Length: > 0 } members)
            text.Append(CultureInfo.InvariantCulture, $", Members = [{string.Join(", ", members.Select(Lit))}]");
        if (MibIndexCells.Names(e.Conditional) is { Count: > 0 } conditional)
            text.Append(CultureInfo.InvariantCulture, $", ConditionalGroups = [{string.Join(", ", conditional.Select(Lit))}]");
        if (e.Refinements is { Count: > 0 } refinements)
        {
            static string Optional(string? value) => value is null ? "null" : Lit(value);
            static string Clause(SmiRefinement clause)
            {
                string access = clause.Access is { } mode ? $"global::Fathom.SmiAccess.{mode}" : "null";
                return $"new({Lit(clause.Object)}, {Optional(clause.Syntax)}, {Optional(clause.WriteSyntax)}, {access}, {(clause.NotImplemented ? "true" : "false")})";
            }
            text.Append(CultureInfo.InvariantCulture, $", Refinements = [{string.Join(", ", refinements.Select(Clause))}]");
        }
        return text.Append(" }").ToString();
    }

    // ── the type a syntax and its convention mean ──────────────────────────────────────────────────

    /// <summary>The BCL type a textual convention means, or <see langword="null"/> when the base syntax decides.</summary>
    private static string? ClrOf(Entry e) => e.Tc switch
    {
        "TruthValue" => "bool",
        "DateAndTime" => "global::System.DateTimeOffset",
        "MacAddress" or "PhysAddress" => "global::System.Net.NetworkInformation.PhysicalAddress",
        // INET-ADDRESS-MIB: a fixed-size address is an IPAddress; one whose type is a sibling's (or has a zone) is its octets.
        "InetAddressIPv4" or "InetAddressIPv6" => "global::System.Net.IPAddress",
        "InetAddress" or "InetAddressIPv4z" or "InetAddressIPv6z" => "global::Fathom.Snmp.SnmpInetAddress",
        "InterfaceIndex" or "InterfaceIndexOrZero" => "int",
        "TimeStamp" or "TimeInterval" => "global::System.TimeSpan",
        "DisplayString" or "SnmpAdminString" or "LldpChassisId" or "LldpPortId" or "LldpManAddress" => e.Syntax.StartsWith("OCTET", StringComparison.Ordinal) && e.Tc is "LldpChassisId" or "LldpPortId" or "LldpManAddress" ? "byte[]" : "string",
        "AutonomousType" or "VariablePointer" or "RowPointer" => "global::Fathom.Snmp.Oid",
        _ => null,
    };

    // A BITS object whose named bits fit a ulong is a [Flags] enum; one naming a bit past 63 stays its octets.
    private static bool IsFlags(Entry e)
        => Starts(e.Syntax, "BITS") && e.Enums.Length > 0 && Members(e.Enums).All(bit => bit.Value is >= 0 and < 64);

    private static string TypeOf(Entry e, Dictionary<string, string> enumOf)
    {
        if (ClrOf(e) is { } clr) return clr;
        if (enumOf.TryGetValue(e.Name, out string? named)) return named;
        return Starts(e.Syntax, "OCTET STRING") && !IsText(e.Syntax, e.Tc, e.Hint, e.Text) ? "byte[]" : BaseType(e.Syntax);
    }

    // Binary OCTET STRING keys need structural equality without converting the bytes to display text.
    private static string KeyTypeOf(Entry e, Dictionary<string, string> enumOf)
        => TypeOf(e, enumOf) == "byte[]" && Starts(e.Syntax, "OCTET STRING") && ClrOf(e) is null
            ? "global::Fathom.Snmp.SnmpValue" : TypeOf(e, enumOf);

    private static string BaseType(string syntax) => syntax switch
    {
        _ when Starts(syntax, "Counter64") => "global::Fathom.Snmp.Counter64",
        _ when Starts(syntax, "Counter") => "global::Fathom.Snmp.Counter32",
        _ when Starts(syntax, "TimeTicks") => "global::System.TimeSpan",
        _ when Starts(syntax, "Gauge") || Starts(syntax, "Unsigned") => "uint",
        _ when Starts(syntax, "IpAddress") || syntax == "NetworkAddress" => "global::System.Net.IPAddress",
        _ when Starts(syntax, "OBJECT IDENTIFIER") => "global::Fathom.Snmp.Oid",
        _ when Starts(syntax, "Opaque") => "byte[]",
        _ when Starts(syntax, "BITS") => "byte[]",
        _ when Starts(syntax, "OCTET STRING") || Starts(syntax, "DisplayString") => "string",
        _ when Starts(syntax, "INTEGER") || Starts(syntax, "Integer") => "int",
        _ => "string",
    };

    private static string SyntaxExpr(Entry e) => e.Syntax switch
    {
        "" => "null",
        _ when Starts(e.Syntax, "Counter64") => "global::Fathom.Snmp.SmiType.Counter64",
        _ when Starts(e.Syntax, "Counter") => "global::Fathom.Snmp.SmiType.Counter32",
        _ when Starts(e.Syntax, "TimeTicks") => "global::Fathom.Snmp.SmiType.TimeTicks",
        _ when Starts(e.Syntax, "Gauge") || Starts(e.Syntax, "Unsigned") => "global::Fathom.Snmp.SmiType.Gauge32",
        _ when Starts(e.Syntax, "IpAddress") || e.Syntax == "NetworkAddress" => "global::Fathom.Snmp.SmiType.IpAddress",
        _ when Starts(e.Syntax, "OBJECT IDENTIFIER") => "global::Fathom.Snmp.SmiType.ObjectIdentifier",
        _ when Starts(e.Syntax, "Opaque") => "global::Fathom.Snmp.SmiType.Opaque",
        _ when Starts(e.Syntax, "OCTET STRING") || Starts(e.Syntax, "BITS") || Starts(e.Syntax, "DisplayString") => "global::Fathom.Snmp.SmiType.OctetString",
        _ when Starts(e.Syntax, "INTEGER") || Starts(e.Syntax, "Integer") => "global::Fathom.Snmp.SmiType.Integer",
        _ => "null",
    };

    private static string Nullable(string clr)
        => clr is "string" or "byte[]" || clr.EndsWith("IPAddress", StringComparison.Ordinal) || clr.EndsWith("PhysicalAddress", StringComparison.Ordinal) ? clr + "?" : clr;

    /// <summary>
    /// An OID as its arcs, not its text: a <c>uint</c> collection expression is static data, where a string literal
    /// is the assembly's user-string heap -- which a large corpus of OIDs alone overflows (16 MB, ECMA-335 II.24.2.4).
    /// </summary>
    private static string OidExpr(string oid) => $"global::Fathom.Snmp.Oid.Create([{oid.Replace(".", ", ", StringComparison.Ordinal)}])";

    /// <summary>Whether a module name matches an <c>Include</c> pattern: comma-separated, <c>*</c> any run of characters.</summary>
    internal static bool Matches(string module, string patterns)
        => patterns.Split(',').Any(p => Glob(module, 0, p.Trim(), 0));

    private static bool Glob(string text, int t, string pattern, int p)
    {
        while (p < pattern.Length)
        {
            if (pattern[p] == '*')
            {
                for (int k = t; k <= text.Length; k++) if (Glob(text, k, pattern, p + 1)) return true;
                return false;
            }
            if (t >= text.Length || char.ToUpperInvariant(text[t]) != char.ToUpperInvariant(pattern[p])) return false;
            t++; p++;
        }
        return t == text.Length;
    }

    private static string Str(string? s) => s is { Length: > 0 }
        ? Lit(string.Join(" ", s.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)))
        : "null";

    /// <summary>
    /// <b>Text from a MIB as a C# string literal, by Roslyn's own formatter</b> — never concatenated into source. A
    /// MIB is data: a quote, a backslash, a newline or a <c>\u</c> escape in a descriptor or a UNITS clause comes out
    /// escaped, so the worst a hostile module can do is fail to compile.
    /// </summary>
    internal static string Lit(string s) => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(s, quote: true);

    private static string Units(Entry e) => e.Units.Length > 0 ? $", in {Doc(e.Units)}" : string.Empty;

    private static string Readable(string syntax, string tc)
    {
        string flat = syntax.Length == 0 ? "no syntax" : string.Join(" ", syntax.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length > 48) flat = flat[..47] + "…";
        return Doc(tc.Length > 0 && !flat.StartsWith(tc, StringComparison.Ordinal) ? $"{tc} ({flat})" : flat);
    }

    private static IEnumerable<(string Label, long Value, string Member)> Members(string enums)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pair in enums.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq < 0) continue;
            if (!long.TryParse(pair[..eq], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value)) continue;
            string label = pair[(eq + 1)..];
            string member = EnumMember(label);
            if (member.Length == 0) member = "_" + value.ToString(CultureInfo.InvariantCulture);
            while (!used.Add(member)) member += "_";
            yield return (label, value, member);
        }
    }

    private static string Unique(string wanted, HashSet<string> taken)
    {
        string name = wanted;
        while (!taken.Add(name)) name += "_";
        return name;
    }

    /// <summary>
    /// A descriptor as a C# identifier: <c>ifDescr</c> is <c>IfDescr</c>. Anything that is not a letter or digit
    /// separates words, so vendor text with dots, slashes or spaces still names something; a leading digit is
    /// prefixed. A name whose first letter lowered is not the descriptor carries <c>[MibName]</c>.
    /// </summary>
    private static string Pascal(string name)
    {
        var text = new StringBuilder(name.Length);
        bool upper = true;
        foreach (char c in name)
        {
            if (!char.IsLetterOrDigit(c) || c > 127) { upper = true; continue; }
            text.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }
        if (text.Length == 0) return "_";
        if (char.IsDigit(text[0])) text.Insert(0, '_');
        return Identifier(text.ToString());
    }

    /// <summary>
    /// A name the emitter made, checked by Roslyn before it is written: a valid identifier, and never a keyword. The
    /// emitter only ever builds names from ASCII letters and digits, so this is the second fence, not the first.
    /// </summary>
    internal static string Identifier(string name)
    {
        if (Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
            || Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetContextualKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None)
            name = "_" + name;
        return Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(name) ? name : "_" + Convert.ToHexString(Encoding.UTF8.GetBytes(name));
    }

    /// <summary>The descriptor a member name stands for by convention -- the inverse Fathom's binder applies.</summary>
    private static string Descriptor(string member) => char.ToLowerInvariant(member[0]) + member[1..];

    /// <summary>Text for a doc comment: one line, XML-escaped.</summary>
    private static string Doc(string text)
        => string.Join(" ", new string([.. text.Select(c => char.IsControl(c) || c is '\u0085' or '\u2028' or '\u2029' ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static string Camel(string pascal) => "@" + char.ToLowerInvariant(pascal[0]) + pascal[1..];

    /// <summary>A module's class name: <c>ACME-MIB</c> is <c>AcmeMib</c>, <c>CISCO-PROCESS-MIB</c> is <c>CiscoProcessMib</c>.</summary>
    internal static string ClassOf(string module)
    {
#pragma warning disable CA1308 // a module name lowered to be re-cased word by word (IF-MIB -> IfMib), never compared
        string name = Pascal(module.ToLowerInvariant());
#pragma warning restore CA1308
        return name[0] == '_' ? "Mib" + name[1..] : name;
    }

    /// <summary>A fixed-size <c>OCTET STRING</c>'s octet count, as the run time reads it (<see cref="MibIndexCells.FixedLength"/>).</summary>
    private static int FixedLength(Entry e)
        => e.Syntax == "NetworkAddress" ? 5 : Starts(e.Syntax, "OCTET") ? MibIndexCells.FixedLength(e.Constraint is { } size ? $"({size})" : e.Tc) : 0;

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
        return text.Length == 0 ? string.Empty : Identifier(text.ToString());
    }

    private static bool Starts(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>Dotted OIDs in tree order, arc by arc, not text order.</summary>
    private sealed class OidOrder : IComparer<string>
    {
        public static OidOrder Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            string[] a = (x ?? "").Split('.'), b = (y ?? "").Split('.');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (!ulong.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out ulong p)) p = ulong.MaxValue;
                if (!ulong.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out ulong q)) q = ulong.MaxValue;
                int c = p.CompareTo(q);
                if (c != 0) return c;
            }
            return a.Length.CompareTo(b.Length);
        }
    }
}
