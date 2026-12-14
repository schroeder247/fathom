// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Fathom;

/// <summary>
/// <b>A network is a service of every address in it.</b> A scope that says <c>Discover: { Service: 10.0.0.0/28 }</c>
/// gets a target per host address of the network — a sweep, composed, followed and reconciled like every
/// other discovered service. The framework's <see cref="IPNetwork"/> parses the word; this enumerates it.
/// IPv4 only, and no wider than a /16: a wider sweep is a mistake a configuration should not be able to make.
/// </summary>
/// <remarks>
/// Resolved by <see cref="FathomDiscovery"/> itself rather than as an <c>IServiceEndpointProviderFactory</c>:
/// the framework's <c>ServiceEndpointQuery</c> reads a service name as a URI and drops everything after a
/// slash, so <c>10.0.0.0/28</c> would reach a provider as <c>10.0.0.0</c>. A network is not a service name in
/// that grammar, and pretending otherwise would lose the prefix.
/// </remarks>
public static class SnmpNetworkEndpoints
{
    /// <summary>The widest network a sweep may name.</summary>
    public const int NarrowestPrefix = 16;

    /// <summary>Whether a service word is a network this provider sweeps.</summary>
    /// <param name="service">The word.</param>
    /// <param name="network">The network, when it is one.</param>
    public static bool TryParse(string service, out IPNetwork network)
        => IPNetwork.TryParse(service, out network) && network.BaseAddress.AddressFamily == AddressFamily.InterNetwork;

    /// <summary>
    /// Every usable address of a network — the hosts, with the network and broadcast addresses left out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Named the way Microsoft names these parts: <c>firstUsable</c>, <c>lastUsable</c> and <c>broadcast</c>
    /// are what Bicep's <c>parseCidr</c> calls them, and there is no reason for this to invent its own words
    /// for a thing already named. The BCL names none of it — <see cref="IPNetwork"/> answers
    /// <see cref="IPNetwork.Contains"/> and nothing else — so the vocabulary is borrowed even though the
    /// implementation cannot be.
    /// </para>
    /// <para>
    /// A /31 and a /32 have no unusable addresses to leave out: RFC 3021 gives a /31 two hosts and no
    /// broadcast, for the point-to-point links it exists for, and a /32 is one host. That is the exception to
    /// <i>usable</i>, and it is the RFC's word that explains it.
    /// </para>
    /// </remarks>
    /// <param name="network">The network.</param>
    /// <exception cref="NotSupportedException">The network is not IPv4.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The network is wider than <see cref="NarrowestPrefix"/>.</exception>
    public static IEnumerable<IPAddress> Hosts(IPNetwork network)
    {
        if (network.BaseAddress.AddressFamily != AddressFamily.InterNetwork) throw new NotSupportedException("only an IPv4 network is swept");
        if (network.PrefixLength < NarrowestPrefix) throw new ArgumentOutOfRangeException(nameof(network), $"a sweep of {network} is wider than /{NarrowestPrefix} and is refused");

        uint baseAddress = BinaryPrimitives.ReadUInt32BigEndian(network.BaseAddress.GetAddressBytes());
        uint count = network.PrefixLength == 32 ? 1u : 1u << (32 - network.PrefixLength);
        uint broadcast = baseAddress + count - 1;

        // A /31 and a /32 have neither a network address nor a broadcast address to skip (RFC 3021).
        bool everyOne = network.PrefixLength >= 31;
        uint firstUsable = everyOne ? baseAddress : baseAddress + 1;
        uint lastUsable = everyOne ? broadcast : broadcast - 1;

        return Addresses(firstUsable, lastUsable);

        static IEnumerable<IPAddress> Addresses(uint firstUsable, uint lastUsable)
        {
            // One buffer for the whole sweep: IPAddress copies what it is handed, and a /16 is 65,534
            // addresses -- which is 65,534 arrays that lived only long enough to be copied out of.
            for (uint address = firstUsable; address <= lastUsable; address++)
            {
                Span<byte> bytes = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(bytes, address);
                yield return new IPAddress(bytes);
            }
        }
    }
}
