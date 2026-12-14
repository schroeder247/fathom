// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Linq.Dynamic.Core;
using System.Linq.Dynamic.Core.CustomTypeProviders;
using System.Linq.Dynamic.Core.Exceptions;
using System.Linq.Expressions;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>The kinds of thing Fathom logs</b>, each its own category prefix so a policy can speak to one of them at
/// one place in the tree: <c>Fathom.{Kind}.{path}</c>, where the path is the tree's own —
/// <c>lab.east.dc-a.core-1</c>. A filter rule on <c>Fathom.Wire.lab.east</c> is every datagram under that
/// scope; one on <c>Fathom.Rules.lab.east.dc-a.core-1</c> is that target's custom rules and nothing else.
/// </summary>
public static class FathomLogKind
{
    /// <summary>What a node read or observed, and how it went (events 10xx).</summary>
    public const string Reads = "Reads";

    /// <summary>A poll's ticks: what failed, what was skipped (events 10xx).</summary>
    public const string Polls = "Polls";

    /// <summary>The wire: PDUs out and in, varbinds, timeouts, retransmits, unmatched replies (events 11xx, 13xx).</summary>
    public const string Wire = "Wire";

    /// <summary>What a policy's own rules said about the samples that matched them (event 1010).</summary>
    public const string Rules = "Rules";

    /// <summary>Every kind, for a policy that speaks to all of them at once.</summary>
    public static IReadOnlyList<string> All { get; } = [Reads, Polls, Wire, Rules];

    /// <summary>The category for <paramref name="kind"/> at <paramref name="path"/>: <c>Fathom.{kind}.{path}</c>, or <c>Fathom.{kind}</c> with no path.</summary>
    /// <param name="kind">One of the kinds above.</param>
    /// <param name="path">The tree path, dotted, or <see langword="null"/> for something outside the tree.</param>
    public static string Category(string kind, string? path)
        => string.IsNullOrEmpty(path) ? $"Fathom.{kind}" : $"Fathom.{kind}.{path}";
}

/// <summary>
/// <b>A rule: when a sample says this, log that.</b> A predicate over the sample and a message, at a level.
/// "If this target's <c>ifOperStatus.1</c> comes back 2, warn" is one rule. Rules live at the data plane —
/// declared under the configuration's <c>watch</c> section or handed to <see cref="FathomDataPlane.Log"/> — where
/// every sample is fully stamped and everything done with data begins.
/// </summary>
/// <param name="When">Which samples.</param>
/// <param name="Level">At what level the match is logged.</param>
/// <param name="Message">What to say; the sample's provenance, object and value are structured properties on every match.</param>
public sealed record FathomLogRule(Func<SnmpVariableSample, bool> When, LogLevel Level, string Message)
{
    /// <summary>A rule written as text — the same predicate grammar the data plane parses — compiled once, here, so a typo fails where it was written.</summary>
    /// <param name="when">The predicate over a sample: <c>Object.Name == "ifOperStatus.1" &amp;&amp; Value.ToInt64() == 2</c>.</param>
    /// <param name="level">At what level the match is logged.</param>
    /// <param name="message">What to say.</param>
    [RequiresDynamicCode("Compiles a predicate from text at run time. Use the constructor with a lambda under Native AOT.")]
    [RequiresUnreferencedCode("Binds members named in text at run time. Use the constructor with a lambda when trimming.")]
    public static FathomLogRule Parse(string when, LogLevel level, string message)
        => new(FathomPredicates.Compile(when), level, message);
}

/// <summary>
/// <b>Rules as a sink.</b> The data plane writes every sample it sees through it once, and each rule that
/// matches logs its message with the sample's provenance — environment, scope, target — its object and its
/// value as structured properties, at the rule's level. It lives at the plane, not in the tree, because a
/// sample is only fully stamped once it has left the environment; below the plane nothing is done with data.
/// </summary>
public sealed class FathomLogTap : IFathomSampleSink
{
    private readonly ILogger _logger;
    private readonly IReadOnlyList<FathomLogRule> _rules;
    private readonly bool[] _failed;                                             // which rules have said their failure

