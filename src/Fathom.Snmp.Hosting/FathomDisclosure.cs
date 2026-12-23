// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>A community, and a place a configuration has it sent.</b> SNMPv1 and v2c carry the community in clear text, so
/// whoever holds the address reads it. Two of them are one when the community and the place are, whatever the
/// configuration calls the device. A v3 user is not one: its passphrases never leave the process.
/// </summary>
/// <param name="Where">The address and port, or the source that finds the addresses.</param>
/// <param name="Community">The community sent there.</param>
internal sealed record FathomDisclosure(string Where, ProtectedSecret Community)
{
    /// <summary>Where the configuration says so, for a message; no part of what makes two of them one.</summary>
    public string Here { get; init; } = string.Empty;

    /// <inheritdoc/>
    public bool Equals(FathomDisclosure? other) => other is not null && Where == other.Where && Community == other.Community;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Where, Community);

    /// <summary>
    /// Every one a configuration makes, from the walk that settles the tree (<see cref="FathomSettlement"/>), so what a
    /// device inherits counts as what it says. A policy in force that would set a community counts whether or not its
    /// condition holds now: what a device answers may be what makes it hold later. A source that finds its devices is a
    /// place of its own, by its service and networks, and a neighbour source by the devices it starts from as well,
    /// because they say where it goes next.
    /// </summary>
    /// <param name="options">The configuration, bound.</param>
    /// <param name="mib">The corpus its policies' conditions are read over.</param>
    /// <param name="secrets">What reads its secrets.</param>
    /// <param name="identities">Where a USM user it does not declare is found.</param>
    public static IReadOnlyCollection<FathomDisclosure> In(FathomConfiguration options, SnmpMib mib, FathomSecretReader secrets, Func<IReadOnlyDictionary<string, UsmUser>>? identities)
    {
        // One stand-in per source, told apart by its port, so two sources of one environment are never taken for one device.
        int sources = 0;
        FathomSettlement.Composing context = FathomSettlement.Composing.Of(
            options, mib, new ConfigurationBuilder().Build(), _ => [new System.Net.IPEndPoint(StandIn, 1 + (sources++ % ushort.MaxValue))], null, null, secrets, identities);
        List<FathomSettlement.SnmpSettled> devices = [];
        FathomSettlement.Walk<object, object>(options, context, (settled, _) =>
        {
            devices.Add(settled);
            return null;
        }, FathomSettlement.Nothing, FathomSettlement.Nothing);

        ILookup<string, SnmpTarget> declared = devices.Where(device => device.Discovery is null).ToLookup(device => device.Environment, device => device.Shaped.Target, StringComparer.OrdinalIgnoreCase);
        var disclosures = new HashSet<FathomDisclosure>();
        ProtectedSecret nobodys = new SnmpTarget { EndPoint = new System.Net.IPEndPoint(StandIn, 0) }.Community;   // what a device nobody gave a community is sent: no secret
        foreach (FathomSettlement.SnmpSettled device in devices)
        {
            string where = device.Discovery is { } service ? Source(service, device.DiscoveryNetworks, declared[device.Environment]) : At(device.Shaped.Target);
            foreach (ProtectedSecret community in Communities(device, context).Where(community => community != nobodys))
                disclosures.Add(new FathomDisclosure(where, community) { Here = device.Here });
        }

        return disclosures;
    }

    private static readonly System.Net.IPAddress StandIn = new([192, 0, 2, 1]);       // TEST-NET-1 (RFC 5737), which no device has

    private static string At(SnmpTarget target) => SnmpAddress.Describe(target.EndPoint);

    private static string Source(string service, IList<string> networks, IEnumerable<SnmpTarget> declared)
    {
        string named = networks.Count == 0 ? $"what {service} finds" : $"what {service} finds in {string.Join(", ", networks)}";
        if (!service.StartsWith(FathomDiscoverOptions.NeighborScheme, StringComparison.OrdinalIgnoreCase)) return named;
        string seed = service[FathomDiscoverOptions.NeighborScheme.Length..];
        IEnumerable<string> seeds = declared.Where(target => seed is "*" || string.Equals(target.Name, seed, StringComparison.OrdinalIgnoreCase)).Select(At);
        return $"{named} from {string.Join(", ", seeds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}";
    }

    // The communities a device may be sent: its own when it is spoken to in clear text, and each a policy in force would set.
    private static IEnumerable<ProtectedSecret> Communities(FathomSettlement.SnmpSettled device, FathomSettlement.Composing context)
    {
        IReadOnlyList<FathomPolicy> inForce = FathomPolicies.InForce(context.Policies, device.Levels.Select(level => (level.Policies, level.Exempt, level.Here)), device.Here);
        SnmpTarget target = device.Shaped.Target;
        if (target.Version is SnmpVersion.V3 && !inForce.Any(policy => policy.Set.Version is SnmpVersion.V1 or SnmpVersion.V2c)) yield break;
        yield return target.Community;
        foreach (FathomPolicy policy in inForce)
            if (policy.Community is { } set) yield return set;
    }
}
