// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Frozen;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>A scope is the set of targets beneath it, and it says so in the type.</b> It enumerates them, indexes
/// them by the name an operator knows them by, and narrows with <see cref="Where(Func{Snmp.SnmpTarget, bool})"/> — which returns another
/// scope, so every verb survives the narrowing.
/// </summary>
/// <remarks>
/// <para>
/// This is the Collection Audit applied to the composite: a type that conceptually <i>is</i> a set of things
/// implements the native collection interface for that shape, indexes by its natural key, and preserves its
/// type when narrowed. Without it a caller can reach a target's values but not the target, and every
/// operation on "some of the environment" has to be written again for the subset.
/// </para>
/// <para>
/// <b><c>Where</c> prunes; it does not flatten.</b> Narrowing keeps the shape of the tree it narrowed —
/// branches with no surviving target drop out, the rest keep their names and their overrides. Flattening the
/// matches into one bag would be simpler and would lose two real things: the scope stamp a sample collects on
/// the way up, and the policy the intermediate levels declared.
/// </para>
/// <para>
/// The nodes themselves are <b>shared</b>, never rebuilt. A narrowed scope points at the very same target
/// nodes, so it is the same channel and the same conversation with the agent — narrowing an environment must not
/// double its poll rate.
/// </para>
/// </remarks>
public class SnmpScope : SnmpContainer, ISnmpScope
{
    private Lazy<SnmpTargetNode[]> _targets;
    private Lazy<SnmpScopeCollection> _scopes;
    // A view over nodes that were already there owns none of them. Disposing the narrowed scope Where() hands
    // back must not close the channels of the targets it merely points at -- they are the tree's.
    private readonly bool _owns = true;

