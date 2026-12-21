// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>A name, resolved where it is used.</b> A bare <c>sysDescr.0</c> becomes its position in the MIB on the way down, so a
/// channel, a twin or a set given a name reads the OID it means, and one the corpus does not know is refused naming it.
/// </summary>
public static class SnmpMibReferences
{
    /// <summary>
    /// Resolve every unresolved reference, or say plainly which one could not be.
    /// </summary>
    /// <param name="mib">The MIB to resolve against.</param>
    /// <param name="objects">What the caller asked for.</param>
    public static IReadOnlyList<SnmpObjectReference> Resolve(
        this SnmpMib mib, IReadOnlyList<SnmpObjectReference> objects)
    {
        ArgumentNullException.ThrowIfNull(mib);
        ArgumentNullException.ThrowIfNull(objects);

        // The common case is that everything is already a position, so nothing is allocated for it.
        return objects.All(o => o.IsResolved) ? objects : [.. objects.Select(mib.Resolve)];
    }

    /// <summary>Resolve one reference, or throw naming it.</summary>
    /// <param name="mib">The MIB to resolve against.</param>
    /// <param name="reference">What the caller asked for.</param>
    public static SnmpObjectReference Resolve(this SnmpMib mib, SnmpObjectReference reference)
    {
        ArgumentNullException.ThrowIfNull(mib);
        if (reference.IsResolved) return reference;

        SnmpObjectReference resolved = mib.Reference(reference.Name);
        return resolved.IsResolved ? resolved : throw mib.Unknown(reference.Name);
    }

    /// <summary>
    /// <b>The instance a write of this reference changes.</b> A scalar's name means its one instance, <c>.0</c>
    /// (RFC 2578 §7.1.12): <c>sysLocation</c> writes <c>sysLocation.0</c>, as it reads it. Anything else is written
    /// exactly as given — a column's instance names its row (<c>ifAdminStatus.3</c>); a column alone names no one
    /// instance, and the agent says so. What a confirmation names, so it names what will change.
    /// </summary>
    /// <param name="mib">The MIB that says what the reference is.</param>
    /// <param name="reference">What the caller asked to write.</param>
    public static SnmpObjectReference Instance(this SnmpMib mib, SnmpObjectReference reference)
    {
        ArgumentNullException.ThrowIfNull(mib);
        SnmpObjectReference resolved = mib.Resolve(reference);
        return mib.Find(resolved.Oid) is { Kind: MibNodeKind.Scalar } scalar && scalar.Oid == resolved.Oid
            ? new SnmpObjectReference($"{scalar.Name}.0", resolved.Oid.Append(0))
            : resolved;
    }
}
