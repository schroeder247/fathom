// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A variable as a device polls it</b>: what it is called, the objects it names, resolved, and its own cadence when
/// it says one. A device's pulls are settled when it is composed (each object once, at the nearest variable's cadence)
/// and answer <see cref="FathomPollPlan.Declared"/>.
/// </summary>
/// <param name="Name">The variable's name: its <see cref="SnmpVariableOptions.Name"/>, or its first object's.</param>
/// <param name="Objects">What to read on each tick.</param>
/// <param name="Interval">The variable's own cadence, which the tree does not override; the tree's when <see langword="null"/>.</param>
public sealed record FathomPull(string Name, IReadOnlyList<SnmpObjectReference> Objects, TimeSpan? Interval)
{
    /// <summary>Each variable as a pull, its objects resolved against <paramref name="mib"/>; a variable naming nothing is left out.</summary>
    /// <param name="variables">The variables.</param>
    /// <param name="mib">What the names resolve against.</param>
    internal static IEnumerable<FathomPull> Of(IEnumerable<SnmpVariableOptions> variables, SnmpMib mib)
        => variables
            .Where(variable => variable.Objects.Count > 0)
            .Select(variable => new FathomPull(variable.Name ?? variable.Objects[0], mib.Resolve([.. variable.Objects.Select(SnmpObjectReference.FromString)]), variable.Interval));

    /// <summary>
    /// <b>The variables a device polls, settled: each object once, at the nearest variable that named it.</b> The levels
    /// arrive outermost first, so a later variable naming an object already named re-paces it rather than polling it
    /// twice — the same rule every word follows. What is left stays with the variable that named it last, so a
    /// variable keeps its name and its objects due together stay one plan, and one PDU.
    /// </summary>
    /// <param name="variables">The variables in force at the device, outermost first.</param>
    /// <param name="mib">What the names resolve against.</param>
    internal static IReadOnlyList<FathomPull> Settle(IEnumerable<SnmpVariableOptions> variables, SnmpMib mib)
    {
        var nearest = new Dictionary<Oid, (SnmpObjectReference Object, string Name, TimeSpan? Interval, int Order)>();
        int order = 0;
        foreach (FathomPull pull in Of(variables, mib))
            foreach (SnmpObjectReference @object in pull.Objects)
                nearest[@object.Oid] = (@object, pull.Name, pull.Interval, nearest.TryGetValue(@object.Oid, out var already) ? already.Order : order++);

        return [.. nearest.Values
            .OrderBy(one => one.Order)
            .GroupBy(one => (one.Name, one.Interval))
            .Select(same => new FathomPull(same.Key.Name, [.. same.Select(one => one.Object)], same.Key.Interval))];
    }
}
