// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// What one level wants to say about a plan passing through it. Every member is nullable, and that is the
/// mechanism rather than a convenience: a level with nothing to say leaves them null, the plan passes through
/// unchanged, and no node has to know whether it is the one being overridden.
/// </summary>
/// <remarks>
/// Only the words a <i>plan</i> carries: how often, and how wide the first ticks spread. How the wire behaves —
/// timeout, retransmits, the breaker — is settled on the target's channel once (<see cref="SnmpReach"/>), because a
/// device has one conversation however many branches poll it, and a branch's word about it reached nothing.
/// </remarks>
/// <param name="Interval">How often to poll, when this level decides that.</param>
/// <param name="Stagger">
/// How <b>widely</b> to spread the first tick across the children of this level — a width, not an offset.
/// A scope holding five hundred targets that all tick together is a stampede the targets see, not a detail,
/// and the level that knows how many children there are is the only one that can spread them: it divides
/// this width among them and hands each child its own <see cref="FathomPollPlan.Offset"/>.
/// </param>
public sealed record FathomPollOverrides(
    TimeSpan? Interval = null,
    TimeSpan? Stagger = null);

/// <summary>
/// <b>What travels down the tree.</b> A plan names the objects to read and carries the cadence resolved so
/// far; each node it passes refines it and hands it on, so the deepest node that speaks has the last word —
/// unless the plan's cadence is a variable's own, which no level of the tree overrides.
/// </summary>
/// <remarks>
/// Immutable, so a node applying its overrides makes a copy for its own subtree and cannot disturb a sibling
/// branch. That is what allows one <c>Observe</c> at the root to mean four different cadences in four
/// different racks without anything resolving a precedence table.
/// </remarks>
/// <param name="Objects">What to read on each tick.</param>
/// <param name="Interval">How often, as resolved by every level so far.</param>
public sealed record FathomPollPlan(IReadOnlyList<SnmpObjectReference> Objects, TimeSpan Interval)
{
    /// <summary>The one empty object list, so two plans with nothing to read compare equal on their shape alone.</summary>
    internal static IReadOnlyList<SnmpObjectReference> NoObjects { get; } = [];

    /// <summary>
    /// <b>The plan that asks every device to poll what its variables declare.</b> It names no objects: each level it
    /// passes refines its cadence as any plan's, and each target answers it with its own variables — the pull bound to
    /// its channel, each object at the cadence of the variable that declared it. What the data plane observes at the
    /// root; observed at one target, it polls that target's variables alone.
    /// </summary>
    public static FathomPollPlan Declared { get; } = new(NoObjects, TimeSpan.FromMinutes(1)) { IsDeclared = true };

    /// <summary>Whether this is <see cref="Declared"/>, refined: the objects are each target's own, not the plan's.</summary>
    public bool IsDeclared { get; init; }

    /// <summary>
    /// Whether <see cref="Interval"/> is the variable's own word, which the tree's cadence words do not override:
    /// a variable that says how often polls that often wherever it is in force, and the tree's words are the
    /// default for a variable that says nothing. Enforcement (<see cref="Enforce"/>) beats both.
    /// </summary>
    public bool IntervalFixed { get; init; }

    /// <summary>The stagger width still to be divided among the children below.</summary>
    public TimeSpan Stagger { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// How long this branch of the tree waits before its <i>first</i> tick — the slot a parent gave it out
    /// of that parent's stagger width. Accumulates down the tree, so a target in a staggered scope inside a
    /// staggered environment is offset by both, and after the first tick it keeps its own cadence anchored
    /// where the offset put it.
    /// </summary>
    public TimeSpan Offset { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// Two plans are the same poll when they read the same objects, in the same order, with every setting the same. A
    /// record compares a list by reference and a poll does not, so <see cref="Objects"/> is compared element by element.
    /// </summary>
    /// <param name="other">The other plan.</param>
    public bool Equals(FathomPollPlan? other) => other is not null
        && Interval == other.Interval && IntervalFixed == other.IntervalFixed && Stagger == other.Stagger && Offset == other.Offset
        && IsDeclared == other.IsDeclared
        && Objects.SequenceEqual(other.Objects);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Interval);
        hash.Add(IntervalFixed);
        hash.Add(Stagger);
        hash.Add(Offset);
        hash.Add(IsDeclared);
        foreach (SnmpObjectReference @object in Objects) hash.Add(@object);
        return hash.ToHashCode();
    }

    /// <summary>The same plan as text, for the keys and the logs that name a poll: what <see cref="Equals(FathomPollPlan)"/> compares.</summary>
    internal string Signature
        => $"{(IsDeclared ? "declared|" : "")}{Interval:c}{(IntervalFixed ? "!" : "")}|{Stagger:c}|{Offset:c}|{string.Join(',', Objects.Select(o => o.ToString()))}";

    /// <summary>
    /// The plan as this node leaves it. The whole of hierarchical precedence is this one expression —
    /// there is no resolver, no priority table, and no node that needs to know its own depth.
    /// </summary>
    /// <param name="overrides">This node's contribution, or <see langword="null"/> for nothing to say.</param>
    public FathomPollPlan With(FathomPollOverrides? overrides) => overrides is null ? this : this with
    {
        Interval = IntervalFixed ? Interval : overrides.Interval ?? Interval,
        Stagger = overrides.Stagger ?? Stagger,
    };

    /// <summary>
    /// The plan as a policy leaves it: enforcement, which beats the watch's own cadence as it beats the
    /// tree's. The one word above <see cref="IntervalFixed"/>.
    /// </summary>
    /// <param name="enforced">What a policy in force at this node states, or <see langword="null"/> for nothing.</param>
    public FathomPollPlan Enforce(FathomPollOverrides? enforced) => enforced is null ? this : this with
    {
        Interval = enforced.Interval ?? Interval,
        IntervalFixed = IntervalFixed || enforced.Interval is not null,
        Stagger = enforced.Stagger ?? Stagger,
    };
}
