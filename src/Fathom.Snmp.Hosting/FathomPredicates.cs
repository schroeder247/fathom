// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Linq.Dynamic.Core;
using System.Linq.Dynamic.Core.CustomTypeProviders;
using System.Linq.Dynamic.Core.Exceptions;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>A rule: when a sample says this, raise an alert.</b> A predicate over the sample and a message, at a level.
/// "If this target's <c>ifOperStatus.1</c> comes back 2, warn" is one rule. It is said once when it becomes true of an
/// object, and once when it stops being: a port that stays down is one alert, not one each poll. Rules live at the data plane —
/// declared under the config's <c>watch</c> section or handed to <c>FathomDataPlane.Log</c> — where
/// every sample is fully stamped and everything done with data begins.
/// </summary>
/// <param name="When">Which samples.</param>
/// <param name="Level">At what level the match is logged.</param>
/// <param name="Message">What to say; the sample's provenance, object and value are structured properties on every match.</param>
public sealed record FathomLogRule(Func<SnmpVariableSample, bool> When, LogLevel Level, string Message)
{
    /// <summary>How long it must stay true before it is said; at once when zero. A port that bounces within it is never said.</summary>
    public TimeSpan For { get; init; }

    /// <summary>How often to say it again while it stays true; never when <see langword="null"/>. Zero says it of every sample that matches.</summary>
    public TimeSpan? Repeat { get; init; }

    /// <summary>
    /// Whether it is about the device and not one object of it, so that it is said once for each device: a rule on
    /// <see cref="SnmpVariableSample.IsUnreachable"/>. A rule written as text is, when it names no object and no value.
    /// </summary>
    public bool PerDevice { get; init; }

    // Which samples are its to judge at all: its watch's. Kept apart from When, because a sample another watch is about does
    // not say that a device came back.
    internal Func<SnmpVariableSample, bool>? Admits { get; init; }

    // The rule as the config wrote it, so that a changed config keeps what a rule it did not change has already said.
    internal string? Text { get; init; }

    /// <summary>A rule written as text — the same predicate grammar the data plane parses — compiled once, here, so a typo fails where it was written.</summary>
    /// <param name="when">The predicate over a sample: <c>Object.Name == "ifOperStatus.1" &amp;&amp; Value == 2</c>.</param>
    /// <param name="level">At what level the match is logged.</param>
    /// <param name="message">What to say.</param>
    [RequiresDynamicCode("Compiles a predicate from text at run time. Use the constructor with a lambda under Native AOT.")]
    [RequiresUnreferencedCode("Binds members named in text at run time. Use the constructor with a lambda when trimming.")]
    public static FathomLogRule Parse(string when, LogLevel level, string message)
    {
        System.Linq.Expressions.Expression<Func<SnmpVariableSample, bool>> parsed = FathomPredicates.Parse(when);
        return new(FathomPredicates.Compile(parsed), level, message) { PerDevice = !FathomPredicates.ReadsObject(parsed), Text = when };
    }
}

/// <summary>
/// Text to predicate, once, for the plane's filter, a policy's rules and an exporter alike. <see cref="Parse"/>
/// keeps the tree, so a second reader — a query pruning what to fetch, a trigger written for another tool —
/// reads the same expression the plane compiles, and one rule stated once is one fact everywhere.
/// </summary>
public static partial class FathomPredicates
{
    // Why the entry points that read a config (AddSnmp, AddFathom, FathomHost.From, FathomConfig.Bind)
    // carry no RequiresDynamicCode of their own though a Where or When in the config is compiled from text.
    // Not "a config without one compiles nothing", which is a statement about the user's data: the text
    // compiles and runs in a native AOT binary. The tree it parses to is interpreted where code cannot be emitted,
    // and what it may name is kept below by DynamicDependency. tools/aot-smoke publishes and runs a watch's Where,
    // a sink's Where and a policy's condition in CI, so this is checked on every change (design review AOT-01).
    internal const string TextRunsUnderAot = "A predicate written as text is parsed to an expression tree, which System.Linq.Expressions interprets where dynamic code is not supported; tools/aot-smoke runs a watch's, a sink's and a policy's in a native AOT binary on every change.";
    internal const string GrammarIsKept = "The members a predicate written as text may name are the sample's and the target's, kept through trimming by the DynamicDependency attributes on FathomPredicates; tools/aot-smoke runs them in a trimmed binary on every change.";

