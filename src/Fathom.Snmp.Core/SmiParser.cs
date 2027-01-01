// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.RegularExpressions;

namespace Fathom;

/// <summary>
/// A pragmatic SMIv2 parser: it extracts the OID tree and OBJECT-TYPE syntax/access from real MIB text
/// so vendor MIBs imported from a directory become typed at runtime — the "import any time, still typed"
/// path. It parses the object skeleton (assignments, SYNTAX, MAX-ACCESS, table/row/column shape, the
/// registering macro), not the full grammar (TC bodies, compliance detail), which is all the runtime
/// service needs. Cross-module parents resolve against the already-loaded corpus and the other modules in
/// the same import.
/// <para>
/// The unit of SMI is the <b>information module</b>, <c>&lt;Name&gt; DEFINITIONS ::= BEGIN … END</c>
/// (RFC 2578 §3), and the RFCs say nothing about files: one configuration holds several modules (RFC 3413 holds
/// three), so <see cref="ParseModules"/> splits a text on every such block and names each module from its
/// own header — never from the file. A text with no header is one fragment, named by its source.
/// </para>
/// </summary>
public static partial class SmiParser
{
    private static readonly char[] TokenSeparators = [' ', '\t', '\r', '\n'];

    // All patterns are [GeneratedRegex] (compile-time, AOT-friendly) — the runtime-Compiled fields this
    // file once mixed in are gone; see the note above EntryName().
    [GeneratedRegex("\"(?:[^\"])*\"", RegexOptions.Singleline)]
    private static partial Regex CommentedString();
    // IMPORTS/EXPORTS list the macro keywords (MODULE-IDENTITY, OBJECT-TYPE, …); strip them or the
    // assignment regex matches "IMPORTS" as a name and swallows to the first real "::=".
    [GeneratedRegex(@"\b(?:IMPORTS|EXPORTS)\b.*?;", RegexOptions.Singleline)]
    private static partial Regex ImportsExports();
    // The module header, RFC 2578 §3: `<name> DEFINITIONS ::= BEGIN` (ASN.1 allows tag defaults between).
    [GeneratedRegex(@"(?<name>[A-Za-z][\w-]*)\s+DEFINITIONS\b[^:;]{0,64}::=\s*BEGIN\b", RegexOptions.Singleline)]
    private static partial Regex ModuleHeader();
    // Whole-word BEGIN/END, so a module's END is found by depth: SMI modules nest `… MACRO ::= BEGIN … END`.
    [GeneratedRegex(@"\b(?:BEGIN|END)\b")]
    private static partial Regex BeginEnd();
    // The IMPORTS clause, and each `FROM <Module>` inside it — modules reference each other by name.
    [GeneratedRegex(@"\bIMPORTS\b(?<body>.*?);", RegexOptions.Singleline)]
    private static partial Regex ImportsClause();
    [GeneratedRegex(@"\bFROM\s+(?<module>[A-Za-z][\w-]*)")]
    private static partial Regex ImportFrom();
    [GeneratedRegex(@"\bDEFVAL\s*\{(?<value>(?:[^{}]|\{[^{}]*\})*)\}")]
    private static partial Regex DefaultClause();
    // Not a macro's own definition (SNMPv2-SMI's `OBJECT-IDENTITY MACRO ::= BEGIN … END`): the END closing the
    // macro before it, followed by the macro's name, read as an object named END that swallowed zeroDotZero (M9).
    [GeneratedRegex(@"(?<name>[A-Za-z][\w-]*)\s+(?<macro>OBJECT-TYPE|MODULE-IDENTITY|OBJECT-IDENTITY|OBJECT-GROUP|NOTIFICATION-TYPE|NOTIFICATION-GROUP|MODULE-COMPLIANCE|AGENT-CAPABILITIES)\b(?!\s+MACRO\b)(?<body>(?:[^:]|:(?!:=))*?)::=\s*\{(?<oid>(?:[^}:]|:(?!:=))*)\}", RegexOptions.Singleline)]
    private static partial Regex MacroObject();
    // Where a definition begins (beta SEC-012): every header the module writes, so one whose assignment MacroObject,
    // PlainOid or TrapType could not read -- `::= goodMib 1 }`, a brace never closed -- is said, never dropped unseen.
    [GeneratedRegex(@"(?<![\w-])(?<name>[A-Za-z][\w-]*)\s+(?<macro>OBJECT-TYPE|MODULE-IDENTITY|OBJECT-IDENTITY|OBJECT-GROUP|NOTIFICATION-TYPE|NOTIFICATION-GROUP|MODULE-COMPLIANCE|AGENT-CAPABILITIES|TRAP-TYPE|OBJECT\s+IDENTIFIER(?=\s*::=))\b(?!\s+MACRO\b)")]
    private static partial Regex DefinitionHeader();
    [GeneratedRegex(@"(?<name>[A-Z][\w-]*)\s+MACRO\s*::=\s*BEGIN\b")]
    private static partial Regex MacroName();
    [GeneratedRegex(@"(?<name>[A-Za-z][\w-]*)\s+OBJECT\s+IDENTIFIER\s*::=\s*\{(?<oid>(?:[^}:]|:(?!:=))*)\}", RegexOptions.Singleline)]
    private static partial Regex PlainOid();
    [GeneratedRegex(@"\bSYNTAX\s+(?<syntax>.+?)\s+(?:MAX-ACCESS|ACCESS|UNITS|STATUS|INDEX|AUGMENTS|::=)\b", RegexOptions.Singleline)]
    private static partial Regex SyntaxClause();
    [GeneratedRegex(@"\b(?:MAX-ACCESS|ACCESS)\s+(?<acc>[\w-]+)")]
    private static partial Regex AccessClause();
    // "futuresoftware (2076)" / "name ( 2076 )" → "($1)" so a named-number survives whitespace tokenization.
    [GeneratedRegex(@"\s*\(\s*(\d+)\s*\)")]
    private static partial Regex NamedNumberSpace();

