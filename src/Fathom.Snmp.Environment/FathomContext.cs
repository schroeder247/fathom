// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The absolute root: a configuration, realised — as a host over a configuration manager.</b> Hand it the
/// configuration in any of its forms — the options graph a fluent chain built, a configuration section a YAML or
/// JSON file bound, a dictionary a PowerShell hashtable is — and it holds everything the configuration describes,
/// composed: the <see cref="Environments"/>, the <see cref="Plane"/> the <c>watches</c> section declares, the
/// <see cref="Channels"/> to every device by name, the named <see cref="Receivers"/> and <see cref="Agents"/>, the <see cref="Mib"/>. A
/// shell session's current context is one of these; an application that already has a host calls
/// <c>AddFathom()</c> on its builder, its own configuration is the configuration, and <see cref="Over"/> is the context
/// over that host — borrowed, where <c>From</c>'s is owned.
/// </summary>
/// <remarks>
/// <para>
/// <b>The context is the configuration, and it is the host.</b> It implements
/// <see cref="IConfigurationManager"/> — the framework's live, mutable configuration root, the one a host
/// builder exposes as <c>Configuration</c> — so it reads like any configuration
/// (<c>context["Environments:lab:Variables:0:Interval"]</c>), carries the reload token, and takes new sources while running:
/// <c>context.AddJsonFile(path, reloadOnChange: true)</c> layers a file over the configuration, live, and every
/// part of the SDK bound to it follows. Its top layer is a <see cref="FathomConfigurationSource"/>, the configuration's
/// own provider, so <see cref="Set(string, object?)"/> writes a key — a value, or a whole section as a
/// dictionary — validates the configuration as it would then stand, and announces the change. Over a configuration
/// that is a tree the write replaces that section; over a live source (a followed file) it layers by name,
/// and a list — whose items have no names to layer by — is the writing layer's whole. It implements
/// <see cref="IHost"/> — <see cref="Services"/>, <see cref="StartAsync"/>, <see cref="StopAsync"/> — so what
/// the configuration declares runs with it: starting the context starts the plane, binds the agents and opens
/// the receivers; stopping it stops them, gracefully, within the host's shutdown timeout.
/// </para>
/// <para>
/// It is built empty: no <c>appsettings.json</c>, no environment variables, no console logging, and no
/// console lifetime — but with log redaction enabled, so a provider added through <c>services</c> receives every
/// <c>[Secret]</c>-classified value erased. A context is embedded in a process that owns its own signals, a shell or a test or an
/// application host, and must not answer Ctrl+C for it. Validation happens before anything starts: a typo
/// in the configuration stops it here, with the path to the typo.
/// </para>
/// <para>
/// <b>Threads and ownership.</b> Safe to share. Reads go to parts that are themselves safe to share; writes
/// (<c>Set</c>, <c>Reload</c>) are taken one at a time, each validated whole and in force when its call returns, so
/// writers on several threads never mix and none is lost. The context owns everything it composed: disposing it
/// stops the polls, closes the agents, the receivers and the sockets, and ends every stream read from it.
/// </para>
/// </remarks>
public sealed partial class FathomContext : IHost, IConfigurationManager, IAsyncDisposable
{
    private readonly ConfigurationManager _configuration;
    private readonly IHost _host;
    private readonly FathomConfigurationProvider _writable;
    private readonly bool _borrowed;
    private int _started;

    private readonly FathomLayeredProvider? _base;

    private FathomContext(ConfigurationManager configuration, IHost host, FathomConfigurationProvider writable, FathomLayeredProvider? layered, bool borrowed = false)
    {
        _configuration = configuration;
        _host = host;
        _writable = writable;
        _base = layered;
        _borrowed = borrowed;
    }