    /// <summary>What a predicate may reach on each admitted type: its public properties, fields and methods.</summary>
    internal const DynamicallyAccessedMemberTypes Grammar =
        DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicMethods;

    // The types a predicate may reach are listed, not discovered: the default provider scans every loaded
    // assembly for an attribute, which is slow and admits anything; this admits the sample and its types.
    internal static readonly ParsingConfig Config = new()
    {
        CustomTypeProvider = new DefaultDynamicLinqCustomTypeProvider(
            new ParsingConfig(),
            // The target is here for its methods: a member is reachable on any parameter, but a CALL -- Tag("site")
            // -- is refused unless the type is admitted. The sample's own types are admitted for the same reason. A
            // call on the target's tag map (Tags.ContainsKey) is refused whatever is admitted: Dynamic LINQ 1.8 allows
            // a dictionary's lookups only on the BCL's mutable and read-only dictionaries. Tag(name) is the word.
            [typeof(SnmpVariableSample), typeof(SnmpObjectReference), typeof(SnmpValue), typeof(MibNode), typeof(Oid), typeof(SmiType), typeof(SnmpTarget)],
            cacheCustomTypes: true),
        // Pinned, not left to defaults: text from a cmdlet or a query string may construct nothing, order by
        // nothing but a member, and reach no indexer by a member's name.
        AllowNewToEvaluateAnyType = false,
        RestrictOrderByToPropertyOrField = true,
        DisableMemberAccessToIndexAccessorFallback = true,
        PrioritizePropertyOrFieldOverTheType = true,
    };

    /// <summary>The most characters a predicate or projection written as text may be.</summary>
    public const int MaxTextLength = 2048;

    /// <summary>The deepest a predicate or projection written as text may nest its brackets.</summary>
    public const int MaxTextDepth = 32;

    /// <summary>
    /// Refuses text too long or too deeply nested to hand a parser. The text comes from a query string, a file or
    /// a directory, and the parser descends once per bracket: unbounded, the author of the text chooses how deep
    /// the process's stack goes, and a stack that overflows cannot be caught.
    /// </summary>
    /// <param name="text">The predicate or projection.</param>
    /// <param name="parameterName">The parameter the caller took it as.</param>
    /// <exception cref="ArgumentException">Longer than <see cref="MaxTextLength"/> or nested deeper than <see cref="MaxTextDepth"/>.</exception>
    internal static void Bounded(string text, string parameterName)
    {
        if (text.Length > MaxTextLength)
            throw new ArgumentException($"The text is {text.Length} characters, where a predicate may be {MaxTextLength}", parameterName);
        int depth = 0, deepest = 0;
        foreach (char c in text)
        {
            if (c is '(' or '[') deepest = Math.Max(deepest, ++depth);
            else if (c is ')' or ']') depth--;
        }

        if (deepest > MaxTextDepth)
            throw new ArgumentException($"The text nests its brackets {deepest} deep, where a predicate may nest {MaxTextDepth}", parameterName);
    }

