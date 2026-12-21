// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>What one entry of a device's <see cref="IFathomTargetNode.InForce"/> is.</summary>
public enum FathomInForceKind
{
    /// <summary>A variable: objects the device pulls.</summary>
    Variable,

    /// <summary>A policy: enforcement applied to the device, or armed to apply while its <c>Observed</c> condition holds.</summary>
    Policy,
}

/// <summary>
/// <b>One thing in force at a device, and the level that put it there.</b> Composition walks a device's path once and
/// keeps what it found on the node — every variable it pulls and every policy in force, each with where it was
/// assigned — so the node, <c>fathom config show --target</c> and the cmdlets read one answer to "why is this here".
/// </summary>
/// <param name="Kind">A variable or a policy.</param>
/// <param name="Name">The variable's name (its first object when it names none) or the policy's.</param>
/// <param name="AssignedAt">Where it came from: <c>environment lab</c>, <c>scope lab/dc-a</c>, <c>target row</c>, or
/// <c>policy deep</c> for a variable a policy appended.</param>
public sealed record FathomInForce(FathomInForceKind Kind, string Name, string AssignedAt)
{
    /// <summary>A variable's objects, as written; empty for a policy.</summary>
    public IReadOnlyList<string> Objects { get; init; } = [];

    /// <summary>
    /// The interval a variable is pulled at: a policy's when one enforces it (<see cref="IntervalBy"/> names it), else the
    /// variable's own; <see langword="null"/> when it runs at the tree's cadence.
    /// </summary>
    public TimeSpan? Interval { get; init; }

    /// <summary>The policy that enforces <see cref="Interval"/> over the variable's own, <c>policy fast</c>; <see langword="null"/> when none does.</summary>
    public string? IntervalBy { get; init; }

    /// <summary>A policy that applies only while its <c>Observed</c> condition holds, rather than always.</summary>
    public bool Armed { get; init; }

    /// <inheritdoc/>
    public override string ToString()
        => $"{Kind} {Name} at {AssignedAt}" + (Objects.Count > 0 ? $": {string.Join(", ", Objects)}" : "") + (Armed ? " (armed)" : "");
}
