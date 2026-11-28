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
    private const string GeneratedCode = "[global::System.CodeDom.Compiler.GeneratedCode(\"Fathom.Mib.Generator\", \"1.0\")]";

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
        string Name, string Oid, string Modules, string Kind, string Syntax, string Tc, string Enums, string Access, string Units, string Hint, string Index, string Augments)
    {
        public bool IsScalar => Kind == "scalar";
        public bool IsColumn => Kind == "column";
        public bool IsTable => Kind == "table";
        public bool IsRow => Kind == "row";
        public bool IsIdentity => Kind == "identity";
        public bool Accessible => Access is "read-only" or "read-write" or "read-create";
        public string Parent => Oid.LastIndexOf('.') is var dot and > 0 ? Oid[..dot] : string.Empty;
        public uint Arc => uint.TryParse(Oid[(Oid.LastIndexOf('.') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out uint arc) ? arc : uint.MaxValue;
        public bool In(string module) => Modules.Split(',').Any(m => string.Equals(m.Trim(), module, StringComparison.Ordinal));
    }

    /// <summary>
    /// A class the author declared with <c>[MibModule]</c> — or, when <paramref name="Declare"/> is set, one the
    /// assembly's <c>[MibModules]</c> asked for, which the generator declares itself.
    /// </summary>
    internal readonly record struct ModuleHook(string Namespace, string Name, string Module, bool Declare = false);

    private static readonly Lazy<ImmutableArray<Entry>> Corpus = new(ReadCorpus);

    /// <summary>The shipped corpus index, read once per compilation host.</summary>
    internal static ImmutableArray<Entry> Shipped => Corpus.Value;

    private static ImmutableArray<Entry> ReadCorpus()
    {
        Assembly assembly = typeof(MibModuleEmitter).Assembly;
        string? resource = assembly.GetManifestResourceNames().FirstOrDefault(name => name.EndsWith("mib-index.tsv", StringComparison.Ordinal));
        if (resource is null) return [];
        using Stream stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var entries = ImmutableArray.CreateBuilder<Entry>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string[] f = line.Split('\t');
            if (f.Length < 5 || f[0].Length == 0) continue;
            entries.Add(new Entry(f[0], f[1], f[2], f[3], f[4], At(f, 5), At(f, 6), At(f, 7), At(f, 8), At(f, 9), At(f, 10), At(f, 11)));
        }

        return entries.ToImmutable();

        static string At(string[] fields, int index) => index < fields.Length ? fields[index] : string.Empty;
    }

    /// <summary>
    /// Parsed <c>.mib</c> definitions as corpus entries, their OIDs made absolute through the anchors the
    /// corpus (or the file itself) places. A definition anchored on nothing known is left out.
    /// </summary>
    internal static IEnumerable<Entry> Placed(IEnumerable<SmiRawDefinition> parsed, ImmutableArray<Entry> corpus)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Entry entry in corpus) known[entry.Name] = entry.Oid;
        // The anchors every module may take for granted (RFC 1155 §5), in case the corpus is absent.
        foreach ((string name, string oid) in new[] { ("iso", "1"), ("org", "1.3"), ("dod", "1.3.6"), ("internet", "1.3.6.1"), ("mgmt", "1.3.6.1.2"), ("mib-2", "1.3.6.1.2.1"), ("transmission", "1.3.6.1.2.1.10"), ("experimental", "1.3.6.1.3"), ("private", "1.3.6.1.4"), ("enterprises", "1.3.6.1.4.1"), ("snmpV2", "1.3.6.1.6") })
            known.TryAdd(name, oid);

        List<SmiRawDefinition> pending = [.. parsed];
        // Fixed point: each pass places what is anchored on something already placed.
        bool progressed = true;
        var placed = new List<(SmiRawDefinition Raw, string Oid)>();
        while (progressed && pending.Count > 0)
        {
            progressed = false;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                SmiRawDefinition raw = pending[i];
                if (!known.TryGetValue(raw.Anchor, out string? anchor)) continue;
                string oid = raw.SubIds.Count == 0 ? anchor : anchor + "." + string.Join(".", raw.SubIds.Select(s => s.ToString(CultureInfo.InvariantCulture)));
                known[raw.Name] = oid;
                placed.Add((raw, oid));
                pending.RemoveAt(i);
                progressed = true;
            }
        }

        // A column is a scalar registered under a row: the parser calls every syntax-bearing object a scalar
        // and leaves the promotion to whoever knows the tree, which here is this.
        var rows = new HashSet<string>(placed.Where(p => p.Raw.Kind == MibNodeKind.Row).Select(p => p.Raw.Name), StringComparer.Ordinal);
        foreach ((SmiRawDefinition raw, string oid) in placed)
        {
            string kind = raw.Kind switch
            {
                MibNodeKind.Scalar => rows.Contains(raw.Anchor) ? "column" : "scalar",
                MibNodeKind.Table => "table",
                MibNodeKind.Row => "row",
                MibNodeKind.ModuleIdentity => "identity",
                _ => "node",
            };
            string syntax = raw.Syntax ?? string.Empty;
            string enums = string.Join(",", SmiParser.NamedNumbers(syntax).Select(n => $"{n.Value.ToString(CultureInfo.InvariantCulture)}={n.Name}"));
            string tc = raw.SyntaxTypeName is { } name && !IsBaseSyntax(name) ? name : string.Empty;
            yield return new Entry(raw.Name, oid, raw.Module, kind, syntax, tc, enums, Access(raw.Access), raw.Units ?? string.Empty, string.Empty, raw.Index ?? string.Empty, raw.Augments ?? string.Empty);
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

    private static bool IsBaseSyntax(string name)
        => name is "INTEGER" or "Integer32" or "OCTET" or "OBJECT" or "BITS" or "Counter32" or "Counter64" or "Counter" or "Gauge32" or "Gauge"
            or "Unsigned32" or "TimeTicks" or "IpAddress" or "Opaque" or "NULL";

    // ── emission ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Fill one declared class with its module.</summary>
    internal static string Fill(ModuleHook hook, IReadOnlyList<Entry> all)
    {
        Dictionary<string, Entry> byOid = [];
        foreach (Entry entry in all) byOid.TryAdd(entry.Oid, entry);
        List<Entry> mine = [.. all.Where(e => e.In(hook.Module)).GroupBy(e => e.Oid, StringComparer.Ordinal).Select(g => g.First()).OrderBy(e => e.Oid, OidOrder.Instance)];

        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        text.AppendLine($"// Generated by Fathom.Mib.Generator from {hook.Module} into the class that asked for it. Do not edit.");
        text.AppendLine("#nullable enable");
        text.AppendLine();
        if (hook.Namespace.Length > 0)
        {
            text.AppendLine($"namespace {hook.Namespace}");
            text.AppendLine("{");
        }

        string pad = hook.Namespace.Length > 0 ? "    " : "";
        text.AppendLine($"{pad}/// <summary>The objects <c>{hook.Module}</c> defines, as types.</summary>");
        text.AppendLine($"{pad}{GeneratedCode}");
        text.AppendLine(hook.Declare ? $"{pad}public static partial class {hook.Name}" : $"{pad}partial class {hook.Name}");
        text.AppendLine($"{pad}{{");
        string inner = pad + "    ";

        if (mine.Count == 0)
        {
            text.AppendLine($"{inner}// No object of module '{hook.Module}' was found in the shipped corpus or among the .mib files given to the compiler.");
            text.AppendLine($"{inner}/// <summary>The module, as declared.</summary>");
            text.AppendLine($"{inner}public static global::Fathom.MibModuleReference Module {{ get; }} = new(\"{hook.Module}\", null);");
            text.AppendLine($"{pad}}}");
            if (hook.Namespace.Length > 0) text.AppendLine("}");
            return text.ToString();
        }

        var taken = new HashSet<string>(StringComparer.Ordinal) { hook.Name, "Module" };
        Entry? identity = mine.Where(e => e.IsIdentity).Select(e => (Entry?)e).FirstOrDefault();
        text.AppendLine($"{inner}/// <summary>The module: what a device's <c>sysORTable</c> names when it implements it.</summary>");
        text.AppendLine($"{inner}public static global::Fathom.MibModuleReference Module {{ get; }} = new(\"{hook.Module}\", {(identity is { } id ? OidExpr(id.Oid) : "null")});");
        text.AppendLine();

        // Enums first, so a property can name one. A textual convention with named numbers is one enum, named
        // after the convention and shared by every column that uses it; an INTEGER enumerated in place is the
        // object's own, named after the object.
        var enumOf = new Dictionary<string, string>(StringComparer.Ordinal);   // object name -> enum type name
        foreach (Entry e in mine.Where(e => (e.IsScalar || e.IsColumn) && e.Enums.Length > 0 && ClrOf(e) is null && (Starts(e.Syntax, "INTEGER") || Starts(e.Syntax, "Integer"))))
        {
            string wanted = e.Tc.Length > 0 ? Pascal(e.Tc) : Pascal(e.Name) + "Value";
            if (e.Tc.Length > 0 && enumOf.ContainsValue(wanted)) { enumOf[e.Name] = wanted; continue; }
            string name = Unique(wanted, taken);
            enumOf[e.Name] = name;
            text.AppendLine($"{inner}/// <summary>What {(e.Tc.Length > 0 ? $"a <c>{e.Tc}</c>" : $"<c>{e.Name}</c>")} can be ({hook.Module}).</summary>");
            text.AppendLine($"{inner}{GeneratedCode}");
            text.AppendLine($"{inner}public enum {name}");
            text.AppendLine($"{inner}{{");
            foreach ((string label, long value, string member) in Members(e.Enums))
            {
                text.AppendLine($"{inner}    /// <summary>The module's <c>{label}({value})</c>.</summary>");
                text.AppendLine($"{inner}    {member} = {value},");
            }
            text.AppendLine($"{inner}}}");
            text.AppendLine();
        }

        // Scalars, flat.
        var propertyOf = new Dictionary<string, string>(StringComparer.Ordinal);   // object name -> property name
        foreach (Entry e in mine.Where(e => e.IsScalar))
        {
            string property = Unique(Pascal(e.Name), taken);
            propertyOf[e.Name] = property;
            text.AppendLine($"{inner}/// <summary><c>{e.Name}</c> — {Readable(e.Syntax, e.Tc)} ({hook.Module}){Units(e)}.</summary>");
            text.AppendLine($"{inner}public static global::Fathom.MibScalar<{TypeOf(e, enumOf)}> {property} {{ get; }} = new(\"{e.Name}\", {OidExpr(e.Oid)}, \"{hook.Module}\", {SyntaxExpr(e)}, {Str(e.Units)}, {Str(e.Hint)});");
            text.AppendLine();
        }

        // Every column and row the corpus knows, by name: an INDEX may name a column of another table, and an
        // AUGMENTS row borrows another row's clause, so a key is resolved against all of them.
        var columnsByName = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (Entry e in mine.Where(e => e.IsColumn || e.IsRow)) columnsByName[e.Name] = e;
        foreach (Entry e in all.Where(e => e.IsColumn || e.IsRow)) columnsByName.TryAdd(e.Name, e);

        // What the module's Snapshot holds of each table: its property, its row type, and -- when the INDEX can
        // be a dictionary key (every part a value-equal type) -- the key's type and how a row's values make it.
        var snapshotTables = new List<(string Property, string RowType, string? KeyType, string? KeyOf)>();

        // Tables: the handle, the columns flat, and the row record beneath.
        foreach (Entry table in mine.Where(e => e.IsTable))
        {
            Entry? row = mine.Where(e => e.IsRow && e.Parent == table.Oid).Select(e => (Entry?)e).FirstOrDefault();
            if (row is null) continue;
            List<Entry> columns = [.. mine.Where(e => e.IsColumn && e.Parent == row.Value.Oid).OrderBy(e => e.Arc)];
            if (columns.Count == 0) continue;

            string tableProperty = Unique(Pascal(table.Name), taken);
            string rowType = Unique(Pascal(row.Value.Name), taken);
            propertyOf[table.Name] = tableProperty;
            text.AppendLine($"{inner}/// <summary><c>{table.Name}</c> — a conceptual table of <see cref=\"{rowType}\"/> ({hook.Module}).</summary>");
            text.AppendLine($"{inner}public static global::Fathom.MibTable<{rowType}> {tableProperty} {{ get; }} = new(\"{table.Name}\", {OidExpr(table.Oid)}, \"{hook.Module}\", {OidExpr(row.Value.Oid)});");
            text.AppendLine();

            var columnProperty = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Entry c in columns)
            {
                string property = Unique(Pascal(c.Name), taken);
                columnProperty[c.Name] = property;
                propertyOf[c.Name] = property;
                text.AppendLine($"{inner}/// <summary><c>{c.Name}</c> — {Readable(c.Syntax, c.Tc)}, a column of <c>{table.Name}</c> ({hook.Module}){Units(c)}.</summary>");
                text.AppendLine($"{inner}public static global::Fathom.MibColumn<{rowType}, {TypeOf(c, enumOf)}> {property} {{ get; }} = new(\"{c.Name}\", {OidExpr(c.Oid)}, \"{hook.Module}\", {SyntaxExpr(c)}, {Str(c.Units)}, {Str(c.Hint)});");
            }
            text.AppendLine();

            // The row: instance properties named as the columns are, so `row.IfDescr` reads beside `IfMib.IfDescr`.
            var members = new HashSet<string>(StringComparer.Ordinal) { rowType, "Index", "Key", "Table", "Definition", "Columns", "Bind", "ToVarbinds", "Equals", "GetHashCode", "ToString" };
            var memberOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Entry c in columns) memberOf[c.Name] = Unique(Pascal(c.Name), members);

            text.AppendLine($"{inner}/// <summary>One row of <c>{table.Name}</c> ({hook.Module}). Bound from a walk; served back as its cells.</summary>");
            text.AppendLine($"{inner}{GeneratedCode}");
            text.AppendLine($"{inner}public sealed partial record {rowType} : global::Fathom.IMibRow<{rowType}>");
            text.AppendLine($"{inner}{{");
            text.AppendLine($"{inner}    /// <summary>The table these rows come from.</summary>");
            text.AppendLine($"{inner}    public static string Table => \"{table.Name}\";");
            text.AppendLine($"{inner}    /// <summary>The table, as the build knows it.</summary>");
            text.AppendLine($"{inner}    public static global::Fathom.MibTable<{rowType}> Definition => {hook.Name}.{tableProperty};");
            text.AppendLine($"{inner}    /// <summary>The columns an agent can answer, in arc order.</summary>");
            text.AppendLine($"{inner}    public static global::System.Collections.Generic.IReadOnlyList<global::Fathom.SnmpObjectReference> Columns {{ get; }} = [{string.Join(", ", columns.Where(c => c.Accessible).Select(c => $"{hook.Name}.{columnProperty[c.Name]}"))}];");
            text.AppendLine($"{inner}    /// <summary>The row's INDEX: the arcs after the column that identify it.</summary>");
            text.AppendLine($"{inner}    public global::Fathom.Snmp.Oid Index {{ get; init; }} = global::Fathom.Snmp.Oid.Create(global::System.ReadOnlySpan<uint>.Empty);");
            foreach (Entry c in columns)
            {
                text.AppendLine($"{inner}    /// <summary><c>{c.Name}</c> — {Readable(c.Syntax, c.Tc)}{(c.Accessible ? "" : "; part of the INDEX, not answered as a column")}.</summary>");
                text.AppendLine($"{inner}    public {Nullable(TypeOf(c, enumOf))} {memberOf[c.Name]} {{ get; init; }}");
            }
            text.AppendLine();
            text.AppendLine($"{inner}    /// <summary>Bind one row. A column the agent did not report takes its type's default.</summary>");
            text.AppendLine($"{inner}    /// <param name=\"row\">The row.</param>");
            text.AppendLine($"{inner}    public static {rowType} Bind(global::Fathom.SnmpRow row)");
            text.AppendLine($"{inner}    {{");
            text.AppendLine($"{inner}        global::System.ArgumentNullException.ThrowIfNull(row);");
            text.AppendLine($"{inner}        {rowType} bound = new()");
            text.AppendLine($"{inner}        {{");
            text.AppendLine($"{inner}            Index = row.Index,");
            foreach (Entry c in columns)
                text.AppendLine($"{inner}            {memberOf[c.Name]} = global::Fathom.MibValues.Read<{TypeOf(c, enumOf)}>(row, \"{c.Name}\"),");
            text.AppendLine($"{inner}        }};");

            // RFC 2578 §7.7: the INDEX columns are not-accessible, so the agent answers nothing for them and
            // the values live in the row's trailing arcs instead. Decode them back onto the row -- without
            // this a row cannot say what it is, and ipAddressTable yields rows with no address (B1).
            (string[] indexNames, bool implied) = IndexClause(row.Value);   // the clause is on the ROW, not the table
            Entry[] indexed = [.. indexNames.Select(n => columns.FirstOrDefault(c => string.Equals(c.Name, n, StringComparison.Ordinal))).Where(c => c.Name is not null && SyntaxExpr(c) != "null")];
            if (indexed.Length == indexNames.Length && indexed.Length > 0)
            {
                string kinds = string.Join(", ", indexed.Select(c => SyntaxExpr(c)));
                string fixedLengths = string.Join(", ", indexed.Select(c => FixedLength(c).ToString(CultureInfo.InvariantCulture)));
                text.AppendLine($"{inner}        global::Fathom.Snmp.SnmpValue?[] parts = global::Fathom.MibValues.SplitIndex(row.Index, [{kinds}], implied: {(implied ? "true" : "false")}, fixedLengths: [{fixedLengths}]);");
                text.AppendLine($"{inner}        return bound with");
                text.AppendLine($"{inner}        {{");
                for (int i = 0; i < indexed.Length; i++)
                    text.AppendLine($"{inner}            {memberOf[indexed[i].Name]} = parts[{i}] is {{ }} p{i} ? p{i}.As<{TypeOf(indexed[i], enumOf)}>() : bound.{memberOf[indexed[i].Name]},");
                text.AppendLine($"{inner}        }};");
            }
            else
            {
                text.AppendLine($"{inner}        return bound;");
            }
            text.AppendLine($"{inner}    }}");
            text.AppendLine();
            // The inverse of Bind's decode: the row an operator means, named by its INDEX values -- typed and named
            // as the clause names them -- and encoded into the arcs §7.7 says they occupy. Emitted only when every
            // entry of the clause is a column of this table; an AUGMENTS row is indexed by another table's.
            // The clause is the row's own, or -- for a row that AUGMENTS another -- the augmented row's (RFC 2578
            // §7.8: the two share an INDEX). Its entries are columns wherever the corpus defines them: ifRcvAddressTable
            // is indexed by ifIndex, a column of ifTable, and that is still a typed int.
            (string[] keyNames, bool keyImplied) = IndexClause(row.Value);
            if (keyNames.Length == 0 && row.Value.Augments.Length > 0 && columnsByName.TryGetValue(row.Value.Augments, out Entry augmented))
                (keyNames, keyImplied) = IndexClause(augmented);
            // Every entry must resolve to a column with a known syntax: §7.7's encoding depends on it, so a clause
            // naming something the corpus cannot type yields no key at all rather than a guessed one.
            Entry[] keyed = [.. keyNames.Select(n => columnsByName.TryGetValue(n, out Entry c) ? c : default).Where(c => c.Name is not null && SyntaxExpr(c) != "null")];
            string KeyName(Entry c) => memberOf.TryGetValue(c.Name, out string? own) ? own : Pascal(c.Name);
            if (keyed.Length == keyNames.Length && keyed.Length > 0)
            {
                string parameters = string.Join(", ", keyed.Select(c => $"{TypeOf(c, enumOf)} {Camel(KeyName(c))}"));
                string values = string.Join(", ", keyed.Select(c => $"global::Fathom.MibValues.Write({Camel(KeyName(c))}, {SyntaxExpr(c)})"));
                string fixedKey = string.Join(", ", keyed.Select(c => FixedLength(c).ToString(CultureInfo.InvariantCulture)));
                text.AppendLine($"{inner}    /// <summary>The row of <c>{table.Name}</c> these INDEX values name (RFC 2578 §7.7): <c>{string.Join(", ", keyNames)}</c>.</summary>");
                foreach (Entry c in keyed)
                    text.AppendLine($"{inner}    /// <param name=\"{Camel(KeyName(c)).TrimStart('@')}\"><c>{c.Name}</c> — {Readable(c.Syntax, c.Tc)}.</param>");
                text.AppendLine($"{inner}    public static global::Fathom.MibRowKey<{rowType}> Key({parameters})");
                text.AppendLine($"{inner}        => new(global::Fathom.MibValues.JoinIndex([{values}], implied: {(keyImplied ? "true" : "false")}, fixedLengths: [{fixedKey}]));");
                text.AppendLine();
            }

            // A byte[] compares by reference, so an INDEX with one in it cannot key a dictionary: that table is a list.
            // The key is decoded from the row's own arcs, so it is the same for every table, AUGMENTS or not.
            bool keyable = keyed.Length == keyNames.Length && keyed.Length > 0 && keyed.All(c => TypeOf(c, enumOf) != "byte[]");
            if (keyable)
            {
                string kinds = string.Join(", ", keyed.Select(SyntaxExpr));
                string sizes = string.Join(", ", keyed.Select(c => FixedLength(c).ToString(CultureInfo.InvariantCulture)));
                string split = $"global::Fathom.MibValues.SplitIndex(row.Index, [{kinds}], implied: {(keyImplied ? "true" : "false")}, fixedLengths: [{sizes}])";
                string Part(Entry c, int i) => $"(parts[{i}] is {{ }} p{i} ? p{i}.As<{TypeOf(c, enumOf)}>() : default!)";
                snapshotTables.Add((tableProperty, rowType,
                    keyed.Length == 1 ? TypeOf(keyed[0], enumOf) : "(" + string.Join(", ", keyed.Select(c => $"{TypeOf(c, enumOf)} {KeyName(c)}")) + ")",
                    $"{{ global::Fathom.Snmp.SnmpValue?[] parts = {split}; return " + (keyed.Length == 1 ? Part(keyed[0], 0) : "(" + string.Join(", ", keyed.Select(Part)) + ")") + "; }"));
            }
            else
            {
                snapshotTables.Add((tableProperty, rowType, null, null));
            }

            text.AppendLine($"{inner}    /// <summary>The cells this row stands for, as varbinds.</summary>");
            text.AppendLine($"{inner}    public global::System.Collections.Generic.IEnumerable<global::Fathom.Snmp.Varbind> ToVarbinds()");
            text.AppendLine($"{inner}    {{");
            foreach (Entry c in columns.Where(c => c.Accessible))
                text.AppendLine($"{inner}        if (global::Fathom.MibValues.Write({memberOf[c.Name]}, {SyntaxExpr(c)}) is {{ }} {Camel(memberOf[c.Name])}) yield return new(global::Fathom.MibValues.Cell({hook.Name}.{columnProperty[c.Name]}.Oid, Index), {Camel(memberOf[c.Name])});");
            text.AppendLine($"{inner}        yield break;");
            text.AppendLine($"{inner}    }}");
            text.AppendLine($"{inner}}}");
            text.AppendLine();
        }

        // Groups: a plain node with scalars directly beneath it is a set of scalars read together.
        foreach (Entry node in mine.Where(e => e.Kind == "node" || e.IsIdentity))
        {
            List<Entry> scalars = [.. mine.Where(e => e.IsScalar && e.Parent == node.Oid).OrderBy(e => e.Arc)];
            if (scalars.Count == 0) continue;
            string groupProperty = Unique(Pascal(node.Name), taken);
            string groupType = Unique(Pascal(node.Name) + "Group", taken);
            text.AppendLine($"{inner}/// <summary><c>{node.Name}</c> — the scalars beneath it, read together as one <see cref=\"{groupType}\"/> ({hook.Module}).</summary>");
            text.AppendLine($"{inner}public static global::Fathom.MibGroup<{groupType}> {groupProperty} {{ get; }} = new(\"{node.Name}\", {OidExpr(node.Oid)}, \"{hook.Module}\");");
            text.AppendLine();

            var members = new HashSet<string>(StringComparer.Ordinal) { groupType, "Definition", "Objects", "Bind", "ToVarbinds", "Equals", "GetHashCode", "ToString" };
            var memberOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Entry s in scalars) memberOf[s.Name] = Unique(Pascal(s.Name), members);

            text.AppendLine($"{inner}/// <summary>The scalars of <c>{node.Name}</c> ({hook.Module}), as one GET fills them.</summary>");
            text.AppendLine($"{inner}{GeneratedCode}");
            text.AppendLine($"{inner}public sealed partial record {groupType} : global::Fathom.IMibGroup<{groupType}>");
            text.AppendLine($"{inner}{{");
            text.AppendLine($"{inner}    /// <summary>The group, as the build knows it.</summary>");
            text.AppendLine($"{inner}    public static global::Fathom.MibGroup<{groupType}> Definition => {hook.Name}.{groupProperty};");
            text.AppendLine($"{inner}    /// <summary>The scalar instances one GET asks for.</summary>");
            text.AppendLine($"{inner}    public static global::System.Collections.Generic.IReadOnlyList<global::Fathom.SnmpObjectReference> Objects {{ get; }} = [{string.Join(", ", scalars.Where(s => s.Accessible).Select(s => $"{hook.Name}.{propertyOf[s.Name]}"))}];");
            foreach (Entry s in scalars)
            {
                text.AppendLine($"{inner}    /// <summary><c>{s.Name}</c> — {Readable(s.Syntax, s.Tc)}.</summary>");
                text.AppendLine($"{inner}    public {Nullable(TypeOf(s, enumOf))} {memberOf[s.Name]} {{ get; init; }}");
            }
            text.AppendLine();
            text.AppendLine($"{inner}    /// <summary>Bind the group from what a GET returned. A scalar the agent did not answer takes its type's default.</summary>");
            text.AppendLine($"{inner}    /// <param name=\"values\">The set.</param>");
            text.AppendLine($"{inner}    public static {groupType} Bind(global::Fathom.SnmpVariableSet values)");
            text.AppendLine($"{inner}    {{");
            text.AppendLine($"{inner}        global::System.ArgumentNullException.ThrowIfNull(values);");
            text.AppendLine($"{inner}        return new()");
            text.AppendLine($"{inner}        {{");
            foreach (Entry s in scalars)
                text.AppendLine($"{inner}            {memberOf[s.Name]} = global::Fathom.MibValues.Read<{TypeOf(s, enumOf)}>(values, {hook.Name}.{propertyOf[s.Name]}.Oid),");
            text.AppendLine($"{inner}        }};");
            text.AppendLine($"{inner}    }}");
            text.AppendLine();
            text.AppendLine($"{inner}    /// <summary>The scalars this group stands for, as varbinds.</summary>");
            text.AppendLine($"{inner}    public global::System.Collections.Generic.IEnumerable<global::Fathom.Snmp.Varbind> ToVarbinds()");
            text.AppendLine($"{inner}    {{");
            foreach (Entry s in scalars.Where(s => s.Accessible))
                text.AppendLine($"{inner}        if (global::Fathom.MibValues.Write({memberOf[s.Name]}, {SyntaxExpr(s)}) is {{ }} {Camel(memberOf[s.Name])}) yield return new({hook.Name}.{propertyOf[s.Name]}.Instance.ToOid(), {Camel(memberOf[s.Name])});");
            text.AppendLine($"{inner}        yield break;");
            text.AppendLine($"{inner}    }}");
            text.AppendLine($"{inner}}}");
            text.AppendLine();
        }

        // The module, compiled into an object: every scalar a property, every table a dictionary keyed by its
        // typed INDEX. One explicit SnapshotAsync fills it; from there it is plain objects.
        {
            List<Entry> scalars = [.. mine.Where(e => e.IsScalar)];
            var members = new HashSet<string>(StringComparer.Ordinal) { "Snapshot", "Definition", "Scalars", "Tables", "Bind", "Equals", "GetHashCode", "ToString" };
            var memberOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Entry scalar in scalars) memberOf[scalar.Name] = Unique(propertyOf[scalar.Name], members);
            var tableMember = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach ((string property, _, _, _) in snapshotTables) tableMember[property] = Unique(property, members);

            text.AppendLine($"{inner}/// <summary>");
            text.AppendLine($"{inner}/// <b>{hook.Module}, as one device holds it</b>: every scalar a property, every table a dictionary keyed by its typed INDEX.");
            text.AppendLine($"{inner}/// One <c>SnapshotAsync&lt;{hook.Name}.Snapshot&gt;()</c> fills it — a GET for the scalars, a walk per table.");
            text.AppendLine($"{inner}/// </summary>");
            text.AppendLine($"{inner}{GeneratedCode}");
            text.AppendLine($"{inner}public sealed partial record Snapshot : global::Fathom.IMibSnapshot<Snapshot>");
            text.AppendLine($"{inner}{{");
            text.AppendLine($"{inner}    /// <summary>The module.</summary>");
            text.AppendLine($"{inner}    public static global::Fathom.MibModuleReference Definition => {hook.Name}.Module;");
            text.AppendLine($"{inner}    /// <summary>The scalar instances one GET asks for.</summary>");
            text.AppendLine($"{inner}    public static global::System.Collections.Generic.IReadOnlyList<global::Fathom.SnmpObjectReference> Scalars {{ get; }} = [{string.Join(", ", scalars.Where(e => e.Accessible).Select(e => $"{hook.Name}.{propertyOf[e.Name]}"))}];");
            text.AppendLine($"{inner}    /// <summary>The tables a snapshot walks.</summary>");
            text.AppendLine($"{inner}    public static global::System.Collections.Generic.IReadOnlyList<global::Fathom.SnmpObjectReference> Tables {{ get; }} = [{string.Join(", ", snapshotTables.Select(t => $"{hook.Name}.{t.Property}"))}];");
            foreach (Entry scalar in scalars)
            {
                text.AppendLine($"{inner}    /// <summary><c>{scalar.Name}</c> — {Readable(scalar.Syntax, scalar.Tc)}.</summary>");
                text.AppendLine($"{inner}    public {Nullable(TypeOf(scalar, enumOf))} {memberOf[scalar.Name]} {{ get; init; }}");
            }
            foreach ((string property, string rowType, string? keyType, _) in snapshotTables)
            {
                text.AppendLine($"{inner}    /// <summary>The rows of <see cref=\"{hook.Name}.{property}\"/>{(keyType is null ? ", in walk order" : ", by INDEX")}.</summary>");
                text.AppendLine(keyType is null
                    ? $"{inner}    public global::System.Collections.Generic.IReadOnlyList<{rowType}> {tableMember[property]} {{ get; init; }} = [];"
                    : $"{inner}    public global::System.Collections.Generic.IReadOnlyDictionary<{keyType}, {rowType}> {tableMember[property]} {{ get; init; }} = new global::System.Collections.Generic.Dictionary<{keyType}, {rowType}>();");
            }
            text.AppendLine();
            text.AppendLine($"{inner}    /// <summary>Build the snapshot from the GET and the walks. A scalar not answered takes its type's default; a table not walked is empty.</summary>");
            text.AppendLine($"{inner}    /// <param name=\"scalars\">The scalars, as a set.</param>");
            text.AppendLine($"{inner}    /// <param name=\"walked\">Every sample the table walks returned.</param>");
            text.AppendLine($"{inner}    public static Snapshot Bind(global::Fathom.SnmpVariableSet scalars, global::System.Collections.Generic.IReadOnlyList<global::Fathom.SnmpVariableSample> walked)");
            text.AppendLine($"{inner}    {{");
            text.AppendLine($"{inner}        global::System.ArgumentNullException.ThrowIfNull(scalars);");
            text.AppendLine($"{inner}        global::System.ArgumentNullException.ThrowIfNull(walked);");
            text.AppendLine($"{inner}        return new()");
            text.AppendLine($"{inner}        {{");
            foreach (Entry scalar in scalars)
                text.AppendLine($"{inner}            {memberOf[scalar.Name]} = global::Fathom.MibValues.Read<{TypeOf(scalar, enumOf)}>(scalars, {hook.Name}.{propertyOf[scalar.Name]}.Oid),");
            foreach ((string property, string rowType, string? keyType, string? keyOf) in snapshotTables)
                text.AppendLine(keyType is null
                    ? $"{inner}            {tableMember[property]} = global::Fathom.SnmpTypedObjects.Shape({hook.Name}.{property}, walked),"
                    : $"{inner}            {tableMember[property]} = global::Fathom.MibValues.Keyed(global::Fathom.SnmpTypedObjects.Shape({hook.Name}.{property}, walked), static row => {keyOf}),");
            text.AppendLine($"{inner}        }};");
            text.AppendLine($"{inner}    }}");
            text.AppendLine($"{inner}}}");
        }

        text.AppendLine($"{pad}}}");
        if (hook.Namespace.Length > 0) text.AppendLine("}");
        return text.ToString();
    }

    // ── the type a syntax and its convention mean ──────────────────────────────────────────────────

    /// <summary>The BCL type a textual convention means, or <see langword="null"/> when the base syntax decides.</summary>
    private static string? ClrOf(Entry e) => e.Tc switch
    {
        "TruthValue" => "bool",
        "DateAndTime" => "global::System.DateTimeOffset",
        "MacAddress" or "PhysAddress" => "global::System.Net.NetworkInformation.PhysicalAddress",
        "InetAddress" or "InetAddressIPv4" or "InetAddressIPv6" => "global::System.Net.IPAddress",   // INET-ADDRESS-MIB: the address's octets
        "InterfaceIndex" or "InterfaceIndexOrZero" => "int",
        "TimeStamp" or "TimeInterval" => "global::System.TimeSpan",
        "DisplayString" or "SnmpAdminString" or "LldpChassisId" or "LldpPortId" or "LldpManAddress" => e.Syntax.StartsWith("OCTET", StringComparison.Ordinal) && e.Tc is "LldpChassisId" or "LldpPortId" or "LldpManAddress" ? "byte[]" : "string",
        "AutonomousType" or "VariablePointer" or "RowPointer" => "global::Fathom.Snmp.Oid",
        _ => null,
    };

    private static string TypeOf(Entry e, Dictionary<string, string> enumOf)
    {
        if (ClrOf(e) is { } clr) return clr;
        if (enumOf.TryGetValue(e.Name, out string? named)) return named;
        return BaseType(e.Syntax);
    }

    private static string BaseType(string syntax) => syntax switch
    {
        _ when Starts(syntax, "Counter64") => "global::Fathom.Snmp.Counter64",
        _ when Starts(syntax, "Counter") => "global::Fathom.Snmp.Counter32",
        _ when Starts(syntax, "TimeTicks") => "global::System.TimeSpan",
        _ when Starts(syntax, "Gauge") || Starts(syntax, "Unsigned") => "uint",
        _ when Starts(syntax, "IpAddress") => "global::System.Net.IPAddress",
        _ when Starts(syntax, "OBJECT IDENTIFIER") => "global::Fathom.Snmp.Oid",
        _ when Starts(syntax, "Opaque") => "byte[]",
        _ when Starts(syntax, "OCTET STRING") || Starts(syntax, "BITS") || Starts(syntax, "DisplayString") => "string",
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
        _ when Starts(e.Syntax, "IpAddress") => "global::Fathom.Snmp.SmiType.IpAddress",
        _ when Starts(e.Syntax, "OBJECT IDENTIFIER") => "global::Fathom.Snmp.SmiType.ObjectIdentifier",
        _ when Starts(e.Syntax, "Opaque") => "global::Fathom.Snmp.SmiType.Opaque",
        _ when Starts(e.Syntax, "OCTET STRING") || Starts(e.Syntax, "BITS") || Starts(e.Syntax, "DisplayString") => "global::Fathom.Snmp.SmiType.OctetString",
        _ when Starts(e.Syntax, "INTEGER") || Starts(e.Syntax, "Integer") => "global::Fathom.Snmp.SmiType.Integer",
        _ => "null",
    };

    private static string Nullable(string clr)
        => clr is "string" or "byte[]" || clr.EndsWith("IPAddress", StringComparison.Ordinal) || clr.EndsWith("PhysicalAddress", StringComparison.Ordinal) ? clr + "?" : clr;

    private static string OidExpr(string oid) => $"global::Fathom.Snmp.Oid.Parse(\"{oid}\")";

    private static string Str(string? s) => s is { Length: > 0 } ? $"\"{s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : "null";

    private static string Units(Entry e) => e.Units.Length > 0 ? $", in {e.Units}" : string.Empty;

    private static string Readable(string syntax, string tc)
    {
        string flat = syntax.Length == 0 ? "no syntax" : string.Join(" ", syntax.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length > 48) flat = string.Concat(flat.AsSpan(0, 47), "…");
        return tc.Length > 0 && !flat.StartsWith(tc, StringComparison.Ordinal) ? $"{tc} ({flat})" : flat;
    }

    private static IEnumerable<(string Label, long Value, string Member)> Members(string enums)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pair in enums.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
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

    private static string Pascal(string name)
    {
        var text = new StringBuilder(name.Length);
        bool upper = true;
        foreach (char c in name)
        {
            if (c == '-' || c == '_' || c == ' ') { upper = true; continue; }
            text.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }
        return text.Length == 0 ? "_" : text.ToString();
    }

    private static string Camel(string pascal) => "@" + char.ToLowerInvariant(pascal[0]) + pascal[1..];

    /// <summary>A module's class name: <c>ACME-MIB</c> is <c>AcmeMib</c>, <c>CISCO-PROCESS-MIB</c> is <c>CiscoProcessMib</c>.</summary>
    internal static string ClassOf(string module)
    {
        string name = Pascal(module.ToLowerInvariant());
        return name.Length > 0 && char.IsDigit(name[0]) ? "Mib" + name : name;
    }

    /// <summary>
    /// A fixed-size <c>OCTET STRING</c>'s octet count — <c>OCTET STRING (6)</c>, a <c>MacAddress</c> — which RFC
    /// 2578 §7.7 encodes in an INDEX with no length prefix; zero for anything variable or not an octet string.
    /// </summary>
    private static int FixedLength(Entry e)
    {
        if (!Starts(e.Syntax, "OCTET")) return 0;
        int open = e.Syntax.IndexOf('(');
        int close = open < 0 ? -1 : e.Syntax.IndexOf(')', open);
        if (open < 0 || close < 0) return 0;
        string size = e.Syntax[(open + 1)..close].Replace("SIZE", string.Empty).Replace("(", string.Empty).Trim();
        return size.Contains("..") || size.Contains('|') ? 0 : int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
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