    /// <summary>A tap for these rules.</summary>
    /// <param name="logger">Where matches are logged — <c>Fathom.Rules.{environment}</c> for the hosted plane.</param>
    /// <param name="rules">The rules.</param>
    public FathomLogTap(ILogger logger, IReadOnlyList<FathomLogRule> rules)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _failed = new bool[rules.Count];
    }

    /// <summary>Evaluate every rule against the sample and log each match.</summary>
    /// <param name="sample">The sample.</param>
    /// <param name="cancellationToken">Unused: a rule is evaluated synchronously.</param>
    public ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default)
    {
        Write(sample);
        return ValueTask.CompletedTask;
    }

    /// <summary>The synchronous form.</summary>
    /// <param name="sample">The sample.</param>
    public void Write(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        for (int i = 0; i < _rules.Count; i++)
        {
            FathomLogRule rule = _rules[i];
            bool matched;
            // Each rule is judged on its own: a When that throws for this sample -- a text rule asking a number of a
            // string -- is that rule's failure, said once, and neither ends the tap nor silences the rules beside it.
            try { matched = _logger.IsEnabled(rule.Level) && rule.When(sample); }
#pragma warning disable CA1031 // a rule is the configuration's code; whatever it throws is reported, never the tap's end
            catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
            {
                if (!_failed[i]) FathomLog.RuleFailed(_logger, failure, rule.Message, sample.Target, sample.Object.Name);
                _failed[i] = true;
                continue;
            }

            if (matched) FathomLog.Rule(_logger, rule.Level, rule.Message, sample.Environment, sample.Scope, sample.Target, sample.Object.Name, sample.Value, sample.At);
        }
    }
}

/// <summary>
/// Text to predicate, once, for the plane's filter, a policy's rules and an exporter alike. <see cref="Parse"/>
/// keeps the tree, so a second reader — a query pruning what to fetch, a trigger written for another tool —
/// reads the same expression the plane compiles, and one rule stated once is one fact everywhere.
/// </summary>
public static class FathomPredicates
{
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

