// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Fathom;

/// <summary>
/// <b>An environment: the top of one address space.</b> A scope with no parent scope, holding the scopes and
/// targets the configuration declares under its name, stamping every sample with that name, and owning the names
/// everything beneath it is asked in. Two environments may hold the same address; each is its own tree.
/// </summary>
/// <remarks>
/// It does not follow the configuration on its own: the root above it (<see cref="FathomEnvironments"/>) holds the
/// one subscription and composes every environment again when the configuration changes, keeping the target
/// nodes whose words did not change. The tier stamps <see cref="SnmpVariableSample.Environment"/>.
/// </remarks>
public sealed class FathomEnvironment : FathomScope, IFathomEnvironment
{
    /// <summary>
    /// <b>The site called <paramref name="name"/></b> — the second step of the path,
    /// <c>Environments["lab"]["dallas"]["core-1"]</c>. A target wherever it is in the environment, sites
    /// included, is <c>Targets["core-1"]</c>.
    /// </summary>
    /// <remarks>
    /// Through <see cref="IFathomScope"/> an environment is still the set of every target beneath it, and that
    /// interface's indexer still finds one by name — the contract every scope keeps.
    /// </remarks>
    /// <param name="name">The site's name.</param>
    /// <exception cref="KeyNotFoundException">No site in this environment has that name.</exception>
    public new IFathomScope this[string name]
        => TryGetValue(name, out IFathomScope? site)
            ? site
            : throw new KeyNotFoundException(
                $"no site named '{name}' in environment '{Name}'"
                + (Scopes.Count == 0 ? "; it declares none" : $"; it declares {string.Join(", ", Scopes.Select(s => s.Name).Order(StringComparer.Ordinal))}")
                + (Targets.TryGetValue(name, out _) ? $". '{name}' is a target: Targets[\"{name}\"]" : string.Empty));

    /// <summary>The site called <paramref name="name"/>, if this environment has one.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="site">What was found.</param>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomScope? site)
        => Scopes.TryGet(name, out site);

    /// <summary>An environment over what it holds.</summary>
    /// <param name="children">The scopes and targets beneath the environment.</param>
    /// <param name="overrides">The environment's word on a plan passing through.</param>
    /// <param name="mib">The names the environment answers in; the standard corpus by default.</param>
    /// <param name="name">What the environment is called; stamped on every sample.</param>
    /// <param name="configuration">The section of the configuration it was composed from, live; empty when built in code.</param>
    public FathomEnvironment(
        IReadOnlyList<IFathomNode> children,
        FathomPollOverrides? overrides = null,
        SnmpMib? mib = null,
        string name = "environment",
        IConfiguration? configuration = null)
        : base(name, children, FathomTier.Environment, overrides, mib ?? SnmpMib.Default, configuration)
        => Mib = mib ?? SnmpMib.Default;

    /// <inheritdoc/>
    public new SnmpMib Mib { get; }
}

/// <summary>
/// <b>The root: every environment the context holds, as one tree.</b> A scope over all of them, so a read at
/// the root reaches every device in every address space and an observation at the root polls them all — and
/// the one node that follows the configuration.
/// </summary>
/// <remarks>
/// <para>
/// <b>It follows its configuration.</b> Composed from a configuration, the root keeps the way it was composed and
/// subscribes — once, in one line — to the configuration's changes: the options monitor in a container, the
/// section's reload token without one. When the configuration changes it is composed again, and composition is
/// reconciliation: a target whose words did not change is the same node, kept running; a target that changed
/// or appeared is composed from its section; a target that is gone is disposed. The monitors it has handed out
/// are live merges that follow the same routing, so a reader enumerating the data plane sees a new target's
/// samples on the channel it already holds and stops seeing a removed one's.
/// </para>
/// <para>
/// A watch is observed here with the set of targets it is in force at, decided per target when the tree was
/// composed (<see cref="FathomTargetNode.Watches"/>): the root routes the plan to the leaves that carry the
/// watch's name, and routes it again when the configuration changes.
/// </para>
/// </remarks>
public sealed class FathomEnvironments : FathomScope
{
    // One route change at a time: a reconcile (the configuration changed) and a reroute (a sample put a policy in
    // force) both replace each observation's polls, and two at once raced on the same monitor. A semaphore rather
    // than a lock: the reroute waits for it asynchronously, and a reconcile, synchronous for its callers, never holds
    // a thread-affine lock across the waits it makes.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "a SemaphoreSlim holds no handle unless AvailableWaitHandle is read, which nothing does; disposing it while a change callback may still release it would throw there")]
    private readonly SemaphoreSlim _routing = new(1, 1);
    private readonly List<Observation> _observations = [];
    private readonly Lock _observing = new();
    private readonly List<IDisposable> _also = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SnmpDeviceIdentity> _identities = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<System.Net.EndPoint>> _learned = new(StringComparer.OrdinalIgnoreCase);
    private IAsyncDisposable? _owned;
    private IDisposable? _following;

