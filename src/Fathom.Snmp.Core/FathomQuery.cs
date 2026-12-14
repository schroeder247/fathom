// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Dynamic.Core;
using System.Linq.Expressions;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A query that is read before it is run.</b> A predicate written against the whole environment names the
/// three things SNMP can actually be told — which scope, which device, which object — so the query is
/// inspected on the way down and an excluded subtree is never asked at all.
/// </summary>
/// <remarks>
/// <para>
/// <c>await foreach (var s in env.Where(s =&gt; s.Scope == "hq" &amp;&amp; s.Object.Name == "sysDescr"))</c>
/// </para>
/// <para>
/// <b>Why this exists.</b> <c>GetAsync(objects).Where(predicate)</c> is correct and was always available, but
/// the predicate arrives after the reads have been decided: <c>Scope == "hq"</c> still opened a socket to
/// every device in every other scope and threw the answers away. The predicate has to travel <i>with</i> the
/// ask, not after it.
/// </para>
/// <para>
/// <b>Pruning is a node saying no, never a parent choosing.</b> Each node asks the query whether it is
/// admitted and yields nothing if it is not. A container still does the one thing it does — refine, delegate,
/// stamp — and no level reasons about its children, which is the containment rule this tree is built on.
/// </para>
/// <para>
/// <b>What is pushed and what is not.</b> Equality and set membership on <c>Environment</c>, <c>Scope</c>,
/// <c>Target</c> and <c>Object.Name</c> prune. Everything else — a comparison on <c>Value</c>, a substring
/// test, a term relating two fields — cannot be expressed in a PDU and stays a filter. That split is not
/// hidden: the whole predicate is applied once at the top after provenance is stamped, so pruning can only
/// ever make the query cheaper and never change what it returns.
/// </para>
/// <para>
/// <b>It refuses rather than degrades.</b> A query that narrows no object would read every object on every
/// admitted device. EF Core 2.x fell back to client evaluation in the same situation and made it a breaking
/// change to throw in 3.0; the lesson is taken here rather than relearned. Name an object, name a branch with
/// <see cref="Walk(SnmpObjectReference)"/>, or say <see cref="Walk()"/> and mean it.
/// </para>
/// </remarks>
public sealed class FathomQuery : IAsyncEnumerable<SnmpVariableSample>
{
    private readonly ISnmpQueryable _root;
    private readonly Expression<Func<SnmpVariableSample, bool>>? _where;
    private readonly ImmutableArray<SnmpObjectReference> _objects;
    private readonly SnmpObjectReference? _walk;
    private readonly FathomQueryTerms _terms;
    private readonly IReadOnlyList<SnmpObjectReference> _asked;
    private readonly Func<SnmpVariableSample, bool>? _filter;
    private readonly CancellationToken _cancellation;
    private readonly bool _whole;
    private IReadOnlyList<SnmpObjectReference>? _shipped;

    private FathomQuery(
        ISnmpQueryable root,
        Expression<Func<SnmpVariableSample, bool>>? where,
        Func<SnmpVariableSample, bool>? filter,
        ImmutableArray<SnmpObjectReference> objects,
        SnmpObjectReference? walk,
        IReadOnlyList<SnmpObjectReference>? asked = null,
        FathomQueryTerms? terms = null,
        bool whole = false,
        CancellationToken cancellation = default)
    {
        _root = root;
        _cancellation = cancellation;
        _whole = whole;
        _where = where;
        _filter = filter;
        _objects = objects;
        _walk = walk;
        // Carried when a derivation already has them. Every level of the tree that holds a corpus calls
        // Resolve, and reading them afresh each time walked the same expression once per level for an answer
        // that cannot change.
        _terms = terms ?? (where is null ? FathomQueryTerms.Anything : FathomQueryTerms.Read(where));

        // The objects the predicate named and the objects the caller named are one list: `Object.Name ==
        // "sysDescr"` and `.Get(Mib.SysDescr)` are the same request written two ways.
        _asked = asked ?? (_terms.Objects is not { } named
            ? objects
            : [.. objects, .. named.Except(objects.Select(o => o.Name)).Select(static n => new SnmpObjectReference(n))]);
    }

    /// <summary>Begin a query over everything beneath <paramref name="root"/>.</summary>
    /// <param name="root">The node to read — a channel, a target, a scope, the environment.</param>
    public static FathomQuery Over(ISnmpQueryable root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new FathomQuery(root, null, null, [], null);
    }

