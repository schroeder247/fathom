// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Linq.Expressions;

namespace Fathom;

/// <summary>
/// <b>What a predicate says about where to look.</b> The part of a query SNMP can be told: which
/// environments, which scopes, which devices, which objects. Everything else in the predicate is invisible
/// here on purpose — it cannot be pushed into a PDU, so it stays a filter.
/// </summary>
/// <remarks>
/// <para>
/// Each field is a set of admitted names, or <see langword="null"/> meaning the predicate said nothing and
/// everything is admitted. That makes the two combinators the obvious ones and keeps them sound:
/// <c>&amp;&amp;</c> intersects (both must hold), <c>||</c> unions only where both sides constrain the same
/// field and gives up otherwise, and anything unrecognised — <c>!</c>, a comparison on the value, a term
/// relating two fields — reads as "said nothing".
/// </para>
/// <para>
/// <b>Giving up is always safe.</b> Reading a term wrongly could only ever <i>widen</i> what is fetched,
/// never narrow it, because the predicate itself is applied in full afterwards. Pruning is an optimisation
/// that cannot change an answer — which is what makes it something a query may do without being asked.
/// </para>
/// </remarks>
public sealed class FathomQueryTerms
{
    /// <summary>A predicate that constrains nothing.</summary>
    public static FathomQueryTerms Anything { get; } = new(null, null, null, null);

    private readonly ImmutableHashSet<string>? _environments;
    private readonly ImmutableHashSet<string>? _scopes;
    private readonly ImmutableHashSet<string>? _targets;

    private FathomQueryTerms(
        ImmutableHashSet<string>? environments,
        ImmutableHashSet<string>? scopes,
        ImmutableHashSet<string>? targets,
        ImmutableHashSet<string>? objects,
        Func<string, bool>? pattern = null)
    {
        _environments = environments;
        _scopes = scopes;
        _targets = targets;
        Objects = objects;
        ObjectPattern = pattern ?? (objects is null ? null : objects.Contains);
    }

    /// <summary>The objects the predicate names outright, or <see langword="null"/> when it names none.</summary>
    public ImmutableHashSet<string>? Objects { get; }

    /// <summary>
    /// <b>Which object names the predicate would keep.</b> A test on the name rather than a list of them —
    /// <c>Object.Name.StartsWith("if")</c> — which a corpus in memory turns into a list anyway, because every
    /// object a module defines is already known here. That is the difference between an SNMP query and a
    /// database one: the schema is local, so "every object whose name looks like this" is answered without
    /// asking a device anything, and the read that follows is a GET of a known list rather than a walk.
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> means the predicate said nothing about the name. An exact name sets both this
    /// and <see cref="Objects"/>, so the cheap path stays cheap and <c>||</c> across a name and a pattern
    /// still composes.
    /// </remarks>
    public Func<string, bool>? ObjectPattern { get; }

    /// <summary>Whether a node of this name at this tier can contribute a sample the predicate would keep.</summary>
    /// <param name="node">The node's name.</param>
    /// <param name="tier">Which provenance field that node stamps.</param>
    public bool Admits(string node, FathomTier tier) => tier switch
    {
        FathomTier.Environment => _environments?.Contains(node) ?? true,
        // A sample's Scope is a path, and a node is one segment of it: a node is admitted when some path asked for passes
        // through it. Never tighter than that, so no node that could answer is left out.
        FathomTier.Scope => _scopes?.Any(path => path.Split(FathomScopePath.Separator).Contains(node, StringComparer.OrdinalIgnoreCase)) ?? true,
        FathomTier.Target => _targets?.Contains(node) ?? true,
        _ => true,   // a tier that stamps nothing constrains nothing
    };

    /// <summary>Read a predicate for the terms that can be pushed into the tree.</summary>
    /// <param name="predicate">The predicate.</param>
    public static FathomQueryTerms Read(Expression<Func<SnmpVariableSample, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Read(predicate.Body, predicate.Parameters[0]);
    }

    // ── the lattice ────────────────────────────────────────────────────────────────────────────────

    private static FathomQueryTerms And(FathomQueryTerms a, FathomQueryTerms b) => new(
        Meet(a._environments, b._environments),
        Meet(a._scopes, b._scopes),
        Meet(a._targets, b._targets),
        Meet(a.Objects, b.Objects),
        Narrower(a.ObjectPattern, b.ObjectPattern));

    private static FathomQueryTerms Or(FathomQueryTerms a, FathomQueryTerms b) => new(
        Join(a._environments, b._environments),
        Join(a._scopes, b._scopes),
        Join(a._targets, b._targets),
        Join(a.Objects, b.Objects),
        Wider(a.ObjectPattern, b.ObjectPattern));