    /// <summary>The context a configuration describes.</summary>
    /// <param name="configuration">
    /// The configuration, as an <see cref="IConfiguration"/> — a file's <c>Fathom</c> section, bound; a configuration
    /// root that holds a <c>Fathom</c> section (read as that section, its providers kept so every effective key can
    /// name its source: <see cref="GetEffectiveConfiguration"/>); or another context, to build on.
    /// </param>
    /// <param name="services">What else the host should hold — logging providers, most often.</param>
    public static FathomContext From(IConfiguration configuration, Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // A root holding a Fathom section -- a host's own configuration, a file with its environment variables --
        // is read as that section. Never ambiguous: Fathom is not a key of the graph, so a root that says it was
        // refused as a typo before. The root is kept for one reason: its providers are what name a key's source.
        IConfigurationRoot? origin = null;
        if (configuration is IConfigurationRoot root && root.GetSection(FathomConfiguration.Section) is { } fathom && fathom.Exists()
            && root.Providers.All(provider => provider is not FathomConfigurationProvider))
        {
            if (FathomConfigurationKeys.Valued(fathom) is { } valued) throw new InvalidOperationException(valued);
            origin = root;
            configuration = fathom;
        }

        // A configuration that is a tree -- a hashtable, an options graph, a parsed dictionary -- is the context's
        // own: held as its writable tree, so a section written replaces that section. Layered as a base, the
        // framework would merge the write into it key by key, and a list's keys are its indices: a user written
        // over two would take the first one's keys and leave the second.
        if (configuration is IConfigurationRoot { Providers: var providers } && providers.ToList() is [FathomConfigurationProvider tree])
            return From((System.Collections.IDictionary)tree.Snapshot()!, services);

        var manager = new ConfigurationManager();
        // A live configuration -- a followed file, another context -- is the base; the context's own writable layer
        // sits over it, so a write shadows the base's key and a save to the file still reaches the tree. Layered
        // through FathomLayeredSource rather than AddConfiguration so a list the layer writes is the layer's
        // whole: the base's items at that key are hidden, never merged with the written ones by position.
        var writable = new FathomConfigurationSource();
        manager.Sources.Add(new FathomLayeredSource(configuration, writable, origin));
        manager.Sources.Add(writable);
        FathomContext context = Realise(manager, services);
        context._origin = origin;
        return context;
    }

    /// <summary>The context a configuration describes.</summary>
    /// <param name="configuration">The configuration, as the options graph a fluent chain built.</param>
    /// <param name="services">What else the host should hold.</param>
    public static FathomContext From(FathomConfiguration configuration, Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // A dictionary holds what a file could hold, and a lambda is not that. Refused here, by name, because
        // the alternative is a condition that vanished in the round trip and a policy that selected nothing.
        if (Uncarried(configuration) is { } lost)
            throw new InvalidOperationException(
                $"{lost}: this condition is a lambda, which a configuration cannot carry -- FathomContext.From reads the "
                + "graph as a configuration. Write it as text (When: \"Tag(\"role\") == \"core\"\"), or compose through "
                + "services.AddFathom(...), which holds the graph itself and keeps the lambda.");

        // The same for a pipeline's strategies in code: Polly's builder is code, and a dictionary cannot carry it.
        foreach ((string name, FathomResilienceOptions pipeline) in configuration.Resilience)
        {
            if (pipeline.Strategies is not null)
                throw new InvalidOperationException(
                    $"Fathom:Resilience:{name}: these strategies are code on Polly's builder, which a configuration cannot carry -- "
                    + "FathomContext.From reads the graph as a configuration. State them as keys (Retry, Timeout, CircuitBreaker, "
                    + "RateLimiter), or compose through services.AddFathom(...), which holds the graph itself and keeps the code.");
        }

        // Through its dictionary, so a fluent configuration takes the one path a file takes -- binder, validator and all.
        return From((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration), services);
    }

