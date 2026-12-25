// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;

namespace Fathom;

/// <summary>Which device an address is: how a notification, which says only where it came from, is given its sender's name.</summary>
public static class SnmpAddresses
{
    /// <summary>
    /// The targets of a scope by the address each is reached at. A target given by a host name is looked up; one that has no
    /// address now is left out, and so is an address several targets share (two agents on one host), since it names neither.
    /// </summary>
    /// <param name="scope">The devices.</param>
    /// <param name="cancellationToken">Stops the look-ups.</param>
    public static async Task<IReadOnlyDictionary<IPAddress, SnmpTarget>> ByAddressAsync(this IFathomScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        (IPAddress Address, SnmpTarget Target)[][] found = await Task.WhenAll(scope.Targets.Select(node => AddressesAsync(node.Target, cancellationToken))).ConfigureAwait(false);
        return found.SelectMany(static each => each)
            .GroupBy(static each => each.Address, static each => each.Target, Same)
            .Where(static at => at.Distinct().Count() == 1)
            .ToFrozenDictionary(static at => at.Key, static at => at.First(), Same);
    }

    // An IPv4 address a dual-stack socket writes as IPv6 (::ffff:10.0.0.1) is the IPv4 one.
    private static readonly IEqualityComparer<IPAddress> Same = EqualityComparer<IPAddress>.Create(
        static (one, other) => Plain(one!).Equals(Plain(other!)), static address => Plain(address).GetHashCode());

    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static async Task<(IPAddress, SnmpTarget)[]> AddressesAsync(SnmpTarget target, CancellationToken cancellationToken)
    {
        if (target.TryGetResolvedEndPoint(out IPEndPoint? at)) return [(at.Address, target)];
        if (target.EndPoint is not DnsEndPoint named) return [];
        try { return [.. (await Dns.GetHostAddressesAsync(named.Host, cancellationToken).ConfigureAwait(false)).Select(address => (address, target))]; }
        catch (SocketException) { return []; }                                                    // no such host now: its traps say their address
    }
}
