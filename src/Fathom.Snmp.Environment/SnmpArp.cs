// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Who a device has talked to</b>: its ARP table and its IPv6 neighbour cache, which IP-MIB (RFC 4293) holds as one,
/// <c>ipNetToPhysicalTable</c>, and an older agent as <c>ipNetToMediaTable</c>, IPv4 alone. What <c>Discover: arp://core-1</c> is fed by.
/// </summary>
internal static class SnmpArp
{
    /// <summary>One machine on a network of the device: the interface it is on, its hardware address and its IP address.</summary>
    internal readonly record struct Entry(int Interface, PhysicalAddress Hardware, IPAddress Address);

    /// <summary>What one device's table holds -- or, when it could not be read, why.</summary>
    internal readonly record struct Cache(IReadOnlyList<Entry> Entries, Exception? Failure);

    /// <summary>The table of every device of a scope, all at once.</summary>
    /// <param name="scope">The devices.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<IReadOnlyDictionary<SnmpTarget, Cache>> CachesAsync(IFathomScope scope, CancellationToken cancellationToken)
    {
        var caches = new Dictionary<SnmpTarget, Cache>(ReferenceEqualityComparer.Instance);
        foreach (IGrouping<SnmpTarget?, SnmpVariableSample> walked in await SnmpSnapshot.PerTargetAsync(scope.WalkAsync(IpMib.IpNetToPhysicalTable, cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            if (walked.Key is not { } from) continue;                                     // no target answered it: a stand-in in the tree
            caches[from] = SnmpSnapshot.FailureOf(walked) is { } failure ? new Cache([], failure) : new Cache(Physical(walked), null);
        }

        // Some agents keep only IPv6 in the newer table, and older ones have only the older table: whoever named no IPv4
        // machine is asked for that one too.
        IFathomScope asked = scope.Where(target => !caches.TryGetValue(target, out Cache cache)
            || (cache.Failure is null && !cache.Entries.Any(entry => entry.Address.AddressFamily is AddressFamily.InterNetwork)));
        await using (asked.ConfigureAwait(false))
        {
            foreach (IGrouping<SnmpTarget?, SnmpVariableSample> walked in await SnmpSnapshot.PerTargetAsync(asked.WalkAsync(IpMib.IpNetToMediaTable, cancellationToken), cancellationToken).ConfigureAwait(false))
            {
                if (walked.Key is not { } from) continue;
                IReadOnlyList<Entry> already = caches.TryGetValue(from, out Cache cache) ? cache.Entries : [];
                caches[from] = SnmpSnapshot.FailureOf(walked) is { } failure ? new Cache(already, failure) : new Cache([.. already, .. Media(walked)], null);
            }
        }

        return caches;
    }

    /// <summary>
    /// The addresses each device of a scope says are its own (<c>ipAddressTable</c>, and <c>ipAdEntAddr</c> of an older agent).
    /// One that does not answer, or does not say, has no entry.
    /// </summary>
    /// <param name="scope">The devices.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<IReadOnlyDictionary<SnmpTarget, IReadOnlySet<IPAddress>>> AddressesAsync(IFathomScope scope, CancellationToken cancellationToken)
    {
        ILookup<SnmpTarget?, SnmpVariableSample> newer = await SnmpSnapshot.PerTargetAsync(scope.WalkAsync(IpMib.IpAddressIfIndex, cancellationToken), cancellationToken).ConfigureAwait(false);
        ILookup<SnmpTarget?, SnmpVariableSample> older = await SnmpSnapshot.PerTargetAsync(scope.WalkAsync(IpMib.IpAdEntAddr, cancellationToken), cancellationToken).ConfigureAwait(false);
        var addresses = new Dictionary<SnmpTarget, IReadOnlySet<IPAddress>>(ReferenceEqualityComparer.Instance);
        foreach (IGrouping<SnmpTarget?, SnmpVariableSample> said in newer.Concat(older))
        {
            if (said.Key is not { } from || SnmpSnapshot.FailureOf(said) is not null) continue;
            HashSet<IPAddress> own = addresses.TryGetValue(from, out IReadOnlySet<IPAddress>? already) ? [.. already] : [];
            own.UnionWith(SnmpTypedObjects.Shape(IpMib.IpAddressTable, said).Select(row => Plain(row.IpAddressAddr.Address)).OfType<IPAddress>());
            own.UnionWith(SnmpTypedObjects.Shape(IpMib.IpAddrTable, said).Select(row => Plain(row.IpAdEntAddr)).OfType<IPAddress>());
            addresses[from] = own;
        }

        return addresses;
    }

    /// <summary>
    /// The address each machine of a table is reached at. An IPv4 address is a machine's own, even when one hardware address has
    /// several: a router that answers ARP for others has all of theirs. A machine on IPv6 has several by itself (RFC 8981),
    /// so it is reached at its IPv4 address when it has one, else at one of them.
    /// </summary>
    /// <param name="entries">The table.</param>
    /// <param name="known">Whether an address is one the machine is already known by, which it then keeps.</param>
    public static IEnumerable<IPAddress> Machines(IEnumerable<Entry> entries, Func<IPAddress, bool> known)
        => entries.GroupBy(entry => (entry.Interface, entry.Hardware)).SelectMany(machine =>
        {
            IPAddress[] four = [.. machine.Select(entry => entry.Address).Where(address => address.AddressFamily is AddressFamily.InterNetwork)];
            return four.Length > 0 ? four : machine.Select(entry => entry.Address).OrderBy(address => known(address) ? 0 : 1).ThenBy(Order, StringComparer.Ordinal).Take(1);
        });

    /// <summary>What puts addresses in order, IPv4 before IPv6, each by its octets.</summary>
    /// <param name="address">The address.</param>
    public static string Order(IPAddress address) => $"{(address.AddressFamily is AddressFamily.InterNetwork ? 4 : 6)}{Convert.ToHexString(address.GetAddressBytes())}";

    private static List<Entry> Physical(IEnumerable<SnmpVariableSample> walk)
        => [.. SnmpTypedObjects.Shape(IpMib.IpNetToPhysicalTable, walk)
            // local(5) is an address of the device itself; the other two name a machine that is not there.
            .Where(row => row.IpNetToPhysicalType is not (IpMib.IpNetToPhysicalTypeValue.Invalid or IpMib.IpNetToPhysicalTypeValue.Local)
                && row.IpNetToPhysicalState is not (IpMib.IpNetToPhysicalStateValue.Invalid or IpMib.IpNetToPhysicalStateValue.Incomplete))
            .Select(row => Machine(row.IpNetToPhysicalIfIndex, row.IpNetToPhysicalPhysAddress, row.IpNetToPhysicalNetAddress.Address))
            .OfType<Entry>()];

    private static List<Entry> Media(IEnumerable<SnmpVariableSample> walk)
        => [.. SnmpTypedObjects.Shape(IpMib.IpNetToMediaTable, walk)
            .Where(row => row.IpNetToMediaType is not IpMib.IpNetToMediaTypeValue.Invalid)
            .Select(row => Machine(row.IpNetToMediaIfIndex, row.IpNetToMediaPhysAddress, row.IpNetToMediaNetAddress))
            .OfType<Entry>()];

    // A row is a machine when a hardware address answered for it, and the address is one a single machine has wherever it
    // is asked from: not a group's, not everyone's, and not one that means something on that link alone.
    private static Entry? Machine(int at, PhysicalAddress? hardware, IPAddress? address)
    {
        if (hardware?.GetAddressBytes() is not { Length: > 0 } octets || octets.All(octet => octet is 0) || octets.All(octet => octet is 0xFF)) return null;
        if (Plain(address) is not { } plain || plain.IsIPv6Multicast || plain.IsIPv6LinkLocal || plain.Equals(IPAddress.Any) || plain.Equals(IPAddress.IPv6Any)) return null;
        if (plain.AddressFamily is AddressFamily.InterNetwork && plain.GetAddressBytes()[0] >= 224) return null;
        return new Entry(at, hardware, plain);
    }

    // The zone a device gives an address is a number of its own, which means nothing here.
    private static IPAddress? Plain(IPAddress? address) => address is { AddressFamily: AddressFamily.InterNetworkV6, ScopeId: not 0 } ? new IPAddress(address.GetAddressBytes()) : address;
}