    /// <summary>Narrow the query. Terms SNMP can express prune the tree; the rest filter what comes back.</summary>
    /// <param name="predicate">The filter, e.g. <c>s =&gt; s.Scope == "hq" &amp;&amp; s.Value.AsInt64() &gt; 1000</c>.</param>
    /// <remarks>
    /// The predicate is compiled here rather than when the query runs, so that running one — which is what a
    /// node beneath does — asks nothing of the runtime that Native AOT cannot give it. The cost of the text
    /// and lambda forms lands where the caller writes them, and nowhere else.
    /// </remarks>
    [RequiresDynamicCode("Compiling a predicate generates code at run time. Use GetAsync(objects) with a lambda filter instead.")]
    public FathomQuery Where(Expression<Func<SnmpVariableSample, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        Expression<Func<SnmpVariableSample, bool>> both = _where is null ? predicate : Both(_where, predicate);
        // Terms are NOT carried: the predicate changed, so what it says about the tree changes with it.
        return new FathomQuery(_root, both, FathomPredicates.Compile(both), _objects, _walk, null, null, _whole, _cancellation);   // a failure is judged by what it can see
    }

    /// <summary>
    /// The same, written as text — what a command line or a shell has, since neither has a compiler. It
    /// parses to the identical expression, so it prunes identically.
    /// </summary>
    /// <param name="predicate">The filter, e.g. <c>Scope == "hq" &amp;&amp; Object.Name == "sysDescr"</c>. Empty narrows nothing.</param>
    /// <exception cref="ArgumentException">The text is not a predicate over a sample; the message says where it went wrong.</exception>
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses. Write the predicate as a lambda instead.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name. Write the predicate as a lambda instead.")]
    public FathomQuery Where(string predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return string.IsNullOrWhiteSpace(predicate) ? this : Where(FathomPredicates.Parse(predicate));
    }

    /// <summary>Read these objects, named by a compiled MIB, an OID or a name.</summary>
    /// <param name="objects">What to read.</param>
    public FathomQuery Get(params ReadOnlySpan<SnmpObjectReference> objects)
        => new(_root, _where, _filter, _objects.AddRange(objects), _walk, null, _terms, _whole, _cancellation);

    /// <summary>Walk a branch instead of naming objects — the ordinary way to ask for a table.</summary>
    /// <param name="root">The subtree to walk.</param>
    public FathomQuery Walk(SnmpObjectReference root) => new(_root, _where, _filter, _objects, root, null, _terms, _whole, _cancellation);

    /// <summary>
    /// Walk everything each admitted device implements. Spelled out because it is the one shape that reads
    /// like a small query and is not one.
    /// </summary>
    public FathomQuery Walk() => Walk(new SnmpObjectReference(Oid.Parse("1.3")));

    /// <summary>
    /// This query, cancelled by <paramref name="cancellationToken"/> as well as by whatever cancels the
    /// enumeration. Here so the verbs that always took a token keep taking one, rather than a caller having
    /// to learn a different way to cancel the moment they write a predicate.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public FathomQuery WithCancellation(CancellationToken cancellationToken)
        => new(_root, _where, _filter, _objects, _walk, _asked, _terms, _whole, cancellationToken);

    /// <summary>
    /// <b>The tree's own question</b>, asked of each device whole: a target reads it from the device whatever branches its
    /// configuration reads it for (its <c>Variables</c>), which say what a device is read and polled for, not what the
    /// SDK may ask it in order to know what it is and who is beside it -- identify, its neighbours, its routing, an
    /// exploration. A channel, which has no branches, reads it as any query.
    /// </summary>
    internal FathomQuery OfWholeDevices() => new(_root, _where, _filter, _objects, _walk, _asked, _terms, whole: true, _cancellation);

    /// <summary>Whether this is the tree's own question, asked of each device whole (<see cref="OfWholeDevices"/>).</summary>
    internal bool Whole => _whole;

    /// <summary>Whether a node of this name at this tier can contribute a sample the query would keep.</summary>
    /// <param name="node">The node's name.</param>
    /// <param name="tier">Which provenance field that node stamps.</param>
    public bool Admits(string node, FathomTier tier) => _terms.Admits(node, tier);

    /// <summary>The objects to ask for, when the query names any.</summary>
    /// <remarks>
    /// A name test that no node in the tree carried a corpus to answer falls back to the shipped one here, so
    /// <c>Object.Name.StartsWith("if")</c> means the same thing against a tree built in code as against one
    /// composed from a configuration. A node with its own corpus has already expanded the test by the time this is
    /// read, and answers from that instead — a vendor module loaded at a scope is not lost to the fallback.
    /// </remarks>
    public IReadOnlyList<SnmpObjectReference> Objects
        => _asked.Count > 0 || _walk is not null || _terms.Objects is not null || _terms.ObjectPattern is null
            ? _asked
            : _shipped ??= Expand(SnmpMib.Default);

