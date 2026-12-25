// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What is on the label.</b> The vendor, model, software version and serial number a device gives for its chassis in
/// <c>entPhysicalTable</c> (ENTITY-MIB, RFC 6933) -- what a support call and an inventory ask for, where
/// <see cref="SnmpDeviceIdentity"/> is what the device registers and implements. Each is <see langword="null"/> when the
/// device leaves it out.
/// </summary>
/// <param name="Vendor">Who made it (<c>entPhysicalMfgName</c>).</param>
/// <param name="Model">The model (<c>entPhysicalModelName</c>).</param>
/// <param name="Version">The software it runs (<c>entPhysicalSoftwareRev</c>), else the version its <c>sysDescr</c> says.</param>
/// <param name="Serial">The serial number (<c>entPhysicalSerialNum</c>).</param>
public sealed partial record SnmpHardware(string? Vendor, string? Model, string? Version, string? Serial)
{
    /// <summary>A device that says nothing of its hardware.</summary>
    internal static SnmpHardware Unsaid { get; } = new(null, null, null, null);

    /// <summary>The version a description says: the word after "Version", as Cisco, Arista and HPE write it.</summary>
    /// <param name="description">The device's <c>sysDescr</c>.</param>
    internal static string? VersionIn(string? description)
        => description is not null && Versioned().Match(description) is { Success: true } said ? said.Groups[1].Value : null;

    [GeneratedRegex(@"\bversion:?\s+([^\s,;]*\d[^\s,;]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Versioned();
}

/// <summary>Reading a device's hardware.</summary>
public static class SnmpHardwareReads
{
    /// <summary>
    /// What a device says of its chassis: one walk of <c>entPhysicalClass</c> to find it, and one GET of its label and
    /// <c>sysDescr</c>. The first chassis is the device; the members of a stack are rows of the same table. A device with no
    /// ENTITY-MIB still answers the version its description says.
    /// </summary>
    /// <param name="device">The device: a channel, a target.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The device did not answer.</exception>
    public static async ValueTask<SnmpHardware> HardwareAsync(this ISnmpQueryable device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        Oid classes = EntityMib.EntPhysicalClass.Oid;
        (Oid Row, long Class)[] parts = await device.WalkAsync(classes, cancellationToken)
            .Where(sample => sample is { Failure: null, Value.IsException: false } && sample.Object.Oid.StartsWith(classes))
            .Select(sample => (sample.Object.Oid.Suffix(classes), sample.Value.AsInt64()))
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);

        // The chassis, else the stack its members are in, else whatever the device lists first.
        (Oid Row, long Class)? chassis = parts.Length == 0 ? null : parts.OrderBy(static part => (EntityMib.IANAPhysicalClass)part.Class switch
        {
            EntityMib.IANAPhysicalClass.Chassis => 0,
            EntityMib.IANAPhysicalClass.Stack => 1,
            _ => 2,
        }).First();

        SnmpObjectReference description = SnmpV2Mib.SysDescr;
        SnmpObjectReference[] asked = chassis is not { } found ? [description] :
        [
            description,
            EntityMib.EntPhysicalMfgName.Oid.Concat(found.Row),
            EntityMib.EntPhysicalModelName.Oid.Concat(found.Row),
            EntityMib.EntPhysicalSoftwareRev.Oid.Concat(found.Row),
            EntityMib.EntPhysicalSerialNum.Oid.Concat(found.Row),
        ];
        List<string?> said;
        // A v1 agent refuses the whole request for the one column it lacks (RFC 1157 §4.1.2): then its description alone.
        try { said = await SaidAsync(asked).ConfigureAwait(false); }
        catch (SnmpErrorException) when (asked.Length > 1) { said = await SaidAsync([description]).ConfigureAwait(false); }
        string? version = SnmpHardware.VersionIn(said.ElementAtOrDefault(0));
        return said.Count < 5
            ? SnmpHardware.Unsaid with { Version = version }
            : new SnmpHardware(said[1], said[2], said[3] ?? version, said[4]);

        ValueTask<List<string?>> SaidAsync(SnmpObjectReference[] objects) => device.GetAsync(objects, cancellationToken)
            .Select(static sample => sample.Failure is { } failure ? throw failure : Said(sample.Value))
            .ToListAsync(cancellationToken);
    }

    // An agent that has the column and nothing to put in it answers an empty string (RFC 6933), or blanks.
    private static string? Said(SnmpValue value)
        => value is { IsException: false, Type: SmiType.OctetString } && value.As<string>()?.Trim('\0', ' ') is { Length: > 0 } text ? text : null;
}
