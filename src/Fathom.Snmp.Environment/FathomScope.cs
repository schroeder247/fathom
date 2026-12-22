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
public class FathomScope : FathomContainer, IFathomScope
{
    private Lazy<FathomTargetNode[]> _targets;
    private Lazy<FathomScopeCollection> _scopes;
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
    public FathomScope(
        string name,
        IReadOnlyList<IFathomNode> children,
        FathomTier tier = FathomTier.Scope,
        FathomPollOverrides? overrides = null,
        SnmpMib? mib = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
        : this(name, children, tier, overrides, mib, configuration, owns: true)
    {
    }

    private FathomScope(
        string name,
        IReadOnlyList<IFathomNode> children,
        FathomTier tier,
        FathomPollOverrides? overrides,
        SnmpMib? mib,
        Microsoft.Extensions.Configuration.IConfiguration? configuration,
        bool owns)
        : base(name, children, tier, overrides, mib, configuration)
    {
        _owns = owns;
        // Walked once and kept: the shape of a built tree does not change, and a scope is enumerated far
        // more often than it is built.
        _targets = new Lazy<FathomTargetNode[]>(() => [.. Descend(this)]);
        // A target node is a scope of one, but not one of the Scopes: an operator asking for the scopes
        // beneath a region means the racks, not the devices standing loose beside them.
        _scopes = new Lazy<FathomScopeCollection>(() => new FathomScopeCollection(Children.OfType<IFathomScope>().Where(child => child is not IFathomTargetNode)));
    }

    /// <summary>Every target node beneath this scope, however deep, in tree order.</summary>
    internal FathomTargetNode[] TargetNodes => IsRecomposed ? (Standing as FathomScope)?.TargetNodes ?? [] : _targets.Value;

    // Walked again the next time it is asked: the shape changed.
    private protected override void OnReplaced()
    {
        _targets = new Lazy<FathomTargetNode[]>(() => [.. Descend(this)]);
        _scopes = new Lazy<FathomScopeCollection>(() => new FathomScopeCollection(Children.OfType<IFathomScope>().Where(child => child is not IFathomTargetNode)));
    }

    /// <summary>A named scope.</summary>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="children">What it holds.</param>
    /// <param name="overrides">Its word on a plan passing through.</param>
    /// <param name="mib">The names it can be asked in.</param>
    /// <param name="configuration">The section of the configuration this node was composed from, live; empty when built in code.</param>
    public static FathomScope Of(
        string name,
        IReadOnlyList<IFathomNode> children,
        FathomPollOverrides? overrides = null,
        SnmpMib? mib = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
        => new(name, children, FathomTier.Scope, overrides, mib, configuration);

    /// <summary>
    /// Every target beneath this scope, however deep, in tree order — and by name: <c>Targets["core-1"]</c>. A target is a
    /// scope of one, so its own is itself.
    /// </summary>
    /// <remarks>
    /// What every scope verb reaches, so a target held as an <see cref="IFathomScope"/> answers them for its device: as a
    /// scope of none it was written and reported that nothing was. Enumerating a target gives what is beneath it, nothing,
    /// because a sequence that held itself would never end for whoever compares or prints one element by element.
    /// </remarks>
    public FathomTargetCollection Targets => new(this is FathomTargetNode itself ? [itself] : TargetNodes, Name);

    /// <summary>The scopes directly beneath this one, by name.</summary>
    public FathomScopeCollection Scopes => IsRecomposed ? (Standing as FathomScope)?.Scopes ?? [] : _scopes.Value;

    /// <summary>How many targets are beneath this scope.</summary>
    public int Count => TargetNodes.Length;

    /// <summary>The target node at <paramref name="index"/>, in tree order.</summary>
    /// <param name="index">The position.</param>
    public IFathomTargetNode this[int index] => TargetNodes[index];

    /// <summary>
    /// The target an operator calls <paramref name="name"/>: this scope's own before one deeper, as <c>hq/core-1</c>
    /// reads. Throws when nothing has the name, or when several deeper do, with <see cref="TryGet"/> as the soft path —
    /// the BCL's indexer contract.
    /// </summary>
    /// <param name="name">The target's name.</param>
    /// <exception cref="KeyNotFoundException">No target has that name.</exception>
    /// <exception cref="InvalidOperationException">Several targets beneath have that name; the message lists where.</exception>
    public IFathomTargetNode this[string name] => TryGet(name, out IFathomTargetNode? node) ? node : Targets[name];   // the collection says why not

    /// <summary>
    /// The target an operator calls <paramref name="name"/>, if exactly one is: this scope's own before one deeper, and
    /// none when several deeper share the name, since taking one of them would be reading, or writing, a device nobody chose.
    /// </summary>
    /// <param name="name">The target's name.</param>
    /// <param name="node">What was found.</param>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomTargetNode? node)
    {
        FathomTargetNode[] own = Named(Children.OfType<FathomTargetNode>(), name);
        FathomTargetNode[] named = own.Length == 1 ? own : Named(TargetNodes, name);
        node = named.Length == 1 ? named[0] : null;
        return node is not null;

        static FathomTargetNode[] Named(IEnumerable<FathomTargetNode> targets, string name)
            => [.. targets.Where(candidate => string.Equals(candidate.Target.Name, name, StringComparison.OrdinalIgnoreCase))];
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
    public IFathomScope Where(Func<SnmpTarget, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Prune(this, predicate) switch
        {
            // A target narrowed to itself is still a view: handing back the node would hand the caller the owner of
            // its channel. The view stamps nothing and refines nothing of its own; the node beneath does both.
            FathomTargetNode target => new FathomScope(Name, [target], FathomTier.None, null, Mib, null, owns: false),
            FathomScope view => view,
            _ => new FathomScope(Name, [], Tier, PollOverrides, Mib, null, owns: false),
        };
    }

    /// <summary>
    /// The same tree with the targets that do not match removed, and the branches that are left empty with
    /// them. Returns <see langword="null"/> when nothing beneath survives. What comes back is a view: it
    /// points at the nodes that were already there and owns none of them.
    /// </summary>
    private static IFathomNode? Prune(IFathomNode node, Func<SnmpTarget, bool> predicate) => node switch
    {
        FathomTargetNode target => predicate(target.Target) ? target : null,

        FathomScope scope =>
            scope.Children.Select(child => Prune(child, predicate)).OfType<IFathomNode>().ToArray() is
            { Length: > 0 } kept
                ? new FathomScope(scope.Name, kept, scope.Tier, scope.PollOverrides, scope.Mib, null, owns: false)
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
    private static IEnumerable<FathomTargetNode> Descend(IFathomNode node)
    {
        foreach (IFathomNode child in node.Children)
        {
            if (child is FathomTargetNode target) yield return target;
            else foreach (FathomTargetNode deeper in Descend(child)) yield return deeper;
        }
    }

    /// <inheritdoc/>
    public IEnumerator<IFathomTargetNode> GetEnumerator() => ((IEnumerable<IFathomTargetNode>)TargetNodes).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// One target, as a node. It is the tier that stamps a sample with the device it came from, and the tier
/// that owns the one channel its variables share — which is what lets a target's branches batch into one
/// PDU rather than one datagram each.
/// </summary>
/// <remarks>
/// <b>It owns the channel it is handed.</b> Disposing the node disposes its branches, which leave the shared
/// channel alone, and then the channel, once. A node the configuration composed (<see cref="FathomEnvironments"/>)
/// belongs to the root instead: the root closes the node's channel when reconciliation drops the node and when the
/// root itself is disposed, so a caller holding a node the tree handed out — <c>Targets["core-1"]</c>, or a
/// container scope that resolved it by name and disposes what it resolved — cannot close a wire the tree still
/// polls over. A <see cref="FathomScope.Where(Func{SnmpTarget, bool})"/> over a node is a view and owns nothing.
/// </remarks>
public sealed class FathomTargetNode : FathomScope, IFathomTargetNode, ISnmpTargetSource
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
    /// <param name="metrics">Where this node's polls measure themselves; the package's own meter when <see langword="null"/>.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the branch becomes a child of this node, which disposes its children")]
    public FathomTargetNode(
        SnmpTarget target,
        ISnmpQueryable channel,
        IReadOnlyList<IFathomNode>? variables = null,
        FathomPollOverrides? overrides = null,
        TimeProvider? clock = null,
        SnmpMib? mib = null,
        ILoggerFactory? loggers = null,
        string? path = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null,
        FathomEnvironmentMetrics? metrics = null)
        : base(
            (target ?? throw new ArgumentNullException(nameof(target))).Name,
            variables is { Count: > 0 } declared
                ? declared
                // Naming no variables means the whole tree. A target with no children would be one that can
                // never answer -- a dead node produced silently by a file that looks complete.
                : [new SnmpVariableScope(Everything, channel, null, clock, mib)],
            FathomTier.Target,
            overrides,
            mib,
            configuration)
    {
        _target = target;
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        // Known by its MIB, a target reads names by it whatever its source -- a twin or a stand-in answers sysName as a
        // device does. The source itself stays what the node closes and whose breaker it reports.
        // And what it answers is noted as it passes, so what the device implements is learned from the reads the node
        // already makes (MibClients.Implements<T>), also when its sysORTable says nothing.
        // Given none, it names with what its source does, so a table is walked and watched here as it is on the channel.
        _reads = mib is null ? channel.Knowing(channel.NamesWith()) : Answered.Over(channel.Knowing(mib));
        Wire = channel as ISnmpChannel;
        _writes = channel as ISnmpWritable;
        _clock = clock ?? TimeProvider.System;
        _variables = new Lazy<SnmpVariableScopeCollection>(() => new SnmpVariableScopeCollection(Children.OfType<ISnmpVariableScope>(), Mib));
        // Its loggers are named by where it is in the tree, so a policy at any level above reaches it by prefix.
        string where = path ?? target.Name;
        _path = where;
        foreach (SnmpVariableScope branch in Children.OfType<SnmpVariableScope>()) branch.Owner ??= this;
        _polls = loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, where));
        _metrics = metrics;
    }

    // This device as the configuration has it now; itself as it was, when the configuration no longer has it.
    private FathomTargetNode Here => IsRecomposed && Standing is FathomTargetNode now ? now : this;

    private readonly string _path;

    /// <summary>Where this node is in the tree: <c>environment.scope.target</c>.</summary>
    public string Path => Here._path;

    /// <summary>
    /// The channel beneath whatever the node reads through (the tree logs its reads), when it is one: what a module
    /// client minted from this node borrows (<see cref="MibClients.GetClient{TClient}(IFathomTargetNode)"/>).
    /// </summary>
    internal ISnmpChannel? Wire { get => _wire; init => _wire = value; }

    private readonly ISnmpChannel? _wire;

    /// <summary>The same, of the device as the configuration has it now: what a client that outlives a reload asks through.</summary>
    /// <exception cref="InvalidOperationException">The configuration no longer has the device.</exception>
    internal ISnmpChannel? WireNow => IsRecomposed ? ((FathomTargetNode)Now)._wire : _wire;

    /// <summary>The objects the device has answered for through this node's reads: what <see cref="MibConformances"/> infers groups from.</summary>
    internal SnmpAnsweredObjects Answered => Here._answered;

    private readonly SnmpAnsweredObjects _answered = new();

    private readonly FathomEnvironmentMetrics? _metrics;

    private readonly ILogger? _polls;


    private readonly ISnmpQueryable _channel;
    private readonly ISnmpQueryable _reads;
    private readonly ISnmpWritable? _writes;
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
    public SnmpTarget Target => Here._target;

    private readonly SnmpTarget _target;

    /// <inheritdoc/>
    public FathomTargetResilience Resilience { get => Here._resilience; init => _resilience = value; }

    private readonly FathomTargetResilience _resilience = FathomTargetResilience.None;

    /// <summary>The breaker's state on this target's wire right now; <see cref="FathomCircuit.None"/> without a breaker word.</summary>
    public FathomCircuit Circuit => (Here._channel as IFathomCircuit)?.Circuit ?? FathomCircuit.None;

    /// <summary>What composed this node — its place and its words — so a composition from a changed configuration can tell it is unchanged and keep it.</summary>
    internal string? CompositionKey { get; set; }

    // What composition settled, and what the plane has since seen: the observed policies armed here, and the
    // ones active right now, each with the object that matched and when. Every read of Polled, Enforced and
    // Denied folds the two, so a route asked for after a sample is the route the sample made.
    private readonly System.Threading.Lock _observing = new();
    private IReadOnlyList<FathomPull> _pulls = [];
    private readonly Dictionary<string, Activation> _active = new(StringComparer.OrdinalIgnoreCase);
    private FathomPollOverrides? _cadence;

    // The observed policies in force at this device whose condition holds: armed, and applied by the plane sample by sample.
    internal IReadOnlyList<FathomPolicy> ArmedPolicies { get => Here._armed; private set => _armed = value; }

    private IReadOnlyList<FathomPolicy> _armed = [];

    /// <summary>The observed policies armed at this device, by name — in force here, and applied by the plane sample by sample.</summary>
    public IReadOnlyList<string> Armed => [.. ArmedPolicies.Select(policy => policy.Name)];

    /// <summary>What composition settled here: the variables this device polls, the cadence enforced, the observed policies armed.</summary>
    internal void Composed(IReadOnlyList<FathomPull> pulls, FathomPollOverrides? cadence, IReadOnlyList<FathomPolicy> armed, IReadOnlyList<FathomInForce> inForce)
    {
        InForce = inForce;
        lock (_observing)
        {
            _pulls = pulls;
            _cadence = cadence;
            ArmedPolicies = armed;
        }
    }

    /// <summary>
    /// What this device polls of its own accord, each object once, at the cadence of the variable nearest it that
    /// named it: the variables declared on the path above it and on its own row, the ones a policy appended — at
    /// composition, or live, while an observed policy holds. What <see cref="FathomPollPlan.Declared"/> polls here.
    /// </summary>
    /// <inheritdoc/>
    public IReadOnlyList<FathomInForce> InForce { get => Here._inForce; private set => _inForce = value; }

    private IReadOnlyList<FathomInForce> _inForce = [];

    /// <inheritdoc/>
    public IReadOnlyList<FathomPull> Pulls
    {
        get
        {
            if (Here is var here && here != this) return here.Pulls;
            lock (_observing)
            {
                if (_active.Count == 0) return _pulls;
                SnmpMib mib = Mib ?? SnmpMib.Default;
                List<FathomPull> all = [.. _pulls];
                foreach (Activation activation in _active.Values)
                    if (activation.Policy.Effect is FathomPolicyEffect.Append)
                        all.AddRange(FathomPull.Of(activation.Policy.Variables, mib));
                return all;
            }
        }
    }

    /// <summary>
    /// <see cref="FathomPollPlan.Declared"/>, as this device answers it: one plan per variable it polls, each with that
    /// variable's objects and, when it says one, its own cadence over the tree's. Empty for a device that polls nothing.
    /// </summary>
    /// <param name="declared">The declared plan as the levels above refined it.</param>
    internal IEnumerable<FathomPollPlan> Declared(FathomPollPlan declared)
        => Pulls.Select(pull => declared with
        {
            IsDeclared = false,
            Objects = pull.Objects,
            Interval = pull.Interval ?? declared.Interval,
            IntervalFixed = declared.IntervalFixed || pull.Interval is not null,
        });

    /// <inheritdoc/>
    public FathomPollOverrides? Enforced
    {
        get
        {
            if (Here is var here && here != this) return here.Enforced;
            lock (_observing)
            {
                FathomPollOverrides? enforced = _cadence;
                foreach (FathomPolicy policy in ArmedPolicies)
                    if (_active.ContainsKey(policy.Name) && policy.Effect is FathomPolicyEffect.Modify && policy.Cadence is { } cadence)
                        enforced = enforced is null ? cadence : new FathomPollOverrides(cadence.Interval ?? enforced.Interval, cadence.Stagger ?? enforced.Stagger);
                return enforced;
            }
        }
    }

    /// <summary>Whether an observed policy denies this device right now: its polls are not routed while one does.</summary>
    public bool Denied
    {
        get
        {
            if (Here is var here && here != this) return here.Denied;
            lock (_observing) return _active.Values.Any(activation => activation.Policy.Effect is FathomPolicyEffect.Deny);
        }
    }

    /// <summary>The observed policies active at this device right now, by name.</summary>
    public IReadOnlyCollection<string> Active
    {
        get
        {
            if (Here is var here && here != this) return here.Active;
            lock (_observing) return [.. _active.Keys];
        }
    }

    /// <summary>
    /// <b>A sample this device reported, judged by the observed policies armed here.</b> A match puts a policy
    /// in force — its cadence, its watches, its denial, its audit — from this sample on; a later sample of the
    /// same object that does not match releases it once <see cref="FathomPolicy.Holds"/> has passed since the last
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
            foreach (FathomPolicy policy in ArmedPolicies)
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
                        if (policy.Effect is FathomPolicyEffect.Audit) FathomLog.PolicyMatched(audit, policy.Level, policy.Name, Name, policy.Message);
                        else FathomLog.PolicyActivated(audit, policy.Name, Name, sample.Object.Name, sample.Value);
                    }
                }
                else if (_active.TryGetValue(policy.Name, out Activation? active)
                    && active.Object.Equals(sample.Object.Oid)
                    && now - active.LastMatchAt >= policy.Holds)
                {
                    _active.Remove(policy.Name);
                    changed = true;
                    if (audit is not null && policy.Effect is not FathomPolicyEffect.Audit) FathomLog.PolicyReleased(audit, policy.Name, Name, sample.Object.Name, sample.Value);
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
                if (activation.Policy.Effect is not FathomPolicyEffect.Deny) continue;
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
                if (activation.Policy.Effect is not FathomPolicyEffect.Deny || now - activation.LastMatchAt < activation.Policy.Holds) continue;
                _active.Remove(name);
                changed = true;
                if (audit is not null) FathomLog.PolicyExpired(audit, name, Name, activation.Policy.Holds);
            }
        }

        return changed;
    }

    private sealed record Activation(FathomPolicy Policy, Oid Object, DateTimeOffset LastMatchAt);

    /// <inheritdoc/>
    public SnmpVariableScopeCollection Variables => Here._variables.Value;

    /// <inheritdoc/>
    /// <remarks>
    /// <b>One PDU for the read, as for the poll.</b> Each branch keeps the objects it covers and the branches
    /// share one channel, so the slices are unioned and asked for together -- what <see cref="Watch"/> has
    /// always done per cadence, and what a read did not: three objects across three branches were three
    /// datagrams to one device, each with its own round trip. A branch carries words, not a fence: an object no
    /// branch covers is asked in the same PDU. A child that is not a branch answers for itself.
    /// </remarks>
    public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        if (IsRecomposed) return Now.GetAsync(objects, cancellationToken);
        IReadOnlyList<SnmpObjectReference> asked = Mib?.Resolve(objects) ?? objects;

        List<SnmpObjectReference> covered = [.. asked];
        List<IAsyncEnumerable<SnmpVariableSample>> others = [];
        foreach (IFathomNode child in Children)
            if (child is not SnmpVariableScope) others.Add(child.GetAsync(asked, cancellationToken));

        IAsyncEnumerable<SnmpVariableSample> mine = covered.Count == 0
            ? AsyncEnumerable.Empty<SnmpVariableSample>()
            : _reads.GetAsync([.. covered.Distinct()], cancellationToken).Select(sample => sample.StampedBy(Target));

        // The target's own answer, then each child's that is not a branch, in order: the BCL's SelectMany over them.
        IAsyncEnumerable<SnmpVariableSample>[] answers = [mine, .. others];
        return others.Count == 0 ? mine : answers.ToAsyncEnumerable().SelectMany(answer => answer);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// One walk on the device's channel, whatever its branches: a branch carries words for a poll, never a fence
    /// on what the device may be asked. A child that is not a branch walks for itself.
    /// </remarks>
    public override IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
    {
        if (IsRecomposed) return Now.WalkAsync(root, cancellationToken);
        SnmpObjectReference asked = Mib?.Resolve(root) ?? root;
        IAsyncEnumerable<SnmpVariableSample> mine = _reads.WalkAsync(asked, cancellationToken).Select(sample => sample.StampedBy(Target));
        IAsyncEnumerable<SnmpVariableSample>[] others = [.. Children.Where(child => child is not SnmpVariableScope).Select(child => child.WalkAsync(asked, cancellationToken))];
        return others.Length == 0 ? mine : new[] { mine }.Concat(others).ToAsyncEnumerable().SelectMany(answer => answer);
    }

    /// <inheritdoc/>
    /// <remarks>One SET on the device's channel, so the bindings are applied together or not at all (RFC 3416 §4.2.5), whatever its branches. A refusal is thrown.</remarks>
    public override IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (IsRecomposed) return Now.SetAsync(values, cancellationToken);
        return SnmpWrites.Through(_writes, Mib, Name, values, cancellationToken).Select(sample => sample.StampedBy(Target));
    }

    /// <inheritdoc/>
    /// <remarks>Answered by <see cref="GetAsync"/> or <see cref="FathomContainer.WalkAsync"/> directly: a target's branches are not levels a query descends, they are the slices of one PDU.</remarks>
    public override IAsyncEnumerable<SnmpVariableSample> QueryAsync(FathomQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (IsRecomposed) return Now.QueryAsync(query, cancellationToken);
        if (!query.Admits(Name, FathomTier.Target)) return AsyncEnumerable.Empty<SnmpVariableSample>();
        return query.Walks is { } branch ? WalkAsync(branch, cancellationToken) : GetAsync(query.Objects, cancellationToken);
    }


    /// <inheritdoc/>
    /// <remarks>
    /// <b>The target is the micro-scheduler, and the collection is the batch.</b> This node's branches share
    /// one channel, so the branches due at one cadence become one poll carrying the union of their slices —
    /// every due object in one PDU per tick, by composition. Nothing coalesces requests afterwards. Each object
    /// is the nearest branch's that covers it, taking that branch's words; an object no branch covers is polled
    /// with the target's own. A child that is not a branch watches on its own.
    /// <see cref="FathomPollPlan.Declared"/> is answered with this device's variables (<see cref="Pulls"/>).
    /// </remarks>
    public override FathomMonitor Watch(FathomPollPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (IsRecomposed) return Now.Watch(plan);
        if (plan.IsDeclared)
        {
            if (Mib is not null) plan = plan with { Objects = Mib.Resolve(plan.Objects) };
            return Root is not null ? base.Watch(plan) : FathomMonitor.Merge([.. Declared(plan).Where(pulled => plan.Asks(pulled.Objects)).Select(Watch)]);
        }

        if (Mib is not null) plan = plan with { Objects = Mib.Resolve(plan.Objects) };
        plan = Implemented(plan);
        // The tree's word, then enforcement over it: a policy's cadence beats the variable's own and the tree's.
        FathomPollPlan mine = plan.With(PollOverrides).Enforce(Enforced);

        var batches = new Dictionary<FathomPollPlan, List<SnmpObjectReference>>();
        List<FathomMonitor> monitors = [];
        // Each object to the nearest branch covering it -- the longest prefix -- so two branches that nest poll it once.
        ILookup<int, SnmpObjectReference> owned = mine.Objects.ToLookup(Owner);
        for (int index = 0; index < Children.Count; index++)
        {
            FathomPollPlan slot = Slot(mine, index, Children.Count);
            if (Children[index] is not ISnmpVariableScope branch)
            {
                monitors.Add(Children[index].Watch(slot));
                continue;
            }

            if (!owned.Contains(index)) continue;
            FathomPollPlan refined = branch.Refine(slot with { Objects = [.. owned[index]] });
            if (refined.Objects.Count == 0) continue;
            Batch(refined);
        }

        // What no branch covers is still this device's to poll, with its own words: a variable never waits on a branch.
        if (owned.Contains(-1)) Batch(mine with { Objects = [.. owned[-1]] });

        foreach ((FathomPollPlan shape, List<SnmpObjectReference> objects) in batches)
            monitors.Add(FathomPoll.Start(shape with { Objects = [.. objects.Distinct()] }, _reads, _clock, _polls, Name, _metrics));

        return FathomMonitor.Merge(monitors).StampedBy(Target);

        void Batch(FathomPollPlan refined)
        {
            FathomPollPlan shape = refined with { Objects = FathomPollPlan.NoObjects };
            if (!batches.TryGetValue(shape, out List<SnmpObjectReference>? objects)) batches[shape] = objects = [];
            objects.AddRange(refined.Objects);
        }
    }

    // The index of the nearest branch covering an object -- the longest prefix -- or -1 when none does.
    private int Owner(SnmpObjectReference @object)
    {
        int owner = -1, depth = -1;
        for (int index = 0; index < Children.Count; index++)
            if (Children[index] is ISnmpVariableScope branch && branch.Branch.Covers(@object) && branch.Branch.Oid.Length > depth)
                (owner, depth) = (index, branch.Branch.Oid.Length);
        return owner;
    }

    // RFC 2580 §6.5.2.3: what the device's own capabilities statement says it does not implement is never asked for. The
    // identity is the one this node was composed with, and a new identity composes a new node, so this is decided once
    // per poll, not per tick.
    private FathomPollPlan Implemented(FathomPollPlan plan)
    {
        if (Target.Identity is not { NotImplemented.Count: > 0 } identity) return plan;
        SnmpMib mib = Mib ?? SnmpMib.Default;
        SnmpObjectReference[] skipped = [.. plan.Objects.Where(reference => reference.IsResolved && mib.Find(reference.Oid) is { } definition && identity.NotImplemented.Contains(definition.Name))];
        if (skipped.Length == 0) return plan;
        if (_polls is { } log && log.IsEnabled(LogLevel.Information))
        {
            string names = string.Join(", ", skipped.Select(reference => reference.Name));
            FathomLog.NotImplemented(log, Name, names);
        }
        return plan with { Objects = [.. plan.Objects.Except(skipped)] };
    }
}