    /// <summary>The scheme a <c>Discover</c> uses to name a seed device whose LLDP neighbours become targets: <c>lldp://core-1</c>, or <c>lldp://*</c> for every device already in the scope. The routing protocols' schemes are <see cref="SnmpRouting.Scheme"/>'s.</summary>
    public const string NeighborScheme = "lldp://";

    /// <summary>
    /// What each Discover answers right now, as the tree composes with it: what an exploration learned for a neighbour
    /// source, else the resolver's answer for a service. The effective view settles discovered targets with it.
    /// </summary>
    internal Func<string, string, IReadOnlyList<System.Net.EndPoint>>? Discovered { get; set; }

    /// <summary>The configuration the tree last composed from, so the tree can compose from it again when it learns something.</summary>
    internal FathomConfiguration? LastOptions { get; set; }

    /// <summary>What a device said it is, when this root has asked it.</summary>
    /// <param name="environment">The environment's name.</param>
    /// <param name="target">The target's name.</param>
    public SnmpDeviceIdentity? Identity(string environment, string target)
        => _identities.TryGetValue($"{environment}|{target}", out SnmpDeviceIdentity? identity) ? identity : null;

    /// <summary>What a neighbour source last learned; <see langword="null"/> until it has.</summary>
    /// <param name="environment">The environment the source is in: <c>ospf://*</c> in two environments is two sources.</param>
    /// <param name="service">The service, as the configuration named it.</param>
    internal IReadOnlyList<System.Net.EndPoint>? Learned(string environment, string service)
        => _learned.TryGetValue(LearnedKey(environment, service), out IReadOnlyList<System.Net.EndPoint>? endpoints) ? endpoints : null;

    private static string LearnedKey(string environment, string service) => $"{environment}|{service}";

    /// <summary>
    /// <b>Ask every device what it is</b> — its <c>sysObjectID</c>, its <c>sysORTable</c> — and compose the tree
    /// again with the answers on the targets, so a policy's <c>Implements("LLDP-MIB")</c> or <c>Vendor == "cisco"</c>
    /// selects on what the device said. A device that does not answer is composed as declared and logged.
    /// </summary>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>How many devices answered.</returns>
    public async ValueTask<int> IdentifyAsync(CancellationToken cancellationToken = default)
    {
        // The tree's own reads, every device at once: the two exchanges one device's IdentifyAsync makes -- a GET of what
        // every agent has, then a walk of sysORTable on the devices that named a sysObjectID -- each made once across the
        // tree. A device that does not answer is its failure among the answers (PHILOSOPHY-APPLIED §5.9ai), said and
        // composed as declared, where each device used to be read alone to get past it.
        ILookup<string, SnmpVariableSample> said = await SnmpSnapshot.PerOriginAsync(this.GetWholeAsync(SnmpIdentification.Asked, cancellationToken), cancellationToken).ConfigureAwait(false);
        var named = new List<(FathomTargetNode Node, string Origin, Fathom.Mibs.SnmpV2Mib.SystemGroup System)>();
        foreach ((FathomTargetNode node, string origin) in Origins())
        {
            SnmpVariableSet answered = SnmpVariableSet.From(said[origin]);
            if (answered.Failure is null && SnmpIdentification.System(answered) is { } system) named.Add((node, origin, system));
            else FathomLog.IdentifyFailed(Log, answered.Failure ?? SnmpIdentification.Unidentified(), node.Path);
        }

        HashSet<SnmpTarget> asking = [.. named.Select(one => one.Node.Target)];
        IFathomScope listing = Where(asking.Contains);
        ILookup<string, SnmpVariableSample> listed;
        await using (listing.ConfigureAwait(false))
            listed = await SnmpSnapshot.PerOriginAsync(listing.WalkWholeAsync(Fathom.Mibs.SnmpV2Mib.SysORTable, cancellationToken), cancellationToken).ConfigureAwait(false);

        int identified = 0;
        foreach ((FathomTargetNode node, string origin, Fathom.Mibs.SnmpV2Mib.SystemGroup system) in named)
        {
            // sysORTable is optional (a v1 agent has none): a device that refuses it -- by an error status, or an answer
            // that is none -- implements what it implements without saying so, as one device's read takes it; any other
            // failure leaves the device unidentified.
            Exception? failure = SnmpSnapshot.FailureOf(listed[origin]);
            if (failure is not (null or SnmpProtocolException or SnmpErrorException))
            {
                FathomLog.IdentifyFailed(Log, failure, node.Path);
                continue;
            }

            SnmpDeviceIdentity identity = SnmpIdentification.Identity(system, failure is null ? [.. SnmpTypedObjects.Keyed(Fathom.Mibs.SnmpV2Mib.SysORTable, listed[origin]).Values] : [], Mib);
            _identities[$"{EnvironmentOf(node)}|{node.Target.Name}"] = identity;
            identified++;
            string vendor = identity.Vendor is null ? "" : $" ({identity.Vendor})";
            string modules = string.Join(", ", identity.Modules);
            FathomLog.Identified(Log, node.Path, identity.Model, vendor, modules, node.Target);
        }

        if (LastOptions is { } options) Reconcile(options);
        return identified;
    }

