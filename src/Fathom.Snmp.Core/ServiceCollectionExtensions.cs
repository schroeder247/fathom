// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Polly;

namespace Fathom;

/// <summary>
/// <b>One call, and the context is a service.</b> Everything Fathom stands on is registered as what it
/// actually is — one socket set, one MIB corpus and one tree of environments for the process — so a consumer
/// injects <see cref="FathomEnvironments"/> (or any face of it) and never assembles anything.
/// </summary>
/// <remarks>
/// Every verb writes the one <see cref="FathomConfiguration"/> graph, which is what makes the fluent face
/// and the file face the same face. The <c>FA1001</c> analyzer refuses to compile a composition verb that
/// does not.
/// </remarks>
public static class FathomServiceCollectionExtensions
{
    /// <summary>
    /// <b>Compose the credential that reads encrypted secrets.</b> A configuration may carry an <c>enc.v1.</c>
    /// token in place of a community string or a USM passphrase; this composes the passphrase that opens it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The passphrase arrives as a <em>delegate</em>, not a string, and deliberately: it is the one value that
    /// must never be written into the configuration, because it is what the configuration's own secrets are encrypted
    /// against. Resolving it from the provider is what lets it come from a systemd credential, an environment
    /// variable, a kernel keyring or a prompt — the places a passphrase belongs. (The SDK's own FA1001
    /// analyzer enforces this: a verb taking a bare string that never reaches <c>FathomConfiguration</c> is
    /// composing something a file cannot say.)
    /// </para>
    /// <para>
    /// Without this verb the SDK composes <see cref="UncomposedSecretProtector"/>, which refuses every token
    /// and names this one. A secret that cannot be read is then a configuration error reported at
    /// composition, never a ciphertext quietly put on the wire as if it were the value (<b>C5</b>).
    /// </para>
    /// </remarks>
    /// <param name="services">The container.</param>
    /// <param name="passphrase">Resolves the passphrase the export used.</param>
    /// <returns>The container, for chaining.</returns>
    public static IServiceCollection AddFathomSecretProtection(this IServiceCollection services, Func<IServiceProvider, string> passphrase)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(passphrase);
        // Every Add* verb leaves a graph that validates itself, whichever one a host reaches for first --
        // DesignConformanceTests holds the invariant, and it caught this verb omitting it.
        services.AddSnmpOptionsGraph();
        services.RemoveAll<IFathomSecretProtector>();
        return services.AddSingleton<IFathomSecretProtector>(provider => new FathomSecretProtector(passphrase(provider)));
    }

    /// <summary>
    /// Add the SDK, bound to a section of configuration — the configuration, wherever it lives. A bad key is a
    /// startup failure naming it, not a device that mysteriously never answers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Dispose the container with <c>await using</c>; <see cref="AddFathom(IServiceCollection, Func{SnmpMib, SnmpMib})"/>
    /// says why.
    /// </para>
    /// </remarks>
    /// <param name="services">The collection.</param>
    /// <param name="section">
    /// The configuration: a <c>Fathom</c> section, or a root that holds one (<c>builder.Configuration</c>, a file read
    /// with its environment variables), which is read as that section — as <see cref="FathomContext.From(IConfiguration, Action{IServiceCollection}?)"/>
    /// reads it, so no caller writes <c>.GetSection("Fathom")</c>.
    /// </param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    public static IServiceCollection AddFathom(
        this IServiceCollection services,
        IConfiguration section,
        Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        Bound(services, section);
        return services.AddFathom(mib);
    }

    // The graph bound to a section of configuration: the file writes the same graph a verb writes.
    private static void Bound(IServiceCollection services, IConfiguration section)
    {
        // Never ambiguous: Fathom is not a key of the graph, so a root that holds it was refused as a typo before.
        if (section is IConfigurationRoot root && root.GetSection(FathomConfiguration.Section) is { } fathom && fathom.Exists())
            section = fathom;

        // The file writes the same graph a verb writes -- one shape, so there is no projection between two
        // of them to forget. Strict: a key the graph does not have is refused naming it.
        // A section another part of Fathom claimed (AddFathomSection) is that part's to bind; the core binds the rest.
        services.AddSingleton<IOptionsChangeTokenSource<FathomConfiguration>>(new ConfigurationChangeTokenSource<FathomConfiguration>(Options.DefaultName, section));
        Validated(services.AddOptions<FathomConfiguration>().Configure<IEnumerable<FathomClaimedSection>>((graph, claimed) =>
            FathomClaimedSection.Unclaimed(section, claimed.Select(claim => claim.Name)).Bind(graph, binder => binder.ErrorOnUnknownConfiguration = true)));
        // The configuration itself, by its name, so every node the tree composes holds its own live section --
        // and [FromKeyedServices("Fathom")] IConfiguration injects it.
        services.TryAddKeyedSingleton(FathomConfiguration.Section, section);

    }

    /// <summary>
    /// <b>Add SNMP, bound to a section of configuration</b> — the devices without the tree: what
    /// <see cref="AddSnmp(IServiceCollection, Func{SnmpMib, SnmpMib}?)"/> adds, with the graph read from
    /// <paramref name="section"/> as <see cref="AddFathom(IServiceCollection, IConfiguration, Func{SnmpMib, SnmpMib}?)"/> reads it.
    /// </summary>
    /// <param name="services">The collection.</param>
    /// <param name="section">The configuration: a <c>Fathom</c> section, or a root that holds one.</param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    /// <returns>The builder, for the clients and channel defaults it takes.</returns>
    public static ISnmpBuilder AddSnmp(this IServiceCollection services, IConfiguration section, Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        Bound(services, section);
        return services.AddSnmp(mib);
    }

    /// <summary>
    /// <b>Add SNMP, described in one chain</b> — the devices without the tree, the graph written in code:
    /// <c>services.AddSnmp(snmp =&gt; snmp.Environments.Add("lab", …)).AddClient&lt;AcmeFanMib.Client&gt;()</c>.
    /// </summary>
    /// <param name="services">The collection.</param>
    /// <param name="configuration">The chain.</param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    /// <returns>The builder, for the clients and channel defaults it takes.</returns>
    public static ISnmpBuilder AddSnmp(this IServiceCollection services, Action<FathomConfiguration> configuration, Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ISnmpBuilder builder = services.AddSnmp(mib);
        services.Configure(configuration);
        return builder;
    }

    /// <summary>
    /// <b>Add SNMP, described in one chain.</b> The same door as the file overload, given the configuration in
    /// code instead: the verbs write the graph <see cref="IConfiguration"/> binds into, so a chain and a file
    /// produce the identical container and may be mixed — a file for the estate, a chain for what the
    /// deployment adds to it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>services.AddFathom(snmp =&gt; snmp.Environments.Add("production", env =&gt; env.Scope("hq", …)));</c>
    /// </para>
    /// <para>
    /// One door. The root is property-based, the shape <c>HostApplicationBuilder</c> recommends: each concern
    /// is a property (<c>snmp.Environments</c>, <c>snmp.Watches</c>, <c>snmp.Policies</c>, <c>snmp.Receivers</c>…),
    /// and beneath a property the chain descends the tree it describes. What only code can hand over — an
    /// agent's state, a channel decorator — has a verb of its own beside this.
    /// </para>
    /// <para>
    /// Dispose the container with <c>await using</c>; <see cref="AddFathom(IServiceCollection, Func{SnmpMib, SnmpMib})"/>
    /// says why.
    /// </para>
    /// </remarks>
    /// <param name="services">The collection.</param>
    /// <param name="configuration">The chain: the environment, and everything beside it.</param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    public static IServiceCollection AddFathom(
        this IServiceCollection services, Action<FathomConfiguration> configuration, Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddFathom(mib);
        // Configured, not replaced: the chain writes into the same options graph a bound file wrote into, so
        // whichever came first is still there and the two layer exactly as two Configure calls do.
        services.Configure(configuration);
        return services;
    }

    /// <summary>
    /// <b>Add SNMP</b>: the process's <see cref="SnmpEngine"/> (its sockets, engine ID, v3 engine cache and each target's
    /// pipeline), the channel factory, the MIB corpus and the configuration graph, and every device the configuration
    /// declares as a keyed channel and, with <see cref="SnmpBuilderExtensions.AddClient{TClient}(ISnmpBuilder)"/>, a keyed
    /// module client. No tree, no plane, no polling: what an application that only talks to devices needs, as
    /// <c>AddHttpClient</c> is to a web stack. <see cref="AddFathom(IServiceCollection, Func{SnmpMib, SnmpMib}?)"/> adds the
    /// environment on top. In a host the host's own configuration is the configuration, under its
    /// <see cref="FathomConfiguration.Section"/>; without one, the graph is what the fluent verbs write in code.
    /// </summary>
    /// <remarks>Dispose the container with <c>await using</c>, as <see cref="AddFathom(IServiceCollection, Func{SnmpMib, SnmpMib}?)"/> says.</remarks>
    /// <param name="services">The collection.</param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    /// <returns>The builder, for the clients and channel defaults it takes.</returns>
    public static ISnmpBuilder AddSnmp(
        this IServiceCollection services, Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The library-author pattern: bind from the container's IConfiguration and register the change token
        // source, so consumers get IOptionsMonitor. Once -- a section bound explicitly already registered its
        // own token source, and a host registers IConfiguration before any of its services is added.
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IConfiguration))
            && !services.Any(descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<FathomConfiguration>)))
        {
            services.AddSingleton<IOptionsChangeTokenSource<FathomConfiguration>>(provider =>
                new ConfigurationChangeTokenSource<FathomConfiguration>(Options.DefaultName, provider.GetRequiredService<IConfiguration>()));
            Validated(services.AddOptions<FathomConfiguration>().Configure<IConfiguration, IEnumerable<FathomClaimedSection>>((graph, root, claimed) =>
                FathomClaimedSection.Unclaimed(root.GetSection(FathomConfiguration.Section), claimed.Select(claim => claim.Name))
                    .Bind(graph, binder => binder.ErrorOnUnknownConfiguration = true)));
            services.TryAddKeyedSingleton<IConfiguration>(FathomConfiguration.Section, (provider, _) => provider.GetRequiredService<IConfiguration>().GetSection(FathomConfiguration.Section));
        }

        services.AddSnmpOptionsGraph();
        services.AddSnmpMib(mib);

        // The clock, so everything that polls, stamps or breaks reads one it can be handed a fake of; a host
        // that registered its own keeps it.
        services.TryAddSingleton(TimeProvider.System);
        // Resilience: the framework's builder, with its telemetry on the host's logging and meter and its
        // clock from the container, is what the channel factory shapes per target.
        services.AddResiliencePipelineRegistry<string>();
        services.AddResilienceEnricher();
        // The meter, from the host's factory (registered here too, idempotently, for a container without a host).
        services.AddMetrics();
        services.TryAddSingleton<FathomMetrics>();
        // Discovered targets: the framework's resolver with its providers in order -- the Services: section of
        // configuration, then a bare hostname through DNS A/AAAA, then pass-through -- and the discovery that
        // follows what the configuration names.
        //
        // No DNS SRV provider, by decision (2026-12-01): it was the only source that asked an estate to publish
        // records of its own (_snmp._udp.<service>.<suffix>) -- a convention of service meshes, where the
        // platform writes those records, rather than of network estates, where nobody does. Every other source
        // names what it reaches without anything to author: the Services: section is a list, a hostname is a
        // name already in DNS, a network in CIDR notation is a sweep.
        // A container with no configuration of its own gets an empty one, so the providers that read the
        // Services: section can be built; the configuration itself was bound above, before this line could matter.
        services.TryAddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddServiceDiscoveryCore(discovery => discovery.AllowAllSchemes = true);
        services.AddConfigurationServiceEndpointProvider();
        // A host name -- a target's, a profile's, a scope's service -- resolves through DNS A/AAAA here, refreshed
        // on the record's period, before pass-through hands an unresolved name on as itself.
        services.AddDnsServiceEndpointProvider();
        // On Windows the resolver's own server discovery came back empty on a host whose DNS server is on one adapter
        // among several (a laptop's Wi-Fi beside idle Ethernet adapters), and its constructor refused to resolve
        // anything ("At least one DNS server is required"). Given none, it is given the machine's servers as the BCL
        // reads them from every adapter that is up; elsewhere its own reading of resolv.conf stands.
        if (OperatingSystem.IsWindows())
            services.PostConfigure<Microsoft.Extensions.ServiceDiscovery.Dns.DnsResolverOptions>(options =>
            {
                if (options.Servers.Count == 0)
                    foreach (System.Net.IPEndPoint server in MachineDnsServers()) options.Servers.Add(server);
            });
        services.AddPassThroughServiceEndpointProvider();
        // Discovery builds the resolver when a configured name first needs it, not when the host composes: building it
        // builds every provider, and DNS's throws from its constructor on a host where it finds no server, which would
        // stop a host whose targets are all addresses (FathomDiscovery's internal constructor says more).
        services.TryAddSingleton(provider => new FathomDiscovery(
            provider.GetRequiredService<Microsoft.Extensions.ServiceDiscovery.ServiceEndpointResolver>,
            provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>(),
            provider.GetService<ILoggerFactory>()));
        // The limits a target's words set, shared by every channel to it.
        services.TryAddSingleton<FathomRateLimits>();
        services.TryAddSingleton<ISnmpCodec, BerSnmpCodec>();

        // The exchange is a singleton because that is the whole point of it: one socket set demultiplexed by
        // request id, so a thousand targets do not cost a thousand sockets. Registering it per target would
        // undo the substrate.
        // Sized by what code registered, else by the configuration's Exchange words, else by its defaults. Sized
        // once: sockets are opened at construction, so the substrate is not re-sized live.
        services.TryAddSingleton<ISnmpExchange>(provider =>
        {
            var exchange = new UdpSnmpExchange(
                provider.GetService<SnmpExchangeOptions>() ?? provider.GetRequiredService<IOptions<FathomConfiguration>>().Value.Exchange,
                provider.GetRequiredService<ISnmpCodec>(),
                provider.GetService<ILoggerFactory>()?.CreateLogger(FathomLogKind.Category(FathomLogKind.Wire, null)),
                provider.GetService<TimeProvider>());
            provider.GetService<FathomMetrics>()?.Pending(() => exchange.Pending);
            return exchange;
        });
        // The configuration's logging blocks become filter rules on the host's logging, live-reloaded with the options.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<LoggerFilterOptions>, FathomLoggingFilters>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOptionsChangeTokenSource<LoggerFilterOptions>, FathomOptionsFollowing<LoggerFilterOptions>>());
        // -- and its Buffer words become rules on the host's log buffer, when the host adds one.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<Microsoft.Extensions.Diagnostics.Buffering.GlobalLogBufferingOptions>, FathomLoggingBuffers>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOptionsChangeTokenSource<Microsoft.Extensions.Diagnostics.Buffering.GlobalLogBufferingOptions>, FathomOptionsFollowing<Microsoft.Extensions.Diagnostics.Buffering.GlobalLogBufferingOptions>>());

        // One engine cache for the process: USM engine state is per (endpoint, user) and discovering it
        // is a round trip, so it must outlive the channels that use it.
        services.TryAddSingleton(provider => new UsmEngineCache(provider.GetService<TimeProvider>()));
        // The users the configuration declares are the default store, so an agent serves the Security section's
        // users in v3 without a second registration. A host that keeps them elsewhere (a directory, a keyring)
        // registers its own store, which wins.
        services.TryAddSingleton<IUsmUserStore, SnmpGraphUsmUserStore>();
        // What the taxonomy marks Secret is erased from a log the moment a host enables redaction; a host
        // that maps the classification itself, later, wins.
        services.AddRedaction(redaction => redaction.SetRedactor<ErasingRedactor>(FathomTaxonomy.Secret));
        // The secret-protection boundary always has an occupant, so the subsystem is never dark: by default it
        // is the protector that can read nothing and says so (C5). AddFathomSecretProtection replaces it.
        services.TryAddSingleton<IFathomSecretProtector>(_ => new UncomposedSecretProtector());
        // The process's SNMP engine (RFC 3411): the sockets, its one engine ID, the v3 engine cache and each target's
        // resilience pipeline, which every channel, sender and receiver shares. A durable identity the host registered is
        // the engine's; without one, the engine mints one for the process.
        services.TryAddSingleton(provider => new SnmpEngine(
            provider.GetRequiredService<ISnmpExchange>(),
            provider.GetRequiredService<ISnmpCodec>(),
            provider.GetRequiredService<UsmEngineCache>(),
            provider.GetService<SnmpEngineIdentity>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<FathomMetrics>(),
            provider.GetService<FathomRateLimits>(),
            () => provider.GetService<Polly.ResiliencePipelineBuilder>() ?? new Polly.ResiliencePipelineBuilder()));
        services.TryAddSingleton<ISnmpChannelFactory, SnmpChannelFactory>();
        services.TryAddSingleton<ISnmpNotificationReceiverFactory, SnmpNotificationReceiverFactory>();
        services.TryAddSingleton<ISnmpAgentHostFactory, SnmpAgentHostFactory>();


        // Named things are keyed services, one registration answering any key from the live configuration.
        // [FromKeyedServices("core-1")] ISnmpChannel is the device that name means -- a profile, a target in the tree when
        // there is one, or a target the graph declares -- as a view that follows it: one per name, owning nothing, so the
        // container keeps no disposable per resolution and a reload that recomposes the device is followed. An unknown
        // name is a clear error at resolution; the container cannot validate a key it has never seen.
        services.TryAddKeyedSingleton<ISnmpChannel>(KeyedService.AnyKey, (provider, key) => FathomNamedChannel.Following(provider, key));
        services.TryAddKeyedSingleton<ISnmpListener>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<ISnmpAgentHostFactory>().Create(Named(key)));
        services.TryAddKeyedSingleton<ISnmpNotificationReceiver>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<ISnmpNotificationReceiverFactory>().Create(Named(key)));

        return new SnmpBuilder(services);
    }

    /// <summary>
    /// <b>Add the environment: SNMP, and the tree on it.</b> Everything <see cref="AddSnmp(IServiceCollection, Func{SnmpMib, SnmpMib}?)"/>
    /// adds, plus what composes the configuration's environments into a live tree: the targets as nodes, the data plane
    /// over what they pull, the watches, policies and sinks, the health check, and the hosted service that runs them.
    /// In a host the host's own configuration is the configuration, under its <see cref="FathomConfiguration.Section"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Dispose the container with <c>await using</c>.</b> What this composes releases asynchronously: the
    /// shared socket set waits for its receive loops, the data plane for its polls, the tree for its channels.
    /// The framework's own service discovery, composed here so a target may be named rather than addressed, holds
    /// a <see cref="Microsoft.Extensions.ServiceDiscovery.ServiceEndpointResolver"/>, which implements
    /// <see cref="IAsyncDisposable"/> alone. <see cref="ServiceProvider.Dispose"/> refuses such a graph by the
    /// container's own design, naming the type and saying "Use DisposeAsync to dispose the container", so
    /// <c>await using ServiceProvider provider = …</c> is the disposal this supports. A host already disposes its
    /// provider asynchronously, and so does <see cref="FathomContext"/>.
    /// </para>
    /// </remarks>
    /// <param name="services">The collection.</param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    public static IServiceCollection AddFathom(
        this IServiceCollection services, Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSnmp(mib);

        // The one sink every host has: the log. Others are registered by the packages that own them (the store,
        // the analysis), and a configuration names them by kind.
        if (!services.Any(d => d.ServiceType == typeof(FathomSinkKind) && d.ImplementationInstance is FathomSinkKind { Kind: "log" }))
            services.AddFathomSink<FathomLogSink>();
        // The one health check, under the host's health service: composed, and every target answering. Once,
        // however many verbs call here -- and not at all when the host registered it itself, with its own name, tags,
        // failure status or timeout (AddHealthChecks().AddFathom(...)), whichever was called first.
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(FathomHealthCheck)))
        {
            services.AddSingleton<FathomHealthCheck>();
            services.AddHealthChecks();
            services.AddOptions<HealthCheckServiceOptions>().Configure<IEnumerable<FathomHealthCheckChosen>>((health, chosen) =>
            {
                if (!chosen.Any()) health.Registrations.Add(new HealthCheckRegistration(FathomHealthCheck.Name, static provider => provider.GetRequiredService<FathomHealthCheck>(), null, null));
            });
        }


        services.TryAddSingleton(provider =>
        {
            ILoggerFactory? loggers = provider.GetService<ILoggerFactory>();
            ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();

            IOptionsMonitor<FathomConfiguration> options = provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>();
            FathomDiscovery discovery = provider.GetRequiredService<FathomDiscovery>();
            SnmpMibSource corpus = provider.GetRequiredService<SnmpMibSource>();
            FathomEnvironments root = FathomEnvironmentComposition.Compose(
                options.CurrentValue,
                corpus.Current,
                // Minted through the factory, so a v3 target gets the USM envelope and every registered
                // decorator applies -- the tree and a caller asking the factory by name get the same channel.
                // Named by its path in the tree, environment first, so a policy at any level above reaches
                // its wire by prefix and the factory mints it over the environment's own sockets when it has them.
                (target, resilience, path) => factory.Create(target, path, resilience),
                provider.GetService<TimeProvider>(),
                loggers,
                provider.GetKeyedService<IConfiguration>(FathomConfiguration.Section),
                discovery.Endpoints,
                provider.GetService<FathomMetrics>(),
                () => corpus.Current,
                target => discovery.Resolve(target),
                // Identities the configuration does not declare come from wherever the host said they do -- a
                // directory, a keyring, systemd credentials -- so a passphrase need never be written into a plan.
                provider.GetService<Fathom.Snmp.IUsmUserStore>() is { } identities ? identities.GetUsers : null);
            // The tree follows the graph: a changed configuration re-composes what changed, and nothing else --
            // and it follows discovery the same way, a service's endpoints being part of what the graph says.
            root.Follow(options);
            root.Following(discovery.OnChange(() => root.Reconcile(options.CurrentValue)));
            // -- and the corpus: a module written into a watched directory re-composes the tree over the new names.
            root.Following(ChangeToken.OnChange(corpus.GetReloadToken, () => root.Reconcile(options.CurrentValue)));
            provider.GetService<FathomMetrics>()?.Targets(() => root.Targets.Count);
            return root;
        });

        // The integration point: the data plane over what the configuration's variables pull, started when the
        // first consumer asks for it and shared by every consumer after -- a cmdlet, a store, a detector and an
        // exporter all enumerate the same polls, each on its own bounded channel. The watches are named views of it.
        // The container disposes it, which ends the polls.
        services.TryAddSingleton(provider =>
        {
            FathomEnvironments root = provider.GetRequiredService<FathomEnvironments>();
            IOptionsMonitor<FathomConfiguration> options = provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>();
            if (!FathomEnvironmentComposition.Pulls(options.CurrentValue))
                throw new InvalidOperationException(
                    "nothing is polled: no level of any environment declares a variable naming the objects to poll, so there "
                    + "is no data plane to hand out. Add `Variables: [ { Objects: [sysUpTime] } ]` to an environment, a scope or a target, or construct new FathomDataPlane(root, plan) yourself.");
            // A reader that falls behind says so where the sinks say they started and failed, and counts it for the meter.
            // Each target answers the declared plan with its own variables, and the root follows the tree, so a changed
            // variable recomposes its targets and the plane re-routes beneath every reader.
            FathomDataPlane plane = new(root.Observe(FathomPollPlan.Declared), provider.GetService<ILoggerFactory>()?.CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, null)));
            provider.GetService<FathomMetrics>()?.Readers(() => plane.Readers);
            provider.GetService<FathomMetrics>()?.Dropped(() => plane.DroppedCount);
            // The configuration's watches are the plane's subscriptions, and their rules are applied once by the plane,
            // with every sample fully stamped.
            ILogger? rules = provider.GetService<ILoggerFactory>()?.CreateLogger(FathomLogKind.Category(FathomLogKind.Rules, null));
            IReadOnlyList<FathomWatch> watches = FathomEnvironmentComposition.Watches(options.CurrentValue);
            plane.Subscribe(watches);
            IDisposable? tap = Apply(watches);
            // -- and the observed policies, which the plane applies sample by sample when the configuration has any.
            IDisposable? enforcing = Enforcing(options.CurrentValue);
            // The watches follow the configuration too: changed rules or policies replace the taps.
            plane.Following(options.OnChange(next =>
            {
                IReadOnlyList<FathomWatch> rewatched;
                try { rewatched = FathomEnvironmentComposition.Watches(next); }
                catch (InvalidOperationException) { return; }                // the tree refuses the same configuration, and says so
                plane.Subscribe(rewatched);
                tap?.Dispose();
                tap = Apply(rewatched);
                enforcing?.Dispose();
                enforcing = Enforcing(next);
            }));
            return plane;

            IDisposable? Apply(IReadOnlyList<FathomWatch> declared)
            {
                FathomLogRule[] parsed = [.. declared.SelectMany(watch => watch.Rules)];
                return parsed.Length > 0 && rules is not null ? plane.Log(rules, parsed) : null;
            }

            IDisposable? Enforcing(FathomConfiguration configuration)
                => configuration.Policies.Values.Any(policy => policy.Observed is { Length: > 0 } || policy.ObservedCondition is not null)
                    ? plane.Enforce(root, provider.GetService<TimeProvider>(), rules)
                    : null;
        });
        // Reachable by whichever face a consumer injects, and the same instance either way.
        services.TryAddSingleton<IFathomScope>(provider => provider.GetRequiredService<FathomEnvironments>());
        services.TryAddSingleton<FathomScope>(provider => provider.GetRequiredService<FathomEnvironments>());
        services.TryAddSingleton<IFathomNode>(provider => provider.GetRequiredService<FathomEnvironments>());
        services.TryAddSingleton<ISnmpQueryable>(provider => provider.GetRequiredService<FathomEnvironments>());

        // What the configuration declares runs with the host: the plane observes, the agents bind, the receivers
        // open, when the host starts -- never when the first consumer happens to ask.
        services.AddHostedService<FathomHostedConfiguration>();

        // The tree's named things are keyed services too: [FromKeyedServices("core-1")] IFathomTargetNode injects a node,
        // and the keyed channel AddSnmp registered now finds the name in the tree first, lending the node's own channel.
        // An unknown name is a clear error at resolution; the container cannot validate a key it has never seen.
        services.TryAddKeyedTransient<IFathomTargetNode>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<FathomEnvironments>().Targets[Named(key)]);
        services.TryAddKeyedTransient<IFathomEnvironment>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<FathomEnvironments>()[Named(key)]);
        services.TryAddKeyedTransient<FathomEnvironment>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<FathomEnvironments>()[Named(key)]);

        return services;
    }

    // A keyed service's key, as the name in the configuration it means.
    private static string Named(object? key) => key as string
        ?? throw new InvalidOperationException($"a keyed SNMP service is keyed by its name in the configuration; '{key}' is not a name");

    /// <summary>
    /// The graph itself: its options and the validator that walks it. Every verb that writes the graph reaches
    /// this, so a graph declared through any one verb — a MIB directory and nothing else — is validated at
    /// start like every other; <c>TryAddEnumerable</c> makes the second and hundredth call free.
    /// </summary>
    // Every DNS server of every adapter that is up, as Windows itself lists them, without the deprecated site-local
    // placeholders (fec0:0:0:ffff::1-3) it reports where IPv6 has none configured.
    private static IEnumerable<System.Net.IPEndPoint> MachineDnsServers()
        => System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                && adapter.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(adapter => adapter.GetIPProperties().DnsAddresses)
            .Where(address => !address.IsIPv6SiteLocal)
            .Distinct()
            .Select(address => new System.Net.IPEndPoint(address, 53));

    /// <summary>
    /// The graph's annotations ([Range], [Required]) as validation rules, and the whole graph validated at start.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "the annotated members are the graph's bindable properties, every one of which the configuration binding generator's emitted code references by name; a trimmer that keeps the binder keeps them")]
    private static OptionsBuilder<FathomConfiguration> Validated(OptionsBuilder<FathomConfiguration> options)
        => options.ValidateDataAnnotations().ValidateOnStart();

    internal static IServiceCollection AddSnmpOptionsGraph(this IServiceCollection services)
    {
        // Validated at start on every path, the fluent one included; the annotations on the graph are rules.
        Validated(services.AddOptions<FathomConfiguration>());
        // The top-level targets join the default environment once every Configure has written the graph, so every reader
        // of environments -- the validator first -- finds them there.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<FathomConfiguration>, FathomTargetsFolded>());
        services.TryAddEnumerable(ServiceDescriptor
            .Singleton<IValidateOptions<FathomConfiguration>, FathomEnvironmentGraphValidator>());
        return services;
    }

    /// <summary>
    /// Wrap every channel this environment mints — the <c>ConfigureHttpClientDefaults</c> shape.
    /// </summary>
    /// <remarks>
    /// Applied first-registered-outermost, so registration reads top-down along the request's path. A
    /// decorator is a function and a configuration cannot carry one, which is why this verb takes code.
    /// </remarks>
    /// <param name="services">The collection.</param>
    /// <param name="decorate">What to wrap each channel in.</param>
    public static IServiceCollection AddSnmpChannelDecorator(
        this IServiceCollection services, Func<ISnmpChannel, ISnmpChannel> decorate)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(decorate);

        services.Configure<FathomConfiguration>(options => options.ChannelDecorators.Add(decorate));
        return services.AddFathom();
    }

    /// <summary>Register the outbound notification tier — trap and inform senders, minted per target.</summary>
    /// <param name="services">The collection.</param>
    public static IServiceCollection AddSnmpNotificationSender(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The v3 pieces too, or a v3 target throws at Create: the salt the channels use, the process's one
        // engine cache, and the durable engine identity when the host registered one.
        services.TryAddSingleton<ISnmpNotificationSenderFactory>(provider => new SnmpNotificationSenderFactory(
            provider.GetRequiredService<ISnmpExchange>(),
            provider.GetRequiredService<ISnmpCodec>(),
            RandomRequestIds.Shared,
            provider.GetService<ILoggerFactory>(),
            new CounterSaltSource(),
            provider.GetRequiredService<UsmEngineCache>(),
            provider.GetService<SnmpEngine>()?.Identity ?? provider.GetService<SnmpEngineIdentity>()));

        return services.AddFathom();
    }

    /// <summary>Register a named agent this process serves.</summary>
    /// <remarks>
    /// The <paramref name="agent"/> is a delegate because what it serves can be richer than a configuration
    /// carries — a live twin, a decorated handler, an implementation of your own. A saved variable set needs
    /// no code: the configuration's <c>Agents:&lt;name&gt;:Serves</c> names the file.
    /// </remarks>
    /// <param name="services">The collection.</param>
    /// <param name="name">What to call it.</param>
    /// <param name="agent">What answers its requests.</param>
    /// <param name="configure">Where it binds, and who may read it.</param>
    /// <returns>The agent's builder, so <c>AddVacm</c>, <c>RequireCommunity</c> and <c>AddDecorator</c> shape this agent.</returns>
    /// <exception cref="InvalidOperationException">The name is already registered with something else to serve.</exception>
    public static ISnmpAgentBuilder AddSnmpAgent(
        this IServiceCollection services,
        string name,
        Func<IServiceProvider, ISnmpAgent> agent,
        Action<SnmpAgentOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(agent);

        // A name is one agent: registering it again with a different thing to serve is a mistake made here,
        // so it is reported here -- not as one agent silently replacing the other at start.
        FathomRegisteredNames.In(services).Claim("agent", name, agent);
        services.Configure<FathomConfiguration>(options =>
        {
            if (!options.Agents.TryGetValue(name, out SnmpAgentOptions? declared))
                options.Agents[name] = declared = new SnmpAgentOptions();

            declared.Agent = agent;
            configure?.Invoke(declared);
        });

        services.AddFathom();
        return new SnmpAgentBuilder(name, services);
    }

    /// <summary>
    /// <b>A device by name, in code</b> — <c>AddHttpClient("name", …)</c>'s shape: writes the top-level <c>Targets</c> a file
    /// can also declare (the default environment's), so <c>[FromKeyedServices("bench")] ISnmpChannel</c> reaches it and
    /// a module client of that name reads it.
    /// </summary>
    /// <param name="services">The collection.</param>
    /// <param name="name">What an operator calls it, and the key it is injected by.</param>
    /// <param name="address">Where it is: <c>host</c>, <c>host:port</c>, or <c>[::1]:161</c>.</param>
    /// <param name="configure">How it is spoken to, if anything beyond the defaults.</param>
    /// <returns>The target's builder, so <c>AddDecorator</c> wraps this device's channels only.</returns>
    public static ISnmpTargetBuilder AddSnmpTarget(
        this IServiceCollection services,
        string name,
        string address,
        Action<SnmpTargetOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(address);

        services.Configure<FathomConfiguration>(options => options.Target(name, address, configure));
        services.AddSnmp();
        return new SnmpTargetBuilder(name, services);
    }

    /// <summary>
    /// <b>A module's client, injected by a device's name</b> — keyed DI, which Microsoft now advises over typed clients,
    /// and SNMP's own case, where many devices implement one module: after <c>services.AddSnmpClient&lt;AcmeFanMib.Client&gt;()</c>,
    /// <c>[FromKeyedServices("fan-1")] AcmeFanMib.Client</c> is the client of the device that name means — a target the
    /// configuration declares, the tree's own when there is a tree. The container's MIB learns the module, so a
    /// configuration, the plane and the shell name its objects too. The same as <c>services.AddSnmp().AddClient&lt;T&gt;()</c>.
    /// </summary>
    /// <remarks>
    /// A client is a view over the keyed channel of its name, one per name for the container's life: it owns nothing, and
    /// follows a reload that moves or recomposes its device. A name that means two devices, or none, is refused at resolution.
    /// </remarks>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="services">The collection.</param>
    public static IServiceCollection AddSnmpClient<TClient>(this IServiceCollection services)
        where TClient : class, ISnmpChannel, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSnmp().AddClient<TClient>();
        return services;
    }

    /// <summary>
    /// <b>A module's client for one device, declared here</b> — <c>AddGrpcClient&lt;TClient&gt;("name", …)</c>'s shape: the
    /// device written to the top-level <c>Targets</c> (<see cref="AddSnmpTarget"/>), injected as
    /// <c>[FromKeyedServices("bench")] AcmeFanMib.Client</c> and minted by <c>factory.Create&lt;AcmeFanMib.Client&gt;("bench")</c>.
    /// A device the configuration already declares needs only <see cref="AddSnmpClient{TClient}(IServiceCollection)"/>.
    /// </summary>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="services">The collection.</param>
    /// <param name="name">The device's name, and the key the client is injected by.</param>
    /// <param name="address">Where it is.</param>
    /// <param name="configure">How it is spoken to, if anything beyond the defaults.</param>
    /// <returns>The target's builder, so <c>AddDecorator</c> wraps this client's channels only.</returns>
    public static ISnmpTargetBuilder AddSnmpClient<TClient>(
        this IServiceCollection services,
        string name,
        string address,
        Action<SnmpTargetOptions>? configure = null)
        where TClient : class, ISnmpChannel, IMibClient<TClient>
    {
        ISnmpTargetBuilder builder = services.AddSnmpTarget(name, address, configure);
        services.AddSnmpClient<TClient>();
        return builder;
    }

    /// <summary>
    /// A named notification receiver — where traps and informs are listened for — written to the
    /// <c>Receivers</c> section a file can also declare; injected as <c>[FromKeyedServices(name)]
    /// ISnmpNotificationReceiver</c>.
    /// </summary>
    /// <param name="services">The collection.</param>
    /// <param name="name">The receiver's name.</param>
    /// <param name="configure">Where it listens, and how much it buffers.</param>
    /// <returns>The receiver's builder.</returns>
    public static ISnmpNotificationReceiverBuilder AddSnmpNotificationReceiver(
        this IServiceCollection services,
        string name,
        Action<SnmpReceiverOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(name);

        services.Configure<FathomConfiguration>(options =>
        {
            if (!options.Receivers.TryGetValue(name, out SnmpReceiverOptions? receiver))
                options.Receivers[name] = receiver = new SnmpReceiverOptions();
            configure?.Invoke(receiver);
        });

        services.AddFathom();
        return new SnmpNotificationReceiverBuilder(name, services);
    }
}
/// <summary>
/// <b>The protector composed when none was.</b> It holds no key, so it can decrypt nothing — and says so in
/// the vocabulary of the verb that fixes it.
/// </summary>
/// <remarks>
/// A registration that is always present is what keeps <see cref="IFathomSecretProtector"/> from being a type
/// the SDK declares and never resolves (<b>C5</b>, <b>G4</b>). The alternative — registering nothing until an
/// operator composes a passphrase — is what left the subsystem dark: the interface had two implementations
/// and no use as a type, so an <c>enc.v1.</c> token in a configuration was carried through composition and put on
/// the wire as if it were the community itself.
/// </remarks>
internal sealed class UncomposedSecretProtector : IFathomSecretProtector
{
    private const string Compose =
        "no secret protection is composed: call AddFathomSecretProtection(\"…\") with the same passphrase the export used";

    /// <inheritdoc/>
    public byte[] Protect(ReadOnlySpan<byte> plaintext) => throw new InvalidOperationException(Compose);

    /// <inheritdoc/>
    public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => throw new InvalidOperationException(Compose);
}

/// <summary>The top-level <c>Targets</c>, folded into the default environment after the graph is written.</summary>
internal sealed class FathomTargetsFolded : IPostConfigureOptions<FathomConfiguration>
{
    public void PostConfigure(string? name, FathomConfiguration options) => FathomConfiguration.Fold(options);
}
