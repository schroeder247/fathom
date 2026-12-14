// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>One port of one device, as LLDP names it.</summary>
/// <param name="Target">The device.</param>
/// <param name="Port">The local port number (<c>lldpLocPortNum</c>).</param>
/// <param name="Id">The port id, rendered (<c>Gi1/0/1</c>, a MAC, an ifIndex).</param>
/// <param name="Description">The port description, when the device gives one.</param>
public sealed record SnmpPort(string Target, int Port, string? Id, string? Description)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Target}:{Id ?? Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
}

/// <summary>
/// <b>Who is on a port.</b> One row of a device's <c>lldpRemTable</c>, with the neighbour's management
/// addresses from <c>lldpRemManAddrTable</c> — what a device reports about the box at the other end of a cable.
/// </summary>
/// <param name="Local">The port this was heard on.</param>
/// <param name="ChassisId">The neighbour's chassis id, rendered by its subtype (a MAC as <c>AA:BB:…</c>, an address as an address, text as text).</param>
/// <param name="ChassisIdSubtype">What kind of chassis id it is.</param>
/// <param name="PortId">The neighbour's port id, rendered by its subtype.</param>
/// <param name="PortDescription">The neighbour's port description.</param>
/// <param name="SystemName">The neighbour's system name.</param>
/// <param name="SystemDescription">The neighbour's system description.</param>
/// <param name="ManagementAddresses">The addresses the neighbour says it is managed at.</param>
public sealed record SnmpNeighbor(
    SnmpPort Local,
    string ChassisId,
    LldpMib.LldpChassisIdSubtype ChassisIdSubtype,
    string PortId,
    string? PortDescription,
    string? SystemName,
    string? SystemDescription,
    IReadOnlyList<IPAddress> ManagementAddresses)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Local} -> {SystemName ?? ChassisId}:{PortId}";
}

/// <summary>A link between two ports of two devices in a scope: a neighbour whose chassis id a device of the scope claims.</summary>
/// <param name="A">One end.</param>
/// <param name="B">The other.</param>
/// <param name="Source">What said so.</param>
public sealed record SnmpLink(SnmpPort A, SnmpPort B, string Source = "lldp")
{
    /// <inheritdoc/>
    public override string ToString() => $"{A} <-> {B}";
}

/// <summary>
/// <b>Topology as a query.</b> An environment is an address space; what devices report about each other is a
/// derived view over typed tables, called at whatever scope is the blast radius — never a node in the tree,
/// never an engine. <see cref="NeighborsAsync"/> reads one device's LLDP tables; <see cref="LinksAsync"/> joins
/// every device's neighbours to the devices of the scope by chassis id.
/// </summary>
public static class SnmpTopology
{
    /// <summary>The neighbours a device hears, port by port, with how to reach them.</summary>
    /// <param name="device">The device.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<IReadOnlyList<SnmpNeighbor>> NeighborsAsync(this ISnmpQueryable device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        string target = NameOf(device);