    /// <summary>
    /// Every target node, with where a read from the root says it answered from (<see cref="SnmpSnapshot.Origin"/>): the
    /// environment it is in, which that environment stamps on its way up, and its name.
    /// </summary>
    private IEnumerable<(FathomTargetNode Node, string Origin)> Origins()
        => Children.OfType<FathomEnvironment>().SelectMany(environment => environment.TargetNodes.Select(node => (node, SnmpSnapshot.Origin(environment.Name, node.Target.Name))));

    /// <summary>
    /// <b>Explore: identify every device, then follow the cables and the routing.</b> For every scope whose
    /// <c>Discover</c> names a neighbour source (<c>lldp://core-1</c>, or <c>lldp://*</c> for every device in the scope),
    /// the seed's LLDP neighbours' management addresses become that scope's discovered targets, and the tree composes
    /// again; an <c>ospf://</c>, <c>bgp://</c> or <c>isis://</c> source does the same with the routers the seed's routing
    /// protocol is up with (<see cref="SnmpRouting"/>), each at the address the protocol reaches it at.
    /// One hop per pass; <paramref name="hops"/> passes reach that many hops out, and <c>Discover:Networks</c>
    /// says how wide it may reach — a neighbour advertising an address in none of them does not become a target,
    /// and a neighbour source naming no network at all is refused when the configuration binds, rather than
    /// scanning whatever it finds. A policy's <c>Deny</c> over <c>In(...)</c> still decides what a target may be
    /// asked, which is a different question from what becomes one: a denied device the tree holds is one it holds.
    /// </summary>
    /// <param name="hops">How many hops out to follow; one by default.</param>
    /// <param name="cancellationToken">Stops the exploration.</param>
    /// <returns>How many devices the tree holds afterwards.</returns>
    public async ValueTask<int> ExploreAsync(int hops = 1, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hops);
        for (int hop = 0; hop < hops; hop++)
        {
            await IdentifyAsync(cancellationToken).ConfigureAwait(false);
            if (LastOptions is not { } options) break;

            // Every neighbour source, in the order the configuration names them, with the endpoints the targets it learned
            // before are read at; and what this pass's sources have reached so far, by identity and by address.
            (string Environment, FathomDiscoverOptions Discover)[] sources = [.. Discovers(options)];
            HashSet<string>[] learnedAt = [.. sources.Select(source => (Learned(source.Environment, source.Discover.Service) ?? [])
                .OfType<System.Net.IPEndPoint>().Select(e => new System.Net.IPEndPoint(e.Address, Port(source.Discover)).ToString()).ToHashSet(StringComparer.Ordinal))];
            var claimed = new HashSet<string>(StringComparer.Ordinal);
            var claimedAt = new HashSet<string>(StringComparer.Ordinal);

            bool learned = false;
            for (int index = 0; index < sources.Length; index++)
            {
                (string environment, FathomDiscoverOptions discover) = sources[index];
                string service = discover.Service;
                if (!TryGetValue(environment, out FathomEnvironment? scope)) continue;
                bool routing = SnmpRouting.TryParseScheme(service, out SnmpRoutingProtocol protocol);
                string seed = service[(routing ? SnmpRouting.Scheme(protocol) : NeighborScheme).Length..];
                FathomTargetNode[] seeds = seed is "*"
                    ? scope.TargetNodes
                    : [.. scope.TargetNodes.Where(node => string.Equals(node.Target.Name, seed, StringComparison.OrdinalIgnoreCase))];
                if (seeds.Length == 0 && seed is not "*")
                    FathomLog.SeedUnknown(Log, service, environment, string.Join(", ", scope.TargetNodes.Select(node => node.Target.Name).Order(StringComparer.OrdinalIgnoreCase)));

                // What the tree already holds, apart from what this source and the sources after it found before: a
                // neighbour that is one of those is the device it already is -- the same name (the sysName LLDP reports),
                // the same identity (a chassis id, a router id), or the same address and port it would be read at -- and
                // is not discovered a second time under its address. A device two sources reach is the one the source
                // written first holds: were each to count the other's copy as held, they would take turns removing it,
                // pass after pass, wherever the two reach it at different addresses (OSPF at a link, BGP at a loopback).
                int port = Port(discover);
                HashSet<string> theirs = [.. Enumerable.Range(index, sources.Length - index)
                    .Where(later => string.Equals(sources[later].Environment, environment, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(later => learnedAt[later])];
                // The environment's targets alone: an environment is an address space, and 10.0.0.5 in one customer's is
                // not the device at 10.0.0.5 in another's.
                SnmpTarget[] held = [.. scope.TargetNodes.Select(node => node.Target).Where(target => !(target.TryGetResolvedEndPoint(out System.Net.IPEndPoint? at) && theirs.Contains(at.ToString())))];
                HashSet<string> heldAt = [.. held.Select(target => target.TryGetResolvedEndPoint(out System.Net.IPEndPoint? at) ? at.ToString() : null).OfType<string>()];

                // What every seed hears, read across the seeds at once; taken seed by seed, so the first to hear a device
                // is the one it is reached from. A seed that does not answer is said, and the rest are still followed.
                HashSet<SnmpTarget> seeded = [.. seeds.Select(node => node.Target)];
                IFathomScope holding = scope.Where(target => held.Contains(target));
                IFathomScope seeding = scope.Where(seeded.Contains);
                List<Reachable> heard;
                await using (holding.ConfigureAwait(false))
                await using (seeding.ConfigureAwait(false))
                {
                    heard = routing
                        ? await HeardOverRoutingAsync(protocol, scope, seeds, seeding, holding, cancellationToken).ConfigureAwait(false)
                        : await HeardOverLldpAsync(scope, seeds, seeding, holding, new HashSet<string>(held.Select(target => target.Name), StringComparer.OrdinalIgnoreCase), cancellationToken).ConfigureAwait(false);
                }

                // Where this source may discover into. Identify:Hops bounds how far out an exploration walks and
                // never how wide, and a neighbour advertises whatever address it likes -- a provider's edge, a
                // handset, somebody else's lab, an eBGP peer in another company -- so one seed reaches as far as its
                // estate speaks LLDP or routes. Every other source states its own extent (a sweep is a prefix, the
                // Services: section is a list somebody wrote, a hostname is one device); a neighbour source states it
                // here, and the graph validator refuses one that does not, so this is never empty for a neighbour
                // source and what is scanned is what the configuration says. No ceiling stands behind it: a number
                // nobody chose would make "scan the estate" mean "scan some of it" without saying which part.
                // IPNetwork parses the words and answers membership; the validator already refused any that do not
                // parse, so Parse cannot throw here.
                System.Net.IPNetwork[] networks = [.. discover.Networks.Select(System.Net.IPNetwork.Parse)];
                List<string> outside = [];

                // One target per device, however many seeds hear it and however many sources reach it this pass. A device
                // is claimed once one of its addresses is taken (or is one the tree holds), not when it is first heard:
                // two seeds hear a router at two addresses, and the first may be the one outside the Networks.
                var reached = new List<System.Net.EndPoint>();
                foreach (Reachable one in heard)
                {
                    string? identity = one.Identity is null ? null : $"{environment}|{one.Identity}";
                    if (identity is not null && claimed.Contains(identity)) continue;
                    foreach (System.Net.IPAddress address in one.Addresses.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1).Take(1))
                    {
                        string where = $"{environment}|{address}";
                        if (heldAt.Contains(new System.Net.IPEndPoint(address, port).ToString()) || claimedAt.Contains(where))
                        {
                            if (identity is not null) claimed.Add(identity);
                            continue;
                        }

                        // An address in none of this source's networks is not this scope's device,
                        // whatever a neighbour advertises: not followed, and said once at the end.
                        if (networks.Length > 0 && !networks.Any(space => space.Contains(address))) { outside.Add(address.ToString()); continue; }
                        reached.Add(new System.Net.IPEndPoint(address, 0));
                        claimedAt.Add(where);
                        if (identity is not null) claimed.Add(identity);
                    }
                }

                if (outside.Count > 0)
                {
                    // Each address once, though two seeds heard it. Joined into a local, the way Explored's addresses
                    // are: the analyzer refuses the join as an argument, since a disabled log should not pay for it (CA1873).
                    string[] left = [.. outside.Distinct(StringComparer.Ordinal)];
                    string refused = string.Join(", ", left);
                    FathomLog.NeighborsOutside(Log, service, left.Length, refused);
                }

                System.Net.EndPoint[] endpoints = [.. reached.DistinctBy(e => e.ToString(), StringComparer.Ordinal)];
                if (Learned(environment, service) is { } before && before.Select(e => e.ToString()).SequenceEqual(endpoints.Select(e => e.ToString()))) continue;
                _learned[LearnedKey(environment, service)] = endpoints;
                learned = true;
                string addresses = string.Join(", ", endpoints.Select(e => e.ToString()));
                FathomLog.Explored(Log, service, endpoints.Length, seed, addresses);
            }

            if (!learned) break;
            Reconcile(options);
        }

        return TargetNodes.Length;
    }

