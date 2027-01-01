// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>An environment: the top of one address space.</b> A scope with no parent scope, holding the scopes and
/// targets the config declares under its name, stamping every sample with that name, and owning the names
/// everything beneath it is asked in. Two environments may hold the same address; each is its own tree.
/// </summary>
/// <remarks>
/// It does not follow the config on its own: the root above it (<see cref="FathomEnvironments"/>) holds the
/// one subscription and composes every environment again when the config changes, keeping the target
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
    /// <param name="configuration">The section of the config it was composed from, live; empty when built in code.</param>
    public FathomEnvironment(
        IReadOnlyList<IFathomNode> children,
        FathomPollOverrides? overrides = null,
        SnmpMib? mib = null,
        string name = "environment",
        IConfiguration? configuration = null)
        : base(name, children, FathomTier.Environment, overrides, mib ?? SnmpMib.Default, configuration)
        => _corpus = mib ?? SnmpMib.Default;

    /// <inheritdoc/>
    public new SnmpMib Mib => IsRecomposed && Standing is FathomEnvironment now ? now._corpus : _corpus;

    private readonly SnmpMib _corpus;
}

/// <summary>
/// <b>The root: every environment the host holds, as one tree.</b> A scope over all of them, so a read at
/// the root reaches every device in every address space and an watch at the root polls them all — and
/// the one node that follows the config.
/// </summary>
/// <remarks>
/// <para>
/// <b>It follows its config.</b> Composed from a config, the root keeps the way it was composed and
/// subscribes — once, in one line — to the config's changes: the options monitor in a container, the
/// section's reload token without one. When the config changes it is composed again, and composition is
/// reconciliation: a target whose words did not change is the same node, kept running; a target that changed
/// or appeared is composed from its section; a target that is gone is disposed. The monitors it has handed out
/// are live merges that follow the same routing, so a reader enumerating the data plane sees a new target's
/// samples on the channel it already holds and stops seeing a removed one's.
/// </para>
/// <para>
/// The data plane watches <see cref="FathomPollPlan.Declared"/> here: each target answers it with its own variables
/// (<see cref="FathomTargetNode.Pulls"/>), decided when the tree was composed, and the root routes it again when the
/// config changes or an observed policy appends or releases a variable.
/// </para>
/// </remarks>
public sealed partial class FathomEnvironments : FathomScope
{
    // One route change at a time: a reconcile (the config changed) and a reroute (a sample put a policy in
    // force) both replace each watch's polls, and two at once raced on the same monitor. A semaphore rather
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

    /// <summary>
    /// What each Discover answers right now, as the tree composes with it: what an exploration learned for a neighbour
    /// source, else the resolver's answer for a service, asked by where the Discover is written. The effective view settles discovered targets with it.
    /// </summary>
    internal Func<string, FathomDiscoverOptions, IReadOnlyList<System.Net.EndPoint>>? Discovered { get; set; }

    /// <summary>The config the tree last composed from, so the tree can compose from it again when it learns something.</summary>
    internal FathomConfig? LastOptions { get; set; }

    /// <summary>What a device said it is, when this root has asked it.</summary>
    /// <param name="environment">The environment's name.</param>
    /// <param name="target">The target's name; one that several of the environment's scopes have names none of them.</param>
    public SnmpDeviceIdentity? Identity(string environment, string target)
        => TryGetValue(environment, out FathomEnvironment? there) && there.Targets.TryGetValue(target, out IFathomTargetNode? node) && node is FathomTargetNode { Path: { } path } ? Identity(path) : null;

    /// <summary>What the device at <paramref name="path"/> said it is: by its place, since two scopes of one environment may each have a device of one name.</summary>
    /// <param name="path">Its path, <c>environment.scope.target</c>.</param>
    internal SnmpDeviceIdentity? Identity(string path) => _identities.GetValueOrDefault(path);

    /// <summary>
    /// What a neighbour source last learned, of what its networks admit now; <see langword="null"/> until it has. By where
    /// it is written, since two scopes may name one seed and take different networks of it, and two environments may each
    /// have a device of its name.
    /// </summary>
    /// <param name="here">Where the Discover is in the config.</param>
    /// <param name="discover">The Discover.</param>
    internal IReadOnlyList<System.Net.EndPoint>? Learned(string here, FathomDiscoverOptions discover)
    {
        if (!_learned.TryGetValue(LearnedKey(here, discover), out IReadOnlyList<System.Net.EndPoint>? endpoints)) return null;
        System.Net.IPNetwork[] networks = Networks(discover);
        return [.. endpoints.Where(endpoint => endpoint is not System.Net.IPEndPoint at || Admits(networks, at.Address))];
    }