    /// <summary>The branch to walk, when the query walks rather than names.</summary>
    public SnmpObjectReference? Walks => _walk;

    /// <summary>
    /// This query with its objects resolved in <paramref name="mib"/> — what a node holding a corpus does on
    /// the way past, exactly as it already does for <c>GetAsync</c>, so a query may name objects in words at
    /// whatever depth the caller entered the tree at.
    /// </summary>
    /// <param name="mib">The names this level can be asked in.</param>
    public FathomQuery Resolve(SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(mib);
        return new FathomQuery(
            _root, _where, _filter, _objects,
            _walk is { } branch ? mib.Resolve(branch) : (SnmpObjectReference?)null,
            mib.Resolve(Expand(mib)),
            _terms,
            _whole,
            _cancellation);
    }

    /// <summary>
    /// The objects a name test matches, taken from the corpus rather than from a device. Every object a
    /// module defines is already known here, so <c>Object.Name.StartsWith("if")</c> is answered locally and
    /// the read that follows is a GET of a known list — not a walk, and not a filter over everything.
    /// </summary>
    /// <remarks>
    /// Only the kinds that have a value on the wire (RFC 2578 §7.1.12) and are not <c>not-accessible</c> are
    /// asked for: a table, a row and an index column have no instance to read, and asking for one would
    /// invite the exception varbind that says so.
    /// </remarks>
    private IReadOnlyList<SnmpObjectReference> Expand(SnmpMib mib)
    {
        if (_asked.Count > 0 || _walk is not null || _terms.ObjectPattern is not { } matches) return _asked;

        SnmpObjectReference[] matched =
        [
            .. mib
                .Where(node => node.Kind is MibNodeKind.Scalar or MibNodeKind.Column
                    && node.Access is not (SmiAccess.NotAccessible or SmiAccess.AccessibleForNotify)
                    && matches(node.Name))
                .Select(static node => (SnmpObjectReference)node),
        ];

        // The same rule the empty query answers to, applied where it was escaping. A name test satisfies
        // "narrow something" by being present, but `Object.Name.Contains("i")` matches most of the corpus --
        // so the test passed and the read was fleet-wide anyway. What matters is the size of the list, not
        // whether a test produced it.
        return matched.Length <= Most
            ? matched
            : throw new InvalidOperationException(
                $"This query's name test matches {matched.Length} objects, which would be {matched.Length} readings from every device it admits. "
                + $"Narrow the test, name the objects with .Get(...), or walk the branch you mean with .Walk(root).");
    }

    /// <summary>
    /// The most objects a name test may expand to before the caller has to say what they meant. Generous
    /// enough that every reasonable prefix fits — a whole conceptual table is a few dozen columns — and small
    /// enough that a test matching half a corpus is caught before it reaches a device.
    /// </summary>
    private const int Most = 256;

    /// <inheritdoc/>
    public IAsyncEnumerator<SnmpVariableSample> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        if (_walk is null && _asked.Count == 0 && _terms.ObjectPattern is null)
        {
            throw new InvalidOperationException(
                "This query narrows no object, so running it would read every object on every device it admits. " +
                "Name one (Object.Name == \"sysDescr\", or .Get(...)), walk a branch (.Walk(IfMib.IfTable)), " +
                "or say .Walk() if reading everything is genuinely what you meant.");
        }

        return RunAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
    }

    private async IAsyncEnumerable<SnmpVariableSample> RunAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Two ways in, one token out: the one the verb was given and the one the enumeration carries.
        using CancellationTokenSource stop =
            CancellationTokenSource.CreateLinkedTokenSource(_cancellation, cancellationToken);

        // Before the tree is touched at all. Asking each child for its stream is eager even though reading
        // one is not, so a query cancelled before it ran would otherwise still have walked the tree building
        // work for nobody.
        stop.Token.ThrowIfCancellationRequested();

        IAsyncEnumerable<SnmpVariableSample> answered = _root.QueryAsync(this, stop.Token);

        // Filtered once, here, and never on the way down: a node below the scope has not been stamped with
        // its scope yet, so `Scope == "hq"` is not yet true of a sample that will satisfy it.
        await foreach (SnmpVariableSample sample in
            (_filter is null ? answered : answered.Where(_filter)).WithCancellation(stop.Token).ConfigureAwait(false))
        {
            yield return sample;
        }
    }

    private static Expression<Func<SnmpVariableSample, bool>> Both(
        Expression<Func<SnmpVariableSample, bool>> first,
        Expression<Func<SnmpVariableSample, bool>> second)
        => Expression.Lambda<Func<SnmpVariableSample, bool>>(
            Expression.AndAlso(first.Body, new Rebind(second.Parameters[0], first.Parameters[0]).Visit(second.Body)),
            first.Parameters[0]);

    /// <summary>Two lambdas ANDed together have two parameters; this makes them one.</summary>
    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}