    /// <summary>Every neighbour source the configuration names, with the environment it is in.</summary>
    /// <param name="configuration">The configuration.</param>
    public static IEnumerable<(string Environment, string Service)> NeighborSources(FathomConfiguration configuration)
        => Discovers(configuration).Select(found => (found.Environment, found.Discover.Service));

    // Every neighbour source's whole Discover, for the words an exploration reads beside the service (its port).
    private static IEnumerable<(string Environment, FathomDiscoverOptions Discover)> Discovers(FathomConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        foreach ((string key, FathomEnvironmentOptions environment) in configuration.Environments)
            foreach (IFathomScopeWords level in Descend(environment))
                if (level.Discover is { Service: { } service } discover && IsNeighborSource(service))
                    yield return (environment.Name ?? key, discover);

        static IEnumerable<IFathomScopeWords> Descend(IFathomScopeWords level)
        {
            yield return level;
            foreach (FathomScopeOptions scope in level.Scopes.Values)
                foreach (IFathomScopeWords deeper in Descend(scope)) yield return deeper;
        }
    }

    /// <summary>A device a seed hears: who it is (a chassis id, a router id; <see langword="null"/> when it does not say), and where it may be reached.</summary>
    private readonly record struct Reachable(string? Identity, IReadOnlyList<System.Net.IPAddress> Addresses);