    private static string LearnedKey(string here, FathomDiscoverOptions discover) => $"{here}={discover.Service}";

    // IPNetwork parses the words and answers membership; the validator already refused any that do not parse, so Parse
    // cannot throw here.
    private static System.Net.IPNetwork[] Networks(FathomDiscoverOptions discover) => [.. discover.Networks.Select(System.Net.IPNetwork.Parse)];

    private static bool Admits(System.Net.IPNetwork[] networks, System.Net.IPAddress address) => networks.Length == 0 || networks.Any(space => space.Contains(address));

    /// <summary>
    /// <b>Ask every device what it is</b> — its <c>sysObjectID</c>, its <c>sysORTable</c> — and compose the tree
    /// again with the answers on the targets, so a policy's <c>Implements("LLDP-MIB")</c> or <c>Vendor == "cisco"</c>
    /// selects on what the device said. A device that does not answer is composed as declared and logged.
    /// </summary>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>How many devices answered.</returns>
    public async ValueTask<int> IdentifyAsync(CancellationToken cancellationToken = default)
    {
        using Activity? activity = FathomEnvironmentTracing.Source.StartActivity(FathomTelemetryNames.SpanIdentify);
        activity?.SetTag(FathomTelemetryNames.TagTargets, TargetNodes.Length);
        try
        {
            int identified = await IdentifiedAsync(cancellationToken).ConfigureAwait(false);
            activity?.SetTag(FathomTelemetryNames.TagIdentified, identified);
            return identified;
        }
        catch (Exception failure)
        {
            activity.Fail(failure);
            throw;
        }
    }

    private async ValueTask<int> IdentifiedAsync(CancellationToken cancellationToken)
    {
        // The tree's own reads, every device at once: the two exchanges one device's IdentifyAsync makes -- a GET of what
        // every agent has, then a walk of sysORTable on the devices that named a sysObjectID -- each made once across the
        // tree. A device that does not answer is its failure among the answers (PHILOSOPHY-APPLIED §5.9ai), said and
        // composed as declared, where each device used to be read alone to get past it.
        ILookup<SnmpTarget?, SnmpVariableSample> said = await SnmpSnapshot.PerTargetAsync(GetAsync(SnmpIdentification.Asked, cancellationToken), cancellationToken).ConfigureAwait(false);
        var named = new List<(FathomTargetNode Node, Fathom.Mibs.SnmpV2Mib.SystemGroup System)>();
        foreach (FathomTargetNode node in TargetNodes)
        {
            SnmpVariableSet answered = SnmpVariableSet.From(said[node.Target]);
            if (answered.Failure is null && SnmpIdentification.System(answered) is { } system) named.Add((node, system));
            else FathomLog.IdentifyFailed(Log, answered.Failure ?? SnmpIdentification.Unidentified(), node.Path);
        }

        HashSet<SnmpTarget> asking = [.. named.Select(one => one.Node.Target)];
        IFathomScope listing = Where(asking.Contains);
        ILookup<SnmpTarget?, SnmpVariableSample> listed;
        await using (listing.ConfigureAwait(false))
            listed = await SnmpSnapshot.PerTargetAsync(listing.WalkAsync(Fathom.Mibs.SnmpV2Mib.SysORTable, cancellationToken), cancellationToken).ConfigureAwait(false);

        int identified = 0;
        foreach ((FathomTargetNode node, Fathom.Mibs.SnmpV2Mib.SystemGroup system) in named)
        {
            // sysORTable is optional (a v1 agent has none): a device that refuses it implements what it implements without
            // saying so, as one device's read takes it; any other failure leaves the device unidentified.
            Exception? failure = SnmpSnapshot.FailureOf(listed[node.Target]);
            if (failure is not (null or SnmpProtocolException))
            {
                FathomLog.IdentifyFailed(Log, failure, node.Path);
                continue;
            }

            SnmpDeviceIdentity identity = SnmpIdentification.Identity(system, failure is null ? [.. SnmpTypedObjects.Keyed(Fathom.Mibs.SnmpV2Mib.SysORTable, listed[node.Target]).Values] : [], Mib);
            _identities[node.Path] = identity;
            identified++;
            string vendor = identity.Vendor is null ? "" : $" ({identity.Vendor})";
            string modules = string.Join(", ", identity.Modules);
            FathomLog.Identified(Log, node.Path, identity.Model, vendor, modules, node.Target);
        }

        if (LastOptions is { } options) Reconcile(options);
        return identified;
    }

