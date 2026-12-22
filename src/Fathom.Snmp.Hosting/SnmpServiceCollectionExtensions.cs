// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Hosting;
using Polly;

namespace Fathom;

/// <summary>
/// <b>Add SNMP: the devices, without the tree.</b> Everything a process that talks to devices stands on is registered as
/// what it actually is — one engine with its sockets, one MIB corpus, one configuration graph for the process — and every
/// device the graph declares is a keyed channel, and a keyed module client once its module is added. The environment
/// (<c>AddFathom</c>) is the layer above, registered on top of this one.
/// </summary>
/// <remarks>
/// Every verb writes the one <see cref="FathomConfiguration"/> graph, which is what makes the fluent face
/// and the file face the same face. The <c>FA1001</c> analyzer refuses to compile a composition verb that
/// does not.
/// </remarks>
public static class SnmpServiceCollectionExtensions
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
    /// <param name="passphrase">Resolves the passphrase the export used, asked once, when the first encrypted secret is met. It is asked while the configuration is being checked, so it must not itself need the options or a logger.</param>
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

    // The graph bound to a section of configuration: the file writes the same graph a verb writes.
    internal static void Bound(IServiceCollection services, IConfiguration section)
    {
        // Never ambiguous: Fathom is not a key of the graph, so a root that holds it was refused as a typo before.
        if (section is IConfigurationRoot root && root.GetSection(FathomConfiguration.Section) is { } fathom && fathom.Exists())
            section = fathom;

        // The file writes the same graph a verb writes -- one shape, so there is no projection between two
        // of them to forget. Strict: a key the graph does not have is refused naming it.
        // A section another part of Fathom claimed (AddFathomSection) is that part's to bind; the core binds the rest.
        services.AddSingleton<IOptionsChangeTokenSource<FathomConfiguration>>(new ConfigurationChangeTokenSource<FathomConfiguration>(Options.DefaultName, section));
        services.AddOptions<FathomConfiguration>().Configure<IEnumerable<FathomClaimedSection>>((graph, claimed) =>
        {
            FathomConfigurationKeys.Bind(FathomClaimedSection.Unclaimed(section, claimed.Select(claim => claim.Name)), graph);
            FathomConfigurationKeys.Refuse(section);
        });
        // The configuration itself, by its name, so every node the tree composes holds its own live section --
        // and [FromKeyedServices("Fathom")] IConfiguration injects it. The section named here is the one, also when a
        // verb before this call left the host's own under the name.
        services.Replace(ServiceDescriptor.KeyedSingleton(FathomConfiguration.Section, section));

    }

    /// <summary>
    /// <b>Add SNMP, bound to a section of configuration</b> — the devices without the tree: what
    /// <see cref="AddSnmp(IServiceCollection, Func{SnmpMib, SnmpMib}?)"/> adds, with the graph read from
    /// <paramref name="section"/> as <c>AddFathom</c> reads it.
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
    /// <b>Add SNMP</b>: the process's <see cref="SnmpEngine"/> (its sockets, engine ID, v3 engine cache and each target's
    /// pipeline), the channel factory, the MIB corpus and the configuration graph, and every device the configuration
    /// declares as a keyed channel and, with <see cref="SnmpBuilderExtensions.AddClient{TClient}(ISnmpBuilder)"/>, a keyed
    /// module client. No tree, no plane, no polling: what an application that only talks to devices needs, as
    /// <c>AddHttpClient</c> is to a web stack. <c>AddFathom</c> adds the
    /// environment on top. In a host the host's own configuration is the configuration, under its
    /// <see cref="FathomConfiguration.Section"/>; without one, the graph is what the fluent verbs write in code.
    /// </summary>
    /// <remarks>Dispose the container with <c>await using</c>, as <c>AddFathom</c> says.</remarks>
    /// <param name="services">The collection.</param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    /// <returns>The builder, for the clients and channel defaults it takes.</returns>
    public static ISnmpBuilder AddSnmp(
        this IServiceCollection services, Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The graph and this call's MIB words are every call's; everything beneath is said once, however many verbs
        // reach here (each of AddSnmpTarget, AddSnmpAgent, AddSnmpChannelDecorator does), so a thousand targets declared
        // in code leave one validator, one binding and one of each registration, not a thousand (design review DI-09).
        services.AddSnmpOptionsGraph();
        services.AddSnmpMib(mib);
        if (services.Any(static descriptor => descriptor.ServiceType == typeof(SnmpAdded))) return new SnmpBuilder(services);
        services.AddSingleton<SnmpAdded>();

        // The library-author pattern: bind from the container's IConfiguration and register the change token source, so
        // consumers get IOptionsMonitor. The configuration is asked for when the options are made, not looked for among
        // the registrations now: AddSnmp() before the host's configuration is registered binds it all the same, and
        // whether the Fathom section is read no longer depends on the order of two calls (design review DI-08). A
        // section bound explicitly registered its own source, and is the one read.
        if (!services.Any(static descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<FathomConfiguration>) && descriptor.ImplementationType != typeof(FathomSecretChanges)))
        {
            services.AddSingleton<IOptionsChangeTokenSource<FathomConfiguration>>(provider =>
                new ConfigurationChangeTokenSource<FathomConfiguration>(Options.DefaultName, provider.GetRequiredService<IConfiguration>()));
            services.AddOptions<FathomConfiguration>().Configure<IConfiguration, IEnumerable<FathomClaimedSection>>((graph, root, claimed) =>
            {
                FathomConfigurationKeys.Bind(FathomClaimedSection.Unclaimed(root.GetSection(FathomConfiguration.Section), claimed.Select(claim => claim.Name)), graph);
                FathomConfigurationKeys.Refuse(root.GetSection(FathomConfiguration.Section));
            });
            services.TryAddKeyedSingleton<IConfiguration>(FathomConfiguration.Section, (provider, _) => provider.GetRequiredService<IConfiguration>().GetSection(FathomConfiguration.Section));
        }


        // The clock, so everything that polls, stamps or breaks reads one it can be handed a fake of; a host
        // that registered its own keeps it.
        services.TryAddSingleton(TimeProvider.System);
        // Resilience: the framework's builder, with its telemetry on the host's logging and meter and its
        // clock from the container, is what the channel factory shapes per target.
        services.AddResiliencePipelineRegistry<string>();
        services.AddResilienceEnricher();
        // Polly says every attempt at Information and every failed one at Error, naming no target; Fathom's pipelines
        // are named for their target and their telemetry is Debug, Fathom saying failures under its own ids (beta DEV-005).
        services.Configure<Polly.Telemetry.TelemetryOptions>(telemetry =>
        {
            Func<Polly.Telemetry.SeverityProviderArguments, Polly.Telemetry.ResilienceEventSeverity>? theirs = telemetry.SeverityProvider;
            telemetry.SeverityProvider = arguments => arguments.Source.PipelineName == FathomResilience.PipelineName || theirs is null
                ? FathomResilience.Severity(arguments)
                : theirs(arguments);
        });
        // The meter, from the host's factory (registered here too, idempotently, for a container without a host).
        services.AddMetrics();
        services.TryAddSingleton(provider =>
        {
            var metrics = new FathomMetrics(provider.GetService<System.Diagnostics.Metrics.IMeterFactory>());
            IOptionsMonitor<FathomConfiguration> options = provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>();
            // Telemetry:PerDevice, now and after every change; a change that does not validate never arrives here.
            void Take(FathomConfiguration next) => metrics.PerDevice = next.Telemetry?.PerDevice ?? false;
            Take(options.CurrentValue);
            options.OnChange(Take);
            return metrics;
        });
        // Discovered targets: the framework's resolver with its providers in order -- the Services: section of
        // configuration, then a bare hostname through DNS A/AAAA, then pass-through -- and the discovery that
        // follows what the configuration names.
        //
        // No DNS SRV provider, by decision (2026-12-01): it was the only source that asked an estate to publish
        // records of its own (_snmp._udp.<service>.<suffix>) -- a convention of service meshes, where the
        // platform writes those records, rather than of network estates, where nobody does. Every other source
        // names what it reaches without anything to author: the Services: section is a list, a hostname is a
        // name already in DNS, a network in CIDR notation is a sweep.
        // A container with no configuration of its own gets an empty one, so the providers that read the Services:
        // section can be built (the framework's takes IConfiguration from the container and nowhere else), and the
        // binding above reads nothing from it. A host's own, registered before or after, is the one resolved.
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
            provider.GetService<ILoggerFactory>(),
            provider.GetService<System.Diagnostics.Metrics.IMeterFactory>()));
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
        services.TryAddSingleton<IUsmUserStore>(provider => new SnmpGraphUsmUserStore(
            provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>(), provider.GetRequiredService<FathomSecretReader>()));
        // What the taxonomy marks Secret is erased from a log the moment a host enables redaction; a host
        // that maps the classification itself, later, wins.
        services.AddRedaction(redaction => redaction.SetRedactor<ErasingRedactor>(FathomTaxonomy.Secret));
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
        // What makes the configuration: the last one that validated stays in force when a change does not (event
        // 1027), so every reader of the options monitor -- injected channels and clients first -- keeps working.
        services.TryAddSingleton<FathomOptionsFactory>();
        services.TryAddSingleton<IOptionsFactory<FathomConfiguration>>(provider => provider.GetRequiredService<FathomOptionsFactory>());
        services.TryAddSingleton<ISnmpChannelFactory, SnmpChannelFactory>();
        services.TryAddSingleton<ISnmpNotificationReceiverFactory, SnmpNotificationReceiverFactory>();
        services.TryAddSingleton<ISnmpAgentHostFactory, SnmpAgentHostFactory>();


        // Named things are keyed services, one registration answering any key from the live configuration.
        // [FromKeyedServices("core-1")] ISnmpChannel is the device that name means -- a profile, a target in the tree when
        // there is one, or a target the graph declares -- as a view that follows it: one per name, owning nothing, so the
        // container keeps no disposable per resolution and a reload that recomposes the device is followed. An unknown
        // name is a clear error at resolution; the container cannot validate a key it has never seen.
        services.TryAddSingleton<FathomNamedChannels>();
        services.TryAddKeyedSingleton<ISnmpChannel>(KeyedService.AnyKey, (provider, key) => FathomNamedChannel.Following(provider, key));
        // An agent's listener and a receiver by name are views too, for the same reason: the factory closes and opens the
        // real one as the configuration changes, and a singleton that held the first would be a closed one after a reload.
        services.TryAddKeyedSingleton<ISnmpListener>(KeyedService.AnyKey, (provider, key) => FathomNamedListener.Following(provider.GetRequiredService<ISnmpAgentHostFactory>(), Named(key)));
        services.TryAddKeyedSingleton<ISnmpNotificationReceiver>(KeyedService.AnyKey, (provider, key) => FathomNamedReceiver.Following(provider.GetRequiredService<ISnmpNotificationReceiverFactory>(), Named(key)));

        // What the configuration declares runs with the host: the agents bind and the receivers open when it starts.
        services.AddHostedService<SnmpHostedConfiguration>();
        // Secrets are read again on their store's cadence, from the host's start.
        services.AddHostedService<FathomSecretRefresh>();

        return new SnmpBuilder(services);
    }

    // Said once: the markers that AddSnmp, and the graph beneath it, have been added to a collection.
    private sealed class SnmpAdded;

    private sealed class SnmpGraphAdded;

    // A keyed service's key, as the name in the configuration it means.
    internal static string Named(object? key) => key as string
        ?? throw new InvalidOperationException($"a keyed SNMP service is keyed by its name in the configuration; '{key}' is not a name");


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


    /// <summary>
    /// The graph itself: its options and the validator that walks it. Every verb that writes the graph reaches
    /// this, so a graph declared through any one verb — a MIB directory and nothing else — is validated at
    /// start like every other; <c>TryAddEnumerable</c> makes the second and hundredth call free.
    /// </summary>
    internal static IServiceCollection AddSnmpOptionsGraph(this IServiceCollection services)
    {
        // Validated at start on every path, the fluent one included; the annotations on the graph are rules. Said once:
        // each saying adds a validator that runs on every making of the options.
        if (!services.Any(static descriptor => descriptor.ServiceType == typeof(SnmpGraphAdded)))
        {
            services.AddSingleton<SnmpGraphAdded>();
            Validated(services.AddOptions<FathomConfiguration>());
        }

        // The top-level targets join the default environment once every Configure has written the graph, so every reader
        // of environments -- the validator first -- finds them there.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<FathomConfiguration>, FathomTargetsFolded>());
        // The secret-protection boundary always has an occupant, so the subsystem is never dark: by default it
        // is the protector that can read nothing and says so (C5). AddFathomSecretProtection replaces it. The one
        // reader of the graph's secrets sits over whichever it is, and the validator reads through it, so a token
        // nothing can open is a fault of the configuration, reported with every other.
        services.TryAddSingleton<IFathomSecretProtector>(UncomposedSecretProtector.Instance);
        services.TryAddSingleton<FathomSecretStores>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOptionsChangeTokenSource<FathomConfiguration>, FathomSecretChanges>());
        services.TryAddSingleton(provider => new FathomSecretReader(provider.GetRequiredService<IFathomSecretProtector>, provider.GetRequiredService<FathomSecretStores>()));
        services.TryAddEnumerable(ServiceDescriptor
            .Singleton<IValidateOptions<FathomConfiguration>, FathomEnvironmentGraphValidator>(
                provider => new FathomEnvironmentGraphValidator(provider.GetRequiredService<FathomSecretReader>())));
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

        services.AddSnmp();                                                                 // first, so what code says is said after the file
        services.Configure<FathomConfiguration>(options => options.ChannelDecorators.Add(decorate));
        return services;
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
            provider.GetService<SnmpEngine>()?.Identity ?? provider.GetService<SnmpEngineIdentity>(),
            provider.GetService<FathomMetrics>()));

        services.AddSnmp();
        return services;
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
        services.AddSnmp();                                                                 // first, so what code says is said after the file
        services.Configure<FathomConfiguration>(options =>
        {
            if (!options.Agents.TryGetValue(name, out SnmpAgentOptions? declared))
                options.Agents[name] = declared = new SnmpAgentOptions();

            declared.Agent = agent;
            configure?.Invoke(declared);
        });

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

        services.AddSnmp();                                                                 // first, so what code says is said after the file
        services.Configure<FathomConfiguration>(options => options.Target(name, address, configure));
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
        where TClient : MibClient, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSnmp().AddClient<TClient>();
        return services;
    }

    /// <summary>
    /// <b>A module's client for one device, declared here</b> — <c>AddGrpcClient&lt;TClient&gt;("name", …)</c>'s shape: the
    /// device written to the top-level <c>Targets</c> (<see cref="AddSnmpTarget"/>), injected as
    /// <c>[FromKeyedServices("bench")] AcmeFanMib.Client</c>; the only device declared with its client is
    /// also injected by the client's type alone, and a name known at run time is <c>factory.Create&lt;AcmeFanMib.Client&gt;("bench")</c>.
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
        where TClient : MibClient, IMibClient<TClient>
    {
        ISnmpTargetBuilder builder = services.AddSnmpTarget(name, address, configure);
        services.AddSnmpClient<TClient>();
        services.AddSingleton(new MibClientDevice<TClient>(name));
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

        services.AddSnmp();                                                                 // first, so what code says is said after the file
        services.Configure<FathomConfiguration>(options =>
        {
            if (!options.Receivers.TryGetValue(name, out SnmpReceiverOptions? receiver))
                options.Receivers[name] = receiver = new SnmpReceiverOptions();
            configure?.Invoke(receiver);
        });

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
    public static UncomposedSecretProtector Instance { get; } = new();

    private const string Compose =
        "no secret protection is composed: call AddFathomSecretProtection(...) with the same passphrase the export used";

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
