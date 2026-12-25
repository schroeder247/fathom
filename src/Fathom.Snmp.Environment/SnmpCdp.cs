// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The neighbours Cisco's own protocol hears.</b> A Cisco network often runs CDP and leaves LLDP off, and then
/// <c>lldpRemTable</c> is empty where <c>cdpCacheTable</c> is not. It is asked only of a device that heard no one by LLDP:
/// where both run they hear the same boxes, and name them differently.
/// </summary>
/// <remarks>
/// Read by OID: CISCO-CDP-MIB is Cisco's text, which the embedded corpus does not carry.
/// </remarks>
internal static class SnmpCdp
{
    /// <summary><c>cdpCacheEntry</c>, INDEX { cdpCacheIfIndex, cdpCacheDeviceIndex }.</summary>
    internal static readonly Oid Entry = Oid.Parse("1.3.6.1.4.1.9.9.23.1.2.1.1");

    private const uint Address = 4, Version = 5, DeviceId = 6, DevicePort = 7;

    /// <summary>Who one device hears by CDP, by the interface each was heard on.</summary>
    /// <param name="device">The device.</param>
    /// <param name="target">Its name.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<IReadOnlyList<SnmpNeighbor>> NeighborsAsync(ISnmpQueryable device, string target, CancellationToken cancellationToken)
    {
        List<SnmpVariableSample> cache = await device.WalkAsync(Entry, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        uint[] interfaces = Interfaces(cache);
        if (interfaces.Length == 0) return [];
        List<SnmpVariableSample> named = await device.GetAsync([.. interfaces.Select(index => new SnmpObjectReference(IfMib.IfDescr.Oid.Append(index)))], cancellationToken)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return Neighbors(target, cache, named);
    }

    /// <summary>The same of every device of a scope at once; one that did not answer, or heard no one, has no entry.</summary>
    /// <param name="scope">The devices.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<IReadOnlyDictionary<SnmpTarget, IReadOnlyList<SnmpNeighbor>>> HeardAsync(IFathomScope scope, CancellationToken cancellationToken)
    {
        var heard = new Dictionary<SnmpTarget, IReadOnlyList<SnmpNeighbor>>(ReferenceEqualityComparer.Instance);
        ILookup<SnmpTarget?, SnmpVariableSample> caches = await SnmpSnapshot.PerTargetAsync(scope.WalkAsync(Entry, cancellationToken), cancellationToken).ConfigureAwait(false);
        SnmpTarget[] hearing = [.. caches.Where(static cache => SnmpSnapshot.FailureOf(cache) is null && Interfaces(cache).Length > 0).Select(static cache => cache.Key).OfType<SnmpTarget>()];
        if (hearing.Length == 0) return heard;
        IFathomScope asked = scope.Where(new HashSet<SnmpTarget>(hearing, ReferenceEqualityComparer.Instance).Contains);
        await using (asked.ConfigureAwait(false))
        {
            ILookup<SnmpTarget?, SnmpVariableSample> names = await SnmpSnapshot.PerTargetAsync(asked.WalkAsync(IfMib.IfDescr, cancellationToken), cancellationToken).ConfigureAwait(false);
            foreach (SnmpTarget target in hearing) heard[target] = Neighbors(target.Name, caches[target], names[target]);
        }

        return heard;
    }

    /// <summary>The device a <c>cdpCacheDeviceId</c> names: its host name, without the domain or the serial number some put after it.</summary>
    /// <param name="deviceId">The id (<c>core-1.example.net</c>, <c>core-1(FOC1234X0AB)</c>).</param>
    internal static string Host(string deviceId)
    {
        ReadOnlySpan<char> name = deviceId.AsSpan().Trim();
        if (name.IndexOf('(') is var serial and > 0) name = name[..serial];
        // An address is a device id too, and its dots are not a domain's.
        return IPAddress.TryParse(name, out _) || name.IndexOf('.') is not (var domain and > 0) ? name.ToString() : name[..domain].ToString();
    }

    private static uint[] Interfaces(IEnumerable<SnmpVariableSample> cache) => [.. cache.Where(In).Select(static cell => cell.Object.Oid[Entry.Length + 1]).Distinct()];

    private static bool In(SnmpVariableSample cell) => cell is { Failure: null, Value.IsException: false } && cell.Object.Oid.StartsWith(Entry) && cell.Object.Oid.Length == Entry.Length + 3;

    private static List<SnmpNeighbor> Neighbors(string target, IEnumerable<SnmpVariableSample> cache, IEnumerable<SnmpVariableSample> named)
    {
        Dictionary<uint, string> interfaces = named
            .Where(static cell => cell is { Failure: null, Value: { IsException: false, Type: SmiType.OctetString } })
            .ToDictionary(static cell => cell.Object.Oid[^1], static cell => cell.Value.As<string>() ?? string.Empty);
        return
        [
            .. cache.Where(In)
                .GroupBy(static cell => (Interface: cell.Object.Oid[Entry.Length + 1], Device: cell.Object.Oid[Entry.Length + 2]))
                .Select(row =>
                {
                    Dictionary<uint, SnmpValue> cells = row.ToDictionary(static cell => cell.Object.Oid[Entry.Length], static cell => cell.Value);
                    string Text(uint column) => cells.TryGetValue(column, out SnmpValue value) && value.Type is SmiType.OctetString ? value.As<string>()?.Trim('\0', ' ') ?? string.Empty : string.Empty;
                    string id = Text(DeviceId);
                    return new SnmpNeighbor(
                        new SnmpPort(target, (int)row.Key.Interface, interfaces.GetValueOrDefault(row.Key.Interface) is { Length: > 0 } name ? name : row.Key.Interface.ToString(CultureInfo.InvariantCulture), null),
                        id, null, Text(DevicePort), null,
                        id.Length > 0 ? Host(id) : null,
                        Text(Version) is { Length: > 0 } version ? version : null,
                        // CiscoNetworkAddress: an IPv4 or an IPv6 address by its length.
                        cells.TryGetValue(Address, out SnmpValue at) && at.Type is SmiType.OctetString && at.As<byte[]>() is { Length: 4 or 16 } bytes ? [new IPAddress(bytes)] : [])
                    { Source = "cdp" };
                }),
        ];
    }
}
