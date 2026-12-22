// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A branch of the object tree, with its own policy and its own channel.</b> The tier that makes a target
/// a pure container: a routing table and <c>sysDescr</c> do not deserve the same timeout or the same cadence,
/// and the place to say so is the branch itself rather than a lookup table on the target above it.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is where OID filtering falls out.</b> A plan arrives naming whatever it names; this node keeps the
/// objects it covers and ignores the rest, and a node covering none of them returns
/// <see cref="FathomMonitor.Empty"/>. Nothing above it writes a condition, nothing consults a dispatch table,
/// and a plan that spans three branches is simply served by three of these — each polling its own subset on
/// its own cadence.
/// </para>
/// <para>
/// The channel is passed in rather than owned, because several branches of one target share a channel. That
/// is what lets four branches become one PDU instead of four datagrams: the sharing is a fact about the
/// target, so it belongs to the target.
/// </para>
/// </remarks>
public sealed class SnmpVariableScope : ISnmpVariableScope
{
    private readonly ISnmpQueryable _channel;
    private readonly ISnmpWritable? _writes;
    private readonly TimeProvider _clock;
    private readonly SnmpMib? _mib;

    /// <summary>Create a branch.</summary>
    /// <param name="branch">The subtree this node owns — every object at or beneath it.</param>
    /// <param name="channel">The wire, shared with this target's other branches.</param>
    /// <param name="overrides">This branch's word on a plan passing through, or <see langword="null"/>.</param>
    /// <param name="clock">The clock this branch polls by when it is observed directly; the system clock by default.</param>
    /// <param name="mib">What a name resolves against when this branch is asked directly; <see langword="null"/> for positions only.</param>
    /// <param name="configuration">The section of the configuration this node was composed from, live; empty when built in code.</param>
    /// <param name="enforced">The cadence a policy assigned to this branch enforces, over the plan's own; <see langword="null"/> for none.</param>
    public SnmpVariableScope(
        SnmpObjectReference branch,
        ISnmpQueryable channel,
        FathomPollOverrides? overrides = null,
        TimeProvider? clock = null,
        SnmpMib? mib = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null,
        FathomPollOverrides? enforced = null)
    {
        Branch = branch;
        Enforced = enforced;
        // Names resolve at the top, and the top is wherever a caller enters: reached directly, the leaf is the top.
        _mib = mib;
        // A branch that knows its MIB reads names by it, over whatever channel it was given: a poll of sysName or ifTable
        // means what a read of it means, a twin's node included.
        ArgumentNullException.ThrowIfNull(channel);
        _channel = channel.Knowing(mib ?? channel.NamesWith());
        _writes = channel as ISnmpWritable;
        PollOverrides = overrides;
        _clock = clock ?? TimeProvider.System;
        Configuration = configuration ?? None.GetSection(branch.ToString());
    }

    private static readonly Microsoft.Extensions.Configuration.IConfigurationRoot None = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();

    /// <inheritdoc/>
    public Microsoft.Extensions.Configuration.IConfiguration Configuration { get; }

    /// <summary>The target this branch is one of, whose variables are what a declared watch of it reads.</summary>
    internal FathomTargetNode? Owner { get; set; }

    /// <summary>The subtree this node owns.</summary>
    public SnmpObjectReference Branch { get; }

    /// <inheritdoc/>
    /// <remarks>A branch is a leaf: the wire is beneath it, not another node.</remarks>
    public IReadOnlyList<IFathomNode> Children => [];

    /// <inheritdoc/>
    public FathomPollOverrides? PollOverrides { get; }

    /// <summary>The cadence a policy assigned to this branch enforces — over the watch's own and the tree's; <see langword="null"/> for none.</summary>
    public FathomPollOverrides? Enforced { get; }

    /// <summary>Which of <paramref name="objects"/> this branch covers. Empty means the plan is not ours.</summary>
    /// <remarks>Internal, not private: the target above unions its branches' slices into one PDU, for a read as for a poll.</remarks>
    internal IReadOnlyList<SnmpObjectReference> Mine(IReadOnlyList<SnmpObjectReference> objects)
        => [.. objects.Where(Branch.Covers)];

    /// <summary>
    /// The plan as this branch leaves it: its own word applied, and its objects narrowed to what it covers.
    /// Refined here and nowhere else — the branch is the last node the plan passes, so its word is final.
    /// An empty object list means the plan is not this branch's.
    /// </summary>
    /// <param name="plan">The plan as it arrived.</param>
    public FathomPollPlan Refine(FathomPollPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.With(PollOverrides).Enforce(Enforced) with { Objects = Mine(_mib?.Resolve(plan.Objects) ?? plan.Objects) };
    }

    /// <inheritdoc/>
    public FathomMonitor Watch(FathomPollPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IsDeclared)
        {
            // What the configuration polls is the target's, and a poll of several objects may read more than this branch covers.
            IReadOnlyList<SnmpObjectReference> asked = plan.Objects.Count == 0 ? [Branch] : Mine(_mib?.Resolve(plan.Objects) ?? plan.Objects);
            return asked.Count == 0 || Owner is null ? FathomMonitor.Empty : Owner.Watch(plan with { Objects = asked }).Within(Branch.Covers);
        }

        FathomPollPlan refined = Refine(plan);
        return refined.Objects.Count == 0 ? FathomMonitor.Empty : FathomPoll.Start(refined, _channel, _clock);
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        IReadOnlyList<SnmpObjectReference> mine = Mine(_mib?.Resolve(objects) ?? objects);
        return mine.Count == 0 ? AsyncEnumerable.Empty<SnmpVariableSample>() : _channel.GetAsync(mine, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A walk is served when the requested subtree and this branch overlap in either direction: asking for
    /// <c>system</c> reaches a branch rooted at <c>sysDescr</c>, and asking for <c>sysDescr</c> reaches a
    /// branch rooted at <c>system</c>. Anything disjoint is not ours.
    /// </remarks>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
    {
        SnmpObjectReference asked = _mib?.Resolve(root) ?? root;
        return Branch.Covers(asked) || asked.Covers(Branch)
            ? _channel.WalkAsync(Branch.Covers(asked) ? asked : Branch, cancellationToken)
            : AsyncEnumerable.Empty<SnmpVariableSample>();
    }

    /// <inheritdoc/>
    /// <remarks>A branch writes what it covers. Anything outside it is refused before a byte is sent, never dropped: a write left out would read as one that was made.</remarks>
    public IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (Varbind value in values)
            if (!Branch.Covers(new SnmpObjectReference(value.Oid)))
                throw new SnmpRefusedException($"'{Branch.Name}' does not cover {value.Oid}; write it on the target");
        return SnmpWrites.Through(_writes, _mib, Branch.Name, values, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        // The channel is the target's, not this branch's — several branches share it, so none may close it.
        return ValueTask.CompletedTask;
    }
}