    /// <summary>Parse MIB text into unresolved definitions — every module in it (see <see cref="ParseModules"/>), flattened.</summary>
    /// <param name="moduleName">The source name: used in diagnostics, and as the module name only when the text has no <c>DEFINITIONS ::= BEGIN</c> header.</param>
    /// <param name="text">The MIB source text — one module, or several.</param>
    public static IReadOnlyList<SmiRawDefinition> ParseModule(string moduleName, string text)
        => ParseModule(moduleName, text, null);

    /// <summary>
    /// Parse MIB text into unresolved definitions — every module in it, flattened, each definition carrying
    /// its own module's name — collecting a <see cref="SmiDiagnostic"/> for every assignment whose OID clause
    /// the parser could not read and every header without an END (rather than silently dropping either).
    /// </summary>
    /// <param name="moduleName">The source name: used in diagnostics, and as the module name only when the text has no <c>DEFINITIONS ::= BEGIN</c> header.</param>
    /// <param name="text">The MIB source text — one module, or several.</param>
    /// <param name="diagnostics">An optional sink for parse warnings; pass a list to see what was skipped.</param>
    public static IReadOnlyList<SmiRawDefinition> ParseModule(string moduleName, string text, ICollection<SmiDiagnostic>? diagnostics)
    {
        var all = new List<SmiRawDefinition>();
        foreach (SmiParsedModule module in ParseModules(text, moduleName, diagnostics)) all.AddRange(module.Definitions);
        return all;
    }