    /// <summary>Create a scope.</summary>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="children">The scopes and targets it holds.</param>
    /// <param name="tier">Which provenance field it stamps.</param>
    /// <param name="overrides">Its word on a plan passing through, or <see langword="null"/> for none.</param>
    /// <param name="mib">The names it can be asked in.</param>
    /// <param name="configuration">The section of the configuration this node was composed from, live; empty when built in code.</param>
    public SnmpScope(
        string name,
        IReadOnlyList<ISnmpNode> children,
        SnmpTier tier = SnmpTier.Scope,
        SnmpPollOverrides? overrides = null,
        SnmpMib? mib = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
        : this(name, children, tier, overrides, mib, configuration, owns: true)
    {
    }

    private SnmpScope(
        string name,
        IReadOnlyList<ISnmpNode> children,
        SnmpTier tier,
        SnmpPollOverrides? overrides,
        SnmpMib? mib,
        Microsoft.Extensions.Configuration.IConfiguration? configuration,
        bool owns)
        : base(name, children, tier, overrides, mib, configuration)
    {
        _owns = owns;
        // Walked once and kept: the shape of a built tree does not change, and a scope is enumerated far
        // more often than it is built.
        _targets = new Lazy<SnmpTargetNode[]>(() => [.. Descend(this)]);
        // A target node is a scope of one, but not one of the Scopes: an operator asking for the scopes
        // beneath a region means the racks, not the devices standing loose beside them.
        _scopes = new Lazy<SnmpScopeCollection>(() => new SnmpScopeCollection(Children.OfType<ISnmpScope>().Where(child => child is not ISnmpTargetNode)));
    }

    /// <summary>Every target node beneath this scope, however deep, in tree order.</summary>
    internal SnmpTargetNode[] TargetNodes => _targets.Value;

    // Walked again the next time it is asked: the shape changed.
    private protected override void OnReplaced()
    {
        _targets = new Lazy<SnmpTargetNode[]>(() => [.. Descend(this)]);
        _scopes = new Lazy<SnmpScopeCollection>(() => new SnmpScopeCollection(Children.OfType<ISnmpScope>().Where(child => child is not ISnmpTargetNode)));
    }

    /// <summary>A named scope.</summary>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="children">What it holds.</param>
    /// <param name="overrides">Its word on a plan passing through.</param>
    /// <param name="mib">The names it can be asked in.</param>
    /// <param name="configuration">The section of the configuration this node was composed from, live; empty when built in code.</param>
    public static SnmpScope Of(
        string name,
        IReadOnlyList<ISnmpNode> children,
        SnmpPollOverrides? overrides = null,
        SnmpMib? mib = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
        => new(name, children, SnmpTier.Scope, overrides, mib, configuration);

    /// <summary>Every target beneath this scope, however deep, in tree order — and by name: <c>Targets["core-1"]</c>.</summary>
    public SnmpTargetCollection Targets => new(_targets.Value, Name);

    /// <summary>The scopes directly beneath this one, by name.</summary>
    public SnmpScopeCollection Scopes => _scopes.Value;

    /// <summary>How many targets are beneath this scope.</summary>
    public int Count => _targets.Value.Length;

    /// <summary>The target node at <paramref name="index"/>, in tree order.</summary>
    /// <param name="index">The position.</param>
    public ISnmpTargetNode this[int index] => _targets.Value[index];

    /// <summary>
    /// The target an operator calls <paramref name="name"/>. Throws when nothing does, with
    /// <see cref="TryGet"/> as the soft path — the BCL's indexer contract.
    /// </summary>
    /// <param name="name">The target's name.</param>
    public ISnmpTargetNode this[string name] =>
        TryGet(name, out ISnmpTargetNode? node)
            ? node
            : throw new KeyNotFoundException($"no target named '{name}' beneath '{Name}'");

    /// <summary>The target an operator calls <paramref name="name"/>, if there is one.</summary>
    /// <param name="name">The target's name.</param>
    /// <param name="node">What was found.</param>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ISnmpTargetNode? node)
    {
        node = _targets.Value.FirstOrDefault(
            candidate => string.Equals(candidate.Target.Name, name, StringComparison.OrdinalIgnoreCase));

        return node is not null;
    }

    /// <summary>
    /// The scope of the targets matching <paramref name="predicate"/> — a scope, so every verb still applies
    /// and it narrows again.
    /// </summary>
    /// <remarks>
    /// LINQ's word, because this narrows a <i>set</i> and any predicate yields a valid set. Narrowing the OID
    /// tree is a different geometry and keeps its own verb, <c>Subtree</c>: an arbitrary filter over a tree
    /// has no single root and no contiguity, so a <c>Where</c> that returned a subtree would be lying.
    /// </remarks>
    /// <param name="predicate">What to keep.</param>
    public ISnmpScope Where(Func<SnmpTarget, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Prune(this, predicate) switch
        {
            // A target narrowed to itself is still a view: handing back the node would hand the caller the owner of
            // its channel. The view stamps nothing and refines nothing of its own; the node beneath does both.
            SnmpTargetNode target => new SnmpScope(Name, [target], SnmpTier.None, null, Mib, null, owns: false),
            SnmpScope view => view,
            _ => new SnmpScope(Name, [], Tier, PollOverrides, Mib, null, owns: false),
        };
    }

    /// <summary>
    /// The same tree with the targets that do not match removed, and the branches that are left empty with
    /// them. Returns <see langword="null"/> when nothing beneath survives. What comes back is a view: it
    /// points at the nodes that were already there and owns none of them.
    /// </summary>
    private static ISnmpNode? Prune(ISnmpNode node, Func<SnmpTarget, bool> predicate) => node switch
    {
        SnmpTargetNode target => predicate(target.Target) ? target : null,

        SnmpScope scope =>
            scope.Children.Select(child => Prune(child, predicate)).OfType<ISnmpNode>().ToArray() is
            { Length: > 0 } kept
                ? new SnmpScope(scope.Name, kept, scope.Tier, scope.PollOverrides, scope.Mib, null, owns: false)
                : null,

        _ => node,
    };

    /// <inheritdoc/>
    /// <remarks>A view disposes nothing: the nodes it narrows to are the tree's, and the tree disposes them.</remarks>
    public override ValueTask DisposeAsync()
    {
        if (!_owns)
        {
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }

        return base.DisposeAsync();
    }

    /// <summary>Every target node beneath <paramref name="node"/>, depth first.</summary>
    private static IEnumerable<SnmpTargetNode> Descend(ISnmpNode node)
    {
        foreach (ISnmpNode child in node.Children)
        {
            if (child is SnmpTargetNode target) yield return target;
            else foreach (SnmpTargetNode deeper in Descend(child)) yield return deeper;
        }
    }

    /// <inheritdoc/>
    public IEnumerator<ISnmpTargetNode> GetEnumerator() => ((IEnumerable<ISnmpTargetNode>)_targets.Value).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// One target, as a node. It is the tier that stamps a sample with the device it came from, and the tier
/// that owns the one channel its variables share — which is what lets a target's branches batch into one
/// PDU rather than one datagram each.
/// </summary>
/// <remarks>
/// <b>It owns the channel it is handed.</b> Disposing the node disposes its branches, which leave the shared
/// channel alone, and then the channel, once. A node the configuration composed (<see cref="SnmpEnvironments"/>)
/// belongs to the root instead: the root closes the node's channel when reconciliation drops the node and when the
/// root itself is disposed, so a caller holding a node the tree handed out — <c>Targets["core-1"]</c>, or a
/// container scope that resolved it by name and disposes what it resolved — cannot close a wire the tree still
/// polls over. A <see cref="SnmpScope.Where(Func{SnmpTarget, bool})"/> over a node is a view and owns nothing.
/// </remarks>
public sealed class SnmpTargetNode : SnmpScope, ISnmpTargetNode
{
    /// <summary>The whole subtree, when a target names no variables.</summary>
    // The whole tree is iso (1): a branch of 1.3 (iso.org) would leave out iso.std (1.0), where LLDP-MIB lives.
    private static readonly SnmpObjectReference Everything = new(Oid.Parse("1"));

    /// <summary>Create a target node.</summary>
    /// <param name="target">Which device.</param>
    /// <param name="channel">How to reach it.</param>
    /// <param name="variables">The branches to watch; the whole tree if none are named.</param>
    /// <param name="overrides">Its word on a plan passing through.</param>
    /// <param name="clock">The clock this target polls by; the system clock by default.</param>
    /// <param name="mib">The names it can be asked in.</param>
    /// <param name="loggers">Where the node logs its polls and rules, under its path; silent when <see langword="null"/>.</param>
    /// <param name="path">Where the node is in the tree, dotted, naming its categories; the target's name when <see langword="null"/>.</param>
    /// <param name="configuration">The section of the configuration this node was composed from, live; empty when built in code.</param>
    /// <param name="metrics">Where this node's polls measure themselves; nothing when the host has no meter.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the branch becomes a child of this node, which disposes its children")]
    public SnmpTargetNode(
        SnmpTarget target,
        ISnmpQueryable channel,
        IReadOnlyList<ISnmpNode>? variables = null,
        SnmpPollOverrides? overrides = null,
        TimeProvider? clock = null,
        SnmpMib? mib = null,
        ILoggerFactory? loggers = null,
        string? path = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null,
        SnmpMetrics? metrics = null)
        : base(
            (target ?? throw new ArgumentNullException(nameof(target))).Name,
            variables is { Count: > 0 } declared
                ? declared
                // Naming no variables means the whole tree. A target with no children would be one that can
                // never answer -- a dead node produced silently by a file that looks complete.
                : [new SnmpVariableScope(Everything, channel, null, clock, mib)],
            SnmpTier.Target,
            overrides,
            mib,
            configuration)
    {
        Target = target;
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        Wire = channel as ISnmpChannel;
        _clock = clock ?? TimeProvider.System;
        _variables = new Lazy<SnmpVariableScopeCollection>(() => new SnmpVariableScopeCollection(Children.OfType<ISnmpVariableScope>(), Mib));
        // Its loggers are named by where it is in the tree, so a policy at any level above reaches it by prefix.
        string where = path ?? target.Name;
        Path = where;
        _polls = loggers?.CreateLogger(SnmpLogKind.Category(SnmpLogKind.Polls, where));
        _metrics = metrics;
    }

    /// <summary>Where this node is in the tree: <c>environment.scope.target</c>.</summary>
    public string Path { get; }

    /// <summary>
    /// The channel beneath whatever the node reads through (the tree logs its reads), when it is one: what a module
    /// client minted from this node borrows (<see cref="MibClients.GetClient{TClient}(ISnmpTargetNode)"/>).
    /// </summary>
    internal ISnmpChannel? Wire { get; init; }

    private readonly SnmpMetrics? _metrics;

    private readonly ILogger? _polls;


    private readonly ISnmpQueryable _channel;
    private readonly TimeProvider _clock;

    /// <summary>The clock this target's polls and answers are timed by: when it said something, or failed to.</summary>
    internal TimeProvider Clock => _clock;
    private readonly Lazy<SnmpVariableScopeCollection> _variables;
    private int _closed;

    /// <summary>
    /// Whether disposing this node leaves its channel open — <see cref="StreamReader"/>'s <c>leaveOpen</c>, for a
    /// node. Set by the composition: a node it builds is the root's, and the root closes the channel itself.
    /// </summary>
    internal bool LeaveOpen { get; init; }

    /// <inheritdoc/>
    /// <remarks>
    /// The branches first, then the channel, once — unless the node is the root's (<see cref="LeaveOpen"/>), whose
    /// channel the root closes when it is done with the node.
    /// </remarks>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        if (!LeaveOpen) await CloseAsync().ConfigureAwait(false);
    }

    /// <summary>Close the channel this node was handed, once — what the root does for a node it composed.</summary>
    internal async ValueTask CloseAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        // The container's own order: an asynchronous release where there is one, else a synchronous one. A source
        // that is neither holds nothing to release.
        if (_channel is IAsyncDisposable asynchronous) await asynchronous.DisposeAsync().ConfigureAwait(false);
        else (_channel as IDisposable)?.Dispose();
    }

    /// <summary>Which target this node speaks for.</summary>
    public SnmpTarget Target { get; }

    /// <summary>The breaker's state on this target's wire right now; <see cref="SnmpCircuit.None"/> without a breaker word.</summary>
    public SnmpCircuit Circuit => (_channel as ISnmpCircuit)?.Circuit ?? SnmpCircuit.None;

    /// <summary>What composed this node — its place and its words — so a composition from a changed configuration can tell it is unchanged and keep it.</summary>
    internal string? CompositionKey { get; set; }

    // What composition settled, and what the plane has since seen: the observed policies armed here, and the
    // ones active right now, each with the object that matched and when. Every read of Watches, Enforced and
    // Denied folds the two, so a route asked for after a sample is the route the sample made.
    private readonly System.Threading.Lock _observing = new();
    private readonly HashSet<string> _watches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Activation> _active = new(StringComparer.OrdinalIgnoreCase);
    private SnmpPollOverrides? _cadence;

    // The observed policies in force at this device whose condition holds: armed, and applied by the plane sample by sample.
    internal IReadOnlyList<SnmpPolicy> ArmedPolicies { get; private set; } = [];

    /// <summary>The observed policies armed at this device, by name — in force here, and applied by the plane sample by sample.</summary>
    public IReadOnlyList<string> Armed => [.. ArmedPolicies.Select(policy => policy.Name)];

    /// <summary>What composition settled here: the watches in force, the cadence enforced, the observed policies armed.</summary>
    internal void Composed(IReadOnlySet<string> watches, SnmpPollOverrides? cadence, IReadOnlyList<SnmpPolicy> armed)
    {
        lock (_observing)
        {
            _watches.Clear();
            _watches.UnionWith(watches);
            _cadence = cadence;
            ArmedPolicies = armed;
        }
    }

    /// <summary>
    /// The watches in force at this device, by name: assigned on the path above it, selected by their own
    /// condition, appended by a policy — composed, or observed — or in force everywhere. The root routes each
    /// watch's plan to the leaves that carry its name.
    /// </summary>
    public IReadOnlySet<string> Watches
    {
        get
        {
            lock (_observing)
            {
                if (_active.Count == 0) return _watches;
                var all = new HashSet<string>(_watches, StringComparer.OrdinalIgnoreCase);
                foreach (Activation activation in _active.Values) all.UnionWith(activation.Policy.Watches);
                return all;
            }
        }
    }

    /// <inheritdoc/>
    public SnmpPollOverrides? Enforced
    {
        get
        {
            lock (_observing)
            {
                SnmpPollOverrides? enforced = _cadence;
                foreach (SnmpPolicy policy in ArmedPolicies)
                    if (_active.ContainsKey(policy.Name) && policy.Effect is SnmpPolicyEffect.Modify && policy.Cadence is { } cadence)
                        enforced = enforced is null ? cadence : new SnmpPollOverrides(cadence.Interval ?? enforced.Interval, cadence.Stagger ?? enforced.Stagger);
                return enforced;
            }
        }
    }

    /// <summary>Whether an observed policy denies this device right now: its polls are not routed while one does.</summary>
    public bool Denied
    {
        get
        {
            lock (_observing) return _active.Values.Any(activation => activation.Policy.Effect is SnmpPolicyEffect.Deny);
        }
    }

    /// <summary>The observed policies active at this device right now, by name.</summary>
    public IReadOnlyCollection<string> Active
    {
        get
        {
            lock (_observing) return [.. _active.Keys];
        }
    }

    /// <summary>
    /// <b>A sample this device reported, judged by the observed policies armed here.</b> A match puts a policy
    /// in force — its cadence, its watches, its denial, its audit — from this sample on; a later sample of the
    /// same object that does not match releases it once <see cref="SnmpPolicy.Holds"/> has passed since the last
    /// match. Returns whether what is in force changed, so the root can route its polls again.
    /// </summary>
    /// <param name="sample">The sample, as the plane saw it.</param>
    /// <param name="clock">The clock the hold is measured on.</param>
    /// <param name="audit">Where an activation and a release are said; silent when <see langword="null"/>.</param>
    public bool Observed(SnmpVariableSample sample, TimeProvider clock, ILogger? audit = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(clock);
        if (ArmedPolicies.Count == 0) return false;

        bool changed = false;
        DateTimeOffset now = clock.GetUtcNow();
        lock (_observing)
        {
            foreach (SnmpPolicy policy in ArmedPolicies)
            {
                bool matches;
                // A predicate over a value of the wrong kind -- ToInt64 on a string -- is a sample it does not
                // describe, not a fault: the object it is about has not arrived.
                try { matches = policy.Observed!(sample); }
                catch (Exception failure) when (failure is InvalidOperationException or InvalidCastException or FormatException or OverflowException) { matches = false; }

                if (matches)
                {
                    if (_active.TryGetValue(policy.Name, out Activation? already))
                    {
                        _active[policy.Name] = already with { Object = sample.Object.Oid, LastMatchAt = now };
                        continue;
                    }

                    _active[policy.Name] = new Activation(policy, sample.Object.Oid, now);
                    changed = true;
                    if (audit is not null)
                    {
                        if (policy.Effect is SnmpPolicyEffect.Audit) SnmpLog.PolicyMatched(audit, policy.Level, policy.Name, Name, policy.Message);
                        else SnmpLog.PolicyActivated(audit, policy.Name, Name, sample.Object.Name, sample.Value);
                    }
                }
                else if (_active.TryGetValue(policy.Name, out Activation? active)
                    && active.Object.Equals(sample.Object.Oid)
                    && now - active.LastMatchAt >= policy.Holds)
                {
                    _active.Remove(policy.Name);
                    changed = true;
                    if (audit is not null && policy.Effect is not SnmpPolicyEffect.Audit) SnmpLog.PolicyReleased(audit, policy.Name, Name, sample.Object.Name, sample.Value);
                }
            }
        }

        return changed;
    }

    /// <summary>When the denial in force here lifts — the latest match plus its hold; <see langword="null"/> when none is in force.</summary>
    internal DateTimeOffset? DeniedUntil()
    {
        lock (_observing)
        {
            DateTimeOffset? until = null;
            foreach (Activation activation in _active.Values)
            {
                if (activation.Policy.Effect is not SnmpPolicyEffect.Deny) continue;
                DateTimeOffset lifts = activation.LastMatchAt + activation.Policy.Holds;
                if (until is null || lifts > until) until = lifts;
            }

            return until;
        }
    }

    /// <summary>
    /// <b>A denial, lifted by time.</b> A denied device is not polled, so no sample of it can release the
    /// policy; its hold does. Returns whether what is in force changed.
    /// </summary>
    /// <param name="clock">The clock the hold is measured on.</param>
    /// <param name="audit">Where the release is said; silent when <see langword="null"/>.</param>
    public bool Expired(TimeProvider clock, ILogger? audit = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        DateTimeOffset now = clock.GetUtcNow();
        bool changed = false;
        lock (_observing)
        {
            foreach ((string name, Activation activation) in _active.ToArray())
            {
                if (activation.Policy.Effect is not SnmpPolicyEffect.Deny || now - activation.LastMatchAt < activation.Policy.Holds) continue;
                _active.Remove(name);
                changed = true;
                if (audit is not null) SnmpLog.PolicyExpired(audit, name, Name, activation.Policy.Holds);
            }
        }

        return changed;
    }

    private sealed record Activation(SnmpPolicy Policy, Oid Object, DateTimeOffset LastMatchAt);

    /// <inheritdoc/>
    public SnmpVariableScopeCollection Variables => _variables.Value;

    /// <inheritdoc/>
    /// <remarks>
    /// <b>One PDU for the read, as for the poll.</b> Each branch keeps the objects it covers and the branches
    /// share one channel, so the slices are unioned and asked for together -- what <see cref="Observe"/> has
    /// always done per cadence, and what a read did not: three objects across three branches were three
    /// datagrams to one device, each with its own round trip. Objects no branch covers are not asked, exactly
    /// as before; a child that is not a branch answers for itself.
    /// </remarks>
    public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        IReadOnlyList<SnmpObjectReference> asked = Mib?.Resolve(objects) ?? objects;

        List<SnmpObjectReference> covered = [];
        List<IAsyncEnumerable<SnmpVariableSample>> others = [];
        foreach (ISnmpNode child in Children)
        {
            if (child is SnmpVariableScope branch) covered.AddRange(branch.Mine(asked));
            else others.Add(child.GetAsync(asked, cancellationToken));
        }

        IAsyncEnumerable<SnmpVariableSample> mine = covered.Count == 0
            ? AsyncEnumerable.Empty<SnmpVariableSample>()
            : _channel.GetAsync([.. covered.Distinct()], cancellationToken).Select(sample => sample with { Target = sample.Target ?? Name });

        return others.Count == 0 ? mine : MergeAsync([mine, .. others], cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>Answered by <see cref="GetAsync"/> or <see cref="SnmpContainer.WalkAsync"/> directly: a target's branches are not levels a query descends, they are the slices of one PDU.</remarks>
    public override IAsyncEnumerable<SnmpVariableSample> QueryAsync(SnmpQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!query.Admits(Name, SnmpTier.Target)) return AsyncEnumerable.Empty<SnmpVariableSample>();
        return query.Walks is { } branch ? WalkAsync(branch, cancellationToken) : GetAsync(query.Objects, cancellationToken);
    }

    /// <summary>The target's own merge, for the rare child that is not a branch.</summary>
    private static async IAsyncEnumerable<SnmpVariableSample> MergeAsync(
        IReadOnlyList<IAsyncEnumerable<SnmpVariableSample>> answers, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (IAsyncEnumerable<SnmpVariableSample> answer in answers)
            await foreach (SnmpVariableSample sample in answer.WithCancellation(cancellationToken).ConfigureAwait(false))
                yield return sample;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The target is the micro-scheduler, and the collection is the batch.</b> This node's branches share
    /// one channel, so the branches due at one cadence become one poll carrying the union of their slices —
    /// every due object in one PDU per tick, by composition. Nothing coalesces requests afterwards. A branch
    /// that covers none of the plan contributes nothing; a child that is not a branch observes on its own.
    /// </remarks>
    public override SnmpMonitor Observe(SnmpPollPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (Mib is not null) plan = plan with { Objects = Mib.Resolve(plan.Objects) };
        // The tree's word, then enforcement over it: a policy's cadence beats the watch's own and the tree's.
        SnmpPollPlan mine = plan.With(PollOverrides).Enforce(Enforced);

        var batches = new Dictionary<SnmpPollPlan, List<SnmpObjectReference>>();
        List<SnmpMonitor> monitors = [];
        for (int index = 0; index < Children.Count; index++)
        {
            SnmpPollPlan slot = Slot(mine, index, Children.Count);
            if (Children[index] is not ISnmpVariableScope branch)
            {
                monitors.Add(Children[index].Observe(slot));
                continue;
            }

            SnmpPollPlan refined = branch.Refine(slot);
            if (refined.Objects.Count == 0) continue;
            SnmpPollPlan shape = refined with { Objects = SnmpPollPlan.NoObjects };
            if (!batches.TryGetValue(shape, out List<SnmpObjectReference>? objects)) batches[shape] = objects = [];
            objects.AddRange(refined.Objects);
        }

        foreach ((SnmpPollPlan shape, List<SnmpObjectReference> objects) in batches)
            monitors.Add(SnmpPoll.Start(shape with { Objects = [.. objects.Distinct()] }, _channel, _clock, _polls, Name, _metrics));

        return SnmpMonitor.Merge(monitors).StampedBy(Name, SnmpTier.Target);
    }
}

/// <summary>
/// <b>Every target beneath a scope, however deep, by name</b> — <c>Targets["core-1"]</c> — and in tree order.
/// </summary>
/// <remarks>
/// The way to reach a target wherever it is. Beneath an environment or a scope the scope's own indexer does
/// the same (<c>lab["core-1"]</c>); at the root, whose indexer is by environment, this is the one path.
/// </remarks>
public sealed class SnmpTargetCollection : IReadOnlyList<ISnmpTargetNode>
{
    private readonly ISnmpTargetNode[] _targets;
    private readonly string _beneath;

    internal SnmpTargetCollection(IEnumerable<ISnmpTargetNode> targets, string beneath)
    {
        _targets = [.. targets];
        _beneath = beneath;
    }

    /// <summary>How many targets there are.</summary>
    public int Count => _targets.Length;

    /// <summary>The target at <paramref name="index"/>, in tree order.</summary>
    /// <param name="index">The position.</param>
    public ISnmpTargetNode this[int index] => _targets[index];

    /// <summary>The target called <paramref name="name"/>; throws when none is, with <see cref="TryGetValue"/> beside it.</summary>
    /// <param name="name">The target's name.</param>
    /// <exception cref="KeyNotFoundException">No target has that name.</exception>
    public ISnmpTargetNode this[string name] =>
        TryGetValue(name, out ISnmpTargetNode? node)
            ? node
            : throw new KeyNotFoundException($"no target named '{name}' beneath '{_beneath}'");

    /// <summary>The target called <paramref name="name"/>, if there is one.</summary>
    /// <param name="name">The target's name.</param>
    /// <param name="node">What was found.</param>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ISnmpTargetNode? node)
    {
        node = _targets.FirstOrDefault(candidate => string.Equals(candidate.Target.Name, name, StringComparison.OrdinalIgnoreCase));
        return node is not null;
    }

    /// <inheritdoc/>
    public IEnumerator<ISnmpTargetNode> GetEnumerator() => ((IEnumerable<ISnmpTargetNode>)_targets).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// The scopes directly beneath a rung, addressed the way an operator addresses them — by name. A dictionary,
/// because a name here means exactly one scope, and the collection is what enforces that rather than a check
/// somebody has to remember to write.
/// </summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(SnmpScopeCollection), nameof(SnmpScopeCollection.Create))]
public sealed class SnmpScopeCollection : IReadOnlyList<ISnmpScope>
{
    private readonly ISnmpScope[] _scopes;                                       // the order
    private readonly FrozenDictionary<string, ISnmpScope> _named;                // the rule: a name is one scope

    /// <summary>The collection of these scopes: what a collection expression <c>[a, b]</c> builds, as the constructor does.</summary>
    /// <param name="items">The elements, in order.</param>
    public static SnmpScopeCollection Create(ReadOnlySpan<ISnmpScope> items) => new(items.ToArray());

    /// <summary>The collection of these scopes, in this order.</summary>
    /// <param name="scopes">The scopes.</param>
    /// <exception cref="ArgumentException">Two of the scopes have one name.</exception>
    public SnmpScopeCollection(IEnumerable<ISnmpScope> scopes)
    {
        _scopes = [.. scopes ?? throw new ArgumentNullException(nameof(scopes))];
        var named = new Dictionary<string, ISnmpScope>(_scopes.Length, StringComparer.OrdinalIgnoreCase);
        foreach (ISnmpScope scope in _scopes)
            if (!named.TryAdd(scope.Name, scope))
                throw new ArgumentException($"a scope named '{scope.Name}' is here twice; a name means one scope, as '{named[scope.Name].Name}' already is", nameof(scopes));
        _named = named.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>How many there are.</summary>
    public int Count => _scopes.Length;

    /// <summary>The scope at <paramref name="index"/>.</summary>
    /// <param name="index">The position.</param>
    public ISnmpScope this[int index] => _scopes[index];

    /// <summary>The scope called <paramref name="name"/>.</summary>
    /// <param name="name">Its name.</param>
    public ISnmpScope this[string name] =>
        TryGet(name, out ISnmpScope? scope) ? scope : throw new KeyNotFoundException($"no scope named '{name}'");

    /// <summary>The scope called <paramref name="name"/>, if there is one.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="scope">What was found.</param>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ISnmpScope? scope)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _named.TryGetValue(name, out scope);
    }

    /// <inheritdoc/>
    public IEnumerator<ISnmpScope> GetEnumerator() => ((IEnumerable<ISnmpScope>)_scopes).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// <b>A target's branches, by what they cover.</b> Indexed by name, by OID, or by any object beneath one of
/// them: <c>Variables["ifTable"]</c>, <c>Variables["1.3.6.1.2.1.2.2"]</c> and <c>Variables["ifInOctets.1"]</c>
/// are the same branch. A name resolves against the target's MIB.
/// </summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(SnmpVariableScopeCollection), nameof(SnmpVariableScopeCollection.Create))]
public sealed class SnmpVariableScopeCollection : IReadOnlyList<ISnmpVariableScope>
{
    private readonly ISnmpVariableScope[] _branches;

    /// <summary>The collection of these branches over the standard corpus: what a collection expression <c>[a, b]</c> builds.</summary>
    /// <param name="items">The elements, in order.</param>
    public static SnmpVariableScopeCollection Create(ReadOnlySpan<ISnmpVariableScope> items) => new(items.ToArray());

    /// <summary>The collection of these branches, in this order.</summary>
    /// <param name="branches">The branches.</param>
    /// <param name="mib">What a name resolves against; the standard corpus when <see langword="null"/>.</param>
    public SnmpVariableScopeCollection(IEnumerable<ISnmpVariableScope> branches, SnmpMib? mib = null)
    {
        _branches = [.. branches ?? throw new ArgumentNullException(nameof(branches))];
        Mib = mib ?? SnmpMib.Default;
    }

    /// <summary>What a name resolves against.</summary>
    public SnmpMib Mib { get; }

    /// <inheritdoc/>
    public int Count => _branches.Length;

    /// <inheritdoc/>
    public ISnmpVariableScope this[int index] => _branches[index];

    /// <summary>The branch covering that reference — a branch's own name or prefix, or any object beneath it.</summary>
    /// <param name="reference">A name, an OID, or an object.</param>
    /// <exception cref="KeyNotFoundException">No branch covers it.</exception>
    public ISnmpVariableScope this[SnmpObjectReference reference] =>
        TryGet(reference, out ISnmpVariableScope? branch)
            ? branch
            : throw new KeyNotFoundException($"no branch covers '{reference}'");

    /// <summary>The branch covering that reference, if there is one.</summary>
    /// <param name="reference">A name, an OID, or an object.</param>
    /// <param name="branch">The branch.</param>
    public bool TryGet(SnmpObjectReference reference, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ISnmpVariableScope? branch)
    {
        SnmpObjectReference asked = reference.IsResolved || !Mib.TryResolve(reference.Name, out Oid oid) ? reference : new(reference.Name, oid);
        // The deepest branch that covers it: a target watching both `mib-2` and `ifTable` answers `ifTable`
        // for an interface counter, which is the branch whose word applies to it.
        branch = _branches.Where(candidate => candidate.Branch.Covers(asked)).MaxBy(candidate => candidate.Branch.Oid.Length);
        return branch is not null;
    }

    /// <inheritdoc/>
    public IEnumerator<ISnmpVariableScope> GetEnumerator() => ((IEnumerable<ISnmpVariableScope>)_branches).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
