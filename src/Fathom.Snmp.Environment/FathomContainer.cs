// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A node that contains other nodes.</b> The environment, a scope and a target are all this — only the
/// tier differs, and the tier only decides which provenance field gets stamped.
/// </summary>
/// <remarks>
/// <para>
/// Every method here is the same three lines: refine the plan with this node's overrides, hand it to the
/// children, merge what comes back. That repetition is the design working — a container has no behaviour of
/// its own, so there is nothing for a tier to get wrong and nothing to duplicate when a tier is added.
/// </para>
/// <para>
/// This is <b>not</b> a manager. It coordinates nothing: it holds children, refines a plan on the way down
/// and stamps a sample on the way up. The moment a container needs a method that reasons about its children
/// rather than delegating to them, the containment model has failed and the capability belongs in a node
/// type or a predicate instead.
/// </para>
/// </remarks>
public class FathomContainer : IFathomNode, IMibNaming, ISnmpFanOut
{
    private readonly FathomTier _tier;
    private SnmpMib? _mib;

    /// <summary>Which provenance field this node stamps.</summary>
    protected FathomTier Tier => _tier;

    /// <summary>The names this node can be asked in, if it was given any.</summary>
    protected SnmpMib? Mib => _mib;

    // The same, for the SDK's own question "what does this node name with?" (MibChannelExtensions.NamesWith).
    SnmpMib? IMibNaming.NamingMib => _mib;

