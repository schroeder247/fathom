// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>The routing protocols whose neighbours Fathom reads, each from its standard MIB.</summary>
public enum SnmpRoutingProtocol
{
    /// <summary>OSPF version 2: <c>ospfNbrTable</c> (OSPF-MIB, RFC 4750).</summary>
    Ospf,

    /// <summary>BGP-4: <c>bgpPeerTable</c> (BGP4-MIB, RFC 4273).</summary>
    Bgp,

    /// <summary>IS-IS: <c>isisISAdjTable</c> and its addresses (ISIS-MIB, RFC 4444).</summary>
    Isis,
}

/// <summary>
/// <b>Who a router talks routing to.</b> One OSPF neighbour, BGP peer or IS-IS adjacency, as the device itself
/// reports it: who the neighbour is (its router id), where it is (the address the protocol speaks to), and how far
/// the two have got.
/// </summary>
/// <param name="Target">The device that reported it.</param>
/// <param name="Protocol">The protocol.</param>
/// <param name="RouterId">
/// Who the neighbour is: its OSPF router id or BGP identifier (an address, <c>10.255.0.2</c>), or its IS-IS system id
/// (<c>0102.0304.0506</c>). The same on every device that hears it, whichever link it is heard on; <see langword="null"/>
/// when the device does not know yet (a BGP peer that has not opened).
/// </param>
/// <param name="Address">
/// Where the protocol reaches it: the OSPF neighbour's interface address, the BGP peer address, the IS-IS
/// adjacency's address (IPv4 first). <see langword="null"/> for an OSPF neighbour on an unnumbered link, or an
/// IS-IS adjacency that reports no address.
/// </param>
/// <param name="State">The protocol's own word for the state, as its MIB spells it: <c>full</c>, <c>twoWay</c>, <c>established</c>, <c>up</c>.</param>
/// <param name="Up">
/// Whether the neighbour is one: an OSPF neighbour at <c>twoWay</c> or beyond (two routers that are not each
/// other's designated router stop at <c>twoWay</c>), an <c>established</c> BGP session, an IS-IS adjacency that is <c>up</c>.
/// </param>
/// <param name="RemoteAs">The BGP peer's autonomous system; <see langword="null"/> for OSPF and IS-IS.</param>
public sealed record SnmpRoutingNeighbor(string Target, SnmpRoutingProtocol Protocol, string? RouterId, IPAddress? Address, string State, bool Up, uint? RemoteAs)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Target} -> {SnmpRouting.Word(Protocol)} {RouterId ?? Address?.ToString() ?? "?"} ({State})";
}

/// <summary>
/// <b>Routing neighbours as a query.</b> What a router's own routing tables say about the routers it talks to — its
/// OSPF neighbours, BGP peers and IS-IS adjacencies — read from the protocol's standard MIB. The routing-layer
/// counterpart of <see cref="SnmpTopology.NeighborsAsync"/>, which reads the cables (LLDP); and, through a
/// <c>Discover</c> of <c>ospf://</c>, <c>bgp://</c> or <c>isis://</c>, a way to discover targets the way
/// <c>lldp://</c> does.
/// </summary>
public static class SnmpRouting
{
    /// <summary>Every protocol, in the order a read without one asks them.</summary>
    public static IReadOnlyList<SnmpRoutingProtocol> Protocols { get; } = [SnmpRoutingProtocol.Ospf, SnmpRoutingProtocol.Bgp, SnmpRoutingProtocol.Isis];

    /// <summary>
    /// The scheme a <c>Discover</c> uses to name a seed whose neighbours of this protocol become targets:
    /// <c>ospf://</c>, <c>bgp://</c>, <c>isis://</c> — <c>ospf://core-1</c>, or <c>ospf://*</c> for every device
    /// already in the scope.
    /// </summary>
    /// <param name="protocol">The protocol.</param>
    public static string Scheme(SnmpRoutingProtocol protocol) => Word(protocol) + "://";

    /// <summary>Which protocol a <c>Discover</c> service names by its scheme, if it names one.</summary>
    /// <param name="service">The service: <c>ospf://core-1</c>.</param>
    /// <param name="protocol">The protocol it names.</param>
    public static bool TryParseScheme(string? service, out SnmpRoutingProtocol protocol)
    {
        foreach (SnmpRoutingProtocol each in Protocols)
        {
            if (service?.StartsWith(Scheme(each), StringComparison.OrdinalIgnoreCase) is true)
            {
                protocol = each;
                return true;
            }
        }

        protocol = default;
        return false;
    }