    /// <summary>
    /// The devices the seeds hear over LLDP, seed by seed, without the ones the tree already holds: a neighbour whose
    /// system name is a held target's name, or whose chassis id a held device claims, is the device it already is.
    /// </summary>
    private async ValueTask<List<Reachable>> HeardOverLldpAsync(FathomEnvironment scope, FathomTargetNode[] seeds, IFathomScope seeding, IFathomScope holding, HashSet<string> heldNames, CancellationToken cancellationToken)
    {
        // The chassis each held device says it is: LLDP reports a neighbour by its chassis id, which stays the same
        // whatever the device is named here and whichever of its addresses a neighbour advertises. One read across every
        // held device, through the tree: a device without LLDP, or not answering, claims none.
        HashSet<string> heldChassis = new(StringComparer.Ordinal);
        foreach (IGrouping<string, SnmpVariableSample> said in await SnmpSnapshot.PerOriginAsync(holding.GetWholeAsync(SnmpTopology.ChassisAsked, cancellationToken), cancellationToken).ConfigureAwait(false))
            if (SnmpTopology.Chassis(SnmpVariableSet.From(said)) is { } chassis) heldChassis.Add(ChassisKey(chassis.Id, chassis.Subtype));

        IReadOnlyDictionary<string, SnmpTopology.Heard> hearing = await SnmpTopology.HeardAsync(seeding, cancellationToken).ConfigureAwait(false);
        List<Reachable> heard = [];
        foreach (FathomTargetNode node in seeds)
        {
            if (!hearing.TryGetValue(SnmpSnapshot.Origin(scope.Name, node.Target.Name), out SnmpTopology.Heard answer)) continue;
            if (answer.Failure is { } failure)
            {
                FathomLog.IdentifyFailed(Log, failure, node.Path);
                continue;
            }

            foreach (SnmpNeighbor neighbor in answer.Neighbors)
            {
                if (neighbor.SystemName is { Length: > 0 } name && heldNames.Contains(name)) continue;
                string? chassis = neighbor.ChassisId.Length > 0 ? ChassisKey(neighbor.ChassisId, neighbor.ChassisIdSubtype) : null;
                if (chassis is not null && heldChassis.Contains(chassis)) continue;              // the device it already is
                heard.Add(new Reachable(chassis, neighbor.ManagementAddresses));
            }
        }

        return heard;
    }

