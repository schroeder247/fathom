// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Fathom;

/// <summary>
/// <b>The parser's patterns, where the regex source generator cannot emit.</b> A shipped generator targets
/// <c>netstandard2.0</c>, which has no <c>[GeneratedRegex]</c>. The pattern still has one statement, the attribute in
/// <c>SmiParser.cs</c>: here each method reads its own, once. A pattern added there without its line here does not
/// compile (CS8795), so the two cannot drift.
/// </summary>
public static partial class SmiParser
{
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);

    private static Regex Declared([CallerMemberName] string method = "") => Patterns.GetOrAdd(method, static name =>
    {
        GeneratedRegexAttribute declared = typeof(SmiParser)
            .GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!
            .GetCustomAttribute<GeneratedRegexAttribute>()!;
        return new Regex(declared.Pattern, declared.Options);
    });

    private static partial Regex CommentedString() => Declared();
    private static partial Regex ImportsExports() => Declared();
    private static partial Regex ModuleHeader() => Declared();
    private static partial Regex BeginEnd() => Declared();
    private static partial Regex ImportsClause() => Declared();
    private static partial Regex ImportFrom() => Declared();
    private static partial Regex DefaultClause() => Declared();
    private static partial Regex MacroObject() => Declared();
    private static partial Regex DefinitionHeader() => Declared();
    private static partial Regex MacroName() => Declared();
    private static partial Regex PlainOid() => Declared();
    private static partial Regex SyntaxClause() => Declared();
    private static partial Regex AccessClause() => Declared();
    private static partial Regex NamedNumberSpace() => Declared();
    private static partial Regex RunawayStringEnd() => Declared();
    private static partial Regex EntryName() => Declared();
    private static partial Regex SequenceType() => Declared();
    private static partial Regex BraceHead() => Declared();
    private static partial Regex BraceNamedNumber() => Declared();
    private static partial Regex EnumeratedNumber() => Declared();
    private static partial Regex TypeAssignment() => Declared();
    private static partial Regex MacroDefinition() => Declared();
    private static partial Regex TrapType() => Declared();
    private static partial Regex TrapEnterprise() => Declared();
    private static partial Regex TextualConvention() => Declared();
    private static partial Regex DisplayHintClause() => Declared();
    private static partial Regex UnitsClause() => Declared();
    private static partial Regex DescriptionClause() => Declared();
    private static partial Regex IndexClause() => Declared();
    private static partial Regex AugmentsClause() => Declared();
    private static partial Regex MembersClause() => Declared();
    private static partial Regex IncludesClause() => Declared();
    private static partial Regex MandatoryGroupsClause() => Declared();
    private static partial Regex GroupClause() => Declared();
    private static partial Regex RefinementClause() => Declared();
    private static partial Regex RefinedSyntax() => Declared();
    private static partial Regex RefinedWriteSyntax() => Declared();
    private static partial Regex RefinedAccess() => Declared();
    private static partial Regex WhiteSpace() => Declared();
}