        // The device whole, whatever branches its configuration reads it for (FathomTreeQuestions).
        IReadOnlyList<LldpMib.LldpRemEntry> remote = [.. SnmpTypedObjects.Keyed(LldpMib.LldpRemTable, await WholeAsync(device, LldpMib.LldpRemTable, cancellationToken).ConfigureAwait(false)).Values];
        if (remote.Count == 0) return [];
        IReadOnlyDictionary<int, LldpMib.LldpLocPortEntry> ports = SnmpTypedObjects.Keyed(LldpMib.LldpLocPortTable, await WholeAsync(device, LldpMib.LldpLocPortTable, cancellationToken).ConfigureAwait(false));
        IReadOnlyList<LldpMib.LldpRemManAddrEntry> addresses = SnmpTypedObjects.Shape(LldpMib.LldpRemManAddrTable, await WholeAsync(device, LldpMib.LldpRemManAddrTable, cancellationToken).ConfigureAwait(false));
        return Neighbors(target, remote, ports, addresses);
    }

    // One device's walk of a table, whole, as a typed read of one device takes it: its failure thrown.
    private static async ValueTask<List<SnmpVariableSample>> WholeAsync(ISnmpQueryable device, SnmpObjectReference table, CancellationToken cancellationToken)
    {
        List<SnmpVariableSample> walked = await device.WalkWholeAsync(table, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure(walked, nameof(NeighborsAsync));
        return walked;
    }

    /// <summary>
    /// What a device that reports its neighbours is called in them: a target's name, a channel's target's name (the
    /// address it was opened at, when it was opened at one), else <c>device</c>.
    /// </summary>
    /// <param name="device">The device.</param>
    internal static string NameOf(ISnmpQueryable device) => device switch
    {
        IFathomTargetNode node => node.Target.Name,
        ISnmpChannel channel => channel.Target.Name,
        _ => "device",
    };

    /// <summary>
    /// <b>What every device of a scope hears</b>, by where each answered from (<see cref="SnmpSnapshot.Origin"/>): the
    /// scope's own walks of the three tables <see cref="NeighborsAsync"/> reads on one device, every device at once -- its
    /// ports and addresses only where it heard someone -- so a device that does not answer is its failure, among the
    /// answers (PHILOSOPHY-APPLIED §5.9ai). A device that heard no one, or has no LLDP, has no entry.
    /// </summary>
    /// <param name="scope">The devices.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    internal static async ValueTask<IReadOnlyDictionary<string, Heard>> HeardAsync(IFathomScope scope, CancellationToken cancellationToken)
    {
        var heard = new Dictionary<string, Heard>(StringComparer.OrdinalIgnoreCase);
        var hearing = new Dictionary<string, (string Target, IReadOnlyList<LldpMib.LldpRemEntry> Remote)>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, SnmpVariableSample> walked in await SnmpSnapshot.PerOriginAsync(scope.WalkWholeAsync(LldpMib.LldpRemTable, cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            string target = walked.First().Target ?? string.Empty;
            if (SnmpSnapshot.FailureOf(walked) is { } failure) heard[walked.Key] = new Heard(target, [], failure);
            else if (SnmpTypedObjects.Keyed(LldpMib.LldpRemTable, walked) is { Count: > 0 } remote) hearing[walked.Key] = (target, [.. remote.Values]);
        }

        // The ports and the addresses, of the devices that heard someone: what turns a remote row into a neighbour.
        var named = new HashSet<string>(hearing.Values.Select(one => one.Target), StringComparer.OrdinalIgnoreCase);
        IFathomScope asked = scope.Where(target => named.Contains(target.Name));
        ILookup<string, SnmpVariableSample> ports, addresses;
        await using (asked.ConfigureAwait(false))
        {
            ports = await SnmpSnapshot.PerOriginAsync(asked.WalkWholeAsync(LldpMib.LldpLocPortTable, cancellationToken), cancellationToken).ConfigureAwait(false);
            addresses = await SnmpSnapshot.PerOriginAsync(asked.WalkWholeAsync(LldpMib.LldpRemManAddrTable, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        foreach ((string origin, (string target, IReadOnlyList<LldpMib.LldpRemEntry> remote)) in hearing)
        {
            heard[origin] = (SnmpSnapshot.FailureOf(ports[origin]) ?? SnmpSnapshot.FailureOf(addresses[origin])) is { } failure
                ? new Heard(target, [], failure)
                : new Heard(target, Neighbors(target, remote, SnmpTypedObjects.Keyed(LldpMib.LldpLocPortTable, ports[origin]), SnmpTypedObjects.Shape(LldpMib.LldpRemManAddrTable, addresses[origin])), null);
        }

        return heard;
    }

    /// <summary>What one device of a scope heard on its ports -- or, when it could not be read, why.</summary>
    /// <param name="Target">The device's name.</param>
    /// <param name="Neighbors">Who it hears; none when it could not be read.</param>
    /// <param name="Failure">Why it could not be read; <see langword="null"/> when it answered.</param>
    internal readonly record struct Heard(string Target, IReadOnlyList<SnmpNeighbor> Neighbors, Exception? Failure);

    /// <summary>What one device's LLDP tables say is on its ports: each remote row, on the local port it names, reached at the addresses it reports.</summary>
    /// <param name="target">The device that heard them.</param>
    /// <param name="remote">Its <c>lldpRemTable</c>.</param>
    /// <param name="ports">Its <c>lldpLocPortTable</c>, by port number.</param>
    /// <param name="addresses">Its <c>lldpRemManAddrTable</c>.</param>
    private static List<SnmpNeighbor> Neighbors(
        string target,
        IReadOnlyList<LldpMib.LldpRemEntry> remote,
        IReadOnlyDictionary<int, LldpMib.LldpLocPortEntry> ports,
        IReadOnlyList<LldpMib.LldpRemManAddrEntry> addresses)
    {
        var managed = new Dictionary<(uint Port, uint Index), List<IPAddress>>();
        foreach (LldpMib.LldpRemManAddrEntry row in addresses)
        {
            // INDEX { lldpRemTimeMark, lldpRemLocalPortNum, lldpRemIndex, lldpRemManAddrSubtype, lldpRemManAddr }:
            // the address is length-prefixed in the arcs, its family in the subtype before it.
            if (row.Index.Length < 6) continue;
            uint port = row.Index[1], index = row.Index[2], family = row.Index[3], length = row.Index[4];
            if (row.Index.Length < 5 + length) continue;
            byte[] bytes = new byte[length];
            for (int i = 0; i < length; i++) bytes[i] = (byte)row.Index[5 + i];
            if (family is 1 && length is 4 || family is 2 && length is 16)
            {
                if (!managed.TryGetValue((port, index), out List<IPAddress>? list)) managed[(port, index)] = list = [];
                list.Add(new IPAddress(bytes));
            }
        }

        List<SnmpNeighbor> neighbors = [];
        foreach (LldpMib.LldpRemEntry row in remote)
        {
            // INDEX { lldpRemTimeMark, lldpRemLocalPortNum, lldpRemIndex }
            if (row.Index.Length < 3) continue;
            uint port = row.Index[1], index = row.Index[2];
            LldpMib.LldpLocPortEntry? here = ports.GetValueOrDefault((int)port);
            neighbors.Add(new SnmpNeighbor(
                new SnmpPort(target, (int)port, here is null ? null : Render(here.LldpLocPortId, (int)here.LldpLocPortIdSubtype, chassis: false), here?.LldpLocPortDesc),
                Render(row.LldpRemChassisId, (int)row.LldpRemChassisIdSubtype),
                row.LldpRemChassisIdSubtype,
                Render(row.LldpRemPortId, (int)row.LldpRemPortIdSubtype, chassis: false),
                row.LldpRemPortDesc,
                row.LldpRemSysName,
                row.LldpRemSysDesc,
                managed.TryGetValue((port, index), out List<IPAddress>? reached) ? reached : []));
        }

        return neighbors;
    }

    /// <summary>
    /// The links between the devices of a scope: every device's neighbours, joined to the devices of the scope
    /// by the chassis id each one claims (<c>lldpLocChassisId</c>). A neighbour no device of the scope claims is
    /// not a link here — it is a neighbour, and <see cref="NeighborsAsync"/> still lists it.
    /// </summary>
    /// <param name="scope">The scope: the environment, a site, a rack.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<IReadOnlyList<SnmpLink>> LinksAsync(this IFathomScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope is IFathomTargetNode)
        {
            // A target asked alone is read as the scope of one it is, so a dark one has no links, as it has none in a scope.
            IFathomScope alone = scope.Where(static _ => true);
            await using (alone.ConfigureAwait(false)) return await alone.LinksAsync(cancellationToken).ConfigureAwait(false);
        }

        // The scope's own reads, every device at once, so a device without LLDP, or one not answering, has no links to
        // contribute and costs the rest none: its failure is an answer beside theirs (PHILOSOPHY-APPLIED §5.9ai). The
        // answers are taken as the scope holds the devices, not as they arrived, so which end of a cable is A does not
        // depend on which device was quicker.
        var place = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (IFathomTargetNode node in scope) place.TryAdd(node.Target.Name, place.Count);
        int Place(string? target) => place.GetValueOrDefault(target ?? string.Empty, int.MaxValue);

        var claims = new Dictionary<string, string>(StringComparer.Ordinal);                  // chassis id -> target
        var answered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, SnmpVariableSample> said in (await SnmpSnapshot.PerOriginAsync(scope.GetWholeAsync(ChassisAsked, cancellationToken), cancellationToken).ConfigureAwait(false))
            .Where(answer => SnmpSnapshot.FailureOf(answer) is null)
            .OrderBy(answer => Place(answer.First().Target)).ThenBy(answer => answer.Key, StringComparer.Ordinal))
        {
            string target = said.First().Target ?? string.Empty;
            answered.Add(target);
            if (Chassis(SnmpVariableSet.From(said)) is { } chassis) claims[chassis.Id] = target;
        }

        // A device that could not say which chassis it is is not asked who it hears: it has no links to give, and a second
        // wait on it would only hold up the rest.
        IFathomScope asked = scope.Where(target => answered.Contains(target.Name));
        IReadOnlyDictionary<string, Heard> hearing;
        await using (asked.ConfigureAwait(false)) hearing = await HeardAsync(asked, cancellationToken).ConfigureAwait(false);
        IEnumerable<(string Target, SnmpNeighbor Neighbor)> heard = hearing
            .Where(answer => answer.Value.Failure is null)
            .OrderBy(answer => Place(answer.Value.Target)).ThenBy(answer => answer.Key, StringComparer.Ordinal)
            .SelectMany(answer => answer.Value.Neighbors.Select(neighbor => (answer.Value.Target, neighbor)));

        var links = new List<SnmpLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string target, SnmpNeighbor neighbor) in heard)
        {
            if (!claims.TryGetValue(neighbor.ChassisId, out string? other)) continue;
            var a = neighbor.Local;
            var b = new SnmpPort(other, 0, neighbor.PortId, neighbor.PortDescription);
            string key = string.CompareOrdinal(a.Target, b.Target) <= 0 ? $"{a}|{b}" : $"{b}|{a}";
            if (!seen.Add(key)) continue;
            links.Add(new SnmpLink(a, b));
        }

        return links;
    }

    /// <summary>
    /// <b>Which chassis a device says it is</b> (<c>lldpLocChassisId</c> and its subtype, in one request): the identity
    /// LLDP neighbours report it by, whatever it is named or wherever it is reached. <see langword="null"/> for a
    /// device without LLDP.
    /// </summary>
    /// <param name="device">The device.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    /// <returns>The chassis id as <see cref="Render"/> writes it, with its subtype; what a neighbour's <see cref="SnmpNeighbor.ChassisId"/> matches.</returns>
    public static async ValueTask<(string Id, LldpMib.LldpChassisIdSubtype Subtype)?> ChassisAsync(this ISnmpQueryable device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        List<SnmpVariableSample> asked = await device.GetWholeAsync(ChassisAsked, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Chassis(SnmpVariableSet.From(asked));
    }

    /// <summary>What a chassis read asks: <c>lldpLocChassisIdSubtype</c> and <c>lldpLocChassisId</c>, in one request.</summary>
    internal static readonly SnmpObjectReference[] ChassisAsked = [LldpMib.LldpLocChassisIdSubtype, LldpMib.LldpLocChassisId];

    /// <summary>The chassis a device's answer to <see cref="ChassisAsked"/> names; <see langword="null"/> for a device without LLDP, or one that could not say.</summary>
    /// <param name="read">What it answered.</param>
    internal static (string Id, LldpMib.LldpChassisIdSubtype Subtype)? Chassis(SnmpVariableSet read)
    {
        if (!read.TryGetValue(LldpMib.LldpLocChassisId.Instance.ToOid(), out SnmpValue id) || id.IsException
            || !read.TryGetValue(LldpMib.LldpLocChassisIdSubtype.Instance.ToOid(), out SnmpValue subtype) || subtype.IsException)
            return null;
        byte[] bytes = id.As<byte[]>();
        return bytes.Length == 0 ? null : (Render(bytes, (int)subtype.As<long>()), (LldpMib.LldpChassisIdSubtype)subtype.As<long>());
    }

    /// <summary>
    /// A chassis or port id as a person reads it: a MAC as hex pairs, an address as an address, text as text,
    /// anything else as hex. The two MIB types number their subtypes differently — a chassis id is a MAC at 4
    /// and an address at 5 (<c>LldpChassisIdSubtype</c>), a port id a MAC at 3 and an address at 4
    /// (<c>LldpPortIdSubtype</c>) — so the caller says which.
    /// </summary>
    /// <param name="id">The bytes.</param>
    /// <param name="subtype">The id's subtype, in its own MIB type's numbering.</param>
    /// <param name="chassis">Whether the id is a chassis id (else a port id).</param>
    public static string Render(byte[]? id, int subtype, bool chassis = true)
    {
        if (id is null || id.Length == 0) return string.Empty;
        int mac = chassis ? 4 : 3, address = chassis ? 5 : 4;
        if (subtype == mac && id.Length == 6) return Convert.ToHexString(id).Insert(10, ":").Insert(8, ":").Insert(6, ":").Insert(4, ":").Insert(2, ":");
        if (subtype == address && id.Length is 5 or 17 && id[0] is 1 or 2) return new IPAddress(id[1..]).ToString();   // AddressFamilyNumbers-prefixed
        if (id.All(b => b is >= 0x20 and < 0x7F)) return Encoding.ASCII.GetString(id);
        return Convert.ToHexString(id);
    }
}