    /// <summary>Create a container.</summary>
    /// <param name="name">What this node is called — the value it stamps onto samples passing up.</param>
    /// <param name="children">What it contains.</param>
    /// <param name="tier">Which provenance field it fills.</param>
    /// <param name="overrides">Its own word on a plan passing down, or <see langword="null"/> for none.</param>
    /// <param name="mib">
    /// The names this node can be asked in. Given at every level rather than only the root, because the depth
    /// you call at is the scope — a caller who addresses one rack must be able to name the same objects the
    /// whole environment can. Resolution is idempotent and the check for it is a cheap scan, so the topmost
    /// node does the work and the rest pass through.
    /// </param>
    /// <param name="configuration">The section of the configuration this node was composed from, live; empty when built in code.</param>
    public FathomContainer(
        string name,
        IReadOnlyList<IFathomNode> children,
        FathomTier tier = FathomTier.None,
        FathomPollOverrides? overrides = null,
        SnmpMib? mib = null,
        IConfiguration? configuration = null)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Children = children ?? throw new ArgumentNullException(nameof(children));
        _tier = tier;
        PollOverrides = overrides;
        _mib = mib;
        Configuration = configuration ?? None.GetSection(name);
    }

    // What a node built in code, from no configuration, holds: a section with nothing in it.
    private static readonly IConfigurationRoot None = new ConfigurationBuilder().Build();

    /// <inheritdoc/>
    public IConfiguration Configuration { get; }

    /// <summary>What this node is called.</summary>
    public string Name { get; private protected set; }

    /// <inheritdoc/>
    public IReadOnlyList<IFathomNode> Children
    {
        get => IsRecomposed ? Standing?.Own ?? [] : _children;
        private set => _children = value;
    }

    private IReadOnlyList<IFathomNode> _children = [];

    // What this node itself was composed with, whatever has taken its place since: what its end closes.
    private IReadOnlyList<IFathomNode> Own => _children;

    // ── a node a changed configuration composed again ───────────────────────────────────────────────

    private FathomEnvironments? _recomposed;
    private volatile Found? _standing;

    // What was found at this node's place, and in which composition: one object, so a reader on another thread sees both.
    private sealed record Found(int Composition, FathomContainer? Node);

    /// <summary>
    /// A changed configuration composed this node again, or dropped it: whoever still holds it is answered by the node
    /// that stands at its place now. It used to answer for itself, so a device moved to another address went on being read,
    /// and written, at the old one (beta BRK-011).
    /// </summary>
    /// <param name="root">The root that follows the configuration, which knows what stands there.</param>
    internal void Recomposed(FathomEnvironments root) => _recomposed = root;

    /// <summary>Whether this node has been composed again, or dropped, since it was handed out.</summary>
    private protected bool IsRecomposed => _recomposed is not null;

    /// <summary>The node that is this one now: itself while it stands, the one composed in its place after a change, <see langword="null"/> when the configuration no longer has it.</summary>
    internal FathomContainer? Standing
    {
        get
        {
            if (_recomposed is not { } root) return this;
            int now = root.Composition;
            if (_standing is not { } found || found.Composition != now)
                _standing = found = new Found(now, root.At(_place, this is FathomTargetNode ? Name : null));
            return found.Node;
        }
    }

    /// <summary>The node that is this one now, to be asked something.</summary>
    /// <exception cref="InvalidOperationException">The configuration no longer has it.</exception>
    private protected FathomContainer Now => Standing ?? throw new InvalidOperationException(
        $"the configuration no longer has '{(_place.IndexOf('/', StringComparison.Ordinal) is var root and >= 0 ? _place[(root + 1)..] : Name)}': it was removed or renamed since this was taken from the tree");

    /// <inheritdoc/>
    public FathomPollOverrides? PollOverrides { get; private protected set; }

    /// <inheritdoc/>
    /// <remarks>The plan is refined here and nowhere else; the children never learn who refined it.</remarks>
    public virtual FathomMonitor Watch(FathomPollPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (IsRecomposed) return Now.Watch(plan);
        if (_mib is not null) plan = plan with { Objects = _mib.Resolve(plan.Objects) };
        if (plan.IsDeclared)
        {
            // What the configuration polls is the root's to route: it knows the cadence and the slot every level above
            // gave each device, so what is watched here is the poll already running and not a second one beside it.
            if (Root is { } root) return root.Watch(plan, Beneath);
            // A view of a rooted tree (Where) asks each of its own, and what comes back is stamped to the root already.
            if (Children.Count > 0 && Children.All(static child => child is FathomContainer { Rooted: true }))
                return FathomMonitor.Merge(Children.Where(Stands).Select(child => child.Watch(plan)));
        }

        FathomPollPlan mine = plan.With(PollOverrides);

        // Spreading happens HERE and can happen nowhere else: this is the only point that knows both the
        // width its configuration asked for and how many children there are to divide it among. A stagger
        // applied lower down would give every sibling the same offset, which spreads nothing.
        // Stamped on the way back up, exactly as Gather stamps the query path. Both directions carry the
        // same samples to the same readers, so both owe the same provenance.
        IFathomNode[] standing = [.. Children.Where(Stands)];
        return FathomMonitor
            .Merge(standing.Select((child, index) => child.Watch(Slot(mine, index, standing.Length))))
            .StampedBy(Name, _tier);
    }

    // A view (Where) points at the nodes it was made of, and a device the configuration has since dropped is not of it now.
    private static bool Stands(IFathomNode node) => node is not FathomContainer { Standing: null };

    /// <summary>Whether a configuration composed this node, by a file or by <c>AddFathom(f =&gt; ...)</c>: its variables say what is polled.</summary>
    internal bool IsComposed => (Root ?? this as FathomEnvironments)?.Recomposer is not null;

    /// <summary>The root this node was composed under, which routes what the configuration polls; <see langword="null"/> for a node used by itself.</summary>
    internal FathomEnvironments? Root { get; private set; }

    /// <summary>Whether a declared watch of this node is its root's to route: under one, or a view of nodes that are.</summary>
    private bool Rooted => Root is not null || (Children.Count > 0 && Children.All(static child => child is FathomContainer { Rooted: true }));

    private string _place = string.Empty;

    /// <summary>Whether a route is at this node or beneath it. By place and not by instance, so a node held across a reload still finds its own.</summary>
    private bool Beneath(FathomRoute route)
        => route.Path.StartsWith(_place, StringComparison.Ordinal) && (route.Path.Length == _place.Length || route.Path[_place.Length] == '/');

    /// <summary>The node at a place beneath <paramref name="node"/>, a device or what holds devices.</summary>
    private protected static FathomContainer? Beneath(FathomContainer node, string place, bool target)
    {
        foreach (FathomContainer child in node.Children.OfType<FathomContainer>())
        {
            if (string.Equals(child._place, place, StringComparison.Ordinal) && child is FathomTargetNode == target) return child;
            if (child is not FathomTargetNode && place.StartsWith($"{child._place}/", StringComparison.Ordinal) && Beneath(child, place, target) is { } found) return found;
        }

        return null;
    }

    /// <summary>Tell every node beneath where it is under <paramref name="root"/>, in the words <see cref="Route"/> uses.</summary>
    private protected void Settle(FathomEnvironments root, string place)
    {
        foreach (FathomContainer child in Children.OfType<FathomContainer>())
        {
            child.Root = root;
            child._place = $"{place}/{child.Name}";
            child.Settle(root, child._place);
        }
    }

    /// <summary>Put other children beneath this node: what a changed configuration composed. The node keeps its name, tier and words.</summary>
    /// <param name="children">What it holds now.</param>
    /// <param name="mib">The corpus it answers in now; unchanged when <see langword="null"/>.</param>
    private protected void Replace(IReadOnlyList<IFathomNode> children, SnmpMib? mib = null)
    {
        Children = children ?? throw new ArgumentNullException(nameof(children));
        if (mib is not null) _mib = mib;
        OnReplaced();
    }

    /// <summary>Told after <see cref="Replace"/>, so a derived node can drop what it had walked and kept.</summary>
    private protected virtual void OnReplaced()
    {
    }

    /// <summary>
    /// The leaves a plan reaches beneath this node, each with the plan as every level refined it on the way
    /// down and the stamps of the levels it passed — the same walk <see cref="Watch"/> makes, laid flat, so
    /// a live merge can key what it holds by where it is and start or stop one leaf without the rest.
    /// </summary>
    /// <param name="plan">What to poll.</param>
    /// <param name="above">The stamps of the nodes above this one, root first.</param>
    /// <param name="path">Where this node is, for the key.</param>
    internal virtual IEnumerable<FathomRoute> Route(FathomPollPlan plan, ImmutableArray<(string Node, FathomTier Tier)> above, string path)
    {
        if (_mib is not null) plan = plan with { Objects = _mib.Resolve(plan.Objects) };
        FathomPollPlan mine = plan.With(PollOverrides);
        ImmutableArray<(string Node, FathomTier Tier)> stamps = above.Add((Name, _tier));
        IReadOnlyList<IFathomNode> children = Children;
        for (int index = 0; index < children.Count; index++)
        {
            IFathomNode child = children[index];
            FathomPollPlan slot = Slot(mine, index, children.Count);
            string where = $"{path}/{NameOf(child)}";
            if (child is FathomContainer container and not FathomTargetNode)
            {
                foreach (FathomRoute route in container.Route(slot, stamps, where)) yield return route;
            }
            else if (child is FathomTargetNode target)
            {
                // What is in force at the device is part of the route: a policy that takes effect or is released
                // changes the key, so the root's re-route restarts this leaf and no other; a denied device has no
                // route at all.
                if (target.Denied) continue;
                // The declared plan becomes the device's own variables here, one route each, so a variable an
                // observed policy appends or releases starts or stops that poll alone.
                if (slot.IsDeclared)
                {
                    foreach (FathomPollPlan pulled in target.Declared(slot).Where(pulled => slot.Asks(pulled.Objects)))
                        yield return new FathomRoute(where, child, pulled.Enforce(target.Enforced), stamps);
                    continue;
                }

                yield return new FathomRoute(where, child, slot.Enforce(target.Enforced), stamps);
            }
            else
            {
                yield return new FathomRoute(where, child, slot, stamps);
            }
        }

        static string NameOf(IFathomNode node) => node switch
        {
            FathomContainer container => container.Name,
            IFathomScope scope => scope.Name,
            ISnmpVariableScope branch => branch.Branch.ToString(),
            _ => node.GetType().Name,
        };
    }

    /// <summary>The plan as the <paramref name="index"/>th of <paramref name="count"/> children receives it, offset into this node's width.</summary>
    private protected static FathomPollPlan Slot(FathomPollPlan plan, int index, int count)
    {
        if (plan.Stagger <= TimeSpan.Zero || count <= 1) return plan;

        // Deterministic: the nth child always takes the nth slot, so a restart lands on the same spread and
        // two runs of one configuration behave alike. The width is consumed here, not passed further down.
        return plan with
        {
            Offset = plan.Offset + (plan.Stagger * index / count),
            Stagger = TimeSpan.Zero,
        };
    }

    /// <inheritdoc/>
    public virtual IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        if (IsRecomposed) return Now.GetAsync(objects, cancellationToken);
        IReadOnlyList<SnmpObjectReference> asked = _mib?.Resolve(objects) ?? objects;
        return GatherAsync(
            [.. Leaves(asked, static (mib, o) => mib.Resolve(o), [], static _ => true).Select(leaf => leaf.Stamped(AnsweredAsync(stop => leaf.Node.GetAsync(leaf.Ask, stop), leaf.Ask, leaf.Node, cancellationToken)))],
            cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The prune is one line and it is this node declining, not this node choosing for its children: each
    /// level asks the query whether <i>it</i> is admitted, so a scope the query excludes never opens a socket
    /// and never had to be reasoned about from above.
    /// </remarks>
    public virtual IAsyncEnumerable<SnmpVariableSample> QueryAsync(
        FathomQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (IsRecomposed) return Now.QueryAsync(query, cancellationToken);
        if (!query.Admits(Name, _tier)) return AsyncEnumerable.Empty<SnmpVariableSample>();
        FathomQuery asked = _mib is null ? query : query.Resolve(_mib);

        // Flattened first, exactly as Watch flattens through Route(): the admitted leaves beneath this
        // node, each with the stamps of the levels between here and it, merged ONCE. Descending instead --
        // each container merging its children's merges -- was watched under a debugger costing a bounded
        // channel, a pump task, a linked cancellation source and thirteen async frames per level, and a
        // record copy per sample per level on the way back up. The answer is identical; the merge is one.
        return GatherAsync(
            [.. Leaves(asked, static (mib, q) => q.Resolve(mib), [], container => container.Admits(query)).Select(leaf => leaf.Stamped(AnsweredAsync(stop => leaf.Node.QueryAsync(leaf.Ask, stop), leaf.Ask.Objects, leaf.Node, cancellationToken)))],
            cancellationToken);
    }

    /// <summary>
    /// The leaves an ask reaches beneath this node, each carrying the ask as the corpus nearest it resolved
    /// it and the stamps of the containers between here and it. A target is a leaf, as it is for a poll:
    /// it answers for its branches in one PDU rather than being descended into. A container the ask does
    /// not admit is never descended, which is the prune, done once on the way down.
    /// </summary>
    /// <typeparam name="TAsk">What travels down: a list of objects, a walk's root, or a query.</typeparam>
    /// <param name="ask">The ask, as resolved at this level.</param>
    /// <param name="resolve">How a level with a corpus resolves the ask before handing it further down.</param>
    /// <param name="above">The stamps of the containers between the node that was asked and this one.</param>
    /// <param name="admits">Whether a container beneath is admitted at all; every one, for a plain read.</param>
    private IEnumerable<FathomLeaf<TAsk>> Leaves<TAsk>(
        TAsk ask, Func<SnmpMib, TAsk, TAsk> resolve, ImmutableArray<(string Node, FathomTier Tier)> above, Func<FathomContainer, bool> admits)
    {
        foreach (IFathomNode child in Children.Where(Stands))
        {
            if (child is not FathomContainer container)
            {
                yield return new FathomLeaf<TAsk>(child, ask, above);
                continue;
            }

            if (!admits(container)) continue;
            TAsk asked = container._mib is null ? ask : resolve(container._mib, ask);
            ImmutableArray<(string Node, FathomTier Tier)> stamps = above.Add((container.Name, container._tier));

            if (container is FathomTargetNode)
            {
                yield return new FathomLeaf<TAsk>(container, asked, stamps);
                continue;
            }

            foreach (FathomLeaf<TAsk> leaf in container.Leaves(asked, resolve, stamps, admits))
                yield return leaf;
        }
    }

    /// <summary>Whether a query admits this node -- the check a node makes for itself, asked here on its behalf.</summary>
    private bool Admits(FathomQuery query) => query.Admits(Name, _tier);

    /// <inheritdoc/>
    public virtual IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
    {
        if (IsRecomposed) return Now.WalkAsync(root, cancellationToken);
        SnmpObjectReference asked = _mib?.Resolve(root) ?? root;
        return GatherAsync(
            [.. Leaves(asked, static (mib, r) => mib.Resolve(r), [], static _ => true).Select(leaf => leaf.Stamped(AnsweredAsync(stop => leaf.Node.WalkAsync(leaf.Ask, stop), [leaf.Ask], leaf.Node, cancellationToken)))],
            cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The same fan-out as a read: every device beneath is written at once, by its own channel, and one that refuses or
    /// does not answer says so as samples while the others are written.
    /// </remarks>
    public virtual IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (IsRecomposed) return Now.SetAsync(values, cancellationToken);
        SnmpObjectReference[] written = [.. values.Select(value => new SnmpObjectReference(value.Oid))];
        return GatherAsync(
            [.. Leaves(values, static (_, v) => v, [], static _ => true).Select(leaf => leaf.Stamped(AnsweredAsync(stop => leaf.Node.SetAsync(leaf.Ask, stop), written, leaf.Node, cancellationToken)))],
            cancellationToken);
    }

    // Asked by the write that answers with one value, before it sends anything.
    int ISnmpFanOut.Devices => this is FathomTargetNode ? 1 : Leaves(true, static (_, v) => v, [], static _ => true).Count();

    /// <summary>
    /// Whether a failure is a device's answer: what a peer or the network can cause (<see cref="SnmpException"/>, which
    /// is every protocol failure; a socket, a stream or a handshake that failed; a timeout; the leaf's own deadline). Those
    /// become failure samples and the read goes on. Anything else is a mistake in the program (a disposed object, a bad
    /// argument, a null) and is thrown to the reader: said as samples, a typed read across a scope would leave the
    /// device out and the mistake would look like a device that did not answer (design review API-04).
    /// </summary>
    private static bool IsTheDevices(Exception failed, CancellationToken reader) => failed
        is SnmpException or System.Net.Sockets.SocketException or IOException or TimeoutException or System.Security.Authentication.AuthenticationException
        || (failed is OperationCanceledException && !reader.IsCancellationRequested);

    /// <summary>
    /// <b>A leaf's answer, its failure included.</b> A leaf that fails -- before it returns a sequence, or after some of
    /// it -- answers with a failure for each object it was asked (<see cref="SnmpVariableSample.Failure"/>), by its own
    /// clock, and the read goes on with its siblings: a faulted source ends that source only (PHILOSOPHY-APPLIED §6.1),
    /// and the failure is an answer, not the merge's fault (§7.3). Its channel has already said it (1002). Cancellation
    /// is the reader leaving only when the reader has left; a leaf's own deadline that surfaces as one is a failure.
    /// </summary>
    /// <param name="ask">The question, put to the leaf.</param>
    /// <param name="asked">What the question named: the objects of a read, the root of a walk, a query's objects.</param>
    /// <param name="leaf">Who was asked, whose clock says when it failed.</param>
    /// <param name="cancellationToken">The reader's.</param>
    private static async IAsyncEnumerable<SnmpVariableSample> AnsweredAsync(
        Func<CancellationToken, IAsyncEnumerable<SnmpVariableSample>> ask,
        IReadOnlyList<SnmpObjectReference> asked,
        IFathomNode leaf,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IAsyncEnumerator<SnmpVariableSample>? reading = null;
        Exception? failure = null;
        try
        {
            try { reading = ask(cancellationToken).GetAsyncEnumerator(cancellationToken); }
            catch (Exception failed) when (IsTheDevices(failed, cancellationToken)) { failure = failed; }

            while (reading is not null && failure is null)
            {
                bool more;
                try { more = await reading.MoveNextAsync().ConfigureAwait(false); }
                catch (Exception failed) when (IsTheDevices(failed, cancellationToken))
                {
                    failure = failed;
                    break;
                }

                if (!more) break;
                yield return reading.Current;
            }
        }
        finally
        {
            if (reading is not null) await reading.DisposeAsync().ConfigureAwait(false);
        }

        if (failure is null) yield break;
        var target = leaf as FathomTargetNode;
        DateTimeOffset at = (target?.Clock ?? TimeProvider.System).GetUtcNow();
        foreach (SnmpObjectReference @object in asked) yield return SnmpVariableSample.FromFailure(@object, failure, at) with { AnsweredBy = target?.Target };
    }

    // How many devices one read asks at a time: what the configuration's exchange has slots for, and every one when nothing says.
    // A view (Where) has no root of its own, and is as wide as the tree its devices are in.
    private int Width => (Root ?? this as FathomEnvironments ?? Leaves(true, static (_, v) => v, [], static _ => true).Select(leaf => (leaf.Node as FathomContainer)?.Root).FirstOrDefault())
        is { LastOptions: { } options }
            ? options.Environments.Values.Select(environment => environment.Exchange).Prepend(options.Exchange ?? new SnmpExchangeOptions()).OfType<SnmpExchangeOptions>().Min(exchange => exchange.ResolveInFlight()) ?? int.MaxValue
            : int.MaxValue;

    /// <summary>
    /// Ask every child the same question at once, merge what comes back as it arrives, and stamp it. The
    /// merge is a <see cref="Channel{T}"/>: one writer per child, one reader — the BCL's own N-way merge,
    /// since its async LINQ has none. Bounded to one answer in flight per child, so a slow reader paces the
    /// children rather than buffering an environment's worth of samples; a reader that leaves early stops them.
    /// </summary>
    private async IAsyncEnumerable<SnmpVariableSample> GatherAsync(
        IReadOnlyList<IAsyncEnumerable<SnmpVariableSample>> answers,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (answers.Count == 0) yield break;

        Channel<SnmpVariableSample> merged = Channel.CreateBounded<SnmpVariableSample>(
            new BoundedChannelOptions(answers.Count) { SingleReader = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task answering = AnswerAsync([.. answers], merged.Writer, Width, stop.Token);
        try
        {
            await foreach (SnmpVariableSample sample in merged.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return sample.StampedBy(Name, _tier);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await answering.ConfigureAwait(false);   // never faults: a child's failure is the channel's, a cancel is swallowed
        }
    }

    /// <summary>Every child's answer copied into one writer; the writer completes when the last child has answered.</summary>
    private static async Task AnswerAsync(
        IAsyncEnumerable<SnmpVariableSample>[] answers, ChannelWriter<SnmpVariableSample> writer, int width, CancellationToken stop)
    {
        try
        {
            // No wider than the exchange has slots: past them a device was refused here and never asked, and its answer was
            // missing as a silent device's is (beta BRK-009).
            if (answers.Length > width)
                await Parallel.ForEachAsync(answers, new ParallelOptions { MaxDegreeOfParallelism = width, CancellationToken = stop }, async (answer, token) => await CopyAsync(answer, writer, token).ConfigureAwait(false)).ConfigureAwait(false);
            else await Task.WhenAll(answers.Select(answer => CopyAsync(answer, writer, stop))).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // the reader left
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private static async Task CopyAsync(
        IAsyncEnumerable<SnmpVariableSample> answer, ChannelWriter<SnmpVariableSample> writer, CancellationToken stop)
    {
        try
        {
            await foreach (SnmpVariableSample sample in answer.WithCancellation(stop).ConfigureAwait(false))
                await writer.WriteAsync(sample, stop).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // whatever a child throws is the reader's to see, now, as the merge's fault; its siblings stop when the reader leaves
        catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
        {
            writer.TryComplete(failure);
        }
    }

    /// <inheritdoc/>
    public virtual async ValueTask DisposeAsync()
    {
        foreach (IFathomNode child in Own) await child.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// One leaf a read reaches: what it is, the ask as the corpus nearest it resolved it, and the stamps of the
/// containers between the node that was asked and this one -- the read-path twin of <see cref="FathomRoute"/>.
/// </summary>
/// <typeparam name="TAsk">What travelled down to it.</typeparam>
/// <param name="Node">The leaf: a target, a branch, a channel, a decorator, a stand-in in a test.</param>
/// <param name="Ask">The ask as resolved by the nearest corpus above the leaf.</param>
/// <param name="Stamps">The containers above, outermost first, each with the field it stamps.</param>
internal readonly record struct FathomLeaf<TAsk>(IFathomNode Node, TAsk Ask, ImmutableArray<(string Node, FathomTier Tier)> Stamps)
{
    /// <summary>
    /// The leaf's samples, stamped as the path would have stamped them -- in one <c>with</c> per sample rather
    /// than one per level. Each tier keeps the value nearest the leaf, which is what applying the stamps
    /// innermost-first with <c>??</c> produced when every level stamped for itself.
    /// </summary>
    /// <param name="samples">What the leaf answered.</param>
    public IAsyncEnumerable<SnmpVariableSample> Stamped(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        if (Stamps.IsEmpty) return samples;

        string? environment = null, scope = null, target = null;
        for (int i = Stamps.Length - 1; i >= 0; i--)
        {
            (string node, FathomTier tier) = Stamps[i];
            switch (tier)
            {
                case FathomTier.Environment: environment ??= node; break;
                case FathomTier.Scope: scope = scope is null ? node : $"{node}/{scope}"; break;   // the path, as StampedBy builds it
                case FathomTier.Target: target ??= node; break;
                default: break;
            }
        }

        return samples.Select(sample => sample with
        {
            Environment = sample.Environment ?? environment,
            Scope = sample.Scope is null ? scope : scope is null ? sample.Scope : $"{scope}/{sample.Scope}",
            Target = sample.Target ?? target,
        });
    }
}

/// <summary>One leaf a plan reaches: where it is, what it is, the plan as refined on the way, and the stamps of the levels above.</summary>
/// <param name="Path">Where in the tree, root first, names joined by <c>/</c>.</param>
/// <param name="Node">The leaf — a target, or a node that watches for itself.</param>
/// <param name="Plan">The plan as every level above refined it.</param>
/// <param name="Stamps">The nodes above, root first, each with the stamp it sets.</param>
internal readonly record struct FathomRoute(string Path, IFathomNode Node, FathomPollPlan Plan, ImmutableArray<(string Node, FathomTier Tier)> Stamps)
{
    /// <summary>What identifies this leaf's poll: its place and its plan. A different plan at the same place is a different poll.</summary>
    public string Key => $"{Path}|{Plan.Signature}";

    /// <summary>Start it: the leaf watches its plan, and the samples are stamped by every level above, nearest first.</summary>
    public FathomMonitor Watch()
    {
        FathomMonitor monitor = Node.Watch(Plan);
        for (int i = Stamps.Length - 1; i >= 0; i--) monitor = monitor.StampedBy(Stamps[i].Node, Stamps[i].Tier);
        return monitor;
    }
}
