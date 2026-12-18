// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Anything that can be asked for values.</b> A channel, a variable branch, a target, a scope and the
/// whole environment answer this identically, so a caller never learns a second vocabulary descending the tree
/// and a decorator written for one level composes at any other.
/// </summary>
/// <remarks>
/// The return type is a stream at every level, including the bottom. That is deliberate: a read of forty
/// objects across six targets is samples arriving, not a list that must complete before the first one is
/// usable. Materialising is a choice the caller makes, never a fork in the type system.
/// </remarks>
public interface ISnmpQueryable
{
    /// <summary>Read the named objects from everything beneath this node.</summary>
    /// <param name="objects">What to read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default);

    /// <summary>Walk a subtree of everything beneath this node.</summary>
    /// <param name="root">The subtree to walk.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default);

    /// <summary>
    /// <b>Answer a query that has already been read.</b> The same read as <see cref="GetAsync"/>, except that
    /// the node is handed the query itself and may decline: a scope the query excludes yields nothing and
    /// sends nothing, so the predicate reaches the wire as a decision rather than arriving after it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Defaulted, so nothing had to change to gain it. A node that overrides it prunes; a node that does not —
    /// a channel, a decorator, a stand-in in a test — simply answers what the query asks for, which is
    /// correct and merely unpruned. That is the whole reason this is a default member and not a new
    /// interface: pruning is an optimisation, and an optimisation may never be a thing an implementer must
    /// remember to be correct.
    /// </para>
    /// <para>
    /// It does <b>not</b> filter. A node below a scope has not been stamped with its scope yet, so a
    /// predicate naming one is not yet true of a sample that will satisfy it; the query applies itself once,
    /// at the top, where provenance is complete.
    /// </para>
    /// </remarks>
    /// <param name="query">The query, already read for the terms it can push.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> QueryAsync(FathomQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Walks is { } branch
            ? WalkAsync(branch, cancellationToken)
            : GetAsync(query.Objects, cancellationToken);
    }
}

/// <summary>
/// <b>Anything that can be told to observe.</b> The plan travels <i>down</i>, each node applying its own
/// overrides on the way past; the monitor comes back <i>up</i>, merged. One interface, both directions.
/// </summary>
/// <remarks>
/// <para>
/// This is the exact symmetry of the query side: just as a container's stream <i>is</i> the merge of its
/// children's, a container's monitor <i>is</i> the merge of its children's monitors. Which is why fan-out is
/// never written — the depth you call at is the blast radius.
/// </para>
/// <para>
/// <b>A poller is a node capability, the same way merging is.</b> An environment can sweep, a scope can stagger
/// five hundred targets so they do not stampede, a target batches every due object into one PDU, a branch keeps
/// its own cadence. A node that schedules nothing simply delegates, precedence decides whose cadence wins, and
/// there is no scheduler outside the tree.
/// </para>
/// </remarks>
public interface IFathomPollable
{
    /// <summary>Begin observing <paramref name="plan"/> across everything beneath this node.</summary>
    /// <param name="plan">What to poll, and how often — refined by each node it passes through.</param>
    /// <returns>The merged monitor for this node's subtree.</returns>
    FathomMonitor Observe(FathomPollPlan plan);
}

/// <summary>
/// A node in the tree: a container that answers both directions. Environment, scope, target, variable branch
/// and channel are all this — the tier is the only thing that differs.
/// </summary>
public interface IFathomNode : ISnmpQueryable, IFathomPollable, IAsyncDisposable
{
    /// <summary>What this node contains. A leaf contains nothing and does the work itself.</summary>
    IReadOnlyList<IFathomNode> Children { get; }

    /// <summary>
    /// This node's own contribution to a plan passing through it — <see langword="null"/> where it has
    /// nothing to say, which is how a level that configures nothing costs nothing.
    /// </summary>
    FathomPollOverrides? PollOverrides { get; }

    /// <summary>
    /// This node's slice of the configuration, live: the section it was composed from, read as any configuration
    /// is (<c>node.Configuration["Interval"]</c>), typed on demand (<c>Get&lt;SnmpTargetOptions&gt;()</c>), and
    /// carrying the configuration's reload token. A node built in code has an empty one.
    /// </summary>
    Microsoft.Extensions.Configuration.IConfiguration Configuration { get; }
}

/// <summary>
/// <b>A scope: a place in the tree you can navigate.</b> The structural contract, beside the behavioural
/// pair: what holds targets and scopes, indexed by name, narrowed by <see cref="Where"/> to another scope,
/// enumerated as its targets. A data aggregator that flattens the tree depends on this and never on a class,
/// so a test can stand in a tree of its own and a decorator can keep the surface it wraps.
/// </summary>
/// <remarks>
/// Behaviour and structure are two contracts on purpose. <see cref="IFathomNode"/> is what every node does —
/// read, walk, observe — and is all the polling path ever sees. This is what a scope <i>is</i>, which a
/// caller navigating needs and a leaf never has. A decorator of one tier implements that tier, so wrapping the
/// environment does not cost it its scopes.
/// </remarks>
public interface IFathomScope : IFathomNode, IReadOnlyList<IFathomTargetNode>
{
    /// <summary>What an operator calls it.</summary>
    string Name { get; }

