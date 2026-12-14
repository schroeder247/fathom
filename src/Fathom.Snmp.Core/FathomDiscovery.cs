// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.ServiceDiscovery;

namespace Fathom;

/// <summary>
/// <b>Discovered targets.</b> A scope may say where its targets come from instead of listing them
/// (<see cref="FathomScopeOptions.Discover"/>): a service name the framework's service discovery resolves — the
/// <c>Services:</c> section of configuration — or a bare hostname, which the operating system looks up as every
/// program on the machine does (its hosts file, its DNS servers and search domains); and this holds what each name
/// resolved to, follows each source's change token, looks every name up again every
/// <see cref="HostRefresh"/> and whenever the host's addresses change, and asks the environment to compose itself
/// again when the endpoints change. So a discovered target arrives and leaves the way a declared one does: under a reader
/// that is never restarted, through the same reconcile.
/// </summary>
/// <remarks>
/// The environment composes from what is known at the time; before the first resolution a discovered scope
/// has no targets, and the hosted service resolves before it composes so a started host has them. Resolution
/// failures are logged and leave the last known endpoints in place — a name that stops resolving does not
/// empty a scope.
/// <para>
/// Its release is synchronous — it stops following the network, the configuration and each source's change
/// token — so it is <see cref="IDisposable"/>, the shape a container disposes either way. The container that
/// holds it still needs <c>await using</c>: the framework's resolver beneath it releases only asynchronously
/// (see <see cref="FathomServiceCollectionExtensions.AddFathom(Microsoft.Extensions.DependencyInjection.IServiceCollection, Func{SnmpMib, SnmpMib})"/>).
/// </para>
/// </remarks>
public sealed class FathomDiscovery : IDisposable
{
    private readonly Func<ServiceEndpointResolver> _resolve;
    private ServiceEndpointResolver? _resolver;
    private int _asked;                                                     // refreshes asked for and not yet begun, the running one included
    private volatile bool _disposed;                                        // set first by Dispose: what fires after it starts nothing
    private readonly IOptionsMonitor<FathomConfiguration> _options;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, IReadOnlyList<EndPoint>> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IDisposable> _following = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDisposable? _documentChanges;
    private readonly ITimer _period;
    private Action? _changed;

    /// <summary>
    /// How often every name is looked up again: five minutes. The operating system's lookup answers an address and not
    /// how long it holds, so a record that changes is followed on this period, and at once when the host's own addresses
    /// change (a cable, a VPN, a move between networks).
    /// </summary>
    public static readonly TimeSpan HostRefresh = TimeSpan.FromMinutes(5);

    /// <summary>Discovery over the framework's resolver, for the services the configuration names.</summary>
    /// <param name="resolver">The framework's resolver.</param>
    /// <param name="options">The configuration; a change to it re-resolves what it names.</param>
    /// <param name="loggers">Where resolution is said; silent when <see langword="null"/>.</param>
    public FathomDiscovery(ServiceEndpointResolver resolver, IOptionsMonitor<FathomConfiguration> options, ILoggerFactory? loggers = null)
        : this(Given(resolver), options, loggers)
    {
    }