/// <summary>
/// <b>Every target beneath a scope, however deep, by name</b> — <c>Targets["core-1"]</c> — and in tree order.
/// </summary>
/// <remarks>
/// The way to reach a target wherever it is, at every rung. A site's own indexer does the same beneath it
/// (<c>dallas["core-1"]</c>); an environment's indexer is by site and the root's by environment, so there this is
/// the one path.
/// </remarks>
public sealed class FathomTargetCollection : IReadOnlyList<IFathomTargetNode>
{
    private readonly IFathomTargetNode[] _targets;
    private readonly string _beneath;

    internal FathomTargetCollection(IEnumerable<IFathomTargetNode> targets, string beneath)
    {
        _targets = [.. targets];
        _beneath = beneath;
    }

    /// <summary>How many targets there are.</summary>
    public int Count => _targets.Length;

    /// <summary>The target at <paramref name="index"/>, in tree order.</summary>
    /// <param name="index">The position.</param>
    public IFathomTargetNode this[int index] => _targets[index];

    /// <summary>The target called <paramref name="name"/>; throws when none is, or when several are, with <see cref="TryGetValue"/> beside it.</summary>
    /// <param name="name">The target's name.</param>
    /// <exception cref="KeyNotFoundException">No target has that name.</exception>
    /// <exception cref="InvalidOperationException">Several targets, in different scopes, have that name; the message lists where.</exception>
    public IFathomTargetNode this[string name]
    {
        get
        {
            IFathomTargetNode[] named = Named(name);
            return named.Length switch
            {
                1 => named[0],
                0 => throw new KeyNotFoundException($"no target named '{name}' beneath '{_beneath}'"),
                _ => throw Shared(named, "a name says one target, so reach each through its scope (scope[\"name\"]), or give each its own name"),
            };
        }
    }