    /// <summary>
    /// The routers the seeds talk a routing protocol to, seed by seed: only neighbours that are one
    /// (<see cref="SnmpRoutingNeighbor.Up"/>) -- a BGP peer that never came up names an address somebody once typed --
    /// and without the ones the tree already holds, which a held device's own router id (<c>ospfRouterId</c>,
    /// <c>bgpIdentifier</c>, <c>isisSysID</c>) says. A neighbour is reached at the address the protocol speaks to; an
    /// OSPF neighbour on an unnumbered link, which has none, at its router id, which is by custom a loopback address.
    /// </summary>
    private async ValueTask<List<Reachable>> HeardOverRoutingAsync(SnmpRoutingProtocol protocol, FathomEnvironment scope, FathomTargetNode[] seeds, IFathomScope seeding, IFathomScope holding, CancellationToken cancellationToken)
    {
        string word = SnmpRouting.Word(protocol);
        HashSet<string> heldIds = new(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, SnmpVariableSample> said in await SnmpSnapshot.PerOriginAsync(holding.GetWholeAsync(SnmpRouting.Asked(protocol), cancellationToken), cancellationToken).ConfigureAwait(false))
            if (SnmpRouting.RouterId(protocol, SnmpVariableSet.From(said)) is { } id) heldIds.Add(id);

        IReadOnlyDictionary<string, SnmpRouting.Heard> hearing = await SnmpRouting.HeardAsync(seeding, protocol, cancellationToken).ConfigureAwait(false);
        List<Reachable> heard = [];
        foreach (FathomTargetNode node in seeds)
        {
            if (!hearing.TryGetValue(SnmpSnapshot.Origin(scope.Name, node.Target.Name), out SnmpRouting.Heard answer)) continue;
            if (answer.Failure is { } failure)
            {
                FathomLog.IdentifyFailed(Log, failure, node.Path);
                continue;
            }

            foreach (SnmpRoutingNeighbor neighbor in answer.Neighbors)
            {
                if (!neighbor.Up) continue;
                if (neighbor.RouterId is { } id && heldIds.Contains(id)) continue;                 // the device it already is
                System.Net.IPAddress? address = neighbor.Address
                    ?? (protocol is not SnmpRoutingProtocol.Isis && System.Net.IPAddress.TryParse(neighbor.RouterId, out System.Net.IPAddress? loopback) ? loopback : null);
                heard.Add(new Reachable(neighbor.RouterId is { } named ? $"{word}:{named}" : null, address is null ? [] : [address]));
            }
        }

        return heard;
    }

    /// <summary>Whether a <c>Discover</c> service is a neighbour source, learned by exploring the tree: <c>lldp://</c>, <c>ospf://</c>, <c>bgp://</c> or <c>isis://</c>.</summary>
    /// <param name="service">The service.</param>
    public static bool IsNeighborSource(string? service)
        => service?.StartsWith(NeighborScheme, StringComparison.OrdinalIgnoreCase) is true || SnmpRouting.TryParseScheme(service, out _);

    private static string ChassisKey(string id, Fathom.Mibs.LldpMib.LldpChassisIdSubtype subtype) => $"{(int)subtype}:{id}";

    // The port a source's discovered targets are read at: its channel's, else SNMP's.
    private static int Port(FathomDiscoverOptions discover) => discover.Channel?.Port is > 0 and var given ? given : SnmpAddress.DefaultPort;

    private static string EnvironmentOf(FathomTargetNode node)
        => node.Path.IndexOf('.', StringComparison.Ordinal) is var dot and > 0 ? node.Path[..dot] : node.Path;

    /// <summary>The root over these environments.</summary>
    /// <param name="environments">The environments.</param>
    /// <param name="mib">The corpus the tree was composed over; the standard corpus by default.</param>
    /// <param name="configuration">The configuration the tree was composed from, live; empty when built in code.</param>
    public FathomEnvironments(IReadOnlyList<FathomEnvironment> environments, SnmpMib? mib = null, IConfiguration? configuration = null)
        : base("fathom", environments ?? throw new ArgumentNullException(nameof(environments)), FathomTier.None, null, mib ?? SnmpMib.Default, configuration)
        => Mib = mib ?? SnmpMib.Default;