    /// <summary>Discovery over the framework's resolver, built the first time a configured name needs it.</summary>
    /// <param name="resolver">
    /// Builds the framework's resolver -- the container's, as <c>AddFathom</c> registers discovery. Built when a name first
    /// needs it: a host that never resolves a name never builds it, and one whose resolver cannot be built fails each such
    /// resolution, logged, rather than failing to start.
    /// </param>
    /// <param name="options">The configuration; a change to it re-resolves what it names.</param>
    /// <param name="loggers">Where resolution is said; silent when <see langword="null"/>.</param>
    internal FathomDiscovery(Func<ServiceEndpointResolver> resolver, IOptionsMonitor<FathomConfiguration> options, ILoggerFactory? loggers = null)
    {
        _resolve = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, "discovery")) ?? NullLogger.Instance;
        _documentChanges = options.OnChange(configuration => RefreshSoon());
        // The host's addresses changed -- a cable, a VPN, a move between networks -- and every name may now
        // answer differently: resolve them all again, and the tree follows.
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        _period = TimeProvider.System.CreateTimer(_ => RefreshSoon(), null, HostRefresh, HostRefresh);
    }

    private static Func<ServiceEndpointResolver> Given(ServiceEndpointResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return () => resolver;
    }

    // Built on first use and kept; a build that throws is tried again by the next resolution, as the container would.
    // Two first uses at once both ask the container, which answers both with its one singleton.
    private ServiceEndpointResolver Resolver => _resolver ??= _resolve();

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => RefreshSoon();

    // A change asks for a refresh; a burst of them (a Wi-Fi reconnect raises several address changes, an editor several
    // saves) is the one refresh running and one after it, never one each over the top of each other. On the thread
    // pool, not the callback's thread: the network-change and file-watch threads are the framework's.
    private void RefreshSoon()
    {
        if (_disposed) return;                                                // a timer or an event that fired as it was disposed
        if (Interlocked.Increment(ref _asked) == 1) Fire(Task.Run(RefreshingAsync));
    }

    private async Task RefreshingAsync()
    {
        do
        {
            // Every change asked for so far happened before this refresh begins, so it answers them all.
            Volatile.Write(ref _asked, 1);
#pragma warning disable CA1031 // the loop must reach its decrement, or no change would ever refresh again; logged as 1012.
            try { await RefreshAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception failure) when (failure is not OperationCanceledException) { FathomLog.DiscoveryFailed(_logger, failure, "*"); }
#pragma warning restore CA1031
        }
        while (Interlocked.Decrement(ref _asked) != 0);
    }

    /// <summary>
    /// A named target with the address its name resolved to, as discovery last saw it; the target as it was
    /// when the name is unknown here and <paramref name="lookup"/> is off, or looked up on the spot when it is on.
    /// </summary>
    /// <param name="target">The target; a literal address passes through.</param>
    /// <param name="lookup">Whether to look a name up now when discovery has not resolved it yet.</param>
    public SnmpTarget Resolve(SnmpTarget target, bool lookup = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.EndPoint is not DnsEndPoint dns || target.Resolved is not null) return target;
        IPEndPoint? known = Endpoints(dns.Host).OfType<IPEndPoint>()
            .OrderBy(endpoint => endpoint.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
            .FirstOrDefault();
        if (known is not null) return target with { Resolved = new IPEndPoint(known.Address, dns.Port) };
        return lookup ? SnmpAddress.Resolve(target) : target;
    }

    /// <summary>What a service last resolved to; nothing until it has.</summary>
    /// <param name="service">The service, as the configuration named it.</param>
    public IReadOnlyList<EndPoint> Endpoints(string service)
        => _endpoints.TryGetValue(service ?? throw new ArgumentNullException(nameof(service)), out IReadOnlyList<EndPoint>? endpoints) ? endpoints : [];

    /// <summary>Told when any service's endpoints changed — what the environment listens to.</summary>
    /// <param name="changed">What to do.</param>
    public IDisposable OnChange(Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        _changed += changed;
        return new Unsubscribe(() => _changed -= changed);
    }

    /// <summary>Resolve every service the configuration names now, and follow each from here on.</summary>
    /// <param name="cancellationToken">Stops the resolution.</param>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        // Every name at once, a few dozen in flight: an environment of thousands of names resolves in seconds, not
        // one lookup after another.
        int changed = 0;
        await Parallel.ForEachAsync(
            Services(_options.CurrentValue).Distinct(StringComparer.OrdinalIgnoreCase),
            new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = cancellationToken },
            async (service, token) =>
            {
                if (await ResolveAsync(service, token).ConfigureAwait(false)) Interlocked.Exchange(ref changed, 1);
            }).ConfigureAwait(false);
        if (changed != 0) _changed?.Invoke();
    }

    private async Task<bool> ResolveAsync(string service, CancellationToken cancellationToken)
    {
        try
        {
            EndPoint[] endpoints;
            bool moved = false;
            // A neighbour source is learned by exploring the tree (FathomEnvironments.ExploreAsync), not resolved
            // here: the resolver has no device to ask. Until then it names nothing, which composes as nothing.
            if (FathomEnvironments.IsNeighborSource(service)) return false;
            if (SnmpNetworkEndpoints.TryParse(service, out IPNetwork network))
            {
                // A network is swept here, not resolved: it names every address in it, and never changes.
                endpoints = [.. SnmpNetworkEndpoints.Hosts(network).Select(address => new IPEndPoint(address, 0))];
            }
            else
            {
                ServiceEndpointSource source = await Resolver.GetEndpointsAsync(service, cancellationToken).ConfigureAwait(false);
                EndPoint[] given = [.. source.Endpoints.Select(endpoint => endpoint.EndPoint)];
                if (given is [DnsEndPoint named] && string.Equals(named.Host, service, StringComparison.OrdinalIgnoreCase))
                {
                    // The name the resolver hands on as itself -- a bare host name, a target's address: every address it
                    // answers is a device's.
                    endpoints = await LookedUpAsync(named, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    (endpoints, moved) = await ListedAsync(given, cancellationToken).ConfigureAwait(false);
                }
                // Followed: the source's token fires once, when what it resolved to changes -- a configuration
                // reload -- and that is a resolution again, with a fresh token to follow.
                IDisposable following = source.ChangeToken.RegisterChangeCallback(state => Fire(ChangedAsync((string)state!)), service);
                _following.AddOrUpdate(service, following, (_, previous) => { previous.Dispose(); return following; });
                if (_disposed) { following.Dispose(); return false; }               // disposed while it resolved: follow nothing
            }

            FathomLog.Discovered(_logger, service, endpoints.Length);
            return Remember(service, endpoints) | moved;
        }
#pragma warning disable CA1031 // a name that will not resolve leaves the last known endpoints in place, and says so
        catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
        {
            FathomLog.DiscoveryFailed(_logger, failure, service);
            return false;
        }
    }

    // What a service resolved to, kept; whether that is a change.
    private bool Remember(string key, EndPoint[] endpoints)
    {
        bool changed = !_endpoints.TryGetValue(key, out IReadOnlyList<EndPoint>? before) || !before.SequenceEqual(endpoints);
        _endpoints[key] = endpoints;
        return changed;
    }

    // A Services: list, as targets. A name it lists is a target of its own, named by that name: each looked up on its own,
    // all at once, and what each answered kept under the name, which is where Resolve finds it -- so the channel built for
    // it needs no lookup of its own, and a name whose server is down for a while keeps the address it had. A name that has
    // never resolved is left out, and said: composed, its channel would have to look it up, and fail the tree's
    // composition with it. One name that does not resolve fails no other, and the list follows its configuration still.
    private async Task<(EndPoint[] Endpoints, bool Moved)> ListedAsync(EndPoint[] listed, CancellationToken cancellationToken)
    {
        int moved = 0;
        bool[] keep = await Task.WhenAll(listed.Select(async endpoint =>
        {
            if (endpoint is not DnsEndPoint named) return true;
            try
            {
                if (Remember(named.Host, await LookedUpAsync(named, cancellationToken).ConfigureAwait(false))) Interlocked.Exchange(ref moved, 1);
                return true;
            }
            catch (Exception failure) when (failure is System.Net.Sockets.SocketException or ArgumentException)
            {
                FathomLog.DiscoveryFailed(_logger, failure, named.Host);
                return _endpoints.ContainsKey(named.Host);
            }
        })).ConfigureAwait(false);
        return ([.. listed.Where((_, i) => keep[i])], moved != 0);
    }

    // A host name, looked up by the operating system, every address it answers a device's. In a fixed order -- IPv4
    // first, then by the address's bytes -- because a server that rotates its records answers the same set in another
    // order, and that is no change: it must not recompose the tree, nor move a target to another of its addresses. A
    // name that does not resolve throws, as does one that resolves to nothing, which the caller logs, leaving what the
    // name resolved to last.
    private static async Task<EndPoint[]> LookedUpAsync(DnsEndPoint named, CancellationToken cancellationToken)
    {
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(named.Host, named.AddressFamily, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0) throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound);
        return [.. addresses
            .OrderBy(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(address => Convert.ToHexString(address.GetAddressBytes()), StringComparer.Ordinal)
            .Select(address => new IPEndPoint(address, named.Port))];
    }

    // Work started from a callback: its failures are the resolver's, already logged; nothing awaits it.
    private static void Fire(Task work) => work.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private async Task ChangedAsync(string service)
    {
        if (await ResolveAsync(service, CancellationToken.None).ConfigureAwait(false)) _changed?.Invoke();
    }

    /// <summary>Every service the configuration names, at whatever depth -- and every host name a target or a profile is addressed by, which resolves the same way.</summary>
    /// <param name="configuration">The configuration.</param>
    public static IEnumerable<string> Services(FathomConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        foreach (IFathomScopeWords level in configuration.Environments.Values.SelectMany(Descend))
        {
            if (level.Discover is { Service: { Length: > 0 } service }) yield return service;
            foreach (SnmpTargetOptions target in level.Targets)
                if (Host(target.Address, target.Channel?.Port) is { } host) yield return host;
        }

        foreach (SnmpChannelProfileOptions profile in configuration.Channels.Values)
            if (Host(profile.Address, profile.Channel?.Port) is { } host) yield return host;

        static string? Host(string? address, int? port)
        {
            if (string.IsNullOrWhiteSpace(address)) return null;
            try { return SnmpAddress.Parse(address, port ?? SnmpAddress.DefaultPort) is DnsEndPoint dns ? dns.Host : null; }
            catch (FormatException) { return null; }                                       // validation says so, where it is
        }

        static IEnumerable<IFathomScopeWords> Descend(IFathomScopeWords level)
        {
            yield return level;
            foreach (FathomScopeOptions scope in level.Scopes.Values)
                foreach (IFathomScopeWords deeper in Descend(scope)) yield return deeper;
        }
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>Stop following: the network, the configuration, the period, and every source's change token. The resolver is the container's.</summary>
    public void Dispose()
    {
        _disposed = true;
        _period.Dispose();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _documentChanges?.Dispose();
        foreach (IDisposable following in _following.Values) following.Dispose();
        _following.Clear();
    }
}
