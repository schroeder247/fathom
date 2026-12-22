// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// <b>What travels down the tree.</b> A plan names the objects to read and carries the cadence resolved so
/// far; each node it passes refines it and hands it on, so the deepest node that speaks has the last word —
/// unless the plan's cadence is a variable's own, which no level of the tree overrides.
/// </summary>
/// <remarks>
/// Immutable, so a node applying its overrides makes a copy for its own subtree and cannot disturb a sibling
/// branch. That is what allows one <c>Watch</c> at the root to mean four different cadences in four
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
    /// its channel, each object at the cadence of the variable that declared it. What the data plane watches at the
    /// root; observed at one target, it polls that target's variables alone.
    /// </summary>
    public static FathomPollPlan Declared { get; } = new(NoObjects, TimeSpan.FromMinutes(1)) { IsDeclared = true };

    /// <summary>Whether this is <see cref="Declared"/>, refined: the objects are each target's own, not the plan's.</summary>
    public bool IsDeclared { get; init; }

    /// <summary>
    /// <see cref="Declared"/>, of these objects alone: the polls the configuration's variables already declare that read any
    /// of them. It never adds a poll, so a device that polls none of them contributes nothing.
    /// </summary>
    /// <param name="objects">What to watch.</param>
    public static FathomPollPlan DeclaredOf(params IReadOnlyList<SnmpObjectReference> objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return Declared with { Objects = objects };
    }

    /// <summary>Whether a poll of <paramref name="polled"/> reads anything a declared plan asks for; everything, when it names no objects.</summary>
    internal bool Asks(IReadOnlyList<SnmpObjectReference> polled)
        => Objects.Count == 0 || polled.Any(one => Objects.Any(asked => asked.Covers(one) || one.Covers(asked)));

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