    /// <summary>Both hold, so either alone is already a necessary condition and both together is tighter.</summary>
    private static Func<string, bool>? Narrower(Func<string, bool>? a, Func<string, bool>? b)
        => a is null ? b : b is null ? a : name => a(name) && b(name);

    /// <summary>Either may hold, so a side that tests nothing leaves the name untested.</summary>
    private static Func<string, bool>? Wider(Func<string, bool>? a, Func<string, bool>? b)
        => a is null || b is null ? null : name => a(name) || b(name);

    /// <summary>Both must hold, so the admitted names are the ones both admit.</summary>
    private static ImmutableHashSet<string>? Meet(ImmutableHashSet<string>? a, ImmutableHashSet<string>? b)
        => a is null ? b : b is null ? a : a.Intersect(b);

    /// <summary>Either may hold, so a side that constrains nothing leaves the whole term unconstrained.</summary>
    private static ImmutableHashSet<string>? Join(ImmutableHashSet<string>? a, ImmutableHashSet<string>? b)
        => a is null || b is null ? null : a.Union(b);

    // ── reading the expression ─────────────────────────────────────────────────────────────────────

    private enum Facet { None, Environment, Scope, Target, Object }

    private static FathomQueryTerms Read(Expression body, ParameterExpression sample) => body switch
    {
        BinaryExpression { NodeType: ExpressionType.AndAlso } both
            => And(Read(both.Left, sample), Read(both.Right, sample)),
        BinaryExpression { NodeType: ExpressionType.OrElse } either
            => Or(Read(either.Left, sample), Read(either.Right, sample)),
        BinaryExpression { NodeType: ExpressionType.Equal } equal => Equality(equal, sample),
        MethodCallExpression call => Matching(call, sample) ?? StaticEquality(call, sample) ?? Membership(call, sample),
        _ => Anything,
    };

    private static FathomQueryTerms Equality(BinaryExpression equal, ParameterExpression sample)
    {
        if (Of(equal.Left, sample) is var left and not Facet.None && Value(equal.Right) is string right)
            return For(left, [right]);
        if (Of(equal.Right, sample) is var side and not Facet.None && Value(equal.Left) is string value)
            return For(side, [value]);
        return Anything;
    }

    /// <summary>
    /// <c>string.Equals(s.Target, "core-2", StringComparison.OrdinalIgnoreCase)</c> — the form a shell's <c>-eq</c> is written in,
    /// since the shell ignores case. A tier's names are admitted ignoring case whatever was said, which is never tighter
    /// than the predicate; an object name compared ignoring case is a pattern, since the corpus names it in one case.
    /// </summary>
    /// <returns><see langword="null"/> when this call is not that shape.</returns>
    private static FathomQueryTerms? StaticEquality(MethodCallExpression call, ParameterExpression sample)
    {
        if (call is not { Object: null, Method.Name: nameof(string.Equals) } || call.Method.DeclaringType != typeof(string)
            || call.Arguments is not [{ } first, { } second, ..]) return null;
        (Facet facet, string? text) = Of(first, sample) is var left and not Facet.None ? (left, Value(second) as string)
            : (Of(second, sample), Value(first) as string);
        if (facet == Facet.None || text is null) return Anything;

        StringComparison comparison = call.Arguments.Count > 2 && Value(call.Arguments[2]) is StringComparison said ? said : StringComparison.Ordinal;
        return facet == Facet.Object && comparison != StringComparison.Ordinal
            ? new FathomQueryTerms(null, null, null, null, name => string.Equals(name, text, comparison))
            : For(facet, [text]);
    }

    /// <summary><c>names.Contains(s.Target)</c> — the set form, which is how a fleet query names five devices.</summary>
    private static FathomQueryTerms Membership(MethodCallExpression call, ParameterExpression sample)
    {
        if (call.Method.Name != nameof(Enumerable.Contains)) return Anything;

        // Instance form is `source.Contains(item)`; the static form puts the source first. A field on the
        // receiving side means `s.Target.Contains("core")`, a substring test and not a set at all.
        (Expression? source, Expression? item) = call.Object is { } instance
            ? (instance, call.Arguments.Count == 1 ? call.Arguments[0] : null)
            : call.Arguments.Count == 2 ? (call.Arguments[0], call.Arguments[1]) : (null, null);

        if (source is null || item is null) return Anything;
        if (Of(item, sample) is var facet && facet == Facet.None) return Anything;
        if (Value(source) is not IEnumerable<string> names) return Anything;

        return For(facet, [.. names]);
    }

