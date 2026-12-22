// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fathom;

/// <summary>
/// <b>Add the environment.</b> Everything <see cref="SnmpServiceCollectionExtensions.AddSnmp(IServiceCollection, Func{SnmpMib, SnmpMib}?)"/>
/// registers, and on it one tree of environments for the process — so a consumer injects <see cref="FathomEnvironments"/>
/// (or any face of it) and never assembles anything.
/// </summary>
/// <remarks>
/// Every verb writes the one <see cref="FathomConfiguration"/> graph, which is what makes the fluent face
/// and the file face the same face. The <c>FA1001</c> analyzer refuses to compile a composition verb that
/// does not.
/// </remarks>
public static class FathomServiceCollectionExtensions
{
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
        SnmpServiceCollectionExtensions.Bound(services, section);
        return services.AddFathom(mib);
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
    /// <b>Add the environment: SNMP, and the tree on it.</b> Everything <see cref="SnmpServiceCollectionExtensions.AddSnmp(IServiceCollection, Func{SnmpMib, SnmpMib}?)"/>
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


        // What the tree measures, on the host's meter factory (registered by AddSnmp).
        services.TryAddSingleton<FathomEnvironmentMetrics>();

        services.TryAddSingleton(provider =>
        {
            ILoggerFactory? loggers = provider.GetService<ILoggerFactory>();
            ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();

            IOptionsMonitor<FathomConfiguration> options = provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>();
            FathomDiscovery discovery = provider.GetRequiredService<FathomDiscovery>();
            SnmpMibSource corpus = provider.GetRequiredService<SnmpMibSource>();
            FathomEnvironments root = FathomEnvironmentComposition.Compose(
                provider.GetRequiredService<FathomSecretReader>(),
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
                provider.GetService<FathomEnvironmentMetrics>(),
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
            // A change the options refuse never reaches the tree, and the options say nothing of it: said here (beta DEV-003).
            foreach (IOptionsChangeTokenSource<FathomConfiguration> source in provider.GetServices<IOptionsChangeTokenSource<FathomConfiguration>>())
                root.Following(Refusals(source, provider.GetRequiredService<IOptionsFactory<FathomConfiguration>>(), loggers));
            provider.GetService<FathomEnvironmentMetrics>()?.Targets(() => root.Targets.Count);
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
            if (!FathomSettlement.Pulls(options.CurrentValue))
                throw new InvalidOperationException(
                    "nothing is polled: no level of any environment declares a variable naming the objects to poll, so there "
                    + "is no data plane to hand out. Add `Variables: [ { Objects: [sysUpTime] } ]` to an environment, a scope or a target, or construct new FathomDataPlane(root, plan) yourself.");
            // A reader that falls behind says so where the sinks say they started and failed, and counts it for the meter.
            // Each target answers the declared plan with its own variables, and the root follows the tree, so a changed
            // variable recomposes its targets and the plane re-routes beneath every reader.
            FathomDataPlane plane = new(root.Observe(FathomPollPlan.Declared), provider.GetService<ILoggerFactory>()?.CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, null)));
            provider.GetService<FathomEnvironmentMetrics>()?.Readers(() => plane.Readers);
            provider.GetService<FathomEnvironmentMetrics>()?.Dropped(() => plane.DroppedCount);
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
        services.TryAddSingleton<IFathomChannelLender, FathomTreeLender>();
        services.TryAddKeyedTransient<IFathomTargetNode>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<FathomEnvironments>().Targets[SnmpServiceCollectionExtensions.Named(key)]);
        services.TryAddKeyedTransient<IFathomEnvironment>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<FathomEnvironments>()[SnmpServiceCollectionExtensions.Named(key)]);
        services.TryAddKeyedTransient<FathomEnvironment>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<FathomEnvironments>()[SnmpServiceCollectionExtensions.Named(key)]);

        return services;
    }

    // A host's configuration followed for what the options would refuse: each change is bound and validated as the
    // options will be, and a refusal is event 1027 naming the key, as the context's own layer says it; the tree keeps the
    // last good configuration, as the options do. One file edit raises its token twice, so a reason is said once until
    // the configuration changes to another (or validates again: 1028).
    private static IDisposable Refusals(IOptionsChangeTokenSource<FathomConfiguration> source, IOptionsFactory<FathomConfiguration> made, ILoggerFactory? loggers)
    {
        ILogger log = loggers?.CreateLogger("Fathom.Configuration") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        string? said = null;
        return ChangeToken.OnChange(source.GetChangeToken, () =>
        {
            try
            {
                _ = made.Create(Options.DefaultName);
                if (Interlocked.Exchange(ref said, null) is not null) FathomLog.ConfigurationChangeTaken(log);
            }
            catch (Exception refused) when (refused is OptionsValidationException or InvalidOperationException or FormatException or ArgumentException)
            {
                if (!string.Equals(Interlocked.Exchange(ref said, refused.Message), refused.Message, StringComparison.Ordinal))
                    FathomLog.ConfigurationChangeRefused(log, refused.Message);
            }
        });
    }
}