/// <summary>
/// <b>Where a query starts.</b> One verb on the thing every tier already implements, so the same sentence
/// begins at a channel, a target, a scope or the whole environment — the depth you call at is the scope.
/// </summary>
/// <remarks>
/// A distinct verb rather than an extension called <c>Where</c>, because <see cref="IFathomScope"/> already has
/// a <c>Where</c> that narrows a scope to a scope. Two things called <c>Where</c> on one receiver, differing
/// only in what the lambda's parameter turns out to be, is the kind of overload that reads fine and resolves
/// surprisingly.
/// </remarks>
public static class SnmpQueryables
{
    /// <summary>Begin a query over everything beneath this node.</summary>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    public static FathomQuery Query(this ISnmpQueryable source) => FathomQuery.Over(source);

    /// <summary>
    /// <b>Read whatever a predicate describes.</b> The same verb every tier already answers, given a
    /// sentence instead of a list: which scope, which device, which object, and any condition on the value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>await foreach (var s in env.GetAsync(s =&gt; s.Scope == "hq" &amp;&amp; s.Object.Name.StartsWith("ifIn")))</c>
    /// </para>
    /// <para>
    /// An overload rather than a second vocabulary. A caller who has a list keeps passing a list; a caller
    /// who has a description passes that, and neither has to know the other exists. What comes back is a
    /// stream of samples either way, so everything downstream — a projection, a table, a sink, a watch —
    /// cannot tell which was written.
    /// </para>
    /// </remarks>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    /// <param name="predicate">What to read and from where.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="InvalidOperationException">The predicate narrows no object; the message says what to write.</exception>
    [RequiresDynamicCode("Compiling a predicate generates code at run time. Use GetAsync(objects) with a lambda filter instead.")]
    public static FathomQuery GetAsync(
        this ISnmpQueryable source,
        Expression<Func<SnmpVariableSample, bool>> predicate,
        CancellationToken cancellationToken = default)
        => FathomQuery.Over(source).Where(predicate).WithCancellation(cancellationToken);

    /// <summary>Read named objects, from wherever a predicate admits — the two halves said separately.</summary>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    /// <param name="objects">What to read.</param>
    /// <param name="predicate">Where to read it, and any condition on what comes back.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    [RequiresDynamicCode("Compiling a predicate generates code at run time. Use GetAsync(objects) with a lambda filter instead.")]
    public static FathomQuery GetAsync(
        this ISnmpQueryable source,
        IReadOnlyList<SnmpObjectReference> objects,
        Expression<Func<SnmpVariableSample, bool>> predicate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return FathomQuery.Over(source).Where(predicate).Get([.. objects]).WithCancellation(cancellationToken);
    }

    /// <summary>Walk a branch, from wherever a predicate admits.</summary>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    /// <param name="root">The subtree to walk.</param>
    /// <param name="predicate">Where to walk it, and any condition on what comes back.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    [RequiresDynamicCode("Compiling a predicate generates code at run time. Use WalkAsync(root) with a lambda filter instead.")]
    public static FathomQuery WalkAsync(
        this ISnmpQueryable source,
        SnmpObjectReference root,
        Expression<Func<SnmpVariableSample, bool>> predicate,
        CancellationToken cancellationToken = default)
        => FathomQuery.Over(source).Where(predicate).Walk(root).WithCancellation(cancellationToken);

    /// <summary>Begin a query and narrow it in one step.</summary>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    /// <param name="predicate">The filter, e.g. <c>s =&gt; s.Scope == "hq" &amp;&amp; s.Object.Name == "sysDescr"</c>.</param>
    [RequiresDynamicCode("Compiling a predicate generates code at run time. Use GetAsync(objects) with a lambda filter instead.")]
    public static FathomQuery Query(this ISnmpQueryable source, Expression<Func<SnmpVariableSample, bool>> predicate)
        => FathomQuery.Over(source).Where(predicate);

    /// <summary>Begin a query and narrow it with text — what a command line and a shell have.</summary>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    /// <param name="predicate">The filter, e.g. <c>Scope == "hq" &amp;&amp; Object.Name == "sysDescr"</c>.</param>
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses. Write the predicate as a lambda instead.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name. Write the predicate as a lambda instead.")]
    public static FathomQuery Query(this ISnmpQueryable source, string predicate)
        => FathomQuery.Over(source).Where(predicate);
}