    /// <summary>
    /// Parse a text into its information modules (RFC 2578 §3): one <see cref="SmiParsedModule"/> per
    /// <c>&lt;Name&gt; DEFINITIONS ::= BEGIN … END</c> block, each named from its own header and carrying what
    /// it imports. A text with no header is one fragment named <paramref name="source"/>. A header whose END is
    /// missing runs to the next header (or the end of the text) and is reported; an END with no header before it
    /// is reported too — both as warnings, so a malformed configuration still yields what it defines.
    /// </summary>
    /// <param name="text">The MIB source text — one module, or several.</param>
    /// <param name="source">Where the text came from (a file name), for diagnostics and as the name of a headerless fragment.</param>
    /// <param name="diagnostics">An optional sink for parse warnings.</param>
    public static IReadOnlyList<SmiParsedModule> ParseModules(string text, string? source = null, ICollection<SmiDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        source ??= string.Empty;
        // Comments and strings go first: an END inside a DESCRIPTION must not close a module.
        string stripped = StripComments(text, source, diagnostics);
        string clean = BlankStrings(stripped);
        int[] breaks = Breaks(clean);   // comments became spaces and strings stay, so every newline is still where the text has it
        var modules = new List<SmiParsedModule>();

        MatchCollection headers = ModuleHeader().Matches(clean);
        if (headers.Count == 0)
        {
            SmiParsedModule fragment = ParseBody(source, clean, stripped, 0, breaks, diagnostics);   // a fragment: no header, so the source names it
            // A text with no header and nothing a fragment could hold is not a MIB at all -- an import of
            // nothing would otherwise be accepted in silence. Said as an error, at its first line of content.
            if (fragment.Definitions.Count == 0 && fragment.TextualConventions.Count == 0 && clean.AsSpan().TrimStart().Length > 0)
            {
                diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Error, source,
                    "not a MIB module: no '<Name> DEFINITIONS ::= BEGIN' header and no definition")
                { Line = LineOf(breaks, clean.Length - clean.AsSpan().TrimStart().Length) });
            }
            modules.Add(fragment);
            return modules;
        }

        int cursor = 0;
        for (int h = 0; h < headers.Count; h++)
        {
            Match header = headers[h];
            if (header.Index < cursor) continue;   // a header swallowed by a previous module's body — cannot happen once the previous END was found
            ReportStrayEnd(clean, cursor, header.Index, source, diagnostics);

            string name = header.Groups["name"].Value;
            int bodyStart = header.Index + header.Length;
            // Headers never nest, so a module ends at its matching END or, failing that, at the next header.
            int limit = h + 1 < headers.Count ? headers[h + 1].Index : clean.Length;
            int depth = 1, end = -1, endLength = 0;
            foreach (Match token in BeginEnd().Matches(clean, bodyStart))
            {
                if (token.Index >= limit) break;
                if (token.Value == "BEGIN") depth++;
                else if (--depth == 0) { end = token.Index; endLength = token.Length; break; }
            }

            string body;
            if (end < 0)
            {
                diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, name,
                    limit < clean.Length
                        ? $"module '{name}' has no END before the next module header — its definitions were taken up to that header"
                        : $"module '{name}' has no END — its definitions were taken up to the end of the text"));
                body = clean[bodyStart..limit];
                cursor = limit;
            }
            else
            {
                body = clean[bodyStart..end];
                cursor = end + endLength;
            }
            modules.Add(ParseBody(name, body, stripped[bodyStart..(bodyStart + body.Length)], bodyStart, breaks, diagnostics));
        }
        ReportStrayEnd(clean, cursor, clean.Length, source, diagnostics);
        return modules;
    }

    /// <summary>
    /// The named numbers of an enumeration, read out of a SYNTAX clause — the <c>up(1), down(2)</c> of
    /// <c>INTEGER { up(1), down(2), testing(3) }</c> (RFC 2578 §7.1.1), and the same for <c>BITS</c>.
    /// Empty for every other syntax, including the size and range constraints that share the parentheses
    /// (<c>OCTET STRING (SIZE (0..255))</c>, <c>Integer32 (1..65535)</c>) but name nothing.
    /// </summary>
    /// <remarks>
    /// An SMI enumeration is a C# <see langword="enum"/> written in another language: a closed set of
    /// labelled integers. Reading it here is what lets the compile-time generator emit one, so a status
    /// column reads as <c>IfOperStatus.Down</c> rather than as the number 2.
    /// <para>
    /// Public rather than internal, although today only the generator and its tests call it: a module
    /// imported at run time carries enumerations too, and <see cref="MibNode"/> does not surface them, so
    /// this is the only way to read the labels of a vendor MIB's status column. If <c>MibNode</c> ever
    /// grows them, this becomes its implementation and the reason to keep it public goes away.
    /// </para>
    /// </remarks>
    /// <param name="syntax">The SYNTAX clause text, as <see cref="SmiRawDefinition.Syntax"/> carries it.</param>
    public static IReadOnlyList<SmiNamedNumber> NamedNumbers(string? syntax)
    {
        if (syntax is null) return [];
        int open = syntax.IndexOf('{', StringComparison.Ordinal);
        int close = syntax.AsSpan().LastIndexOf('}');
        if (open < 0 || close <= open) return [];

        var numbers = new List<SmiNamedNumber>();
        foreach (Match number in EnumeratedNumber().Matches(syntax[(open + 1)..close]))
            if (long.TryParse(number.Groups["value"].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long value))
                numbers.Add(new SmiNamedNumber(number.Groups["name"].Value, value));
        return numbers;
    }

    // An END in the text outside any module — a header/END mismatch the other way round.
    private static void ReportStrayEnd(string clean, int from, int to, string source, ICollection<SmiDiagnostic>? diagnostics)
    {
        if (diagnostics is null || to <= from) return;
        foreach (Match token in BeginEnd().Matches(clean, from))
        {
            if (token.Index >= to) break;
            if (token.Value == "END")
            {
                diagnostics.Add(new SmiDiagnostic(SmiSeverity.Warning, source, "END without a preceding 'DEFINITIONS ::= BEGIN' header was ignored"));
                return;
            }
        }
    }

    private static SmiParsedModule ParseBody(string moduleName, string body, string raw, int start, int[] breaks, ICollection<SmiDiagnostic>? diagnostics)
    {
        var imports = new List<string>();
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        string importedText = ImportsClause().Match(body).Groups["body"].Value;
        int previous = 0;
        foreach (Match from in ImportFrom().Matches(importedText))
        {
            string module = from.Groups["module"].Value;
            if (!imports.Contains(module, StringComparer.Ordinal)) imports.Add(module);
            foreach (string symbol in importedText[previous..from.Index].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                bindings.TryAdd(symbol, module);
            previous = from.Index + from.Length;
        }

        // Both copies blank the clause to the SAME width, so `raw` stays index-aligned with `clean`: the quoted
        // clauses (UNITS, DISPLAY-HINT) are read from `raw` at the offsets found in `clean`. Replacing it with a
        // short " ; " in `clean` alone shifted every offset after the imports -- and nearly every module has
        // imports -- so a parsed MIB's UNITS were read from the wrong window and lost.
        // The clauses are found in `body`, whose strings are already blanked, and blanked at those same offsets in
        // `raw`: run on `raw` itself the pattern read a DESCRIPTION containing the word EXPORTS as the clause, and
        // blanked the text up to the next semicolon -- the next object's UNITS with it.
        MatchCollection clauses = ImportsExports().Matches(body);
        string clean = ImportsExports().Replace(body, match => new string(' ', match.Length));
        char[] blanked = raw.ToCharArray();
        foreach (Match clause in clauses) Array.Fill(blanked, ' ', clause.Index, Math.Min(clause.Length, blanked.Length - clause.Index));
        raw = new string(blanked);
        var defs = new List<SmiRawDefinition>();

        // The conventions this module defines (RFC 2579 §3). Structure is read from the blanked copy, so a
        // DESCRIPTION that happens to contain the word SYNTAX cannot derail it; the DISPLAY-HINT is then read
        // from the ORIGINAL at the very same offsets, which is what blanking-in-place buys.
        var conventions = new List<SmiTextualConvention>();
        foreach (Match convention in TextualConvention().Matches(clean))
        {
            Match hint = DisplayHintClause().Match(raw, convention.Index, convention.Length);
            conventions.Add(new SmiTextualConvention(
                convention.Groups["name"].Value,
                TypeExpression(clean, convention.Index + convention.Length),
                hint.Success ? hint.Groups["hint"].Value : null));
        }

        // A type assignment with no TEXTUAL-CONVENTION macro -- SMIv1's `DisplayString ::= OCTET STRING` (RFC 1213),
        // a vendor's `OldState ::= INTEGER { on(1), off(2) }` -- names a type as a convention does, with no hint
        // (RFC 3584 §2.1.2). Productions inside a MACRO's own definition are grammar, not types, and are skipped.
        Range[] macros = [.. MacroDefinition().Matches(clean).Select(match => new Range(match.Index, match.Index + match.Length))];
        foreach (Match assigned in TypeAssignment().Matches(clean))
        {
            string name = assigned.Groups["name"].Value;
            if (macros.Any(range => assigned.Index >= range.Start.Value && assigned.Index < range.End.Value)
                || conventions.Exists(known => string.Equals(known.Name, name, StringComparison.Ordinal))) continue;
            conventions.Add(new SmiTextualConvention(name, TypeExpression(clean, assigned.Index + assigned.Length), null));
        }

        // The row types this module declares (`AcmeEntry ::= SEQUENCE { ... }`): an OBJECT-TYPE whose SYNTAX names
        // one is a row, whatever the type is called -- not only one named *Entry.
        HashSet<string> sequences = [.. SequenceType().Matches(clean).Select(match => match.Groups["name"].Value)];
        var read = new HashSet<int>();   // where each definition a pattern read begins: a header at none of them was not read
        foreach (Match m in MacroObject().Matches(clean))
        {
            string name = m.Groups["name"].Value;
            read.Add(m.Index);
            if (!TryParseBrace(m.Groups["oid"].Value, out string anchor, out List<uint> subs))
            {
                diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, moduleName,
                    $"could not parse the OID clause '{{{Quote(m.Groups["oid"].Value)}}}' of {m.Groups["macro"].Value}; the definition was skipped", name)
                { Line = LineOf(breaks, start + m.Groups["oid"].Index) });
                continue;
            }
            string macro = m.Groups["macro"].Value;
            string macroBody = m.Groups["body"].Value;
            (MibNodeKind kind, string? syntax, string? typeName) = Classify(macro, macroBody, sequences);
            SmiAccess access = ParseAccess(macroBody);
            Group? initial = macro == "OBJECT-TYPE" ? DefaultClause().Match(macroBody).Groups["value"] : null;
            Match units = UnitsClause().Match(raw, m.Index, m.Length);
            Match description = DescriptionClause().Match(raw, m.Index, m.Length);
            // A row's INDEX and AUGMENTS (RFC 2578 §7.7, §7.8): what a table's typed key is built from. Kept in the
            // corpus's own form, entries comma-joined in the clause's order, IMPLIED where the module says it.
            Match index = IndexClause().Match(macroBody);
            Match augments = AugmentsClause().Match(macroBody);
            // The conformance a module states (RFC 2580): a group's members, a compliance's mandatory and conditional
            // groups. Read in this same pass, so what a device implements is generated from the compile it already has.
            (string? members, string? mandatory, string? conditional) = kind switch
            {
                MibNodeKind.ObjectGroup or MibNodeKind.NotificationGroup or MibNodeKind.Notification
                    => (Names(MembersClause().Matches(macroBody).Select(match => match.Groups["members"].Value)), null, null),
                MibNodeKind.AgentCapabilities
                    => (Names(IncludesClause().Matches(macroBody).Select(match => match.Groups["groups"].Value)), null, null),
                MibNodeKind.ModuleCompliance
                    => (null, Names(MandatoryGroupsClause().Matches(macroBody).Select(match => match.Groups["groups"].Value)),
                        Names(GroupClause().Matches(macroBody).Select(match => match.Groups["group"].Value))),
                _ => ((string?)null, (string?)null, (string?)null),
            };
            IReadOnlyList<SmiRefinement>? refinements = kind is MibNodeKind.ModuleCompliance or MibNodeKind.AgentCapabilities
                ? Refinements(macroBody)
                : null;
            defs.Add(new SmiRawDefinition(name, moduleName, anchor, subs, kind, syntax, access, typeName,
                units.Success ? units.Groups["units"].Value : null,
                index.Success ? string.Join(",", index.Groups["index"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(entry => WhiteSpace().Replace(entry, " "))) : null,
                augments.Success ? augments.Groups["row"].Value : null,
                // The text an operator reads, as one paragraph: a module lays it out over indented lines, and
                // that layout is the file's, not the meaning's.
                description.Success ? WhiteSpace().Replace(description.Groups["text"].Value, " ").Trim() : null,
                members, mandatory, conditional, refinements)
            {
                DefaultValue = initial is { Success: true } ? raw.Substring(m.Groups["body"].Index + initial.Index, initial.Length).Trim() : null,
            });
        }

        foreach (Match m in PlainOid().Matches(clean))
        {
            string name = m.Groups["name"].Value;
            read.Add(m.Index);
            if (!TryParseBrace(m.Groups["oid"].Value, out string anchor, out List<uint> subs))
            {
                diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, moduleName,
                    $"could not parse the OID clause '{{{Quote(m.Groups["oid"].Value)}}}' of OBJECT IDENTIFIER; the definition was skipped", name)
                { Line = LineOf(breaks, start + m.Groups["oid"].Index) });
                continue;
            }
            defs.Add(new SmiRawDefinition(name, moduleName, anchor, subs, MibNodeKind.Node, null, SmiAccess.NotAccessible, null));
        }

        // SMIv1's TRAP-TYPE (RFC 1215): `x TRAP-TYPE ENTERPRISE e ... ::= n` is the notification RFC 3584 §3.1 names
        // e.0.n, and a generic trap (ENTERPRISE snmp, 0..5) the SNMPv2 one it became, snmpTraps.(n+1). Dropped, the
        // trap a v1 agent sends was never named.
        foreach (Match trap in TrapType().Matches(clean))
        {
            string name = trap.Groups["name"].Value;
            read.Add(trap.Index);
            Match enterprise = TrapEnterprise().Match(trap.Groups["body"].Value);
            if (!enterprise.Success || !uint.TryParse(trap.Groups["number"].Value, System.Globalization.CultureInfo.InvariantCulture, out uint specific))
            {
                diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, moduleName, "a TRAP-TYPE with no ENTERPRISE or no trap number names no notification (RFC 1215)", name)
                { Line = LineOf(breaks, start + trap.Index) });
                continue;
            }

            bool generic = enterprise.Groups["enterprise"].Value == "snmp" && specific <= 5;
            Match description = DescriptionClause().Match(raw, trap.Index, trap.Length);
            defs.Add(new SmiRawDefinition(name, moduleName, generic ? "snmpTraps" : enterprise.Groups["enterprise"].Value,
                generic ? [specific + 1] : [0, specific], MibNodeKind.Notification, null, SmiAccess.NotAccessible, null,
                Description: description.Success ? WhiteSpace().Replace(description.Groups["text"].Value, " ").Trim() : null,
                Members: Names(MembersClause().Matches(trap.Groups["body"].Value).Select(match => match.Groups["members"].Value))));
        }

        // A header no pattern read (beta SEC-012): its assignment is not `::= { parent n }` -- written `::= parent n }`,
        // or a brace never closed -- so the definition is lost. Said at its line, quoting what stands there, never silent.
        if (diagnostics is not null)
        {
            foreach (Match header in DefinitionHeader().Matches(clean))
            {
                if (read.Contains(header.Index) || macros.Any(range => header.Index >= range.Start.Value && header.Index < range.End.Value)) continue;
                string macro = WhiteSpace().Replace(header.Groups["macro"].Value, " ");
                Match next = DefinitionHeader().Match(clean, header.Index + header.Length);
                int end = next.Success ? next.Index : clean.Length;
                int assigned = clean.IndexOf("::=", header.Index + header.Length, end - header.Index - header.Length, StringComparison.Ordinal);
                diagnostics.Add(new SmiDiagnostic(SmiSeverity.Warning, moduleName,
                    assigned < 0
                        ? $"the {macro} has no OID assignment ('::= {{ parent n }}'); the definition was skipped"
                        : $"the {macro}'s OID assignment '{Quote(clean[assigned..end])}' is not '::= {{ parent n }}'; the definition was skipped",
                    header.Groups["name"].Value)
                { Line = LineOf(breaks, start + (assigned < 0 ? header.Index : assigned)) });
            }
        }

        for (int i = 0; i < defs.Count; i++)
        {
            SmiRawDefinition d = defs[i];
            bindings.TryGetValue(d.Anchor, out string? parent);
            bindings.TryGetValue(d.SyntaxTypeName ?? string.Empty, out string? type);
            if (parent is not null || type is not null) defs[i] = d with { AnchorModule = parent, SyntaxModule = type };
        }
        return new SmiParsedModule(moduleName, imports, defs, conventions)
        {
            Macros = [.. MacroName().Matches(clean).Select(match => match.Groups["name"].Value).Distinct(StringComparer.Ordinal)],
        };
    }

    // The offset of every newline, so a diagnostic says the line an offset is on without counting from the top each time.
    private static int[] Breaks(string text)
    {
        var breaks = new List<int>();
        for (int at = 0; at < text.Length; at++) if (text[at] == '\n') breaks.Add(at);
        return [.. breaks];
    }

    // The line, from 1, that an offset is on: one more than the newlines before it.
    private static int LineOf(int[] breaks, int offset)
    {
        int found = Array.BinarySearch(breaks, offset);
        return (found >= 0 ? found : ~found) + 1;
    }

    // A clause quoted in a diagnostic: its first line (beta MIB-009) -- a brace never closed otherwise quotes the next objects whole.
    private static string Quote(string clause)
    {
        string trimmed = clause.Trim();
        int newline = trimmed.IndexOf('\n', StringComparison.Ordinal);
        return newline < 0 ? trimmed : trimmed[..newline].TrimEnd() + " ...";
    }

    private static (MibNodeKind Kind, string? Syntax, string? TypeName) Classify(string macro, string body, HashSet<string> sequences)
    {
        // The registering macro IS the kind (RFC 2578 §5, §6, §8; RFC 2580 §3–§6) — only OBJECT-TYPE needs
        // its body read, to tell a scalar from a table, a row and (after resolution) a column.
        switch (macro)
        {
            case "NOTIFICATION-TYPE": return (MibNodeKind.Notification, null, null);
            case "MODULE-IDENTITY": return (MibNodeKind.ModuleIdentity, null, null);
            case "OBJECT-IDENTITY": return (MibNodeKind.ObjectIdentity, null, null);
            case "OBJECT-GROUP": return (MibNodeKind.ObjectGroup, null, null);
            case "NOTIFICATION-GROUP": return (MibNodeKind.NotificationGroup, null, null);
            case "MODULE-COMPLIANCE": return (MibNodeKind.ModuleCompliance, null, null);
            case "AGENT-CAPABILITIES": return (MibNodeKind.AgentCapabilities, null, null);
            case "OBJECT-TYPE": break;
            default: return (MibNodeKind.Node, null, null);
        }

        Match s = SyntaxClause().Match(body);
        // Spacing is layout, not meaning: `SEQUENCE  OF` and `OCTET  STRING` are the types their one-space forms are.
        string syntax = s.Success ? WhiteSpace().Replace(s.Groups["syntax"].Value.Trim(), " ") : string.Empty;
        if (syntax.StartsWith("SEQUENCE OF", StringComparison.Ordinal)) return (MibNodeKind.Table, null, null);
        // A row entry's SYNTAX is the (capitalized) row type: a SEQUENCE this module declares, or one named *Entry.
        if (sequences.Contains(syntax) || EntryName().IsMatch(syntax)) return (MibNodeKind.Row, null, syntax);
        // The clause's head token is the declared type name — a TC reference (RowStatus, DisplayString)
        // or a base type's first word — and semantic behavior (the RFC 2579 §2 row lifecycle) keys on it.
        int head = syntax.AsSpan().IndexOfAny(" ({");
        string? typeName = syntax.Length == 0 ? null : head < 0 ? syntax : syntax[..head];
        return (MibNodeKind.Scalar, syntax, typeName); // Scalar now; promoted to Column in the resolve pass
    }

    private static SmiAccess ParseAccess(string body)
    {
        Match a = AccessClause().Match(body);
        return a.Success ? a.Groups["acc"].Value switch
        {
            "read-only" => SmiAccess.ReadOnly,
            "read-write" => SmiAccess.ReadWrite,
            "write-only" => SmiAccess.ReadWrite,                  // SMIv1; RFC 3584 §2.1.1 (5): it becomes read-write
            "read-create" => SmiAccess.ReadCreate,
            "accessible-for-notify" => SmiAccess.AccessibleForNotify,
            _ => SmiAccess.NotAccessible,
        } : SmiAccess.NotAccessible;
    }

    // A brace body like "ciscoMgmt 109" or "iso org(3) dod(6) 1" → anchor name + trailing numeric subids.
    private static bool TryParseBrace(string braceContent, out string anchor, out List<uint> subs)
    {
        anchor = string.Empty;
        subs = new List<uint>();
        // Normalize a named-number written with spaces — "futuresoftware (2076)" or "name ( 2076 )" — to the
        // canonical "name(2076)" so the tokenizer keeps the name and its number together (real MIBs vary here).
        braceContent = NamedNumberSpace().Replace(braceContent, "($1)");
        string[] tokens = braceContent.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return false;

        int i = 0;
        // A bare-name first token (no number) is a *relative* reference — the anchor to resolve, followed by
        // numeric children: "{ ciscoMgmt 109 }". A first token that already carries a number — "iso(1)" or a
        // bare "1" — is the *fully-qualified* form where every arc spells its own value; there we collect the
        // numbers and leave the anchor empty (an absolute OID). Anchoring on the named root and ALSO adding its
        // number is the classic double-root bug ("iso(1) org(3)…" → 1.1.3.6…).
        Match head = BraceHead().Match(tokens[0]);
        if (head.Success && !head.Groups[2].Success)
        {
            anchor = head.Groups[1].Value; // bare name → relative anchor
            i = 1;
        }
        for (; i < tokens.Length; i++)
        {
            Match named = BraceNamedNumber().Match(tokens[i]);
            if (named.Success && uint.TryParse(named.Groups[1].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out uint arc)) subs.Add(arc);
            else return false; // an unexpected token (or an arc beyond uint) — skip this definition
        }
        return anchor.Length > 0 || subs.Count > 0;
    }

    // A string never closed before the next definition (beta MIB-007): inside a string, a line that is an OID assignment's
    // `::= { ... }` followed by a definition header. RFC 2578 strings cannot hold a quote, so a string still open there
    // pairs its quote with the next definition's and shifts every one after it: the name took the next object's OID.
    [GeneratedRegex(@"\G[ \t]*::=[ \t]*\{[^}\n""]*\}[ \t]*\r?\n\s*[A-Za-z][\w-]*\s+(?:OBJECT-TYPE|MODULE-IDENTITY|OBJECT-IDENTITY|OBJECT-GROUP|NOTIFICATION-TYPE|NOTIFICATION-GROUP|MODULE-COMPLIANCE|AGENT-CAPABILITIES|TRAP-TYPE|OBJECT\s+IDENTIFIER|::=)")]
    private static partial Regex RunawayStringEnd();

    private static string StripComments(string text, string source, ICollection<SmiDiagnostic>? diagnostics)
    {
        var sb = new StringBuilder(text.Length);
        bool inString = false;
        int i = 0, line = 1, opened = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\n')
            {
                line++;
                if (inString && RunawayStringEnd().IsMatch(text, i + 1))
                {
                    // Closed where the author meant it to be, at the end of the line before the assignment, and said.
                    diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, source,
                        $"a quoted string is not closed before the OID assignment at line {line}; it was closed there")
                    { Line = opened });
                    sb.Append('"');
                    inString = false;
                }
            }

            if (c == '"') { inString = !inString; if (inString) opened = line; sb.Append(c); i++; continue; }
            if (!inString && c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                // RFC 2578: a comment ends at the next "--" OR at end of line, whichever comes first.
                i += 2;
                while (i < text.Length && text[i] != '\n')
                {
                    if (text[i] == '-' && i + 1 < text.Length && text[i + 1] == '-') { i += 2; break; }
                    i++;
                }
                sb.Append(' '); // keep token separation; a terminating newline is emitted next iteration
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    // A string's CONTENTS are blanked, not the string itself: the quotes stay and the interior becomes
    // spaces, so the result is the same length as its input. That is what lets a module body be sliced out
    // of the structural copy and out of the original by the SAME offsets -- the structure is read from the
    // blanked text (an END inside a DESCRIPTION must not close a module) while the quoted clauses that carry
    // meaning, DISPLAY-HINT and UNITS, are read from the original.
    private static string BlankStrings(string text)
        => CommentedString().Replace(text, match => string.Concat("\"", new string(' ', Math.Max(0, match.Length - 2)), "\""));

    // [GeneratedRegex]: compile-time compiled, AOT-friendly — the inline Regex.Match/IsMatch calls re-parsed
    // their pattern on every definition/token.
    [GeneratedRegex(@"^[A-Z][\w-]*Entry$")]
    private static partial Regex EntryName();

    // A row type's declaration: `AcmeEntry ::= SEQUENCE {` (RFC 2578 §7.1.12), the SEQUENCE OF's element.
    [GeneratedRegex(@"(?<![\w-])(?<name>[A-Z][\w-]*)\s*::=\s*SEQUENCE\s*\{")]
    private static partial Regex SequenceType();

    [GeneratedRegex(@"^([A-Za-z][\w-]*)(\(\d+\))?$")]
    private static partial Regex BraceHead();

    [GeneratedRegex(@"^(?:[A-Za-z][\w-]*\()?(\d+)\)?$")]
    private static partial Regex BraceNamedNumber();

    // A named number inside an enumeration: `up(1)`, `notPresent(6)`, `other(-1)`. SMI descriptors start
    // lowercase (RFC 2578 §3.1), which is what keeps this off the `SIZE (0..255)` and `(1..65535)` clauses
    // that share the parentheses but name nothing.
    [GeneratedRegex(@"(?<name>[a-z][\w-]*)\s*\(\s*(?<value>-?\d+)\s*\)")]
    private static partial Regex EnumeratedNumber();

    // A type assignment: an upper-case name, `::=`, and a type -- not a SEQUENCE (a row's), a CHOICE, a macro, a
    // module header or a convention (read above), and not an ASN.1 tag (`[APPLICATION 0]`, the SMI's own types).
    [GeneratedRegex(@"(?<![\w-])(?<name>[A-Z][\w-]*)\s*::=\s*(?=[A-Za-z])(?!SEQUENCE\b|CHOICE\b|TEXTUAL-CONVENTION\b|BEGIN\b|OBJECT-TYPE\b|TRAP-TYPE\b)")]
    private static partial Regex TypeAssignment();

    // A macro's own definition (`OBJECT-TYPE MACRO ::= BEGIN ... END`): grammar productions, not types.
    [GeneratedRegex(@"\bMACRO\s*::=\s*BEGIN\b.*?\bEND\b", RegexOptions.Singleline)]
    private static partial Regex MacroDefinition();

    // An SMIv1 trap (RFC 1215 §2), and its ENTERPRISE clause; the TRAP-TYPE macro's own definition is not one.
    [GeneratedRegex(@"(?<name>[a-z][\w-]*)\s+TRAP-TYPE\b(?!\s+MACRO)(?<body>(?:[^:]|:(?!:=))*?)::=\s*(?<number>\d+)", RegexOptions.Singleline)]
    private static partial Regex TrapType();
    [GeneratedRegex(@"\bENTERPRISE\s+(?<enterprise>[A-Za-z][\w-]*)")]
    private static partial Regex TrapEnterprise();

    // A TEXTUAL-CONVENTION assignment (RFC 2579 §3), up to its SYNTAX keyword. SYNTAX is the LAST clause, so no
    // keyword follows to stop at: what it names is read by structure (TypeExpression), never by line.
    [GeneratedRegex(@"(?<name>[A-Z][\w-]*)\s*::=\s*TEXTUAL-CONVENTION\b(?<body>.*?)\bSYNTAX\b", RegexOptions.Singleline)]
    private static partial Regex TextualConvention();

    /// <summary>
    /// <b>One type expression</b> (RFC 2578 §7.1, RFC 2579 §3), read from <paramref name="start"/>: a type's name
    /// (one word, or <c>OCTET STRING</c>, <c>OBJECT IDENTIFIER</c>), then each constraint that follows it, every one
    /// a balanced <c>{ }</c> or <c>( )</c> -- <c>INTEGER { up(1), down(2) }</c>, <c>OCTET STRING (SIZE (0..255))</c>.
    /// </summary>
    /// <remarks>
    /// A module may break the expression anywhere: <c>SYNTAX</c> alone on its line, a blank line among the labels,
    /// the closing brace in the first column. Reading the rest of the line and the lines indented under it lost
    /// labels or took the next definition's words, and the type came out wrong. Whitespace is folded to one space.
    /// </remarks>
    internal static string TypeExpression(string text, int start)
    {
        int at = Skip(text, start);
        int from = at;
        at = Word(text, at);
        if (text.AsSpan(from, at - from) is "OCTET" or "OBJECT") at = Word(text, Skip(text, at));
        for (int next = Skip(text, at); next < text.Length && text[next] is '{' or '('; next = Skip(text, at))
            at = Balanced(text, next);
        return WhiteSpace().Replace(text[from..at], " ");

        static int Skip(string text, int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            return at;
        }

        static int Word(string text, int at)
        {
            while (at < text.Length && (char.IsAsciiLetterOrDigit(text[at]) || text[at] == '-')) at++;
            return at;
        }

        // Past the group that opens at `at`, counting both kinds of bracket; an unclosed group runs to the end.
        static int Balanced(string text, int at)
        {
            int depth = 0;
            for (; at < text.Length; at++)
            {
                if (text[at] is '{' or '(') depth++;
                else if (text[at] is '}' or ')' && --depth == 0) return at + 1;
            }
            return at;
        }
    }

    // DISPLAY-HINT on a convention (RFC 2579 §3.1) and UNITS on an object (RFC 2578 §7.5): both quoted, and
    // the strings are blanked before parsing, so these run on the ORIGINAL text rather than the clean copy.
    [GeneratedRegex("\\bDISPLAY-HINT\\s+\"(?<hint>[^\"]*)\"")]
    private static partial Regex DisplayHintClause();
    [GeneratedRegex("\\bUNITS\\s+\"(?<units>[^\"]*)\"")]
    private static partial Regex UnitsClause();

    // DESCRIPTION (RFC 2578 §7.3): quoted like UNITS, so read from the original text at the macro's offsets.
    [GeneratedRegex("\\bDESCRIPTION\\s+\"(?<text>[^\"]*)\"")]
    private static partial Regex DescriptionClause();

    // A row's INDEX { a, b, IMPLIED c } and AUGMENTS { otherEntry } (RFC 2578 §7.7, §7.8).
    [GeneratedRegex(@"\bINDEX\s*\{(?<index>[^}]*)\}")]
    private static partial Regex IndexClause();
    [GeneratedRegex(@"\bAUGMENTS\s*\{\s*(?<row>[A-Za-z][\w-]*)\s*\}")]
    private static partial Regex AugmentsClause();

    // RFC 2580 §3.1, §4.1: the objects an OBJECT-GROUP collects, the notifications a NOTIFICATION-GROUP does.
    [GeneratedRegex(@"\b(?:OBJECTS|NOTIFICATIONS|VARIABLES)\s*\{(?<members>[^}]*)\}")]
    private static partial Regex MembersClause();

    // RFC 2580 §6.5.1: the groups an AGENT-CAPABILITIES statement says the agent implements, one clause per SUPPORTS.
    [GeneratedRegex(@"\bINCLUDES\s*\{(?<groups>[^}]*)\}")]
    private static partial Regex IncludesClause();

    // RFC 2580 §5.4.2: the groups a MODULE-COMPLIANCE requires; one clause per MODULE it names.
    [GeneratedRegex(@"\bMANDATORY-GROUPS\s*\{(?<groups>[^}]*)\}")]
    private static partial Regex MandatoryGroupsClause();

    // RFC 2580 §5.4.3: a GROUP refinement, a group that is conditionally required. Not the tail of OBJECT-GROUP.
    [GeneratedRegex(@"(?<![\w-])GROUP\s+(?<group>[A-Za-z][\w-]*)")]
    private static partial Regex GroupClause();

    // RFC 2580 §5.4.4 OBJECT and §6.5.2 VARIATION: one refinement each, up to the next clause that starts another (or
    // another MODULE/SUPPORTS). Strings are already blanked in the body, so a DESCRIPTION cannot hide a keyword. Not
    // OBJECT-GROUP, OBJECTS or OBJECT IDENTIFIER: the keyword is a word on its own followed by a descriptor.
    [GeneratedRegex(@"(?<![\w-])(?:OBJECT|VARIATION)\s+(?!IDENTIFIER\b)(?<object>[a-z][\w-]*)(?<body>.*?)(?=(?<![\w-])(?:OBJECT\s+(?!IDENTIFIER\b)[a-z]|VARIATION\s|GROUP\s|MODULE\b|SUPPORTS\b)|\z)", RegexOptions.Singleline)]
    private static partial Regex RefinementClause();

    // A refinement's own clauses, each up to the next keyword. (?<![\w-]) keeps SYNTAX from matching inside WRITE-SYNTAX.
    [GeneratedRegex(@"(?<![\w-])SYNTAX\s+(?<syntax>.+?)(?=\s+(?:WRITE-SYNTAX|MIN-ACCESS|ACCESS|CREATION-REQUIRES|DEFVAL|DESCRIPTION)\b|\z)", RegexOptions.Singleline)]
    private static partial Regex RefinedSyntax();
    [GeneratedRegex(@"\bWRITE-SYNTAX\s+(?<syntax>.+?)(?=\s+(?:MIN-ACCESS|ACCESS|CREATION-REQUIRES|DEFVAL|DESCRIPTION)\b|\z)", RegexOptions.Singleline)]
    private static partial Regex RefinedWriteSyntax();
    [GeneratedRegex(@"(?<![\w-])(?:MIN-ACCESS|ACCESS)\s+(?<access>[a-z-]+)")]
    private static partial Regex RefinedAccess();

    private static List<SmiRefinement>? Refinements(string body)
    {
        List<SmiRefinement>? refinements = null;
        foreach (Match clause in RefinementClause().Matches(body))
        {
            string text = clause.Groups["body"].Value;
            Match syntax = RefinedSyntax().Match(text);
            Match write = RefinedWriteSyntax().Match(text);
            Match access = RefinedAccess().Match(text);
            string? level = access.Success ? access.Groups["access"].Value : null;
            (refinements ??= []).Add(new SmiRefinement(
                clause.Groups["object"].Value,
                syntax.Success ? WhiteSpace().Replace(syntax.Groups["syntax"].Value, " ").Trim() : null,
                write.Success ? WhiteSpace().Replace(write.Groups["syntax"].Value, " ").Trim() : null,
                level is null or "not-implemented" ? null : ParseAccess("MAX-ACCESS " + level),
                string.Equals(level, "not-implemented", StringComparison.Ordinal)));
        }

        return refinements;
    }

    // A clause's names, comma-joined in its order, as the corpus writes INDEX: null when it names none.
    private static string? Names(IEnumerable<string> lists)
    {
        string joined = string.Join(",", lists.SelectMany(list => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        return joined.Length == 0 ? null : joined;
    }
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}

/// <summary>One unresolved assignment: a name pinned under a parent by sub-identifiers.</summary>
/// <param name="Name">The object descriptor.</param>
/// <param name="Module">The information module that registered it.</param>
/// <param name="Anchor">The name it is registered under — the <c>ifEntry</c> of <c>::= { ifEntry 1 }</c>.</param>
/// <param name="SubIds">The sub-identifiers under that anchor.</param>
/// <param name="Kind">The SMI macro that registered it.</param>
/// <param name="Syntax">The SYNTAX clause verbatim, before any textual convention is resolved.</param>
/// <param name="Access">MAX-ACCESS, or SMIv1's ACCESS.</param>
/// <param name="SyntaxTypeName">The declared type name — a base type, or a textual convention to resolve.</param>
/// <param name="Units">The UNITS clause (RFC 2578 §7.5), when the object carries one.</param>
/// <param name="Index">
/// A row's INDEX clause (RFC 2578 §7.7) as the corpus writes it — <c>ifIndex</c>,
/// <c>ipNetToPhysicalIfIndex,ipNetToPhysicalNetAddressType,ipNetToPhysicalNetAddress</c>, <c>IMPLIED name</c>
/// — or <see langword="null"/> for anything that is not an indexed row. What a table's typed key is built from.
/// </param>
/// <param name="Augments">The row this row AUGMENTS (RFC 2578 §7.8), whose INDEX it shares.</param>
/// <param name="Description">The DESCRIPTION clause (RFC 2578 §7.3), as one paragraph, when the definition carries one.</param>
/// <param name="Members">
/// An OBJECT-GROUP's OBJECTS or a NOTIFICATION-GROUP's NOTIFICATIONS (RFC 2580 §3.1, §4.1), a NOTIFICATION-TYPE's OBJECTS,
/// or an AGENT-CAPABILITIES statement's INCLUDES groups across its SUPPORTS clauses (§6.5.1), comma-joined in order.
/// </param>
/// <param name="MandatoryGroups">A MODULE-COMPLIANCE's MANDATORY-GROUPS (RFC 2580 §5.4.2), every MODULE clause's, comma-joined.</param>
/// <param name="ConditionalGroups">A MODULE-COMPLIANCE's GROUP refinements (RFC 2580 §5.4.3): required only where their DESCRIPTION's condition holds.</param>
/// <param name="Refinements">A MODULE-COMPLIANCE's OBJECT clauses (RFC 2580 §5.4.4) or an AGENT-CAPABILITIES statement's VARIATION clauses (§6.5.2).</param>
public sealed record SmiRawDefinition(string Name, string Module, string Anchor, IReadOnlyList<uint> SubIds, MibNodeKind Kind, string? Syntax, SmiAccess Access, string? SyntaxTypeName, string? Units = null, string? Index = null, string? Augments = null, string? Description = null, string? Members = null, string? MandatoryGroups = null, string? ConditionalGroups = null, IReadOnlyList<SmiRefinement>? Refinements = null)
{
    internal string? AnchorModule { get; init; }
    internal string? SyntaxModule { get; init; }

    /// <summary>The raw DEFVAL expression inside its outer braces, or null if absent.</summary>
    public string? DefaultValue { get; init; }
}

/// <summary>
/// <b>One object as a conformance statement refines it</b> (RFC 2580): a MODULE-COMPLIANCE's OBJECT clause (§5.4.4) or an
/// AGENT-CAPABILITIES statement's VARIATION (§6.5.2).
/// </summary>
/// <param name="Object">The object refined, by descriptor.</param>
/// <param name="Syntax">The narrower SYNTAX it may have, verbatim; null when the clause leaves it.</param>
/// <param name="WriteSyntax">The narrower WRITE-SYNTAX a SET may carry, verbatim; null when the clause leaves it.</param>
/// <param name="Access">
/// A compliance's MIN-ACCESS (the least a compliant implementation may give) or a variation's ACCESS (what this agent
/// gives); null when the clause leaves it, or when the agent does not implement the object at all.
/// </param>
/// <param name="NotImplemented">A variation's <c>ACCESS not-implemented</c>: the agent does not implement the object.</param>
public sealed record SmiRefinement(string Object, string? Syntax, string? WriteSyntax, SmiAccess? Access, bool NotImplemented);

/// <summary>One information module as parsed: its name (from its own header), the modules its IMPORTS clause references, and its definitions.</summary>
/// <param name="Name">The module name — the identifier before <c>DEFINITIONS</c>, or the source name for a headerless fragment.</param>
/// <param name="Imports">The module names its <c>IMPORTS … FROM</c> clause references (RFC 2578 §3).</param>
/// <param name="Definitions">Every assignment the module makes, still unresolved.</param>
/// <param name="TextualConventions">The types it defines over the base ones (RFC 2579 §3).</param>
public sealed record SmiParsedModule(
    string Name,
    IReadOnlyList<string> Imports,
    IReadOnlyList<SmiRawDefinition> Definitions,
    IReadOnlyList<SmiTextualConvention> TextualConventions)
{
    /// <summary>
    /// The macros the module defines (<c>OBJECT-GROUP MACRO ::= BEGIN … END</c>): the grammar SNMPv2-CONF, RFC-1212 and
    /// RFC-1215 hold in place of objects. A module of macros only defines nothing to compile, and is not broken for it.
    /// </summary>
    public IReadOnlyList<string> Macros { get; init; } = [];
}
