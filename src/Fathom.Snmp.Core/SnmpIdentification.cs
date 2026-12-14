// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Asking a device what it is.</b> One GET of the <c>system</c> group and one walk of <c>sysORTable</c>
/// (RFC 3418): the product its <c>sysObjectID</c> names, the enterprise it sits under, and the modules the
/// agent says it implements — resolved through the corpus to module names, so a policy can say
/// <c>When: Implements("LLDP-MIB")</c> and a typed read can be refused before it is tried.
/// </summary>
public static class SnmpIdentification
{
    private static readonly Oid Enterprises = Oid.Parse("1.3.6.1.4.1");

    /// <summary>
    /// What identifying asks first: the two objects every agent has, and only those -- a GET that also names
    /// <c>sysORLastChange</c> is refused whole by a v1 agent (noSuchName, RFC 1157 §4.1.2), which would leave every v1
    /// device unidentified.
    /// </summary>
    internal static readonly SnmpObjectReference[] Asked = [SnmpV2Mib.SysObjectID, SnmpV2Mib.SysDescr];

    /// <summary>Read a device's identity.</summary>
    /// <param name="device">The device — a channel, a target node.</param>
    /// <param name="mib">The corpus that names what it reports; the standard corpus by default.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The device did not answer <c>sysObjectID.0</c>.</exception>
    public static async ValueTask<SnmpDeviceIdentity> IdentifyAsync(this ISnmpQueryable device, SnmpMib? mib = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        mib ??= SnmpMib.Default;

        // The device whole, whatever branches its configuration reads it for (FathomTreeQuestions).
        List<SnmpVariableSample> asked = await device.GetWholeAsync(Asked, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpV2Mib.SystemGroup system = System(SnmpVariableSet.From(asked)) ?? throw Unidentified();

        // sysORTable is optional (a v1 agent has none): an empty table is a device that implements what it
        // implements without saying so, not a failure.
        IReadOnlyList<SnmpV2Mib.SysOREntry> capabilities = [];
        try
        {
            List<SnmpVariableSample> listed = await device.WalkWholeAsync(SnmpV2Mib.SysORTable, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
            SnmpSingleTarget.Ensure(listed, nameof(IdentifyAsync));
            capabilities = [.. SnmpTypedObjects.Keyed(SnmpV2Mib.SysORTable, listed).Values];
        }
        catch (SnmpException refused) when (refused is SnmpProtocolException or SnmpErrorException) { /* the agent has no such table, or refuses it */ }

        return Identity(system, capabilities, mib);
    }

    /// <summary>
    /// The <c>system</c> group a device's answer to <see cref="Asked"/> binds, when it named the <c>sysObjectID</c> every
    /// agent must implement (RFC 3418 §2); <see langword="null"/> when it did not.
    /// </summary>
    /// <param name="answered">What the device answered.</param>
    internal static SnmpV2Mib.SystemGroup? System(SnmpVariableSet answered)
    {
        SnmpV2Mib.SystemGroup system = SnmpV2Mib.SystemGroup.Bind(answered);
        return system.SysObjectID.Length == 0 ? null : system;
    }

    /// <summary>Why a device that answered without its <c>sysObjectID</c> is not identified.</summary>
    internal static SnmpProtocolException Unidentified()
        => new("the device did not answer sysObjectID.0, which every agent must implement (RFC 3418 §2)");

    /// <summary>The identity a <c>system</c> group and a <c>sysORTable</c> describe, as the corpus names them.</summary>
    /// <param name="system">The group.</param>
    /// <param name="capabilities">The table's rows.</param>
    /// <param name="mib">The corpus.</param>
    public static SnmpDeviceIdentity Identity(SnmpV2Mib.SystemGroup system, IReadOnlyList<SnmpV2Mib.SysOREntry> capabilities, SnmpMib? mib = null)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(capabilities);
        mib ??= SnmpMib.Default;

        var modules = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        var listed = ImmutableArray.CreateBuilder<(Oid Id, string Description)>();
        foreach (SnmpV2Mib.SysOREntry row in capabilities)
        {
            if (row.SysORID.Length == 0) continue;
            listed.Add((row.SysORID, row.SysORDescr ?? string.Empty));
            // The nearest node the corpus knows at or above the id names the module: an agent lists its
            // MODULE-IDENTITY, a compliance statement, or the module's root — each registered in the module.
            if (mib.Find(row.SysORID) is { } node)
                foreach (string module in node.Module.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    modules.Add(module);
        }

        uint? enterprise = system.SysObjectID.StartsWith(Enterprises) && system.SysObjectID.Length > Enterprises.Length
            ? system.SysObjectID[Enterprises.Length]
            : null;
        string? vendor = enterprise is { } number && mib.Find(Enterprises.Append(number)) is { } named && named.Oid.Length == Enterprises.Length + 1
            ? named.Name
            : null;

        return new SnmpDeviceIdentity(
            system.SysObjectID,
            mib.Describe(system.SysObjectID),
            vendor,
            enterprise,
            system.SysDescr,
            modules.ToImmutable(),
            listed.ToImmutable());
    }
}