    /// <summary>
    /// A test on the object's name — <c>StartsWith</c>, <c>EndsWith</c>, <c>Contains</c>, <c>Equals</c> — with
    /// a constant to compare against. Recognised by shape rather than compiled, so the planner still needs no
    /// runtime code generation, and an unrecognised shape simply reads as "said nothing".
    /// </summary>
    /// <returns><see langword="null"/> when this call is not a name test, so the caller may try another reading.</returns>
    private static FathomQueryTerms? Matching(MethodCallExpression call, ParameterExpression sample)
    {
        if (call.Object is not { } named || Of(named, sample) != Facet.Object) return null;
        if (call.Arguments is not [{ } argument, ..] || Value(argument) is not string text) return null;

        // When the caller named no comparison, the plan must use the one the BCL overload itself would --
        // culture for StartsWith and EndsWith, ordinal for Contains and Equals. Substituting a stricter one
        // here would exclude a name the predicate keeps, and losing an answer is the one thing this reader
        // may never do.
        StringComparison? chosen = call.Arguments.Count > 1 ? Value(call.Arguments[1]) as StringComparison? : null;

        Func<string, bool>? matches = call.Method.Name switch
        {
            nameof(string.StartsWith) => name => name.StartsWith(text, chosen ?? StringComparison.CurrentCulture),
            nameof(string.EndsWith) => name => name.EndsWith(text, chosen ?? StringComparison.CurrentCulture),
            nameof(string.Contains) => name => name.Contains(text, chosen ?? StringComparison.Ordinal),
            nameof(string.Equals) => name => name.Equals(text, chosen ?? StringComparison.Ordinal),
            _ => null,
        };

        return matches is null ? null : new FathomQueryTerms(null, null, null, null, matches);
    }

    // A tier's names are matched ignoring case: a predicate that tells case apart is still applied to every sample, and
    // admitting a node it would refuse costs a read, where refusing one it would keep loses an answer.
    private static FathomQueryTerms For(Facet facet, ImmutableHashSet<string> names) => facet switch
    {
        Facet.Environment => new(names.WithComparer(StringComparer.OrdinalIgnoreCase), null, null, null),
        Facet.Scope => new(null, names.WithComparer(StringComparer.OrdinalIgnoreCase), null, null),
        Facet.Target => new(null, null, names.WithComparer(StringComparer.OrdinalIgnoreCase), null),
        Facet.Object => new(null, null, null, names),
        _ => Anything,
    };

    /// <summary>Which pushable field, if any, this side of a comparison reads.</summary>
    private static Facet Of(Expression side, ParameterExpression sample) => side switch
    {
        MemberExpression { Expression: ParameterExpression p } m when p == sample => m.Member.Name switch
        {
            nameof(SnmpVariableSample.Environment) => Facet.Environment,
            nameof(SnmpVariableSample.Scope) => Facet.Scope,
            nameof(SnmpVariableSample.Target) => Facet.Target,
            _ => Facet.None,
        },
        MemberExpression
        {
            Member.Name: nameof(SnmpObjectReference.Name),
            Expression: MemberExpression { Member.Name: nameof(SnmpVariableSample.Object), Expression: ParameterExpression p },
        } when p == sample => Facet.Object,
        _ => Facet.None,
    };

    /// <summary>
    /// The value of a side that does not read the sample — a literal, or a variable the lambda captured.
    /// </summary>
    /// <remarks>
    /// Read off the closure rather than compiled. <c>s.Target == name</c> puts <c>name</c> in the tree as a
    /// field of a compiler-generated object held in a <see cref="ConstantExpression"/>, so the value is
    /// already there to be fetched — and fetching it keeps this whole reader free of runtime code
    /// generation, which is what lets a node answer a query under Native AOT. Anything shaped otherwise
    /// reads as "said nothing", which only ever widens the fetch.
    /// </remarks>
    private static object? Value(Expression side) => side switch
    {
        ConstantExpression constant => constant.Value,

        // `names.Contains(s.Target)` over an array binds to MemoryExtensions in .NET 10, which reaches the
        // captured array through a conversion to ReadOnlySpan. The conversion is not the value; the thing
        // being converted is.
        UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } converted
            => Value(converted.Operand),
        MethodCallExpression { Object: null, Method.IsSpecialName: true, Arguments: [{ } only] } conversion
            when conversion.Method.Name is "op_Implicit" or "op_Explicit" => Value(only),

        // A static member has no instance to read it from, and null is the right receiver rather than a
        // reason to give up: `t.Target == Wellknown.Core` is a shape people write.
        MemberExpression { Expression: null, Member: var stat } => Fetch(stat, null),
        MemberExpression { Expression: { } inner, Member: var member } => Value(inner) is { } owner ? Fetch(member, owner) : null,
        _ => null,
    };

    /// <summary>One field or property, off an instance or off the type when there is none.</summary>
    /// <param name="member">The member the expression named.</param>
    /// <param name="owner">What to read it from; <see langword="null"/> for a static one.</param>
    private static object? Fetch(System.Reflection.MemberInfo member, object? owner) => member switch
    {
        System.Reflection.FieldInfo field => field.GetValue(owner),
        System.Reflection.PropertyInfo property => property.GetValue(owner),
        _ => null,
    };
}