    /// <summary>The protocol as a word on a command line and in a scheme: <c>ospf</c>, <c>bgp</c>, <c>isis</c>.</summary>
    /// <param name="protocol">The protocol.</param>
    public static string Word(SnmpRoutingProtocol protocol) => protocol switch
    {
        SnmpRoutingProtocol.Ospf => "ospf",
        SnmpRoutingProtocol.Bgp => "bgp",
        SnmpRoutingProtocol.Isis => "isis",
        _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, "not a routing protocol Fathom reads"),
    };

    /// <summary>
    /// The routing neighbours a device reports: its OSPF neighbours, BGP peers and IS-IS adjacencies, every state —
    /// a peer that is down is the one worth seeing. A device that does not run a protocol has none of its neighbours.
    /// </summary>
    /// <param name="device">The device.</param>
    /// <param name="protocol">One protocol; every protocol when <see langword="null"/>.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <remarks>
    /// Asked of one protocol, an agent's refusal of that protocol's table is the answer, and is thrown. Asked of every
    /// protocol, an agent that refuses one table -- some answer an error status (genErr, noSuchName) rather than an empty
    /// walk for a MIB they do not implement, or a subagent that has stopped answers for it -- has no neighbours of that
    /// protocol, and the others are still read; a device that does not answer at all is still thrown.
    /// </remarks>
    public static async ValueTask<IReadOnlyList<SnmpRoutingNeighbor>> RoutingNeighborsAsync(this ISnmpQueryable device, SnmpRoutingProtocol? protocol = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        string target = SnmpTopology.NameOf(device);
        List<SnmpRoutingNeighbor> neighbors = [];
        foreach (SnmpRoutingProtocol each in protocol is { } one ? [one] : Protocols)
        {
            try
            {
                // The device whole, whatever branches its configuration reads it for (FathomTreeQuestions).
                List<SnmpVariableSample> walked = await device.WalkWholeAsync(Table(each), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
                SnmpSingleTarget.Ensure(walked, nameof(RoutingNeighborsAsync));
                List<SnmpVariableSample> addresses = [];
                if (each is SnmpRoutingProtocol.Isis && walked.Count > 0)
                {
                    addresses = await device.WalkWholeAsync(IsisMib.IsisISAdjIPAddrTable, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
                    SnmpSingleTarget.Ensure(addresses, nameof(RoutingNeighborsAsync));
                }

                neighbors.AddRange(Neighbors(target, each, walked, addresses));
            }
            catch (SnmpException refused) when (protocol is null && refused is SnmpErrorException or SnmpProtocolException)
            {
                // this agent does not implement that protocol's MIB, and said so with an error status (genErr, noSuchName)
                // or an answer that is not one: none of its neighbours
            }
        }

        return neighbors;
    }

    /// <summary>
    /// <b>What every device of a scope reports of one protocol</b>, by where each answered from
    /// (<see cref="SnmpSnapshot.Origin"/>): the scope's own walk, every device at once, so a device that does not answer
    /// is its failure among the answers (PHILOSOPHY-APPLIED §5.9ai). A device that reports no neighbour has no entry.
    /// </summary>
    /// <param name="scope">The devices.</param>
    /// <param name="protocol">The protocol.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    internal static async ValueTask<IReadOnlyDictionary<string, Heard>> HeardAsync(IFathomScope scope, SnmpRoutingProtocol protocol, CancellationToken cancellationToken)
    {
        var heard = new Dictionary<string, Heard>(StringComparer.OrdinalIgnoreCase);
        var hearing = new Dictionary<string, (string Target, List<SnmpVariableSample> Walked)>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, SnmpVariableSample> walked in await SnmpSnapshot.PerOriginAsync(scope.WalkWholeAsync(Table(protocol), cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            string target = walked.First().Target ?? string.Empty;
            if (SnmpSnapshot.FailureOf(walked) is { } failure) heard[walked.Key] = new Heard(target, [], failure);
            else if (walked.Any()) hearing[walked.Key] = (target, [.. walked]);
        }

        // IS-IS keeps an adjacency's addresses in a table of their own: asked only of the devices that have one.
        ILookup<string, SnmpVariableSample>? addresses = null;
        if (protocol is SnmpRoutingProtocol.Isis && hearing.Count > 0)
        {
            var named = new HashSet<string>(hearing.Values.Select(one => one.Target), StringComparer.OrdinalIgnoreCase);
            IFathomScope asked = scope.Where(target => named.Contains(target.Name));
            await using (asked.ConfigureAwait(false))
                addresses = await SnmpSnapshot.PerOriginAsync(asked.WalkWholeAsync(IsisMib.IsisISAdjIPAddrTable, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        foreach ((string origin, (string target, List<SnmpVariableSample> walked)) in hearing)
        {
            IReadOnlyList<SnmpVariableSample> at = addresses is null ? [] : [.. addresses[origin]];
            heard[origin] = SnmpSnapshot.FailureOf(at) is { } failure
                ? new Heard(target, [], failure)
                : new Heard(target, Neighbors(target, protocol, walked, at), null);
        }

        return heard;
    }

    /// <summary>What one device of a scope reported of a protocol -- or, when it could not be read, why.</summary>
    /// <param name="Target">The device's name.</param>
    /// <param name="Neighbors">Its neighbours; none when it could not be read.</param>
    /// <param name="Failure">Why it could not be read; <see langword="null"/> when it answered.</param>
    internal readonly record struct Heard(string Target, IReadOnlyList<SnmpRoutingNeighbor> Neighbors, Exception? Failure);

    /// <summary>
    /// What a device says it is to a protocol's neighbours, in one request: <c>ospfRouterId</c>, <c>bgpIdentifier</c>,
    /// <c>isisSysID</c> — what <see cref="SnmpRoutingNeighbor.RouterId"/> matches on the devices that hear it.
    /// </summary>
    /// <param name="protocol">The protocol.</param>
    internal static SnmpObjectReference[] Asked(SnmpRoutingProtocol protocol) => protocol switch
    {
        SnmpRoutingProtocol.Ospf => [OspfMib.OspfRouterId],
        SnmpRoutingProtocol.Bgp => [Bgp4Mib.BgpIdentifier],
        _ => [IsisMib.IsisSysID],
    };

    /// <summary>The router id a device's answer to <see cref="Asked"/> names; <see langword="null"/> for one that does not run the protocol.</summary>
    /// <param name="protocol">The protocol.</param>
    /// <param name="read">What it answered.</param>
    internal static string? RouterId(SnmpRoutingProtocol protocol, SnmpVariableSet read)
    {
        Oid asked = protocol switch
        {
            SnmpRoutingProtocol.Ospf => OspfMib.OspfRouterId.Instance.ToOid(),
            SnmpRoutingProtocol.Bgp => Bgp4Mib.BgpIdentifier.Instance.ToOid(),
            _ => IsisMib.IsisSysID.Instance.ToOid(),
        };
        if (read.Failure is not null || !read.TryGetValue(asked, out SnmpValue value) || value.IsException) return null;
        if (protocol is SnmpRoutingProtocol.Isis) return SystemId(value.AsBytes());
        // An IpAddress is four octets; an agent that answers with another type (an empty string, a Null) names no router.
        return value.AsBytes() is { Length: 4 } octets ? Identifier(new IPAddress(octets)) : null;
    }

    /// <summary>The table a protocol's neighbours are rows of.</summary>
    private static SnmpObjectReference Table(SnmpRoutingProtocol protocol) => protocol switch
    {
        SnmpRoutingProtocol.Ospf => OspfMib.OspfNbrTable,
        SnmpRoutingProtocol.Bgp => Bgp4Mib.BgpPeerTable,
        _ => IsisMib.IsisISAdjTable,
    };

    /// <summary>One device's walk of a protocol's table, as its neighbours.</summary>
    private static List<SnmpRoutingNeighbor> Neighbors(string target, SnmpRoutingProtocol protocol, IReadOnlyList<SnmpVariableSample> walked, IReadOnlyList<SnmpVariableSample> addresses)
    {
        switch (protocol)
        {
            case SnmpRoutingProtocol.Ospf:
                return [.. SnmpTypedObjects.Keyed(OspfMib.OspfNbrTable, walked).Values.Select(row => new SnmpRoutingNeighbor(
                    target,
                    SnmpRoutingProtocol.Ospf,
                    Identifier(row.OspfNbrRtrId),
                    // 0.0.0.0 is an unnumbered link, which OSPF-MIB names by its ifIndex (ospfNbrAddressLessIndex) instead
                    row.OspfNbrIpAddr is { } at && !at.Equals(IPAddress.Any) ? at : null,
                    Label(row.OspfNbrState),
                    row.OspfNbrState >= OspfMib.OspfNbrStateValue.TwoWay,
                    null))];

            case SnmpRoutingProtocol.Bgp:
                return [.. SnmpTypedObjects.Keyed(Bgp4Mib.BgpPeerTable, walked).Select(row => new SnmpRoutingNeighbor(
                    target,
                    SnmpRoutingProtocol.Bgp,
                    Identifier(row.Value.BgpPeerIdentifier),                     // 0.0.0.0 until the peer has opened
                    row.Value.BgpPeerRemoteAddr ?? row.Key,
                    Label(row.Value.BgpPeerState),
                    row.Value.BgpPeerState is Bgp4Mib.BgpPeerStateValue.Established,
                    // AS 0 is reserved (RFC 7607), and what a row without the column reads as: no AS
                    row.Value.BgpPeerRemoteAs > 0 ? (uint)row.Value.BgpPeerRemoteAs : null))];

            default:
                return Isis(target, walked, addresses);
        }
    }

    // An IS-IS system id is six octets that are not text, so it is read off the walk as bytes, not through the typed row,
    // which renders octets as a person would read a string; and an adjacency's addresses are rows of a table of their own,
    // joined to it by the circuit and adjacency their INDEX begins with.
    private static List<SnmpRoutingNeighbor> Isis(string target, IReadOnlyList<SnmpVariableSample> walked, IReadOnlyList<SnmpVariableSample> addresses)
    {
        Oid column = IsisMib.IsisISAdjNeighSysID.Oid;
        var systems = new Dictionary<(uint Circuit, uint Adjacency), string?>();
        foreach (SnmpVariableSample sample in walked)
        {
            Oid oid = sample.Object.Oid;
            if (oid.Length == column.Length + 2 && oid.StartsWith(column) && !sample.Value.IsException)
                systems[(oid[^2], oid[^1])] = SystemId(sample.Value.AsBytes());
        }

        var reached = new Dictionary<(uint Circuit, uint Adjacency), IPAddress>();
        foreach (((uint circuit, uint adjacency, uint _), IsisMib.IsisISAdjIPAddrEntry row) in SnmpTypedObjects.Keyed(IsisMib.IsisISAdjIPAddrTable, addresses))
        {
            // IPv4 first; an IPv6 link-local address reaches the neighbour only through the interface it was heard on.
            if (row.IsisISAdjIPAddrAddress.Address is not { } address || address.IsIPv6LinkLocal) continue;
            if (!reached.TryGetValue((circuit, adjacency), out IPAddress? held)
                || held.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                reached[(circuit, adjacency)] = address;
        }

        return [.. SnmpTypedObjects.Keyed(IsisMib.IsisISAdjTable, walked).Select(row => new SnmpRoutingNeighbor(
            target,
            SnmpRoutingProtocol.Isis,
            systems.GetValueOrDefault(row.Key),
            reached.GetValueOrDefault(row.Key),
            Label(row.Value.IsisISAdjState),
            row.Value.IsisISAdjState is IsisMib.IsisISAdjStateValue.Up,
            null))];
    }

    /// <summary>An OSPF router id or BGP identifier as text; <see langword="null"/> for none, or the 0.0.0.0 that stands for none.</summary>
    private static string? Identifier(IPAddress? id) => id is null || id.Equals(IPAddress.Any) ? null : id.ToString();

    /// <summary>An IS-IS system id as routers print it: three groups of four hex digits, <c>0102.0304.0506</c>.</summary>
    private static string? SystemId(ReadOnlySpan<byte> id)
    {
        if (id.Length != 6) return id.IsEmpty ? null : Convert.ToHexString(id);
        string hex = Convert.ToHexString(id);
        return $"{hex[..4]}.{hex[4..8]}.{hex[8..]}";
    }

    /// <summary>A state as its MIB spells it — the enum's member with the MIB's lower-case first letter: <c>twoWay</c>, <c>established</c>.</summary>
    private static string Label<T>(T state) where T : struct, Enum
        => state.ToString() is { Length: > 0 } name && char.IsLetter(name[0]) ? char.ToLowerInvariant(name[0]) + name[1..] : state.ToString();
}