    /// <summary>The first policy or watch whose condition only code can hold; <see langword="null"/> when none.</summary>
    private static string? Uncarried(FathomConfiguration configuration)
    {
        foreach ((string name, FathomPolicyOptions policy) in configuration.Policies)
        {
            if (policy.Condition is not null) return $"Fathom:Policies:{name}:When";
            if (policy.ObservedCondition is not null) return $"Fathom:Policies:{name}:Observed";
        }

        foreach ((string name, FathomWatchOptions watch) in configuration.Watches)
            if (watch.Rule is not null) return $"Fathom:Watches:{name}:Where";
        return null;
    }

    /// <summary>The context a configuration describes.</summary>
    /// <param name="configuration">The configuration, as a dictionary — a PowerShell hashtable, a parsed file. Held live: a write to the context writes this tree.</param>
    /// <param name="services">What else the host should hold.</param>
    public static FathomContext From(System.Collections.IDictionary configuration, Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var manager = new ConfigurationManager();
        manager.Sources.Add(new FathomConfigurationSource(configuration));
        return Realise(manager, services);
    }

    /// <summary>
    /// <b>The context of a host an application built</b> — borrowed, not owned. A host composed with <c>builder.AddFathom()</c>
    /// holds Fathom's writable layer over its own <c>Fathom</c> configuration, and this is the context over it: a write
    /// through <see cref="Set(string, object?)"/> is the host's configuration written, and the host's tree follows, as the
    /// API's <c>PUT /configuration</c> and a shell attached to the host write it — one write, to one provider. The host is
    /// the application's: a borrowed context never starts, stops or disposes it (design/SERVER-DESIGN.md §13).
    /// </summary>
    /// <param name="host">A host composed with <c>builder.AddFathom()</c>.</param>
    /// <exception cref="InvalidOperationException">The host's configuration has no writable layer for Fathom: it was composed with <c>services.AddFathom()</c>.</exception>
    public static FathomContext Over(IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        // The configuration the SDK bound, keyed by the section's name, with the writable layer on top of it.
        if (host.Services.GetKeyedService<IConfiguration>(FathomConfiguration.Section) is not ConfigurationManager configuration
            || ((IConfigurationRoot)configuration).Providers.OfType<FathomConfigurationProvider>().LastOrDefault() is not { } writable)
        {
            throw new InvalidOperationException(
                "this host's configuration has no writable layer for Fathom, so there is no context to write it through: compose the "
                + "host with builder.AddFathom() on its builder, not services.AddFathom(), and its own Fathom configuration gains one");
        }

        var context = new FathomContext(configuration, host, writable, ((IConfigurationRoot)configuration).Providers.OfType<FathomLayeredProvider>().LastOrDefault(), borrowed: true)
        {
            _claimed = [.. host.Services.GetServices<FathomClaimedSection>().Select(claim => claim.Name)],
            _origin = host.Services.GetService<IConfiguration>() as IConfigurationRoot,
        };
        return context;
    }

    // What opens an encrypted secret here: the host's one reader, so a token is opened once whoever asks.
    private FathomSecretReader Secrets => _host.Services.GetRequiredService<FathomSecretReader>();