    /// <summary>
    /// <b>Explore: identify every device, then follow the cables.</b> For every scope whose <c>Discover</c> names
    /// a neighbour source (<c>lldp://core-1</c>, or <c>lldp://*</c> for every device in the scope), the seed's LLDP
    /// neighbours' management addresses become that scope's discovered targets, and the tree composes again. A seed
    /// named <c>arp://core-1</c> gives the machines in its ARP table instead, whether or not they speak SNMP.
    /// One hop per pass; <paramref name="hops"/> passes reach that many cables out, and <c>Discover:Networks</c>
    /// says how wide it may reach — a neighbour advertising an address in none of them does not become a target,
    /// and a neighbour source naming no network at all is refused when the config binds, rather than
    /// scanning whatever it finds. A policy's <c>Deny</c> over <c>In(...)</c> still decides what a target may be
    /// asked, which is a different question from what becomes one: a denied device the tree holds is one it holds.
    /// </summary>
    /// <param name="hops">How many hops out to follow; one by default.</param>
    /// <param name="cancellationToken">Stops the exploration.</param>
    /// <returns>How many devices the tree holds afterwards.</returns>
    public async ValueTask<int> ExploreAsync(int hops = 1, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hops);
        using Activity? activity = FathomEnvironmentTracing.Source.StartActivity(FathomTelemetryNames.SpanExplore);
        try
        {
            int held = await ExploredAsync(hops, cancellationToken).ConfigureAwait(false);
            activity?.SetTag(FathomTelemetryNames.TagTargets, held);
            return held;
        }
        catch (Exception failure)
        {
            activity.Fail(failure);
            throw;
        }
    }

    private async ValueTask<int> ExploredAsync(int hops, CancellationToken cancellationToken)
    {
        for (int hop = 0; hop < hops; hop++)
        {
            await IdentifyAsync(cancellationToken).ConfigureAwait(false);
            if (LastOptions is not { } options) break;

            bool learned = false;
            (string Environment, string Here, FathomDiscoverOptions Discover)[] sources = [.. Discovers(options)];

            // What the sources before this one reach this pass, by environment: each device is found by one source, the
            // first to reach it, however many hear it, and is spoken to with that one's words.
            var takenAt = new HashSet<(string Environment, string At)>();
            var reachedChassis = new HashSet<(string Environment, string Chassis)>();
            foreach ((string environment, string here, FathomDiscoverOptions discover) in sources)
            {
                string service = discover.Service;
                if (!TryGetValue(environment, out FathomEnvironment? scope) || FathomDiscoverOptions.Seed(service) is not { } seed) continue;
                bool arp = service.StartsWith(FathomDiscoverOptions.ArpScheme, StringComparison.OrdinalIgnoreCase);
                FathomTargetNode[] nodes = scope.TargetNodes;
                FathomTargetNode[] seeds = seed is "*"
                    // Most of what an ARP table finds is no agent: only a device that has said what it is is asked for its own.
                    ? arp ? [.. nodes.Where(Answers)] : nodes
                    : [.. nodes.Where(node => string.Equals(node.Target.Name, seed, StringComparison.OrdinalIgnoreCase))];
                if (seeds.Length == 0 && seed is not "*")
                {
                    string holds = Listed(nodes.Select(node => node.Target.Name).Order(StringComparer.OrdinalIgnoreCase));
                    FathomLog.SeedUnknown(Log, service, environment, holds);
                }

                // What the environment already holds, apart from what an exploration found before: a neighbour that is
                // one of those is the device it already is, and is not discovered a second time. What a source before this
                // one reaches this pass is held too. An environment is an address space, so another's devices say nothing here.
                int port = PortOf(discover);
                HashSet<string> found =
                [
                    .. sources.Where(other => string.Equals(other.Environment, environment, StringComparison.OrdinalIgnoreCase))
                        .SelectMany(other => At(Learned(other.Here, other.Discover), PortOf(other.Discover))),
                ];
                FathomTargetNode[] held = [.. nodes.Where(node => AtOf(node.Target) is not { } at || !found.Contains(at) || takenAt.Contains((environment, at)))];
                HashSet<string> heldAt =
                [
                    .. held.Select(node => AtOf(node.Target)).OfType<string>(),
                    .. takenAt.Where(taken => taken.Environment == environment).Select(taken => taken.At),
                ];

                // Where this source may discover into. Identify:Hops bounds how far out an exploration walks and
                // never how wide, and a neighbour advertises whatever address it likes -- a provider's edge, a
                // handset, somebody else's lab -- so one seed reaches as far as its estate speaks LLDP, and an ARP table
                // holds whatever its device has talked to. Every
                // other source states its own extent (a sweep is a prefix, the Services: section is a list
                // somebody wrote, a hostname is one device); a neighbour source states it here, and the graph
                // validator refuses one that does not, so this is never empty for a neighbour source and what is
                // scanned is what the config says. No ceiling stands behind it: a number nobody chose
                // would make "scan the estate" mean "scan some of it" without saying which part.
                System.Net.IPNetwork[] networks = Networks(discover);
                IReadOnlyList<System.Net.EndPoint> before = Learned(here, discover) ?? [];
                List<string> outside = [];
                (List<System.Net.IPAddress> reached, bool unheard) = arp
                    ? await ArpReachedAsync().ConfigureAwait(false)
                    : await LldpReachedAsync().ConfigureAwait(false);

                // A seed the config names that does not answer says nothing about what is behind it: what it gave before stands.
                // Not for every device of a scope, where the one that is gone would keep itself.
                if (unheard && seed is not "*")
                    reached.AddRange(before.OfType<System.Net.IPEndPoint>().Select(endpoint => endpoint.Address).Where(address => !heldAt.Contains(AtPort(address, port))));

                if (outside.Count > 0)
                {
                    // Joined into a local, the way Explored's addresses are: the analyzer refuses the join as an
                    // argument, since a disabled log should not pay for it (CA1873).
                    string refused = Listed(outside);
                    FathomLog.NeighborsOutside(Log, service, outside.Count, refused);
                }

                System.Net.EndPoint[] endpoints = [.. reached.Distinct().Select(address => new System.Net.IPEndPoint(address, 0))];
                takenAt.UnionWith(At(endpoints, port).Select(at => (environment, at)));
                string key = LearnedKey(here, discover);
                if (_learned.TryGetValue(key, out IReadOnlyList<System.Net.EndPoint>? stood) && stood.SequenceEqual(endpoints)) continue;
                _learned[key] = endpoints;
                learned = true;
                string addresses = Listed(endpoints.Select(e => e.ToString()!));
                FathomLog.Explored(Log, service, endpoints.Length, seed, addresses);

                async ValueTask<(List<System.Net.IPAddress> Reached, bool Unheard)> LldpReachedAsync()
                {
                    // A held device is known by the name LLDP reports it by (its sysName), by the address and port it would be
                    // read at, and by the chassis it says it is: LLDP reports a neighbour by its chassis id, which stays
                    // the same whatever the device is named here and whichever of its addresses a neighbour advertises. One
                    // read across every held device, through the tree: a device without LLDP, or not answering, claims none.
                    HashSet<string> heldNames = new(held.Select(node => node.Target.Name), StringComparer.OrdinalIgnoreCase);
                    HashSet<string> heldChassis = new(StringComparer.Ordinal);
                    IFathomScope holding = Among(scope, held);
                    await using (holding.ConfigureAwait(false))
                    {
                        foreach (IGrouping<SnmpTarget?, SnmpVariableSample> said in await SnmpSnapshot.PerTargetAsync(holding.GetAsync(SnmpTopology.ChassisAsked, cancellationToken), cancellationToken).ConfigureAwait(false))
                            if (SnmpTopology.Chassis(SnmpVariableSet.From(said)) is { } chassis) heldChassis.Add(ChassisKey(chassis.Id, chassis.Subtype));
                    }

                    // What every seed hears, read across the seeds at once; taken seed by seed, so the first to hear a chassis
                    // is the one it is reached from. A seed that does not answer is said, and the rest are still followed.
                    IReadOnlyDictionary<SnmpTarget, SnmpTopology.Heard> hearing;
                    IFathomScope seeding = Among(scope, seeds);
                    await using (seeding.ConfigureAwait(false)) hearing = await SnmpTopology.HeardAsync(seeding, cancellationToken).ConfigureAwait(false);

                    List<System.Net.IPAddress> heard = [];
                    bool failed = false;
                    foreach (FathomTargetNode node in seeds)
                    {
                        if (!hearing.TryGetValue(node.Target, out SnmpTopology.Heard said)) continue;
                        if (said.Failure is { } failure)
                        {
                            FathomLog.IdentifyFailed(Log, failure, node.Path);
                            failed = true;
                            continue;
                        }

                        foreach (SnmpNeighbor neighbor in said.Neighbors)
                        {
                            if (neighbor.SystemName is { Length: > 0 } name && heldNames.Contains(name)) continue;
                            string? chassis = neighbor.ChassisId.Length > 0 ? ChassisKey(neighbor.ChassisId, neighbor.ChassisIdSubtype) : null;
                            if (chassis is not null && heldChassis.Contains(chassis)) continue;              // the device it already is
                            if (chassis is not null && reachedChassis.Contains((environment, chassis))) continue;   // one target per chassis, however many seeds hear it
                            foreach (System.Net.IPAddress address in neighbor.ManagementAddresses.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1).Take(1))
                            {
                                // An address in none of this source's networks is not this scope's device,
                                // whatever a neighbour advertises: not followed, and said once at the end. Another seed
                                // may hear the same device at one that is.
                                bool already = heldAt.Contains(AtPort(address, port));
                                if (!already && !Admits(networks, address)) { outside.Add(address.ToString()); continue; }
                                if (chassis is not null) reachedChassis.Add((environment, chassis));
                                if (!already) heard.Add(address);
                            }
                        }
                    }

                    return (heard, failed);
                }

                async ValueTask<(List<System.Net.IPAddress> Reached, bool Unheard)> ArpReachedAsync()
                {
                    // An ARP table names a machine by an address and nothing else, so a device the environment holds is known
                    // by every address it says is its own: a router is one device on each of its networks, and is in its own table.
                    HashSet<string> ours = [.. At(before, port)];
                    FathomTargetNode[] own = [.. nodes.Where(node => AtOf(node.Target) is { } at && ours.Contains(at)).Except(held)];
                    IReadOnlyDictionary<SnmpTarget, IReadOnlySet<System.Net.IPAddress>> addresses;
                    IFathomScope asked = Among(scope, held.Concat(own).Where(Answers));
                    await using (asked.ConfigureAwait(false)) addresses = await SnmpArp.AddressesAsync(asked, cancellationToken).ConfigureAwait(false);
                    HashSet<System.Net.IPAddress> claimed = [.. held.SelectMany(node => addresses.TryGetValue(node.Target, out IReadOnlySet<System.Net.IPAddress>? said) ? said : System.Collections.Frozen.FrozenSet<System.Net.IPAddress>.Empty)];
                    var owners = new Dictionary<string, IReadOnlySet<System.Net.IPAddress>>(StringComparer.Ordinal);
                    foreach (FathomTargetNode node in own)
                        if (AtOf(node.Target) is { } at && addresses.TryGetValue(node.Target, out IReadOnlySet<System.Net.IPAddress>? said)) owners[at] = said;

                    IReadOnlyDictionary<SnmpTarget, SnmpArp.Cache> caches;
                    IFathomScope seeding = Among(scope, seeds);
                    await using (seeding.ConfigureAwait(false)) caches = await SnmpArp.CachesAsync(seeding, cancellationToken).ConfigureAwait(false);

                    bool failed = false;
                    HashSet<System.Net.IPAddress> candidates = [], left = [];
                    foreach (FathomTargetNode node in seeds)
                    {
                        if (!caches.TryGetValue(node.Target, out SnmpArp.Cache cache)) continue;
                        if (cache.Failure is { } failure)
                        {
                            FathomLog.IdentifyFailed(Log, failure, node.Path);
                            failed = true;
                            continue;
                        }

                        left.UnionWith(cache.Entries.Select(entry => entry.Address).Where(address => !Admits(networks, address)));
                        candidates.UnionWith(SnmpArp.Machines(cache.Entries.Where(entry => Admits(networks, entry.Address)), address => ours.Contains(AtPort(address, port))));
                    }

                    // The ones in the tree first, so a device with several addresses keeps the one it is known by.
                    List<System.Net.IPAddress> heard = [];
                    foreach (System.Net.IPAddress address in candidates.OrderBy(address => ours.Contains(AtPort(address, port)) ? 0 : 1).ThenBy(SnmpArp.Order, StringComparer.Ordinal))
                    {
                        string at = AtPort(address, port);
                        if (heldAt.Contains(at) || !claimed.Add(address)) continue;
                        heard.Add(address);
                        if (owners.TryGetValue(at, out IReadOnlySet<System.Net.IPAddress>? said)) claimed.UnionWith(said);
                    }

                    outside.AddRange(left.OrderBy(SnmpArp.Order, StringComparer.Ordinal).Select(address => address.ToString()));
                    return ([.. heard.OrderBy(SnmpArp.Order, StringComparer.Ordinal)], failed);
                }
            }

            if (!learned) break;
            Reconcile(options);
        }

        return TargetNodes.Length;
    }

    // Whether a device has ever said what it is: one that has not is not waited for again, pass after pass.
    private bool Answers(FathomTargetNode node) => _identities.ContainsKey(node.Path);

    private static IFathomScope Among(FathomEnvironment scope, IEnumerable<FathomTargetNode> nodes)
    {
        HashSet<SnmpTarget> among = new(nodes.Select(node => node.Target), ReferenceEqualityComparer.Instance);
        return scope.Where(among.Contains);
    }

    private static int PortOf(FathomDiscoverOptions discover) => discover.Channel?.Port is > 0 and var given ? given : SnmpAddress.DefaultPort;

    private static string AtPort(System.Net.IPAddress address, int port) => new System.Net.IPEndPoint(address, port).ToString();

    private static IEnumerable<string> At(IReadOnlyList<System.Net.EndPoint>? endpoints, int port) => (endpoints ?? []).OfType<System.Net.IPEndPoint>().Select(endpoint => AtPort(endpoint.Address, port));

    private static string? AtOf(SnmpTarget target) => target.TryGetResolvedEndPoint(out System.Net.IPEndPoint? at) ? at.ToString() : null;

    // A router's ARP table is thousands of addresses: a log line names the first of them and counts the rest.
    private static string Listed(IEnumerable<string> names)
    {
        const int Shown = 50;
        string[] all = [.. names];
        return all.Length <= Shown ? string.Join(", ", all) : $"{string.Join(", ", all.Take(Shown))} and {all.Length - Shown} more";
    }

    /// <summary>Every neighbour source the config names, with the environment it is in.</summary>
    /// <param name="configuration">The config.</param>
    public static IEnumerable<(string Environment, string Service)> NeighborSources(FathomConfig configuration)
        => Discovers(configuration).Select(found => (found.Environment, found.Discover.Service));

    // Every neighbour source's whole Discover, for the words an exploration reads beside the service (its port), and where
    // it is written, as the walk that settles the tree says it.
    private static IEnumerable<(string Environment, string Here, FathomDiscoverOptions Discover)> Discovers(FathomConfig configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        foreach ((string key, FathomEnvironmentOptions environment) in configuration.Environments)
            foreach ((string here, IFathomScopeWords level) in Descend($"Fathom:Environments:{key}", environment))
                if (level.Discover is { } discover && FathomDiscoverOptions.IsNeighborSource(discover.Service))
                    yield return (environment.Name ?? key, $"{here}:Discover", discover);

        static IEnumerable<(string Here, IFathomScopeWords Level)> Descend(string here, IFathomScopeWords level)
        {
            yield return (here, level);
            foreach ((string key, FathomScopeOptions scope) in level.Scopes)
                foreach ((string, IFathomScopeWords) deeper in Descend($"{here}:Scopes:{key}", scope)) yield return deeper;
        }
    }

    private static string ChassisKey(string id, Fathom.Mibs.LldpMib.LldpChassisIdSubtype? subtype) => $"{(int?)subtype}:{id}";

    private static string EnvironmentOf(FathomTargetNode node)
        => node.Path.IndexOf('.', StringComparison.Ordinal) is var dot and > 0 ? node.Path[..dot] : node.Path;

    /// <summary>The root over these environments.</summary>
    /// <param name="environments">The environments.</param>
    /// <param name="mib">The corpus the tree was composed over; the standard corpus by default.</param>
    /// <param name="configuration">The config the tree was composed from, live; empty when built in code.</param>
    public FathomEnvironments(IReadOnlyList<FathomEnvironment> environments, SnmpMib? mib = null, IConfiguration? configuration = null)
        : base("fathom", environments ?? throw new ArgumentNullException(nameof(environments)), FathomTier.None, null, mib ?? SnmpMib.Default, configuration)
    {
        Mib = mib ?? SnmpMib.Default;
        Settle(this, Name);
    }

    // The nodes a changed config composed are told where they are too, before anything is routed to them.
    private protected override void OnReplaced()
    {
        base.OnReplaced();
        Settle(this, Name);
    }

    /// <summary>The names the tree answers in.</summary>
    public new SnmpMib Mib { get; private set; }

    /// <summary>
    /// <b>The environment called <paramref name="name"/></b> — the root is the environments, so it is indexed
    /// by one: <c>fathom.Environments["lab"]["dallas"]["core-1"]</c> is the path, environment then site then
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
                    ? $"no environment named '{name}'; the config declares none"
                    : $"no environment named '{name}'; the config declares {string.Join(", ", Scopes.Select(e => e.Name).Order(StringComparer.Ordinal))}"
                      + " (a target is Targets[\"name\"])");

    /// <summary>The environment called <paramref name="name"/>, if there is one.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="environment">What was found.</param>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FathomEnvironment? environment)
    {
        environment = Children.OfType<FathomEnvironment>().FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
        return environment is not null;
    }

    /// <summary>Which composition stands: one more each time the config composes the tree again.</summary>
    internal int Composition { get; private set; }

    /// <summary>
    /// The node standing at a place now. A device that is not there any more is found by its name, as a keyed channel finds
    /// it, when one device has it: a target moved to another scope is still that target.
    /// </summary>
    /// <param name="place">The place, root first, names joined by <c>/</c>.</param>
    /// <param name="target">The device's name; <see langword="null"/> for a scope or an environment.</param>
    internal FathomContainer? At(string place, string? target)
        => Beneath(this, place, target is not null)
            ?? (target is not null && Targets.TryGetValue(target, out IFathomTargetNode? named) ? named as FathomTargetNode : null);

    /// <summary>How this root composes itself again from a changed config; set by the composition that built it.</summary>
    internal Func<FathomConfig, SnmpAssembly>? Recomposer { get; set; }

    /// <summary>Where the root says what it did when the config changed.</summary>
    internal ILogger Log { get; set; } = NullLogger.Instance;

    /// <summary>Where the root measures its recompositions; set by the composition that built it.</summary>
    internal FathomEnvironmentMetrics? Metrics { get; set; }

    /// <summary>What ends with the root — the socket set it was built over, when it was built one.</summary>
    /// <param name="owned">What to dispose last.</param>
    internal void Own(IAsyncDisposable owned) => _owned = owned;

    /// <summary>Follow the options graph a container holds: every change re-composes what changed.</summary>
    /// <param name="options">The monitor over the graph.</param>
    internal void Follow(IOptionsMonitor<FathomConfig> options)
    {
        _following?.Dispose();
        _following = options.OnChange(next => Reconcile(next));
    }

    /// <summary>Something else this root follows — discovery, the corpus — ended with it.</summary>
    /// <param name="subscription">The subscription.</param>
    internal void Following(IDisposable subscription) => _also.Add(subscription);

    /// <summary>
    /// Watch a plan across every environment. The monitor is a live merge: it follows the tree, so a target
    /// added to the config later polls into it and a target removed stops, with every reader still attached.
    /// </summary>
    /// <param name="plan">What to poll, and how often — refined by each node it passes through.</param>
    public override FathomMonitor Watch(FathomPollPlan plan) => Watch(plan, null);

    /// <summary>The same, over the leaves <paramref name="admits"/> keeps — what a watch watches: the targets it is in force at.</summary>
    /// <param name="plan">What to poll.</param>
    /// <param name="admits">Which leaves; every leaf when <see langword="null"/>.</param>
    internal FathomMonitor Watch(FathomPollPlan plan, Func<FathomRoute, bool>? admits)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var watch = new Observation(plan, admits);
        FathomMonitor live = FathomMonitor.Live(Routes(watch), disposed: _ => Forget(watch));
        watch.Live = live;
        lock (_observing) _observations.Add(watch);
        return live;
    }

    /// <summary>Change the plan a monitor this root handed out watches; its readers stay attached.</summary>
    /// <param name="live">The monitor.</param>
    /// <param name="plan">The plan it should watch now.</param>
    internal async ValueTask ReplanAsync(FathomMonitor live, FathomPollPlan plan)
    {
        Observation? watch;
        lock (_observing) watch = _observations.Find(o => ReferenceEquals(o.Live, live));
        if (watch is null) return;
        watch.Plan = plan;
        await live.ReplaceAsync(Routes(watch)).ConfigureAwait(false);
    }

    /// <summary>
    /// Compose the tree again from a changed config, keeping what did not change. Called by whatever this
    /// root follows; safe to call directly with a graph a caller changed in code.
    /// </summary>
    /// <param name="options">The config as it stands now.</param>
    public void Reconcile(FathomConfig options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Recomposer is null) return;                          // built in code, from nothing it can compose again

        using Activity? activity = FathomEnvironmentTracing.Source.StartActivity(FathomTelemetryNames.SpanReconcile);
        long started = TimeProvider.System.GetTimestamp();
        _routing.Wait();
        try
        {
            SnmpAssembly next;
            try
            {
                next = Recomposer(options);
            }
#pragma warning disable CA1031 // a config that will not compose leaves the tree as it was, and says so: the tree is what is running
            catch (Exception failure)
#pragma warning restore CA1031
            {
                FathomLog.ReconcileFailed(Log, Name, failure);
                Metrics?.Reconciled(TimeProvider.System.GetElapsedTime(started), failure);
                activity.Fail(failure);
                return;
            }

            FathomTargetNode[] before = TargetNodes;
            FathomContainer[] held = [.. Containers(this)];
            Replace(next.Environments, next.Mib);
            Mib = next.Mib;
            LastOptions = options;
            Composition++;
            // Whoever holds a node that was composed again, or dropped, is answered by what stands in its place from here on.
            var standing = new HashSet<FathomContainer>(Containers(this), ReferenceEqualityComparer.Instance);
            foreach (FathomContainer superseded in held)
                if (!standing.Contains(superseded)) superseded.Recomposed(this);

            int added = 0, removed = 0, kept = 0;
            Observation[] observations;
            lock (_observing) observations = [.. _observations];
            foreach (Observation watch in observations)
            {
                (int a, int r, int k) = watch.Live.ReplaceAsync(Routes(watch)).AsTask().GetAwaiter().GetResult();
                added += a;
                removed += r;
                kept += k;
            }

            // A node the config dropped is the root's to end, and its channel with it.
            foreach (FathomTargetNode gone in before)
                if (!next.Reused.Contains(gone)) EndAsync(gone).AsTask().GetAwaiter().GetResult();

            FathomLog.Reconciled(Log, Name, TargetNodes.Length, added, removed, kept);
            Metrics?.Reconciled(TimeProvider.System.GetElapsedTime(started));
            activity?.SetTag(FathomTelemetryNames.TagTargets, TargetNodes.Length);
        }
        finally
        {
            _routing.Release();
        }
    }

    // Every environment, scope and target beneath a node.
    private static IEnumerable<FathomContainer> Containers(FathomContainer node)
        => node.Children.OfType<FathomContainer>().SelectMany(static child => child is FathomTargetNode ? [child] : Containers(child).Prepend(child));

    /// <summary>
    /// Route every watch again over the tree as it stands — what a sample that put a policy in force or
    /// released one asks for. A leaf whose route did not change keeps its poll; the rest start or stop under
    /// the readers already attached.
    /// </summary>
    /// <param name="cancellationToken">Stops the re-route between one watch and the next.</param>
    public async ValueTask RerouteAsync(CancellationToken cancellationToken = default)
    {
        await _routing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Observation[] observations;
            lock (_observing) observations = [.. _observations];
            foreach (Observation watch in observations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await watch.Live.ReplaceAsync(Routes(watch)).ConfigureAwait(false);
            }
        }
        finally
        {
            _routing.Release();
        }
    }

    private IEnumerable<FathomLiveChild> Routes(Observation watch)
        => Route(watch.Plan, [], Name)
            .Where(route => watch.Admits?.Invoke(route) ?? true)
            .Select(route => new FathomLiveChild(route.Key, route.Node, route.Watch));

    private void Forget(Observation watch)
    {
        lock (_observing) _observations.Remove(watch);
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
        // Every monitor this root handed out reads polls the root owns, so it ends with them: its readers' await foreach
        // returns (beta DEV-001), where a reader the caller never disposed waited on polls that no longer ran.
        Observation[] observations;
        lock (_observing) observations = [.. _observations];
        foreach (Observation watch in observations) await watch.Live.DisposeAsync().ConfigureAwait(false);
        FathomTargetNode[] nodes = TargetNodes;
        await base.DisposeAsync().ConfigureAwait(false);
        foreach (FathomTargetNode node in nodes) await node.CloseAsync().ConfigureAwait(false);
        if (_owned is not null) await _owned.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>What one composition of a config yields: the environments, and which target nodes were kept from before.</summary>
/// <param name="Environments">The environments, in the config's order.</param>
/// <param name="Reused">The target nodes carried over unchanged from the previous composition.</param>
/// <param name="Mib">The corpus the tree was composed over.</param>
internal sealed record SnmpAssembly(
    IReadOnlyList<FathomEnvironment> Environments,
    IReadOnlySet<FathomTargetNode> Reused,
    SnmpMib Mib);