    /// <summary>The names the tree answers in.</summary>
    public new SnmpMib Mib { get; private set; }

    /// <summary>
    /// <b>The environment called <paramref name="name"/></b> — the root is the environments, so it is indexed
    /// by one: <c>context.Environments["lab"]["dallas"]["core-1"]</c> is the path, environment then site then
    /// target. A target wherever it is, is <c>Targets["core-1"]</c>.
    /// </summary>
    /// <remarks>
    /// Through <see cref="IFathomScope"/> the root is still the set of every target beneath it, and that
    /// interface's indexer still finds one by name — the contract every scope keeps. This type's own indexer
    /// is the path's first step.
    /// </remarks>
    /// <param name="name">The environment's name.</param>
    /// <exception cref="KeyNotFoundException">No environment has that name.</exception>
    public new FathomEnvironment this[string name]
        => TryGetValue(name, out FathomEnvironment? environment)
            ? environment
            : throw new KeyNotFoundException(
                Scopes.Count == 0
                    ? $"no environment named '{name}'; the configuration declares none"
                    : $"no environment named '{name}'; the configuration declares {string.Join(", ", Scopes.Select(e => e.Name).Order(StringComparer.Ordinal))}"
                      + " (a target is Targets[\"name\"])");

    /// <summary>The environment called <paramref name="name"/>, if there is one.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="environment">What was found.</param>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FathomEnvironment? environment)
    {
        environment = Children.OfType<FathomEnvironment>().FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
        return environment is not null;
    }

    /// <summary>How this root composes itself again from a changed configuration; set by the composition that built it.</summary>
    internal Func<FathomConfiguration, SnmpAssembly>? Recomposer { get; set; }

    /// <summary>Where the root says what it did when the configuration changed.</summary>
    internal ILogger Log { get; set; } = NullLogger.Instance;

    /// <summary>What ends with the root — the socket set it was built over, when it was built one.</summary>
    /// <param name="owned">What to dispose last.</param>
    internal void Own(IAsyncDisposable owned) => _owned = owned;

    /// <summary>Follow the options graph a container holds: every change re-composes what changed.</summary>
    /// <param name="options">The monitor over the graph.</param>
    internal void Follow(IOptionsMonitor<FathomConfiguration> options)
    {
        _following?.Dispose();
        _following = options.OnChange(next => Reconcile(next));
    }

    /// <summary>Something else this root follows — discovery, the corpus — ended with it.</summary>
    /// <param name="subscription">The subscription.</param>
    internal void Following(IDisposable subscription) => _also.Add(subscription);

    /// <summary>Follow a configuration outside a container: its reload token, re-bound on every change.</summary>
    /// <param name="configuration">The configuration.</param>
    internal void Follow(IConfiguration configuration)
    {
        _following?.Dispose();
        _following = ChangeToken.OnChange(configuration.GetReloadToken, () => Reconcile(FathomConfiguration.Bind(configuration)));
    }

    /// <summary>
    /// Observe a plan across every environment. The monitor is a live merge: it follows the tree, so a target
    /// added to the configuration later polls into it and a target removed stops, with every reader still attached.
    /// </summary>
    /// <param name="plan">What to poll, and how often — refined by each node it passes through.</param>
    public override FathomMonitor Observe(FathomPollPlan plan) => Observe(plan, null);