    /// <summary>A projection written as text — <c>new(Target, Value)</c>, <c>Object.Name</c> — over a sample.</summary>
    /// <param name="selector">The projection.</param>
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name.")]
    public static Func<SnmpVariableSample, object?> Project(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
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
    /// <param name="predicate">The filter.</param>
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name.")]
    public static Expression<Func<SnmpVariableSample, bool>> Parse(string predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        try
        {
            return (Expression<Func<SnmpVariableSample, bool>>)DynamicExpressionParser.ParseLambda<SnmpVariableSample, bool>(
                Config, createParameterCtor: false, predicate);
        }
        catch (ParseException failed)
        {
            throw new ArgumentException($"'{predicate}' is not a predicate over a sample: {failed.Message}", nameof(predicate), failed);
        }
    }

    /// <summary>A predicate written as text, compiled — what the plane's filter and a policy's rules run.</summary>
    /// <param name="predicate">The filter.</param>
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name.")]
    public static Func<SnmpVariableSample, bool> Compile(string predicate) => Compile(Parse(predicate));

    /// <summary>
    /// A predicate over samples, compiled so that it judges a failure by what it can see. One that reads the value --
    /// <see cref="SnmpVariableSample.Value"/> or its <see cref="SnmpVariableSample.Text"/> -- is about values, and a
    /// failure, which has none, never matches it: its NULL would otherwise read as 0, and <c>Value.ToInt64() &lt; 100</c>
    /// would hold for every target that could not be read. One that reads only where a sample came from, its object or
    /// its <see cref="SnmpVariableSample.Failure"/> judges a failure as it judges a value.
    /// </summary>
    /// <param name="predicate">The predicate, as an expression tree: parsed from text, or a lambda.</param>
    public static Func<SnmpVariableSample, bool> Compile(Expression<Func<SnmpVariableSample, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        // A scalar by its bare name: Object.Name == "sysUpTime" holds for the scalar's one instance, sysUpTime.0, as the
        // screen names it. Rewritten only here, where the predicate runs: the tree a query prunes by and a template
        // export translates is the one that was written.
        predicate = (Expression<Func<SnmpVariableSample, bool>>)new ScalarNames().Visit(predicate);
        var reads = new ValueReads();
        reads.Visit(predicate.Body);
        if (!reads.Found) return predicate.Compile();

        ParameterExpression sample = predicate.Parameters[0];
        return Expression.Lambda<Func<SnmpVariableSample, bool>>(
            Expression.AndAlso(Expression.Equal(Expression.Property(sample, FailureProperty), Expression.Constant(null, typeof(Exception))), predicate.Body),
            sample).Compile();
    }

    /// <summary>
    /// Whether a sample is the object <paramref name="name"/> names: its own name (<c>sysName.0</c>, <c>ifOperStatus.2</c>),
    /// or, for a scalar's one instance, the scalar's name bare or with its <c>.0</c> -- so <c>sysUpTime</c> and
    /// <c>sysUpTime.0</c> both name the reading another module names <c>sysUpTimeInstance</c>. The screen shows a scalar
    /// bare. A column's bare name (<c>ifOperStatus</c>) still names no one reading: which row is the reading's.
    /// </summary>
    /// <param name="sample">The reading.</param>
    /// <param name="name">The name an expression compares with.</param>
    internal static bool Names(SnmpVariableSample sample, string? name)
        => string.Equals(sample.Object.Name, name, StringComparison.Ordinal)
            || (name is not null && sample.Definition is { } scalar && scalar.IsScalarInstance(sample.Object.Oid)
                && (string.Equals(scalar.Name, name, StringComparison.Ordinal) || string.Equals(scalar.Name + ".0", name, StringComparison.Ordinal)));

    private static readonly System.Reflection.MethodInfo NamesMethod = typeof(FathomPredicates).GetMethod(nameof(Names), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    // Object.Name == "text" (either way round, or !=), as Names: the one comparison that is about which object.
    private sealed class ScalarNames : ExpressionVisitor
    {
        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual
                && (Named(node.Left, node.Right) ?? Named(node.Right, node.Left)) is { } names)
                return node.NodeType is ExpressionType.Equal ? names : Expression.Not(names);
            return base.VisitBinary(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            // string.Equals(Object.Name, "x") and Object.Name.Equals("x"), the other ways an expression writes the same test.
            if (node.Method.DeclaringType == typeof(string) && node.Method.Name == nameof(string.Equals))
            {
                if (node.Object is null && node.Arguments.Count == 2 && (Named(node.Arguments[0], node.Arguments[1]) ?? Named(node.Arguments[1], node.Arguments[0])) is { } both)
                    return both;
                if (node.Object is not null && node.Arguments.Count == 1 && Named(node.Object, node.Arguments[0]) is { } one)
                    return one;
            }

            return base.VisitMethodCall(node);
        }

        private static MethodCallExpression? Named(Expression name, Expression text)
            => name is MemberExpression { Member.Name: nameof(SnmpObjectReference.Name), Expression: MemberExpression { Member.Name: nameof(SnmpVariableSample.Object), Expression: { } sample } }
                && sample.Type == typeof(SnmpVariableSample) && text.Type == typeof(string)
                ? Expression.Call(NamesMethod, sample, text)
                : null;
    }

    private static readonly System.Reflection.PropertyInfo FailureProperty = typeof(SnmpVariableSample).GetProperty(nameof(SnmpVariableSample.Failure))!;

    /// <summary>Whether an expression reads a sample's value, directly or as its text.</summary>
    private sealed class ValueReads : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Member.DeclaringType == typeof(SnmpVariableSample) && node.Member.Name is nameof(SnmpVariableSample.Value) or nameof(SnmpVariableSample.Text))
                Found = true;
            return base.VisitMember(node);
        }
    }
}