    /// <summary>A projection written as text — <c>new(Target, Value)</c>, <c>Object.Name</c> — over a sample.</summary>
    /// <param name="selector">The projection.</param>
    // The grammar's members, kept through trimming: Dynamic LINQ finds them by reflection, and a member the trimmer took
    // reads as a type name it cannot find ("Type 'Object.Name' not found") only in a native binary (beta PERF-001).
    [DynamicDependency(Grammar, typeof(SnmpVariableSample))]
    [DynamicDependency(Grammar, typeof(SnmpObjectReference))]
    [DynamicDependency(Grammar, typeof(SnmpValue))]
    [DynamicDependency(Grammar, typeof(MibNode))]
    [DynamicDependency(Grammar, typeof(Oid))]
    [DynamicDependency(Grammar, typeof(SmiType))]
    [DynamicDependency(Grammar, typeof(SnmpTarget))]
    [DynamicDependency(Grammar, typeof(string))]
    // Dynamic LINQ types its operators by reflecting over interfaces of its own; a trimmed binary had lost them, and refused
    // '&&' between two Booleans.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IAddSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IArithmeticSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IEqualitySignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.ILogicalSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.INegationSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.INotSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IRelationalSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IShiftSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.ISubtractSignatures", "System.Linq.Dynamic.Core")]
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name.")]
    public static Func<SnmpVariableSample, object?> Project(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        Bounded(selector, nameof(selector));
        try
        {
            LambdaExpression lambda = DynamicExpressionParser.ParseLambda<SnmpVariableSample, object>(Config, createParameterCtor: false, selector);
            Func<SnmpVariableSample, object> compiled = ((Expression<Func<SnmpVariableSample, object>>)lambda).Compile();
            return compiled;
        }
        catch (ParseException failed)
        {
            throw new ArgumentException($"'{selector}' is not a projection of a sample: {failed.Message}", nameof(selector), failed);
        }
    }

    /// <summary>
    /// A predicate written as text, as an expression tree — the form a query can <i>read</i> before it
    /// decides what to fetch. Compiling is a separate step so that text and a lambda arrive at the planner as
    /// the same thing, and neither gets a pruning rule the other lacks.
    /// </summary>
    /// <param name="predicate">
    /// The filter. A value compared with a word is compared by its label, ignoring case: <c>Value == "down"</c> is the
    /// sample's <see cref="SnmpVariableSample.Text"/>, since an SNMP value is a number and <c>down</c> is what the MIB
    /// calls it.
    /// </param>
    // The grammar's members, kept through trimming: Dynamic LINQ finds them by reflection, and a member the trimmer took
    // reads as a type name it cannot find ("Type 'Object.Name' not found") only in a native binary (beta PERF-001).
    [DynamicDependency(Grammar, typeof(SnmpVariableSample))]
    [DynamicDependency(Grammar, typeof(SnmpObjectReference))]
    [DynamicDependency(Grammar, typeof(SnmpValue))]
    [DynamicDependency(Grammar, typeof(MibNode))]
    [DynamicDependency(Grammar, typeof(Oid))]
    [DynamicDependency(Grammar, typeof(SmiType))]
    [DynamicDependency(Grammar, typeof(SnmpTarget))]
    [DynamicDependency(Grammar, typeof(string))]
    // Dynamic LINQ types its operators by reflecting over interfaces of its own; a trimmed binary had lost them, and refused
    // '&&' between two Booleans.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IAddSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IArithmeticSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IEqualitySignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.ILogicalSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.INegationSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.INotSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IRelationalSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IShiftSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.ISubtractSignatures", "System.Linq.Dynamic.Core")]
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name.")]
    public static Expression<Func<SnmpVariableSample, bool>> Parse(string predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        Bounded(predicate, nameof(predicate));
        try
        {
            return (Expression<Func<SnmpVariableSample, bool>>)DynamicExpressionParser.ParseLambda<SnmpVariableSample, bool>(
                Config, createParameterCtor: false, Labelled(predicate));
        }
        // Dynamic LINQ says a parse error as its own exception and a comparison of two types that have none -- an SnmpValue
        // with text, Value == "down" -- as the expression library's InvalidOperationException; both are the text's fault,
        // so both are refused as it, and every caller names the key that held it (beta CFG-012).
        catch (Exception failed) when (failed is ParseException or InvalidOperationException)
        {
            throw new ArgumentException($"'{predicate}' is not a predicate over a sample: {failed.Message}", nameof(predicate), failed);
        }
    }

    // A quoted text, or Value (or a column beside it) and one across an equality. The lone text is what keeps a comparison spelled inside
    // another's quotes out of it: a match begins at the first quote and takes the whole text.
    [GeneratedRegex("""(?<![\w.@])(?<read>Value|Column\(\s*"(?:[^"\\]|\\.)*"\s*\))\s*(?<op>==?|!=|<>)\s*(?<word>"(?:[^"\\]|\\.)*")|(?<word>"(?:[^"\\]|\\.)*")(?:\s*(?<op>==?|!=|<>)\s*Value\b(?!\s*[.(\[]))?""", RegexOptions.CultureInvariant)]
    private static partial Regex ValueBesideWord();