    /// <summary>The same, over the leaves <paramref name="admits"/> keeps — what a watch observes: the targets it is in force at.</summary>
    /// <param name="plan">What to poll.</param>
    /// <param name="admits">Which leaves; every leaf when <see langword="null"/>.</param>
    internal FathomMonitor Observe(FathomPollPlan plan, Func<FathomRoute, bool>? admits)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var observation = new Observation(plan, admits);
        FathomMonitor live = FathomMonitor.Live(Routes(observation), disposed: _ => Forget(observation));
        observation.Live = live;
        lock (_observing) _observations.Add(observation);
        return live;
    }

    /// <summary>Whether the leaf a route reaches carries <paramref name="watch"/> — a leaf that is not a composed target carries every watch.</summary>
    /// <param name="route">The route.</param>
    /// <param name="watch">The watch's name.</param>
    internal static bool InForce(FathomRoute route, string watch)
        => route.Node is not FathomTargetNode target || target.Watches.Contains(watch);

    /// <summary>Change the plan a monitor this root handed out observes; its readers stay attached.</summary>
    /// <param name="live">The monitor.</param>
    /// <param name="plan">The plan it should observe now.</param>
    internal async ValueTask ReplanAsync(FathomMonitor live, FathomPollPlan plan)
    {
        Observation? observation;
        lock (_observing) observation = _observations.Find(o => ReferenceEquals(o.Live, live));
        if (observation is null) return;
        observation.Plan = plan;
        await live.ReplaceAsync(Routes(observation)).ConfigureAwait(false);
    }

    /// <summary>
    /// Compose the tree again from a changed configuration, keeping what did not change. Called by whatever this
    /// root follows; safe to call directly with a graph a caller changed in code.
    /// </summary>
    /// <param name="options">The configuration as it stands now.</param>
    public void Reconcile(FathomConfiguration options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Recomposer is null) return;                          // built in code, from nothing it can compose again

        _routing.Wait();
        try
        {
            SnmpAssembly next;
            try
            {
                next = Recomposer(options);
            }
#pragma warning disable CA1031 // a configuration that will not compose leaves the tree as it was, and says so: the tree is what is running
            catch (Exception failure)
#pragma warning restore CA1031
            {
                FathomLog.ReconcileFailed(Log, Name, failure);
                return;
            }

            FathomTargetNode[] before = TargetNodes;
            Replace(next.Environments, next.Mib);
            Mib = next.Mib;
            LastOptions = options;

            int added = 0, removed = 0, kept = 0;
            Observation[] observations;
            lock (_observing) observations = [.. _observations];
            foreach (Observation observation in observations)
            {
                (int a, int r, int k) = observation.Live.ReplaceAsync(Routes(observation)).AsTask().GetAwaiter().GetResult();
                added += a;
                removed += r;
                kept += k;
            }

            // A node the configuration dropped is the root's to end, and its channel with it.
            foreach (FathomTargetNode gone in before)
                if (!next.Reused.Contains(gone)) EndAsync(gone).AsTask().GetAwaiter().GetResult();

            FathomLog.Reconciled(Log, Name, TargetNodes.Length, added, removed, kept);
        }
        finally
        {
            _routing.Release();
        }
    }

    /// <summary>
    /// Route every observation again over the tree as it stands — what a sample that put a policy in force or
    /// released one asks for. A leaf whose route did not change keeps its poll; the rest start or stop under
    /// the readers already attached.
    /// </summary>
    /// <param name="cancellationToken">Stops the re-route between one observation and the next.</param>
    public async ValueTask RerouteAsync(CancellationToken cancellationToken = default)
    {
        await _routing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Observation[] observations;
            lock (_observing) observations = [.. _observations];
            foreach (Observation observation in observations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await observation.Live.ReplaceAsync(Routes(observation)).ConfigureAwait(false);
            }
        }
        finally
        {
            _routing.Release();
        }
    }

    private IEnumerable<FathomLiveChild> Routes(Observation observation)
        => Route(observation.Plan, [], Name)
            .Where(route => observation.Admits is null || observation.Admits(route))
            .Select(route => new FathomLiveChild(route.Key, route.Node, route.Observe));

    private void Forget(Observation observation)
    {
        lock (_observing) _observations.Remove(observation);
    }

    private sealed class Observation(FathomPollPlan plan, Func<FathomRoute, bool>? admits)
    {
        public FathomPollPlan Plan { get; set; } = plan;
        public Func<FathomRoute, bool>? Admits { get; } = admits;
        public FathomMonitor Live { get; set; } = FathomMonitor.Empty;
    }

    private static async ValueTask EndAsync(FathomTargetNode node)
    {
        await node.DisposeAsync().ConfigureAwait(false);
        await node.CloseAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The channels the tree composed are the root's, closed after the nodes over them and before the sockets
    /// beneath them. Idempotent, as a container needs: it holds the root under each face it was registered as,
    /// and disposes each.
    /// </remarks>
    public override async ValueTask DisposeAsync()
    {
        _following?.Dispose();
        foreach (IDisposable also in _also) also.Dispose();
        FathomTargetNode[] nodes = TargetNodes;
        await base.DisposeAsync().ConfigureAwait(false);
        foreach (FathomTargetNode node in nodes) await node.CloseAsync().ConfigureAwait(false);
        if (_owned is not null) await _owned.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>What one composition of a configuration yields: the environments, and which target nodes were kept from before.</summary>
/// <param name="Environments">The environments, in the configuration's order.</param>
/// <param name="Reused">The target nodes carried over unchanged from the previous composition.</param>
/// <param name="Mib">The corpus the tree was composed over.</param>
internal sealed record SnmpAssembly(
    IReadOnlyList<FathomEnvironment> Environments,
    IReadOnlySet<FathomTargetNode> Reused,
    SnmpMib Mib);