    /// <summary>
    /// Refuse a question whose answer is one per name when two targets have one name: the one's answer would hide the
    /// other's, or stand as the other's.
    /// </summary>
    /// <param name="consequence">What was not done, and what to do instead: the end of the message.</param>
    /// <exception cref="InvalidOperationException">Several targets have one name; the message lists where.</exception>
    internal void EnsureOnePerName(string consequence)
    {
        if (_targets.GroupBy(static node => node.Target.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(static named => named.Skip(1).Any()) is { } shared)
            throw Shared([.. shared], consequence);
    }

    private InvalidOperationException Shared(IFathomTargetNode[] named, string consequence)
        => new($"{named.Length} targets beneath '{_beneath}' are named '{named[0].Target.Name}', at {string.Join(", ", named.Select(Where))}; {consequence}");

    /// <summary>The target called <paramref name="name"/>, if exactly one is: a name several targets share says none of them.</summary>
    /// <param name="name">The target's name.</param>
    /// <param name="node">What was found.</param>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomTargetNode? node)
    {
        IFathomTargetNode[] named = Named(name);
        node = named.Length == 1 ? named[0] : null;
        return node is not null;
    }

    private IFathomTargetNode[] Named(string name)
        => [.. _targets.Where(candidate => string.Equals(candidate.Target.Name, name, StringComparison.OrdinalIgnoreCase))];

    private static string Where(IFathomTargetNode node) => node switch
    {
        FathomTargetNode target => target.Path.Replace('.', '/'),
        FathomDecoratedTargetNode decorated => Where(decorated.Undecorated),
        _ => node.Target.Name,
    };

    /// <inheritdoc/>
    public IEnumerator<IFathomTargetNode> GetEnumerator() => ((IEnumerable<IFathomTargetNode>)_targets).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// The scopes directly beneath a rung, addressed the way an operator addresses them — by name. A dictionary,
/// because a name here means exactly one scope, and the collection is what enforces that rather than a check
/// somebody has to remember to write.
/// </summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(FathomScopeCollection), nameof(FathomScopeCollection.Create))]
public sealed class FathomScopeCollection : IReadOnlyList<IFathomScope>
{
    private readonly IFathomScope[] _scopes;                                       // the order
    private readonly FrozenDictionary<string, IFathomScope> _named;                // the rule: a name is one scope

    /// <summary>The collection of these scopes: what a collection expression <c>[a, b]</c> builds, as the constructor does.</summary>
    /// <param name="items">The elements, in order.</param>
    public static FathomScopeCollection Create(ReadOnlySpan<IFathomScope> items) => new(items.ToArray());

    /// <summary>The collection of these scopes, in this order.</summary>
    /// <param name="scopes">The scopes.</param>
    /// <exception cref="ArgumentException">Two of the scopes have one name.</exception>
    public FathomScopeCollection(IEnumerable<IFathomScope> scopes)
    {
        _scopes = [.. scopes ?? throw new ArgumentNullException(nameof(scopes))];
        var named = new Dictionary<string, IFathomScope>(_scopes.Length, StringComparer.OrdinalIgnoreCase);
        foreach (IFathomScope scope in _scopes)
            if (!named.TryAdd(scope.Name, scope))
                throw new ArgumentException($"a scope named '{scope.Name}' is here twice; a name means one scope, as '{named[scope.Name].Name}' already is", nameof(scopes));
        _named = named.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>How many there are.</summary>
    public int Count => _scopes.Length;

    /// <summary>The scope at <paramref name="index"/>.</summary>
    /// <param name="index">The position.</param>
    public IFathomScope this[int index] => _scopes[index];

    /// <summary>The scope called <paramref name="name"/>.</summary>
    /// <param name="name">Its name.</param>
    public IFathomScope this[string name] =>
        TryGet(name, out IFathomScope? scope) ? scope : throw new KeyNotFoundException($"no scope named '{name}'");

    /// <summary>The scope called <paramref name="name"/>, if there is one.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="scope">What was found.</param>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomScope? scope)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _named.TryGetValue(name, out scope);
    }

    /// <inheritdoc/>
    public IEnumerator<IFathomScope> GetEnumerator() => ((IEnumerable<IFathomScope>)_scopes).GetEnumerator();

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