    /// <summary>Every target beneath this scope, however deep, in tree order — and by name: <c>Targets["core-1"]</c>.</summary>
    FathomTargetCollection Targets { get; }

    /// <summary>The scopes directly beneath this one, by name.</summary>
    FathomScopeCollection Scopes { get; }

    /// <summary>The target of that name, at any depth.</summary>
    /// <param name="name">The target's name.</param>
    /// <exception cref="KeyNotFoundException">No target beneath this scope has that name.</exception>
    IFathomTargetNode this[string name] { get; }

    /// <summary>The target of that name, at any depth, if there is one.</summary>
    /// <param name="name">The target's name.</param>
    /// <param name="node">The target.</param>
    bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomTargetNode? node);

    /// <summary>The scope narrowed to the targets the predicate keeps, with the shape and the words above them intact.</summary>
    /// <param name="predicate">Which targets stay.</param>
    IFathomScope Where(Func<SnmpTarget, bool> predicate);
}

/// <summary>
/// <b>A target: the node for one device.</b> A scope of one — its branches beneath it, its own word on a
/// plan — plus the target it reaches.
/// </summary>
public interface IFathomTargetNode : IFathomScope
{
    /// <summary>Where and how to reach the device.</summary>
    SnmpTarget Target { get; }

    /// <summary>
    /// The branches this target watches, in OID order, indexed by name, by OID, or by any object one of them
    /// covers — <c>core["core-1"].Variables["ifInOctets.1"]</c> is the <c>ifTable</c> branch, and observing
    /// it polls that branch alone.
    /// </summary>
    SnmpVariableScopeCollection Variables { get; }

    /// <summary>
    /// What this device polls of its own accord: its variables — declared on the path above it and on its own row, or
    /// appended by a policy — each object once, at the nearest variable's cadence. What the data plane polls here.
    /// Decided when the tree was composed, and while an observed policy holds.
    /// </summary>
    IReadOnlyList<FathomPull> Pulls { get; }

    /// <summary>The cadence the policies in force here enforce, over a watch's own and the tree's; <see langword="null"/> for none.</summary>
    FathomPollOverrides? Enforced { get; }

    /// <summary>
    /// <b>What is in force here, and where each came from</b>: the variables it pulls and the policies applied or armed,
    /// outermost first, each with the level that assigned it — decided when the tree was composed.
    /// </summary>
    IReadOnlyList<FathomInForce> InForce { get; }
}

/// <summary>
/// <b>A variable branch: the leaf of the tree.</b> An OID prefix on one target, its own word on a plan, and
/// nothing beneath it. The same verbs as every node above — asked for objects it answers with one GET of
/// exactly those, walked it walks its prefix, observed alone it polls itself — so a caller who navigates all
/// the way down triggers the smallest exchange the protocol has, through the same pipeline.
/// </summary>
public interface ISnmpVariableScope : IFathomNode
{
    /// <summary>The prefix this branch covers.</summary>
    SnmpObjectReference Branch { get; }

    /// <summary>The plan as this branch will poll it: its word applied, and only the objects under its prefix kept.</summary>
    /// <param name="plan">The plan as it arrived.</param>
    FathomPollPlan Refine(FathomPollPlan plan);
}

/// <summary>
/// <b>The environment: the top of the tree.</b> What a configuration describes and what DI hands out — every
/// scope and target an operator watches, with the environment-wide defaults every plan starts from and the names
/// it can be asked in.
/// </summary>
public interface IFathomEnvironment : IFathomScope
{
    /// <summary>The names the environment can be asked in.</summary>
    SnmpMib Mib { get; }

    /// <summary>The site called <paramref name="name"/> — the path's second step; a target is <c>Targets[name]</c>.</summary>
    /// <param name="name">The site's name.</param>
    /// <exception cref="KeyNotFoundException">No site in this environment has that name.</exception>
    new IFathomScope this[string name] { get; }

    /// <summary>The site called <paramref name="name"/>, if this environment has one.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="site">What was found.</param>
    bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomScope? site);
}

/// <summary>
/// <b>Anything a stream of samples can be pushed into.</b> The mirror of <see cref="IFathomPollable"/>: a
/// pollable yields a stream, a sink takes one. A store keeps what it is given; a twin keeps the latest of
/// each object and answers as a device would. Feeding a sink a whole stream is
/// <see cref="FathomSinks.WriteAsync(IFathomSampleSink, IAsyncEnumerable{SnmpVariableSample}, CancellationToken)"/>.
/// </summary>
public interface IFathomSampleSink
{
    /// <summary>Take one sample.</summary>
    /// <param name="sample">The sample.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default);
}
