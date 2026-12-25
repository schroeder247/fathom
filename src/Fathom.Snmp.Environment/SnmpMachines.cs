// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>A port a machine was seen behind: one switch's bridge table has its MAC address there.</summary>
/// <param name="Mac">The machine.</param>
/// <param name="Target">The switch.</param>
/// <param name="Index">The port's <c>ifIndex</c>; the bridge's own port number when the switch does not say which interface it is.</param>
/// <param name="Port">The port's name (<c>Gi1/0/12</c>).</param>
public sealed record SnmpMachine(PhysicalAddress Mac, string Target, int Index, string Port)
{
    /// <summary>The address it was looked for by, or <see langword="null"/> when that was its MAC.</summary>
    public IPAddress? Address { get; init; }

    /// <summary>What somebody wrote on the port (<c>ifAlias</c>).</summary>
    public string? Alias { get; init; }

    /// <summary>The VLAN it was seen in, when the switch keeps its table by VLAN.</summary>
    public int? Vlan { get; init; }

    /// <summary>Who LLDP hears on the port: a phone or a switch between this one and the machine.</summary>
    public string? Neighbor { get; init; }

    /// <summary>Whether this is where the machine is, and not a port on the way to the switch it is on.</summary>
    public bool IsHere { get; init; } = true;