    // Value == "down", as the shell's { $_.Value -eq 'down' } is written: the label's comparison. A quoted number is left
    // for the parser to refuse, because an enumeration's text is its label and would never equal it.
    private static string Labelled(string predicate) => ValueBesideWord().Replace(predicate, static match =>
    {
        string word = match.Groups["word"].Value;
        if (!match.Groups["op"].Success || double.TryParse(word.AsSpan(1, word.Length - 2), System.Globalization.CultureInfo.InvariantCulture, out _)) return match.Value;
        string not = match.Groups["op"].Value is "!=" or "<>" ? "!" : string.Empty;
        string read = match.Groups["read"].Value is { Length: > 0 } column && column[0] is 'C' ? column : "Text";
        return $"{not}string.Equals({read}, {word}, StringComparison.OrdinalIgnoreCase)";
    });

    /// <summary>A predicate written as text, compiled — what the plane's filter and a policy's rules run.</summary>
    /// <param name="predicate">The filter.</param>
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name.")]
    public static Func<SnmpVariableSample, bool> Compile(string predicate) => Compile(Parse(predicate));

    /// <summary>
    /// A predicate over samples, compiled so that it judges a failure by what it can see. One that reads the value --
    /// <see cref="SnmpVariableSample.Value"/> or its <see cref="SnmpVariableSample.Text"/> -- is about values, and a
    /// failure, which has none, never matches it: its NULL is no number, so <c>Value.ToInt64() &lt; 100</c> would
    /// throw for every target that could not be read. One that reads only where a sample came from, its object or
    /// its <see cref="SnmpVariableSample.Failure"/> judges a failure as it judges a value.
    /// </summary>
    /// <param name="predicate">The predicate, as an expression tree: parsed from text, or a lambda.</param>
    public static Func<SnmpVariableSample, bool> Compile(Expression<Func<SnmpVariableSample, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var reads = new ValueReads();
        reads.Visit(predicate.Body);
        if (!reads.Found) return predicate.Compile();

        ParameterExpression sample = predicate.Parameters[0];
        return Expression.Lambda<Func<SnmpVariableSample, bool>>(
            Expression.AndAlso(Expression.Equal(Expression.Property(sample, FailureProperty), Expression.Constant(null, typeof(Exception))), predicate.Body),
            sample).Compile();
    }

    /// <summary>Whether a predicate asks which object, or what it said; one that does not is about the device.</summary>
    /// <param name="predicate">The predicate.</param>
    internal static bool ReadsObject(Expression<Func<SnmpVariableSample, bool>> predicate)
    {
        var reads = new ValueReads();
        reads.Visit(predicate.Body);
        return reads.Found || reads.Object;
    }

    private static readonly System.Reflection.PropertyInfo FailureProperty = typeof(SnmpVariableSample).GetProperty(nameof(SnmpVariableSample.Failure))!;

    /// <summary>Whether an expression reads a sample's value, directly or as its text.</summary>
    private sealed class ValueReads : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public bool Object { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Member.DeclaringType == typeof(SnmpVariableSample) && node.Member.Name is nameof(SnmpVariableSample.Value) or nameof(SnmpVariableSample.Text))
                Found = true;
            if (node.Member.DeclaringType == typeof(SnmpVariableSample) && node.Member.Name is nameof(SnmpVariableSample.Object) or nameof(SnmpVariableSample.Rate) or nameof(SnmpVariableSample.Definition))
                Object = true;
            return base.VisitMember(node);
        }

        // What stands beside a sample in its row is the row's, so a rule that asks is about an object and not the device.
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(SnmpVariableSample) && node.Method.Name is nameof(SnmpVariableSample.Column)) Object = true;
            return base.VisitMethodCall(node);
        }
    }
}