    private static FathomContext Realise(ConfigurationManager configuration, Action<IServiceCollection>? services)
    {
        // Empty, deliberately: no appsettings, no environment, no console logging, no console lifetime.
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            Configuration = configuration,
            DisableDefaults = true,
        });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
        builder.Services.AddSingleton<IHostLifetime, EmbeddedLifetime>();               // the process owns its signals, not this context
        var accessor = new FathomContextAccessor();
        builder.Services.AddSingleton(accessor);                                          // the context, reachable from inside its own container once it exists
        services?.Invoke(builder.Services);
        // Validated before anything is composed, so a typo stops here -- the sections the caller's parts claim
        // (AddFathomSection, read from the collection, before any provider exists) left to them.
        string[] claimed = [.. FathomClaimedSection.In(builder.Services).Select(claim => claim.Name)];
        FathomConfiguration.Bind(configuration, claimed);
        builder.Services.AddFathom(configuration).AddSnmpNotificationSender();
        // The context IS the host here, so it decides what the library may not: whatever provider the caller
        // adds -- a shell's streams, a console -- receives every [Secret]-classified value erased (AddFathom
        // registers the redactor; a host enables it). An application host that calls AddFathom decides for itself.
        builder.Logging.EnableRedaction();

        var context = new FathomContext(
            configuration,
            Built(builder),
            ((IConfigurationRoot)configuration).Providers.OfType<FathomConfigurationProvider>().Last(),
            ((IConfigurationRoot)configuration).Providers.OfType<FathomLayeredProvider>().LastOrDefault());
        accessor.Context = context;
        context._claimed = claimed;
        context.Follow();
        return context;
    }

    // The host, its configuration checked once more now that a container holds what opens an encrypted secret (the
    // host's own logging reads the options as it is built), and refused in the words every other fault here is.
    private static IHost Built(HostApplicationBuilder builder)
    {
        try { return builder.Build(); }
        catch (Microsoft.Extensions.Options.OptionsValidationException refused)
        {
            throw new InvalidOperationException(FathomEnvironmentGraphValidator.Describe(refused.Failures), refused);
        }
    }

    // A followed configuration's change is validated as the start was, and a refused one is said where the host logs,
    // naming the key (M8): from here for a context that built its host, and from the start of a host composed with
    // builder.AddFathom(), whose own configuration is the one followed.
    internal void Follow()
    {
        if (_base is not { } followed) return;
        followed.Claimed = _claimed;
        followed.Secrets = Secrets;
        followed.Composes = Composes;
        ILogger logger = _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Fathom.Configuration");
        followed.Reported = refusal =>
        {
            if (refusal is null) FathomLog.ConfigurationChangeTaken(logger);
            else FathomLog.ConfigurationChangeRefused(logger, refusal.Message);
        };
    }

    // ── the configuration, written ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Write a key of the configuration — a value, or a whole section as a dictionary or list — validated as the
    /// configuration would then stand, then announced: everything bound to the context re-binds. A
    /// <see langword="null"/> removes the key. A refused write throws naming what is wrong and changes nothing.
    /// </summary>
    /// <param name="key">The key, sections joined by <c>:</c>: <c>Environments:lab:Interval</c>, <c>Environments:lab:Variables:0:Objects:0</c>, <c>Environments:lab:Scopes:dc-a:Targets:core-1:Community</c>.</param>
    /// <param name="value">What to write.</param>
    public void Set(string key, object? value) => Set(new Dictionary<string, object?> { [key] = value });

    /// <summary>Write several keys as one change: validated together, announced once.</summary>
    /// <param name="keys">The keys and what to write at each.</param>
    public void Set(System.Collections.IDictionary keys) => Set(keys, null);

    /// <summary>
    /// <see cref="Set(System.Collections.IDictionary)"/>, judged before it is taken: <paramref name="refuses"/> is handed what
    /// would send which community where, now and as the write would leave it, and says why not, or <see langword="null"/>.
    /// </summary>
    /// <param name="keys">The keys and what to write at each.</param>
    /// <param name="refuses">Why the change is refused, given the places a community goes now and would go; <see langword="null"/> to take it.</param>
    /// <returns>Why it was refused, nothing having changed; <see langword="null"/> when it was written.</returns>
    internal string? Set(System.Collections.IDictionary keys, Func<IReadOnlyCollection<FathomDisclosure>, IReadOnlyCollection<FathomDisclosure>, string?>? refuses)
    {
        ArgumentNullException.ThrowIfNull(keys);
        lock (_writable.Commit)
        {
            object? before = _writable.Snapshot();
            List<string> remembered = [];
            IReadOnlyCollection<FathomDisclosure> sent = refuses is null ? [] : Discloses(Configuration);
            try
            {
                foreach (System.Collections.DictionaryEntry entry in keys)
                {
                    string key = Convert.ToString(entry.Key, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                    // Into one item of a base's list: the layer takes that list as it stands first, so it owns it
                    // whole and the one key changes in place -- no item is lost, and none mixes with another.
                    if (_base is { } layered)
                    {
                        if (layered.Remember(key) is { } path) remembered.Add(path);
                        layered.Adopt(key, _writable);
                    }

                    // Removed over a live base: the layer hides the base's key, so a followed file's target can be removed
                    // too. An item of a list is the layer's own list by now (Adopt), and is simply taken out of it.
                    bool item = int.TryParse(key[(key.LastIndexOf(ConfigurationPath.KeyDelimiter, StringComparison.Ordinal) + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
                    _writable.Write(key, entry.Value ?? (_base is not null && !item ? FathomConfigurationProvider.Removed : null));
                }
                FathomConfiguration next = FathomConfiguration.Bind(_configuration, _claimed, Secrets);     // the whole configuration, as it would stand
                Composes(next);
                if (refuses?.Invoke(sent, Discloses(next)) is { } refusal)
                {
                    Undo();
                    return refusal;
                }
            }
            catch
            {
                Undo();
                throw;
            }

            _writable.Announce();                                                        // the root's token, then every IOptionsMonitor
            return null;

            void Undo()                                                                  // a refused write changes nothing
            {
                foreach (string path in remembered) _base!.Forget(path);
                _writable.Restore(before);
            }
        }
    }

    /// <summary>
    /// Read the configuration it follows again, now, and drop every key written in place over it — what a caller does
    /// after saving those keys into the followed file, so the file is the whole configuration again. Validated as the
    /// configuration would then stand, announced once; a configuration given as a tree, which follows nothing, is
    /// left as it is.
    /// </summary>
    public void Reload()
    {
        if (_base is null) return;
        lock (_writable.Commit)
        {
            object? before = _writable.Snapshot();
            try
            {
                _origin?.Reload();                                                       // the files, read now: the base follows them at once
                _writable.Restore(null);
                Composes(FathomConfiguration.Bind(_configuration, _claimed, Secrets));
            }
            catch
            {
                _writable.Restore(before);
                throw;
            }

            _base.Forget();
            _writable.Announce();
        }
    }

    /// <summary>Whether keys have been written in place over the configuration it follows since it was read: what <see cref="Reload"/> would drop.</summary>
    public bool IsModified => _base is not null && _writable.Tree.Count > 0;

    /// <summary>
    /// Read the files it follows again, now, and name every key written in place that the files have changed as well since
    /// it was written, the two saying different things: what saving this context into the file would undo. Empty when a save
    /// loses nothing -- a change in the file to anything else is in the context already, beside what was written. A file that
    /// no longer validates is not taken, and <see cref="ConfigurationError"/> says why.
    /// </summary>
    /// <returns>The keys, <c>Environments:lab:Targets:core-1:Timeout</c>.</returns>
    /// <exception cref="InvalidDataException">A followed file does not parse.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1024:Use properties where appropriate", Justification = "it reads the files")]
    public IReadOnlyList<string> GetConflicts()
    {
        if (_base is null) return [];
        lock (_writable.Commit)
        {
            _origin?.Reload();                                                           // the base follows it at once
            // A followed file that does not parse is passed over by its provider, which keeps what it last read.
            if (_base.Unparsed() is { } unparsed) throw new InvalidDataException(unparsed);
            return _base.Conflicts(_writable);
        }
    }

    // Every place a configuration has a community sent.
    private IReadOnlyCollection<FathomDisclosure> Discloses(FathomConfiguration configuration)
        => FathomDisclosure.In(configuration, Services.GetRequiredService<SnmpMibSource>().For(configuration.Mibs), Secrets, Identities);

    // The graph's own store answers for the configuration in force, not for the one asked about, which says its users itself.
    private Func<IReadOnlyDictionary<string, Fathom.Snmp.UsmUser>>? Identities
        => Services.GetService<Fathom.Snmp.IUsmUserStore>() is { } identities and not SnmpGraphUsmUserStore ? identities.GetUsers : null;

    // Refuse a configuration that binds and that the tree could not follow -- a USM user nobody declares, an object no MIB
    // has -- before it is taken: taken, it would leave the tree as it was, answering for a configuration no longer there.
    private void Composes(FathomConfiguration next)
        => FathomSettlement.Check(
            next,
            Services.GetRequiredService<SnmpMibSource>().For(next.Mibs),
            Secrets,
            Identities);

    // ── what the configuration made ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Why the followed configuration's latest change was not taken — a saved file that does not validate, or one
    /// that went empty — while the last good configuration stays live; <see langword="null"/> while the configuration is
    /// the source's own. The same reason is logged as a warning (event 1027), naming the key.
    /// </summary>
    public Exception? ConfigurationError => _base?.Refused;

    /// <summary>
    /// The configuration, bound and validated, as it stands now — re-bound after every change — as a reader may see
    /// it: every <c>[Secret]</c> value (a community, a v3 passphrase or key) rendered by the host's redactor for
    /// <see cref="Snmp.FathomTaxonomy.Secret"/>, <c>***</c> by default, so a view or a serialisation of it never
    /// carries one (M12). The channels, the USM keys and the tree are composed from the configuration itself; handed
    /// to <see cref="FathomConfiguration.ToDictionary"/> — an export with its secrets, a configuration piped into a
    /// new context — this view is read as the configuration it views. Code that needs the credentials themselves
    /// takes the host's <c>IOptionsMonitor&lt;FathomConfiguration&gt;</c>, deliberately.
    /// </summary>
    public FathomConfiguration Options
    {
        get
        {
            FathomConfiguration configuration = Configuration;
            (FathomConfiguration Of, FathomConfiguration View)? seen = _view;
            if (seen is { } cached && ReferenceEquals(cached.Of, configuration)) return cached.View;
            FathomConfiguration view = FathomConfiguration.ToRedactedView(configuration, Redactor);
            _view = (configuration, view);
            return view;
        }
    }

    // The configuration itself, credentials and all: what composition binds.
    private FathomConfiguration Configuration => _host.Services.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue;

    // The redacted view of the latest configuration, made once per change.
    private (FathomConfiguration Of, FathomConfiguration View)? _view;

    // The host's redactor for a secret: the classification decides, and the host's registration renders.
    private Microsoft.Extensions.Compliance.Redaction.Redactor? Redactor
        => _host.Services.GetService<Microsoft.Extensions.Compliance.Redaction.IRedactorProvider>()?.GetRedactor(Snmp.FathomTaxonomy.Secret);

    /// <summary>
    /// The tree the configuration describes — the environments, indexed by name: <c>Environments["lab"]</c>, then a
    /// site, then a target. <c>Environments.Targets["core-1"]</c> finds a target wherever it is.
    /// </summary>
    public FathomEnvironments Environments => _host.Services.GetRequiredService<FathomEnvironments>();


    /// <summary>The data plane over the configuration's watches, or <see langword="null"/> when it watches nothing.</summary>
    public FathomDataPlane? Plane => FathomHostedConfiguration.Pulls(Configuration) ? _host.Services.GetRequiredService<FathomDataPlane>() : null;

    /// <summary>
    /// The state of everything the context polls, folded up from every poll beneath the plane: how many are
    /// running and answering, ticks and failures, the latest tick and the latest failure. Nothing when the
    /// configuration watches nothing. The same numbers leave through the host's meter; this is where a caller
    /// reads them without one.
    /// </summary>
    public FathomPollStatus Status => Plane?.Status ?? FathomPollStatus.None;

    /// <summary>A channel to any device the configuration declares, by its name, minted on demand — also keyed services: <c>[FromKeyedServices("uplink")] ISnmpChannel</c>.</summary>
    public ISnmpChannelFactory Channels => _host.Services.GetRequiredService<ISnmpChannelFactory>();

    /// <summary>The named receivers, opened on demand — also keyed services, and opened when the context starts.</summary>
    public ISnmpNotificationReceiverFactory Receivers => _host.Services.GetRequiredService<ISnmpNotificationReceiverFactory>();

    /// <summary>The named agents, bound on demand — also keyed services, and bound when the context starts.</summary>
    public ISnmpAgentHostFactory Agents => _host.Services.GetRequiredService<ISnmpAgentHostFactory>();

    /// <summary>Senders, one per manager a notification goes to.</summary>
    public ISnmpNotificationSenderFactory Senders => _host.Services.GetRequiredService<ISnmpNotificationSenderFactory>();

    /// <summary>The names the context answers in.</summary>
    public SnmpMib Mib => _host.Services.GetRequiredService<SnmpMib>();

    /// <summary>
    /// The modules the context knows as types: each compiled module's class, its tables' row types and its groups, by
    /// module name (<c>Types["ACME-FAN-MIB"].Class</c>) — what a table read hands its rows back as.
    /// </summary>
    public MibTypes Types => _host.Services.GetRequiredService<MibTypesSource>().Current;

    /// <summary>The host's services, for anything the properties above do not name.</summary>
    public IServiceProvider Services => _host.Services;

    /// <summary>The configuration as it stands, as a dictionary — what a shell hands back as a hashtable — its secrets withheld as <see cref="Options"/> withholds them.</summary>
    public IReadOnlyDictionary<string, object?> ToDictionary()
        => Redactor is { } redactor ? FathomConfiguration.ToRedactedDictionary(Configuration, redactor) : FathomConfiguration.ToRedactedDictionary(Configuration);

    // ── the host ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Start what the configuration declares: the plane, the agents, the receivers. Idempotent. A borrowed context
    /// (<see cref="Over"/>) starts nothing: its host is the application's to start.
    /// </summary>
    /// <param name="cancellationToken">Aborts the start.</param>
    public Task StartAsync(CancellationToken cancellationToken = default)
        => !_borrowed && Interlocked.Exchange(ref _started, 1) == 0 ? StartingAsync(cancellationToken) : Task.CompletedTask;

    // A host that failed before it resolved its hosted services cannot be stopped -- its StopAsync throws an
    // ArgumentNullException of its own, which used to replace the reason the start failed (M7). So a failed
    // start is not a started context: whatever did start is stopped here, quietly, and the caller gets the
    // start's own exception.
    private async Task StartingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _host.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Volatile.Write(ref _started, 0);
#pragma warning disable CA1031 // the start's exception is the one the caller is owed; a stop that cannot run has nothing to add
            try { await _host.StopAsync(CancellationToken.None).ConfigureAwait(false); }
            catch { }
#pragma warning restore CA1031
            throw;
        }
    }

    /// <summary>Stop what was started, gracefully, within the host's shutdown timeout. A borrowed context stops nothing.</summary>
    /// <param name="cancellationToken">Ends the grace.</param>
    public Task StopAsync(CancellationToken cancellationToken = default)
        => !_borrowed && Interlocked.Exchange(ref _started, 0) == 1 ? _host.StopAsync(cancellationToken) : Task.CompletedTask;

    /// <summary>
    /// Close the agents and the receivers this context runs, for the context that is about to take its place: one that listens
    /// on the same ports cannot start while this one holds them. Disposing the result opens them again, for when the other could not
    /// start after all; a context that is itself disposed needs nothing more. A borrowed context (<see cref="Over"/>) keeps its host's.
    /// </summary>
    public IDisposable ReleaseListeners()
    {
        if (_borrowed) return new Released(static () => { });
        object? before;
        lock (_writable.Commit)
        {
            before = _writable.Snapshot();
            foreach (string section in (string[])[nameof(FathomConfiguration.Agents), nameof(FathomConfiguration.Receivers)])
                _writable.Write(section, _base is null ? null : FathomConfigurationProvider.Removed);
            _writable.Announce();
        }

        return new Released(() =>
        {
            lock (_writable.Commit)
            {
                _writable.Restore(before);
                _writable.Announce();
            }
        });
    }

    private sealed class Released(Action again) : IDisposable
    {
        private Action? _again = again;

        public void Dispose() => Interlocked.Exchange(ref _again, null)?.Invoke();
    }

    // ── the configuration, as the framework reads and builds one ────────────────────────────────────────

    /// <summary>A key of the configuration, by its path: <c>context["Watch:Interval"]</c>. Setting it is <see cref="Set(string, object?)"/>.</summary>
    /// <param name="key">The key, sections joined by <c>:</c>.</param>
    /// <remarks>A key that reads a <c>[Secret]</c> value gives it as <see cref="Options"/> does; <see cref="GetSection"/> is the configuration's own face, for a binder.</remarks>
    public string? this[string key]
    {
        get => _configuration[key] is { } value && FathomConfiguration.IsSecretKey(key) ? FathomConfiguration.Mask(value, Redactor) : _configuration[key];
        set => Set(key, value);
    }

    /// <summary>A section of the configuration: <c>context.GetSection("Scopes")</c>.</summary>
    /// <param name="key">The section's key.</param>
    public IConfigurationSection GetSection(string key) => _configuration.GetSection(key);

    /// <summary>The configuration's top-level sections.</summary>
    public IEnumerable<IConfigurationSection> GetChildren() => _configuration.GetChildren();

    /// <summary>Raised when the configuration changes — a write, a source added, a file on disk saved.</summary>
    public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => ((IConfiguration)_configuration).GetReloadToken();

    /// <summary>
    /// The configuration's sources, live: add one and it is loaded and layered at once, everything bound to the
    /// context following. The framework's own memory source comes first, then the configuration the context was
    /// built from; the last is the writable layer <see cref="Set(string, object?)"/> writes.
    /// </summary>
    public IList<IConfigurationSource> Sources => _configuration.Sources;

    /// <summary>
    /// The files its configuration was read from, each as a full path, in the order they were read (a later one wins):
    /// the file <c>From(path)</c> or <c>Set-FathomContext -Path</c> named, and any beside it the configuration layers.
    /// Empty when the configuration was given in code or in the session. A followed file is still listed after it is
    /// deleted, as the context keeps its targets.
    /// </summary>
    public IReadOnlyList<string> Files => _origin is null
        ? []
        : [.. _origin.Providers.OfType<FileConfigurationProvider>().Select(file => Located(file.Source))];

    IDictionary<string, object> IConfigurationBuilder.Properties => ((IConfigurationBuilder)_configuration).Properties;

    IConfigurationBuilder IConfigurationBuilder.Add(IConfigurationSource source)
    {
        ((IConfigurationBuilder)_configuration).Add(source);
        return this;
    }

    IConfigurationRoot IConfigurationBuilder.Build() => _configuration;

    /// <summary>
    /// Stop what was started and end every poll, close every socket, release the configuration's sources. A borrowed
    /// context releases nothing: closing a console over a server never disposes the server.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_borrowed) return;
        await StopAsync().ConfigureAwait(false);
        if (_host is IAsyncDisposable disposable) await disposable.DisposeAsync().ConfigureAwait(false);
        else _host.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    // A context is embedded: a shell, a test or an application host owns the process's signals. The host's
    // default lifetime would hook Ctrl+C and SIGTERM for every context; this one hooks nothing.
    private sealed class EmbeddedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>
/// The context a container belongs to, from inside that container — what an HTTP endpoint mounted in it uses
/// to write the configuration: the one <c>FathomContext.From</c> built, or the one over a host composed with
/// <c>builder.AddFathom()</c>, held as the accessor is made. <see langword="null"/> in a host composed with
/// <c>services.AddFathom()</c>, which has no writable configuration of its own.
/// </summary>
public sealed class FathomContextAccessor
{
    /// <summary>The context, once it exists.</summary>
    public FathomContext? Context { get; internal set; }
}