    /// <summary>The MAC address as it is written on a label: <c>A4:5E:60:01:00:0C</c>.</summary>
    /// <param name="mac">The address.</param>
    public static string Written(PhysicalAddress mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        return string.Join(':', mac.GetAddressBytes().Select(static part => part.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Written(Mac)} at {Target}:{Port}";
}

/// <summary>What a search for a machine found, and which devices could not be asked.</summary>
/// <param name="Seen">Every port it was seen behind: where it is first, then the ports on the way.</param>
/// <param name="Known">For a search by address, each MAC address an ARP table has for it and the device that has it.</param>
/// <param name="Failures">The devices that did not answer, by name, each with why. The machine may be behind one of them.</param>
public sealed record SnmpMachineSearch(
    IReadOnlyList<SnmpMachine> Seen,
    IReadOnlyDictionary<PhysicalAddress, string> Known,
    IReadOnlyDictionary<string, SnmpException> Failures);

/// <summary>
/// <b>Which port is it on?</b> An address becomes a MAC in some router's ARP table, and the MAC is on a port in every switch
/// its frames cross. Each is asked by index, a request or two a device, and not by reading whole tables; the port that leads
/// to another switch that has it too is on the way, and what remains is where the machine is.
/// </summary>
public static class SnmpMachines
{
    // Q-BRIDGE-MIB (RFC 4363): the table by filtering database, and which VLAN each database serves.
    private static readonly Oid VlanTable = Oid.Parse("1.3.6.1.2.1.17.7.1.2.2.1.2");             // dot1qTpFdbPort.<fdb>.<mac>
    private static readonly Oid DatabaseOfVlan = Oid.Parse("1.3.6.1.2.1.17.7.1.4.2.1.3");        // dot1qVlanFdbId.<time>.<vlan>
    private static readonly Oid DatabaseSize = Oid.Parse("1.3.6.1.2.1.17.7.1.2.1.1.2");          // dot1qFdbDynamicCount.<fdb>

    // CISCO-VTP-MIB vtpVlanState.<domain>.<vlan>: IOS keeps a BRIDGE-MIB for each VLAN, read by community@vlan or context vlan-n.
    private static readonly Oid CiscoVlan = Oid.Parse("1.3.6.1.4.1.9.9.46.1.3.1.1.2");

    /// <summary>What a person calls a machine: a MAC address in any of its spellings, or an IP address.</summary>
    /// <param name="text"><c>a4:5e:60:01:00:0c</c>, <c>a45e.6001.000c</c>, <c>A4-5E-60-01-00-0C</c>, <c>10.0.0.12</c>, <c>2001:db8::12</c>.</param>
    /// <param name="mac">The MAC address, when it is one.</param>
    /// <param name="address">The IP address, when it is one.</param>
    /// <returns>Whether it is one or the other; one of the two is then set.</returns>
    public static bool TryParse(string? text, out PhysicalAddress? mac, out IPAddress? address)
    {
        address = null;
        string word = text?.Trim() ?? string.Empty;
        if (PhysicalAddress.TryParse(word, out mac) && mac.GetAddressBytes().Length == 6) return true;
        mac = null;
        // IPAddress reads 10.1 and 1234 as addresses too; nobody looks for a machine by those.
        return (word.Contains(':', StringComparison.Ordinal) || word.Count(static letter => letter == '.') == 3) && IPAddress.TryParse(word, out address);
    }

    /// <summary>Find a machine by whichever address a person has for it: <see cref="TryParse"/>, then the search it calls for.</summary>
    /// <param name="scope">The devices to ask.</param>
    /// <param name="machine">Its MAC address, however it is written, or its IP address.</param>
    /// <param name="channels"><inheritdoc cref="LocateAsync(IFathomScope, PhysicalAddress, ISnmpChannelFactory?, CancellationToken)" path="/param[@name='channels']"/></param>
    /// <param name="cancellationToken">Ends the search.</param>
    /// <exception cref="FormatException">It is neither.</exception>
    public static async ValueTask<SnmpMachineSearch> LocateAsync(this IFathomScope scope, string machine, ISnmpChannelFactory? channels = null, CancellationToken cancellationToken = default)
    {
        if (!TryParse(machine, out PhysicalAddress? mac, out IPAddress? address)) throw new FormatException($"'{machine}' is neither a MAC address nor an IP address");
        return address is null
            ? await scope.LocateAsync(mac!, channels, cancellationToken).ConfigureAwait(false)
            : await scope.LocateAsync(address, channels, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Find a machine by its MAC address among a scope's switches.</summary>
    /// <param name="scope">The devices to ask: an environment, a site, everything.</param>
    /// <param name="mac">The machine's MAC address.</param>
    /// <param name="channels">The container's factory, for a switch that keeps its table by VLAN and is asked once in each (Cisco IOS); such a switch answers for its first VLAN alone when not given.</param>
    /// <param name="cancellationToken">Ends the search.</param>
    public static ValueTask<SnmpMachineSearch> LocateAsync(this IFathomScope scope, PhysicalAddress mac, ISnmpChannelFactory? channels = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(mac);
        return SeenAsync(scope, [mac], null, new Dictionary<PhysicalAddress, string>(), new ConcurrentDictionary<string, SnmpException>(), channels, cancellationToken);
    }

    /// <summary>Find a machine by its IP address: its MAC address from the scope's ARP tables, then the port.</summary>
    /// <param name="scope">The devices to ask, a router the machine talks through among them.</param>
    /// <param name="address">The machine's address.</param>
    /// <param name="channels"><inheritdoc cref="LocateAsync(IFathomScope, PhysicalAddress, ISnmpChannelFactory?, CancellationToken)" path="/param[@name='channels']"/></param>
    /// <param name="cancellationToken">Ends the search.</param>
    public static async ValueTask<SnmpMachineSearch> LocateAsync(this IFathomScope scope, IPAddress address, ISnmpChannelFactory? channels = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(address);
        var failures = new ConcurrentDictionary<string, SnmpException>();
        // Asked by index first. A router whose interface has no address of its own answers nothing to that, so its table is
        // read only when nobody answered.
        Dictionary<PhysicalAddress, string> known = Known(await EachAsync(scope, failures, (device, stop) => AskedAsync(device, address, stop), cancellationToken).ConfigureAwait(false));
        if (known.Count == 0) known = Known(await EachAsync(scope, failures, (device, stop) => ReadAsync(device, address, stop), cancellationToken).ConfigureAwait(false));
        return known.Count == 0 ? new SnmpMachineSearch([], known, failures) : await SeenAsync(scope, [.. known.Keys], address, known, failures, channels, cancellationToken).ConfigureAwait(false);

        static Dictionary<PhysicalAddress, string> Known(IEnumerable<(IFathomTargetNode Device, IReadOnlyList<PhysicalAddress> Said)> answers)
        {
            var known = new Dictionary<PhysicalAddress, string>();
            foreach ((IFathomTargetNode device, IReadOnlyList<PhysicalAddress> said) in answers)
                foreach (PhysicalAddress mac in said) known.TryAdd(mac, device.Target.Name);
            return known;
        }
    }

    // Every device at once, each answering for itself, in the scope's order; one that cannot be asked is a failure by its name.
    private static async Task<List<(IFathomTargetNode Device, T Said)>> EachAsync<T>(IFathomScope scope, ConcurrentDictionary<string, SnmpException> failures, Func<IFathomTargetNode, CancellationToken, Task<T>> ask, CancellationToken cancellationToken)
    {
        IFathomTargetNode[] devices = [.. scope.Targets.Where(device => !failures.ContainsKey(device.Target.Name))];     // a dark device is waited for once
        var said = new (bool Answered, T Said)[devices.Length];
        await Parallel.ForAsync(0, devices.Length, new ParallelOptions { MaxDegreeOfParallelism = SnmpSweep.AtOnce, CancellationToken = cancellationToken }, async (i, stop) =>
        {
            try { said[i] = (true, await ask(devices[i], stop).ConfigureAwait(false)); }
            catch (SnmpException failure) { failures[devices[i].Target.Name] = failure; }
        }).ConfigureAwait(false);
        return [.. devices.Zip(said).Where(static one => one.Second.Answered).Select(static one => (one.First, one.Second.Said))];
    }

    // ---- an address to a MAC ----

    // ipNetToPhysicalPhysAddress and ipNetToMediaPhysAddress are indexed by interface, then address: the interfaces that have an
    // address are the ones with an ARP table.
    private static async Task<IReadOnlyList<PhysicalAddress>> AskedAsync(ISnmpQueryable device, IPAddress address, CancellationToken cancellationToken)
    {
        bool four = address.AddressFamily is AddressFamily.InterNetwork;
        uint[] arcs = [.. address.GetAddressBytes().Select(static part => (uint)part)];
        uint[] interfaces = [.. (await WalkAsync(device, four ? IpMib.IpAdEntIfIndex.Oid : IpMib.IpAddressIfIndex.Oid, cancellationToken).ConfigureAwait(false))
            .Select(static cell => cell.Value.TryGetUInt64(out ulong index) ? (uint)index : 0).Where(static index => index > 0).Distinct()];
        if (interfaces.Length == 0) return [];
        IEnumerable<Oid> asked = interfaces.Select(index => IpMib.IpNetToPhysicalPhysAddress.Oid.Concat(Oid.Create([index, four ? 1u : 2u, (uint)arcs.Length, .. arcs])));
        if (four) asked = asked.Concat(interfaces.Select(index => IpMib.IpNetToMediaPhysAddress.Oid.Concat(Oid.Create([index, .. arcs]))));
        return Macs((await GetAsync(device, [.. asked], cancellationToken).ConfigureAwait(false)).Values);
    }

    // The newer table, then for IPv4 the one it replaced: a device may keep only its IPv6 neighbours in the newer.
    private static async Task<IReadOnlyList<PhysicalAddress>> ReadAsync(ISnmpQueryable device, IPAddress address, CancellationToken cancellationToken)
    {
        bool four = address.AddressFamily is AddressFamily.InterNetwork;
        uint[] arcs = [.. address.GetAddressBytes().Select(static part => (uint)part)];
        IReadOnlyList<PhysicalAddress> said = await HeldAsync(IpMib.IpNetToPhysicalPhysAddress.Oid, [four ? 1u : 2u, (uint)arcs.Length, .. arcs]).ConfigureAwait(false);
        return said.Count > 0 || !four ? said : await HeldAsync(IpMib.IpNetToMediaPhysAddress.Oid, arcs).ConfigureAwait(false);

        async Task<IReadOnlyList<PhysicalAddress>> HeldAsync(Oid column, uint[] index)
            => Macs((await WalkAsync(device, column, cancellationToken).ConfigureAwait(false)).Where(cell => cell.Oid.Length > index.Length && Ends(cell.Oid, index)).Select(static cell => cell.Value));
    }

    private static bool Ends(Oid oid, uint[] arcs)
    {
        for (int i = 1; i <= arcs.Length; i++)
            if (oid[^i] != arcs[^i]) return false;
        return true;
    }

    private static IReadOnlyList<PhysicalAddress> Macs(IEnumerable<SnmpValue> values)
        => [.. values.Where(static value => value.Type is SmiType.OctetString).Select(static value => value.As<byte[]>()).Where(static mac => mac.Length == 6 && mac.Any(static part => part != 0)).Select(static mac => new PhysicalAddress(mac)).Distinct()];

    // ---- a MAC to a port ----

    /// <summary>A bridge table that has the MAC: which device, which port, and who to ask about the port.</summary>
    private sealed record Hit(IFathomTargetNode Device, PhysicalAddress Mac, uint BridgePort, int? Vlan, SnmpTarget? In)
    {
        public int Index { get; init; }
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public string? Alias { get; init; }
        public string? Chassis { get; init; }
        public string? SysName { get; init; }
        public SnmpNeighbor? Neighbor { get; init; }
        public bool Passing { get; init; }
    }

    private static async ValueTask<SnmpMachineSearch> SeenAsync(IFathomScope scope, IReadOnlyList<PhysicalAddress> macs, IPAddress? address, IReadOnlyDictionary<PhysicalAddress, string> known, ConcurrentDictionary<string, SnmpException> failures, ISnmpChannelFactory? channels, CancellationToken cancellationToken)
    {
        List<Hit> hits = [.. (await EachAsync(scope, failures, async (device, stop) =>
        {
            var hit = new List<Hit>();
            foreach (PhysicalAddress mac in macs) hit.AddRange(await HitsAsync(device, mac, channels, stop).ConfigureAwait(false));
            for (int i = 0; i < hit.Count; i++) hit[i] = await DescribedAsync(hit[i], channels, stop).ConfigureAwait(false);
            return hit;
        }, cancellationToken).ConfigureAwait(false)).SelectMany(static answer => answer.Said)];

        var seen = new List<SnmpMachine>();
        foreach (IGrouping<PhysicalAddress, Hit> machine in hits.GroupBy(static hit => hit.Mac))
        {
            // A port whose neighbour has the machine too leads to it. Where LLDP does not say, the port that has the fewest
            // machines behind it is the nearest: an uplink has everybody's.
            Hit[] all = [.. machine];
            all = [.. all.Select(hit => hit with { Passing = hit.Neighbor is { } next && all.Any(other => !ReferenceEquals(other.Device, hit.Device) && Is(next, other)) })];
            Hit[] near = [.. all.Where(static hit => !hit.Passing)];
            if (near.Length == 0) near = all;                                                    // each points at another: a loop, or stale tables
            if (near.Select(static hit => hit.Device).Distinct().Count() > 1)
            {
                (Hit Hit, int Behind)[] counted = await Task.WhenAll(near.Select(async hit => (hit, await BehindAsync(hit, channels, cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);
                int least = counted.Min(static one => one.Behind);
                near = [.. counted.Where(one => one.Behind == least).Select(static one => one.Hit)];
            }

            seen.AddRange(all.OrderBy(hit => !near.Contains(hit)).Select(hit => new SnmpMachine(hit.Mac, hit.Device.Target.Name, hit.Index, hit.Name)
            {
                Address = address,
                Alias = hit.Alias,
                Vlan = hit.Vlan,
                Neighbor = hit.Neighbor is { } next ? next.SystemName ?? next.ChassisId : null,
                IsHere = near.Contains(hit),
            }));
        }

        return new SnmpMachineSearch([.. seen.OrderBy(static one => !one.IsHere)], known, failures);
    }

    private static bool Is(SnmpNeighbor next, Hit device)
        => (device.Chassis is { } chassis && string.Equals(chassis, next.ChassisId, StringComparison.OrdinalIgnoreCase))
            || (device.SysName is { Length: > 0 } name && string.Equals(name, next.SystemName, StringComparison.OrdinalIgnoreCase));

    // By index throughout: dot1dTpFdbPort.<mac>, and dot1qTpFdbPort.<database>.<mac> for each database the switch has. Port 0 is
    // a MAC it has heard of and cannot place.
    private static async Task<IReadOnlyList<Hit>> HitsAsync(IFathomTargetNode device, PhysicalAddress mac, ISnmpChannelFactory? channels, CancellationToken cancellationToken)
    {
        uint[] arcs = [.. mac.GetAddressBytes().Select(static part => (uint)part)];
        Oid plain = BridgeMib.Dot1dTpFdbPort.Oid.Concat(Oid.Create(arcs));
        uint? port = Port((await GetAsync(device, [plain], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(plain));

        var vlans = new Dictionary<uint, int?>();                                                // database -> the VLAN it serves
        foreach ((Oid oid, SnmpValue value) in await WalkAsync(device, DatabaseOfVlan, cancellationToken).ConfigureAwait(false))
            if (value.TryGetUInt64(out ulong database)) vlans.TryAdd((uint)database, (int)oid[^1]);
        if (vlans.Count == 0)
            foreach ((Oid oid, _) in await WalkAsync(device, DatabaseSize, cancellationToken).ConfigureAwait(false)) vlans.TryAdd(oid[^1], null);
        if (vlans.Count > 0)
        {
            Dictionary<Oid, SnmpValue> cells = await GetAsync(device, [.. vlans.Keys.Select(database => VlanTable.Concat(Oid.Create([database, .. arcs])))], cancellationToken).ConfigureAwait(false);
            Hit[] placed = [.. cells.Where(static cell => Port(cell.Value) is not null).Select(cell => new Hit(device, mac, Port(cell.Value)!.Value, vlans[cell.Key[^7]], null))];
            if (placed.Length > 0) return [.. placed.DistinctBy(static hit => hit.BridgePort)];
        }

        if (port is { } at) return [new Hit(device, mac, at, null, null)];
        return channels is null ? [] : await CiscoAsync(device, mac, plain, channels, cancellationToken).ConfigureAwait(false);
    }

    // The device has answered for this very object in its own name by now, so asking it again in a VLAN's asks nothing its
    // policies would refuse.
    private static async Task<IReadOnlyList<Hit>> CiscoAsync(IFathomTargetNode device, PhysicalAddress mac, Oid asked, ISnmpChannelFactory channels, CancellationToken cancellationToken)
    {
        int[] vlans = [.. (await WalkAsync(device, CiscoVlan, cancellationToken).ConfigureAwait(false)).Select(static cell => (int)cell.Oid[^1]).Where(static vlan => vlan is < 1002 or > 1005).Distinct()];   // 1002-1005 are FDDI's and Token Ring's
        var hits = new ConcurrentBag<Hit>();
        await Parallel.ForEachAsync(vlans, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (vlan, stop) =>
        {
            SnmpTarget inside = InVlan(device.Target, vlan);
            ISnmpChannel channel = channels.Create(inside);
            await using (channel.ConfigureAwait(false))
            {
                try
                {
                    if (Port((await GetAsync(channel, [asked], stop).ConfigureAwait(false)).GetValueOrDefault(asked)) is { } port) hits.Add(new Hit(device, mac, port, vlan, inside));
                }
                catch (SnmpException)
                {
                    // A VLAN with no spanning tree here has no table, and IOS says so by not answering.
                }
            }
        }).ConfigureAwait(false);
        return [.. hits.OrderBy(static hit => hit.Vlan).DistinctBy(static hit => hit.BridgePort)];
    }

    private static SnmpTarget InVlan(SnmpTarget target, int vlan) => target.User is { } user
        ? target with { User = user with { ContextName = $"vlan-{vlan}" }, Retries = Math.Min(target.Retries, 1) }
        : target with { Community = $"{target.Community.Reveal()}@{vlan}", Retries = Math.Min(target.Retries, 1) };

    private static uint? Port(SnmpValue value) => value.Type is SmiType.Integer && value.TryGetUInt64(out ulong port) && port > 0 ? (uint)port : null;

    private static async Task<Hit> DescribedAsync(Hit hit, ISnmpChannelFactory? channels, CancellationToken cancellationToken)
    {
        Oid mapped = BridgeMib.Dot1dBasePortIfIndex.Oid.Append(hit.BridgePort);
        SnmpValue interfaceOf = (await InsideAsync(hit, channels, device => GetAsync(device, [mapped], cancellationToken)).ConfigureAwait(false)).GetValueOrDefault(mapped);
        uint index = interfaceOf.TryGetUInt64(out ulong said) && said > 0 ? (uint)said : hit.BridgePort;

        Oid name = IfMib.IfName.Oid.Append(index), description = IfMib.IfDescr.Oid.Append(index), alias = IfMib.IfAlias.Oid.Append(index);
        Oid system = SnmpV2Mib.SysName.Instance.ToOid(), chassis = LldpMib.LldpLocChassisId.Instance.ToOid(), kind = LldpMib.LldpLocChassisIdSubtype.Instance.ToOid();
        Dictionary<Oid, SnmpValue> words = await GetAsync(hit.Device, [name, description, alias, system, kind, chassis], cancellationToken).ConfigureAwait(false);
        string? Text(Oid oid) => words.TryGetValue(oid, out SnmpValue value) && value.Type is SmiType.OctetString && value.As<string>() is { Length: > 0 } text ? text : null;

        hit = hit with
        {
            Index = (int)index,
            Name = Text(name) ?? Text(description) ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Description = Text(description),
            Alias = Text(alias),
            SysName = Text(system),
            Chassis = words.TryGetValue(chassis, out SnmpValue id) && id.Type is SmiType.OctetString && words.TryGetValue(kind, out SnmpValue subtype) && subtype.TryGetUInt64(out ulong type) ? SnmpTopology.Render(id.As<byte[]>(), (int)type) : null,
        };
        if (hit.Chassis is null) return hit;                                                     // no LLDP: nobody to hear
        IReadOnlyList<SnmpNeighbor> neighbors = await hit.Device.NeighborsAsync(cancellationToken).ConfigureAwait(false);
        return hit with { Neighbor = neighbors.FirstOrDefault(neighbor => On(neighbor.Local, hit)) };
    }

    // LLDP numbers ports its own way: the port is the interface it names. A device that names none by anything but a number or a
    // MAC numbers them by ifIndex.
    private static bool On(SnmpPort local, Hit hit)
    {
        if (Named(local.Id) || Named(local.Description)) return true;
        return local.Port == hit.Index && (local.Id is null || local.Id.All(char.IsAsciiDigit) || PhysicalAddress.TryParse(local.Id, out _));

        bool Named(string? said) => said is { Length: > 0 } && (string.Equals(said, hit.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(said, hit.Description, StringComparison.OrdinalIgnoreCase));
    }

    // How many machines the switch has on the port, in the table the machine was found in.
    private static async Task<int> BehindAsync(Hit hit, ISnmpChannelFactory? channels, CancellationToken cancellationToken)
    {
        try
        {
            Oid table = hit.Vlan is not null && hit.In is null ? VlanTable : BridgeMib.Dot1dTpFdbPort.Oid;
            return (await InsideAsync(hit, channels, device => WalkAsync(device, table, cancellationToken)).ConfigureAwait(false)).Count(cell => Port(cell.Value) == hit.BridgePort);
        }
        catch (SnmpException)
        {
            return int.MaxValue;                                                                 // it answered a moment ago; the others still say
        }
    }

    private static async Task<T> InsideAsync<T>(Hit hit, ISnmpChannelFactory? channels, Func<ISnmpQueryable, Task<T>> ask)
    {
        if (hit.In is null || channels is null) return await ask(hit.Device).ConfigureAwait(false);
        ISnmpChannel channel = channels.Create(hit.In);
        await using (channel.ConfigureAwait(false)) return await ask(channel).ConfigureAwait(false);
    }

    // ---- the reads ----

    // What the device has of the objects asked. SNMPv1 has no way to say one of several is missing, so there each is its own.
    private static async Task<Dictionary<Oid, SnmpValue>> GetAsync(ISnmpQueryable device, IReadOnlyList<Oid> asked, CancellationToken cancellationToken)
    {
        try
        {
            List<SnmpVariableSample> read = await device.GetAsync([.. asked.Select(static oid => new SnmpObjectReference(oid))], cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
            SnmpSingleTarget.Ensure(read, nameof(LocateAsync));
            var said = new Dictionary<Oid, SnmpValue>();
            foreach (SnmpVariableSample sample in read)
                if (!sample.Value.IsException) said[sample.Object.Oid] = sample.Value;
            return said;
        }
        catch (SnmpErrorException missing) when (missing.ErrorStatus is SnmpErrorStatus.NoSuchName)
        {
            var said = new Dictionary<Oid, SnmpValue>();
            if (asked.Count > 1)
                foreach (Oid one in asked)
                    foreach ((Oid oid, SnmpValue value) in await GetAsync(device, [one], cancellationToken).ConfigureAwait(false)) said[oid] = value;
            return said;
        }
    }

    private static async Task<List<(Oid Oid, SnmpValue Value)>> WalkAsync(ISnmpQueryable device, Oid column, CancellationToken cancellationToken)
    {
        List<SnmpVariableSample> read = await device.WalkAsync(new SnmpObjectReference(column), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure(read, nameof(LocateAsync));
        return [.. read.Where(static sample => !sample.Value.IsException).Select(static sample => (sample.Object.Oid, sample.Value))];
    }
}
