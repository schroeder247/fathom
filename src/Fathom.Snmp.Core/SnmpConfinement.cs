// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// <b>Where a guarded source may read and write</b>: one or more subtrees, and the MIB their names are read by. One
/// check for a channel and for every node above it, so a confinement means the same wherever it was set.
/// </summary>
/// <param name="mib">How names resolve.</param>
/// <param name="subtrees">Where it may read and write.</param>
internal sealed class SnmpConfinement(SnmpMib mib, IEnumerable<SnmpObjectReference> subtrees)
{
    private readonly SnmpObjectReference[] _within = [.. subtrees.Select(mib.Resolve)];

    /// <summary>What the confinement's names resolve by.</summary>
    public SnmpMib Mib => mib;

    /// <summary>
    /// Whether an object is inside. Arc-wise, like every other containment question in the SDK — a string prefix would
    /// let <c>1.3.6.1.2.1.11</c> pass a confinement to <c>1.3.6.1.2.1.1</c>, which is the whole snmp branch escaping a
    /// confinement to the system group.
    /// </summary>
    /// <param name="resolved">The object, resolved.</param>
    public bool Covers(SnmpObjectReference resolved) => _within.Any(branch => branch.Covers(resolved));

    /// <summary>The object as resolved, or a refusal when it is outside.</summary>
    /// <remarks>
    /// Resolved before comparing, and answered as resolved. A bare string arrives with no OID at all, and an unresolved
    /// reference compares by NAME, which no branch would match: the confinement would refuse everything written in names
    /// while allowing everything written in digits. Handing the original on would make what is beneath resolve it again.
    /// </remarks>
    /// <param name="reference">What was asked for.</param>
    /// <param name="who">Who was asked, for the message.</param>
    /// <exception cref="SnmpRefusedException">It is outside.</exception>
    public SnmpObjectReference Checked(SnmpObjectReference reference, string who)
    {
        SnmpObjectReference asked = mib.Resolve(reference);
        return Covers(asked) ? asked : throw new SnmpRefusedException(
            $"'{who}' is confined to {string.Join(", ", _within.Select(branch => branch.Name))}; '{asked.Name}' is outside it");
    }
}
