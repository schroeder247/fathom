// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The absolute root: a config, realised — as a host over a configuration manager.</b> Hand it the
/// config in any of its forms — the options graph a fluent chain built, a config section a YAML or
/// JSON file bound, a dictionary a PowerShell hashtable is — and it holds everything the config describes,
/// composed: the <see cref="Environments"/>, the <see cref="Plane"/> the <c>watches</c> section declares, the
/// <see cref="Channels"/> to every device by name, the named <see cref="Receivers"/> and <see cref="Agents"/>, the <see cref="Mib"/>. A
/// shell session's current Fathom host is one of these; an application that already has a host calls
/// <c>AddFathom()</c> on its builder, its own config is the config, and <see cref="Over"/> is the host
/// over that host — borrowed, where <c>From</c>'s is owned.
/// </summary>
/// <remarks>
/// <para>
/// <b>The Fathom host is the config, and it is the host.</b> It implements
/// <see cref="IConfigurationManager"/> — the framework's live, mutable configuration root, the one a host
/// builder exposes as <c>Configuration</c> — so it reads like any config
/// (<c>fathom["Environments:lab:Variables:0:Interval"]</c>), carries the reload token, and takes new sources while running:
/// <c>fathom.AddJsonFile(path, reloadOnChange: true)</c> layers a file over the config, live, and every
/// part of the SDK bound to it follows. Its top layer is a <see cref="FathomConfigSource"/>, the config's
/// own provider, so <see cref="Set(string, object?)"/> writes a key — a value, or a whole section as a
/// dictionary — validates the config as it would then stand, and announces the change. Over a config
/// that is a tree the write replaces that section; over a live source (a followed file) it layers by name,
/// and a list — whose items have no names to layer by — is the writing layer's whole. It implements
/// <see cref="IHost"/> — <see cref="Services"/>, <see cref="StartAsync"/>, <see cref="StopAsync"/> — so what
/// the config declares runs with it: starting the host starts the plane, binds the agents and opens
/// the receivers; stopping it stops them, gracefully, within the host's shutdown timeout.
/// </para>
/// <para>
/// It is built empty: no <c>appsettings.json</c>, no environment variables, no console logging, and no
/// console lifetime — but with log redaction enabled, so a provider added through <c>services</c> receives every
/// <c>[Secret]</c>-classified value erased. A host is embedded in a process that owns its own signals, a shell or a test or an
/// application host, and must not answer Ctrl+C for it. Validation happens before anything starts: a typo
/// in the config stops it here, with the path to the typo.
/// </para>
/// <para>
/// <b>Threads and ownership.</b> Safe to share. Reads go to parts that are themselves safe to share; writes
/// (<c>Set</c>, <c>Reload</c>) are taken one at a time, each validated whole and in force when its call returns, so
/// writers on several threads never mix and none is lost. The host owns everything it composed: disposing it
/// stops the polls, closes the agents, the receivers and the sockets, and ends every stream read from it.
/// </para>
/// </remarks>
public sealed partial class FathomHost : IHost, IConfigurationManager, IAsyncDisposable
{
    private readonly ConfigurationManager _configuration;
    private readonly IHost _host;
    private readonly FathomConfigProvider _writable;
    private readonly bool _borrowed;
    private enum Transition { Stop, Start, Dispose }

    private readonly Lock _lifetime = new();
    private Transition _last;
    private Task _transition = Task.CompletedTask;
    private bool _running; // Read and written only by the serialized transitions.

    private readonly FathomLayeredProvider? _base;

    private FathomHost(ConfigurationManager configuration, IHost host, FathomConfigProvider writable, FathomLayeredProvider? layered, bool borrowed = false)
    {
        _configuration = configuration;
        _host = host;
        _writable = writable;
        _base = layered;
        _borrowed = borrowed;
    }

    /// <summary>The host a config describes.</summary>
    /// <param name="configuration">
    /// The config, as an <see cref="IConfiguration"/> — a file's <c>Fathom</c> section, bound; a config
    /// root that holds a <c>Fathom</c> section (read as that section, its providers kept so every effective key can
    /// name its source: <see cref="GetEffectiveConfig"/>); or another host, to build on.
    /// </param>
    /// <param name="services">What else the host should hold — logging providers, most often.</param>
    public static FathomHost From(IConfiguration configuration, Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // A root holding a Fathom section -- a host's own config, a file with its environment variables --
        // is read as that section. Never ambiguous: Fathom is not a key of the graph, so a root that says it was
        // refused as a typo before. The root is kept for one reason: its providers are what name a key's source.
        IConfigurationRoot? origin = null;
        if (configuration is IConfigurationRoot root && root.GetSection(FathomConfig.Section) is { } section && section.Exists()
            && root.Providers.All(provider => provider is not FathomConfigProvider))
        {
            if (FathomConfigKeys.Valued(section) is { } valued) throw new InvalidOperationException(valued);
            origin = root;
            configuration = section;
        }

        // A config that is a tree -- a hashtable, an options graph, a parsed dictionary -- is the host's
        // own: held as its writable tree, so a section written replaces that section. Layered as a base, the
        // framework would merge the write into it key by key, and a list's keys are its indices: a user written
        // over two would take the first one's keys and leave the second.
        if (configuration is IConfigurationRoot { Providers: var providers } && providers.ToList() is [FathomConfigProvider tree])
            return From((System.Collections.IDictionary)tree.Snapshot()!, services);

        var manager = new ConfigurationManager();
        // A live config -- a followed file, another host -- is the base; the host's own writable layer
        // sits over it, so a write shadows the base's key and a save to the file still reaches the tree. Layered
        // through FathomLayeredSource rather than AddConfiguration so a list the layer writes is the layer's
        // whole: the base's items at that key are hidden, never merged with the written ones by position.
        var writable = new FathomConfigSource();
        manager.Sources.Add(new FathomLayeredSource(configuration, writable, origin));
        manager.Sources.Add(writable);
        FathomHost fathom = Realise(manager, services);
        fathom._origin = origin;
        return fathom;
    }

    /// <summary>The host a config describes.</summary>
    /// <param name="configuration">The config, as the options graph a fluent chain built.</param>
    /// <param name="services">What else the host should hold.</param>
    public static FathomHost From(FathomConfig configuration, Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // A dictionary holds what a file could hold, and a lambda is not that. Refused here, by name, because
        // the alternative is a condition that vanished in the round trip and a policy that selected nothing.
        if (Uncarried(configuration) is { } lost)
            throw new InvalidOperationException(
                $"{lost}: this condition is a lambda, which a config cannot carry -- FathomHost.From reads the "
                + "graph as a config. Write it as text (When: \"Tag(\"role\") == \"core\"\"), or compose through "
                + "services.AddFathom(...), which holds the graph itself and keeps the lambda.");

        // The same for a pipeline's strategies in code: Polly's builder is code, and a dictionary cannot carry it.
        foreach ((string name, FathomResilienceOptions pipeline) in configuration.Resilience)
        {
            if (pipeline.Strategies is not null)
                throw new InvalidOperationException(
                    $"Fathom:Resilience:{name}: these strategies are code on Polly's builder, which a config cannot carry -- "
                    + "FathomHost.From reads the graph as a config. State them as keys (Retry, Timeout, CircuitBreaker, "
                    + "RateLimiter), or compose through services.AddFathom(...), which holds the graph itself and keeps the code.");
        }

        // Through its dictionary, so a fluent config takes the one path a file takes -- binder, validator and all.
        return From((System.Collections.IDictionary)FathomConfig.ToDictionary(configuration), services);
    }

    /// <summary>The first policy or watch whose condition only code can hold; <see langword="null"/> when none.</summary>
    private static string? Uncarried(FathomConfig configuration)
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

    /// <summary>The host a config describes.</summary>
    /// <param name="configuration">The config, as a dictionary — a PowerShell hashtable, a parsed file. Held live: a write to the host writes this tree.</param>
    /// <param name="services">What else the host should hold.</param>
    public static FathomHost From(System.Collections.IDictionary configuration, Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var manager = new ConfigurationManager();
        manager.Sources.Add(new FathomConfigSource(configuration));
        return Realise(manager, services);
    }

    /// <summary>
    /// <b>The Fathom host of a host an application built</b> — borrowed, not owned. A host composed with <c>builder.AddFathom()</c>
    /// holds Fathom's writable layer over its own <c>Fathom</c> config, and this is the host over it: a write
    /// through <see cref="Set(string, object?)"/> is the host's config written, and the host's tree follows, as the
    /// API's <c>PUT /config</c> and a shell attached to the host write it — one write, to one provider. The host is
    /// the application's: a borrowed host never starts, stops or disposes it (design/SERVER-DESIGN.md §13).
    /// </summary>
    /// <param name="host">A host composed with <c>builder.AddFathom()</c>.</param>
    /// <exception cref="InvalidOperationException">The host's config has no writable layer for Fathom: it was composed with <c>services.AddFathom()</c>.</exception>
    public static FathomHost Over(IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        // The config the SDK bound, keyed by the section's name, with the writable layer on top of it.
        if (host.Services.GetKeyedService<IConfiguration>(FathomConfig.Section) is not ConfigurationManager configuration
            || ((IConfigurationRoot)configuration).Providers.OfType<FathomConfigProvider>().LastOrDefault() is not { } writable)
        {
            throw new InvalidOperationException(
                "this host's config has no writable layer for Fathom, so there is no host to write it through: compose the "
                + "host with builder.AddFathom() on its builder, not services.AddFathom(), and its own Fathom config gains one");
        }

        var fathom = new FathomHost(configuration, host, writable, ((IConfigurationRoot)configuration).Providers.OfType<FathomLayeredProvider>().LastOrDefault(), borrowed: true)
        {
            _claimed = [.. host.Services.GetServices<FathomClaimedSection>().Select(claim => claim.Name)],
            _origin = host.Services.GetService<IConfiguration>() as IConfigurationRoot,
        };
        return fathom;
    }

    // What opens an encrypted secret here: the host's one reader, so a token is opened once whoever asks.
    private FathomSecretReader Secrets => _host.Services.GetRequiredService<FathomSecretReader>();

    private static FathomHost Realise(ConfigurationManager configuration, Action<IServiceCollection>? services)
    {
        // Empty, deliberately: no appsettings, no environment, no console logging, no console lifetime.
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            Configuration = configuration,
            DisableDefaults = true,
        });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
        builder.Services.AddSingleton<IHostLifetime, EmbeddedLifetime>();               // the process owns its signals, not this host
        var accessor = new FathomHostAccessor();
        builder.Services.AddSingleton(accessor);                                          // the host, reachable from inside its own container once it exists
        services?.Invoke(builder.Services);
        // Validated before anything is composed, so a typo stops here -- the sections the caller's parts claim
        // (AddFathomSection, read from the collection, before any provider exists) left to them.
        string[] claimed = [.. FathomClaimedSection.In(builder.Services).Select(claim => claim.Name)];
        FathomConfig.Bind(configuration, claimed);
        builder.Services.AddFathom(configuration).AddSnmpNotificationSender();
        // The Fathom host IS the host here, so it decides what the library may not: whatever provider the caller
        // adds -- a shell's streams, a console -- receives every [Secret]-classified value erased (AddFathom
        // registers the redactor; a host enables it). An application host that calls AddFathom decides for itself.
        builder.Logging.EnableRedaction();

        var fathom = new FathomHost(
            configuration,
            Built(builder),
            ((IConfigurationRoot)configuration).Providers.OfType<FathomConfigProvider>().Last(),
            ((IConfigurationRoot)configuration).Providers.OfType<FathomLayeredProvider>().LastOrDefault());
        accessor.Host = fathom;
        fathom._claimed = claimed;
        fathom.Follow();
        return fathom;
    }

    // The host, its config checked once more now that a container holds what opens an encrypted secret (the
    // host's own logging reads the options as it is built), and refused in the words every other fault here is.
    private static IHost Built(HostApplicationBuilder builder)
    {
        try { return builder.Build(); }
        catch (Microsoft.Extensions.Options.OptionsValidationException refused)
        {
            throw new InvalidOperationException(FathomEnvironmentGraphValidator.Describe(refused.Failures), refused);
        }
    }

    // A followed config's change is validated as the start was, and a refused one is said where the host logs,
    // naming the key (M8): from here for a Fathom host that built its host, and from the start of a host composed with
    // builder.AddFathom(), whose own config is the one followed.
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

    // ── the config, written ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Write a key of the config — a value, or a whole section as a dictionary or list — validated as the
    /// config would then stand, then announced: everything bound to the host re-binds. A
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
                    _writable.Write(key, entry.Value ?? (_base is not null && !item ? FathomConfigProvider.Removed : null));
                }
                FathomConfig next = FathomConfig.Bind(_configuration, _claimed, Secrets);     // the whole config, as it would stand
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
    /// Read the config it follows again, now, and drop every key written in place over it — what a caller does
    /// after saving those keys into the followed file, so the file is the whole config again. Validated as the
    /// config would then stand, announced once; a config given as a tree, which follows nothing, is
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
                Composes(FathomConfig.Bind(_configuration, _claimed, Secrets));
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

    /// <summary>Whether keys have been written in place over the config it follows since it was read: what <see cref="Reload"/> would drop.</summary>
    public bool IsModified => _base is not null && _writable.Tree.Count > 0;

    /// <summary>
    /// Read the files it follows again, now, and name every key written in place that the files have changed as well since
    /// it was written, the two saying different things: what saving this host into the file would undo. Empty when a save
    /// loses nothing -- a change in the file to anything else is in the host already, beside what was written. A file that
    /// no longer validates is not taken, and <see cref="ConfigError"/> says why.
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

    /// <summary>
    /// <b>The sinks this host could not make</b>, each as the sentence it would refuse to start with: their kind is one
    /// it has not registered (<c>AddFathomSink</c>). Known without starting it, so a file is checked for them; none for a
    /// config that watches nothing, whose sinks are never made.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1024:Use properties where appropriate", Justification = "it is worked out from the config in force, as GetConflicts is")]
    public IReadOnlyList<string> GetUnregisteredSinks()
    {
        FathomConfig configuration = Options;
        if (!FathomHostedConfiguration.Pulls(configuration)) return [];
        HashSet<string> kinds = [.. Services.GetServices<FathomSinkKind>().Select(kind => kind.Kind)];
        return [.. configuration.Sinks
            .Where(sink => !kinds.Contains(sink.Value.Kind, StringComparer.OrdinalIgnoreCase))
            .Select(sink => FathomHostedConfiguration.Unregistered(sink.Key, sink.Value.Kind, kinds))];
    }

    // Every place a config has a community sent.
    private IReadOnlyCollection<FathomDisclosure> Discloses(FathomConfig configuration)
        => FathomDisclosure.In(configuration, Services.GetRequiredService<SnmpMibSource>().For(configuration.Mibs), Secrets, Identities);

    // The graph's own store answers for the config in force, not for the one asked about, which says its users itself.
    private Func<IReadOnlyDictionary<string, Fathom.Snmp.UsmUser>>? Identities
        => Services.GetService<Fathom.Snmp.IUsmUserStore>() is { } identities and not SnmpGraphUsmUserStore ? identities.GetUsers : null;

    // Refuse a config that binds and that the tree could not follow -- a USM user nobody declares, an object no MIB
    // has -- before it is taken: taken, it would leave the tree as it was, answering for a config no longer there.
    private void Composes(FathomConfig next)
        => FathomSettlement.Check(
            next,
            Services.GetRequiredService<SnmpMibSource>().For(next.Mibs),
            Secrets,
            Identities);

    // ── what the config made ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Why the followed config's latest change was not taken — a saved file that does not validate, or one
    /// that went empty — while the last good config stays live; <see langword="null"/> while the config is
    /// the source's own. The same reason is logged as a warning (event 1027), naming the key.
    /// </summary>
    public Exception? ConfigError => _base?.Refused;

    /// <summary>
    /// The config, bound and validated, as it stands now — re-bound after every change — as a reader may see
    /// it: every <c>[Secret]</c> value (a community, a v3 passphrase or key) rendered by the host's redactor for
    /// <see cref="Snmp.FathomTaxonomy.Secret"/>, <c>***</c> by default, so a view or a serialisation of it never
    /// carries one (M12). The channels, the USM keys and the tree are composed from the config itself; handed
    /// to <see cref="FathomConfig.ToDictionary"/> — an export with its secrets, a config piped into a
    /// new host — this view is read as the config it views. Code that needs the credentials themselves
    /// takes the host's <c>IOptionsMonitor&lt;FathomConfig&gt;</c>, deliberately.
    /// </summary>
    public FathomConfig Options
    {
        get
        {
            FathomConfig configuration = Configuration;
            (FathomConfig Of, FathomConfig View)? seen = _view;
            if (seen is { } cached && ReferenceEquals(cached.Of, configuration)) return cached.View;
            FathomConfig view = FathomConfig.ToRedactedView(configuration, Redactor);
            _view = (configuration, view);
            return view;
        }
    }

    // The config itself, credentials and all: what composition binds.
    private FathomConfig Configuration => _host.Services.GetRequiredService<IOptionsMonitor<FathomConfig>>().CurrentValue;

    // The redacted view of the latest config, made once per change.
    private (FathomConfig Of, FathomConfig View)? _view;

    // The host's redactor for a secret: the classification decides, and the host's registration renders.
    private Microsoft.Extensions.Compliance.Redaction.Redactor? Redactor
        => _host.Services.GetService<Microsoft.Extensions.Compliance.Redaction.IRedactorProvider>()?.GetRedactor(Snmp.FathomTaxonomy.Secret);

    /// <summary>
    /// The tree the config describes — the environments, indexed by name: <c>Environments["lab"]</c>, then a
    /// site, then a target. <c>Environments.Targets["core-1"]</c> finds a target wherever it is.
    /// </summary>
    public FathomEnvironments Environments => _host.Services.GetRequiredService<FathomEnvironments>();


    /// <summary>The data plane over the config's watches, or <see langword="null"/> when it watches nothing.</summary>
    public FathomDataPlane? Plane => FathomHostedConfiguration.Pulls(Configuration) ? _host.Services.GetRequiredService<FathomDataPlane>() : null;

    /// <summary>
    /// The state of everything the host polls, folded up from every poll beneath the plane: how many are
    /// running and answering, ticks and failures, the latest tick and the latest failure. Nothing when the
    /// config watches nothing. The same numbers leave through the host's meter; this is where a caller
    /// reads them without one.
    /// </summary>
    public FathomPollStatus Status => Plane?.Status ?? FathomPollStatus.None;

    /// <summary>A channel to any device the config declares, by its name, minted on demand — also keyed services: <c>[FromKeyedServices("uplink")] ISnmpChannel</c>.</summary>
    public ISnmpChannelFactory Channels => _host.Services.GetRequiredService<ISnmpChannelFactory>();

    /// <summary>The named receivers, opened on demand — also keyed services, and opened when the host starts.</summary>
    public ISnmpNotificationReceiverFactory Receivers => _host.Services.GetRequiredService<ISnmpNotificationReceiverFactory>();

    /// <summary>The named agents, bound on demand — also keyed services, and bound when the host starts.</summary>
    public ISnmpAgentHostFactory Agents => _host.Services.GetRequiredService<ISnmpAgentHostFactory>();

    /// <summary>Senders, one per manager a notification goes to.</summary>
    public ISnmpNotificationSenderFactory Senders => _host.Services.GetRequiredService<ISnmpNotificationSenderFactory>();

    /// <summary>The names the host answers in.</summary>
    public SnmpMib Mib => _host.Services.GetRequiredService<SnmpMib>();

    /// <summary>
    /// The modules the host knows as types: each compiled module's class, its tables' row types and its groups, by
    /// module name (<c>Types["ACME-FAN-MIB"].Class</c>) — what a table read hands its rows back as.
    /// </summary>
    public MibTypes Types => _host.Services.GetRequiredService<MibTypesSource>().Current;

    /// <summary>The host's services, for anything the properties above do not name.</summary>
    public IServiceProvider Services => _host.Services;

    /// <summary>The config as it stands, as a dictionary — what a shell hands back as a hashtable — its secrets withheld as <see cref="Options"/> withholds them.</summary>
    public IReadOnlyDictionary<string, object?> ToDictionary()
        => Redactor is { } redactor ? FathomConfig.ToRedactedDictionary(Configuration, redactor) : FathomConfig.ToRedactedDictionary(Configuration);

    // ── the host ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Start what the config declares: the plane, the agents, the receivers. Idempotent. A borrowed host
    /// (<see cref="Over"/>) starts nothing: its host is the application's to start.
    /// </summary>
    /// <param name="cancellationToken">Aborts the start. A caller joining a pending start cancels only its own wait.</param>
    public Task StartAsync(CancellationToken cancellationToken = default)
        => Change(Transition.Start, cancellationToken);

    /// <summary>Stop what was started, gracefully, within the host's shutdown timeout. A borrowed Fathom host stops nothing.</summary>
    /// <param name="cancellationToken">Ends the grace. A caller joining a pending stop cancels only its own wait.</param>
    public Task StopAsync(CancellationToken cancellationToken = default)
        => Change(Transition.Stop, cancellationToken);

    // Publish one task per transition. Opposite transitions run in request order, including failed-start
    // cleanup. A repeated request joins its predecessor instead of reporting success ahead of it.
    private Task Change(Transition next, CancellationToken cancellationToken)
    {
        if (_borrowed) return Task.CompletedTask;
        lock (_lifetime)
        {
            if (_last == Transition.Dispose)
            {
                ObjectDisposedException.ThrowIf(next == Transition.Start, this);
                return _transition.WaitAsync(cancellationToken);
            }
            if (_last == next && !_transition.IsFaulted && !_transition.IsCanceled)
                return _transition.WaitAsync(cancellationToken);

            bool joiningStop = _last == Transition.Stop && !_transition.IsCompleted;
            _last = next;
            return _transition = ChangeAsync(_transition, next, joiningStop, cancellationToken);
        }
    }

    private async Task ChangeAsync(Task previous, Transition next, bool joiningStop, CancellationToken cancellationToken)
    {
        // Yield even when the predecessor is complete so no hosted service is called under our lock.
        // Its callers own its failure. Disposal also observes a stop it joined.
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
        if (next == Transition.Start)
        {
            if (!_running)
            {
                await StartingAsync(cancellationToken).ConfigureAwait(false);
                _running = true;
            }
            return;
        }

        if (next == Transition.Stop)
        {
            await StopOwnedAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            await (joiningStop ? previous : StopOwnedAsync(CancellationToken.None)).ConfigureAwait(false);
        }
        catch (Exception stopFailure)
        {
            try { await ReleaseAsync().ConfigureAwait(false); }
            catch (Exception releaseFailure) { throw new AggregateException(stopFailure, releaseFailure); }
            throw;
        }
        await ReleaseAsync().ConfigureAwait(false);
    }

    private Task StopOwnedAsync(CancellationToken cancellationToken)
    {
        if (!_running) return Task.CompletedTask;
        _running = false;
        return _host.StopAsync(cancellationToken);
    }

    private async ValueTask ReleaseAsync()
    {
        if (_host is IAsyncDisposable disposable) await disposable.DisposeAsync().ConfigureAwait(false);
        else _host.Dispose();
    }

    // A host that failed before it resolved its hosted services cannot be stopped -- its StopAsync throws an
    // ArgumentNullException of its own, which used to replace the reason the start failed (M7). So a failed
    // start is not a started host: whatever did start is stopped here, quietly, and the caller gets the
    // start's own exception.
    private async Task StartingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _host.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
#pragma warning disable CA1031 // the start's exception is the one the caller is owed; a stop that cannot run has nothing to add
            try { await _host.StopAsync(CancellationToken.None).ConfigureAwait(false); }
            catch { }
#pragma warning restore CA1031
            throw;
        }
    }

    /// <summary>
    /// Close the agents and the receivers this host runs, for the host that is about to take its place: one that listens
    /// on the same ports cannot start while this one holds them. Disposing the result opens them again, for when the other could not
    /// start after all; a Fathom host that is itself disposed needs nothing more. A borrowed Fathom host (<see cref="Over"/>) keeps its host's.
    /// </summary>
    public IDisposable ReleaseListeners()
    {
        if (_borrowed) return new Released(static () => { });
        object? before;
        lock (_writable.Commit)
        {
            before = _writable.Snapshot();
            foreach (string section in (string[])[nameof(FathomConfig.Agents), nameof(FathomConfig.Receivers)])
                _writable.Write(section, _base is null ? null : FathomConfigProvider.Removed);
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

    // ── the config, as the framework reads and builds one ────────────────────────────────────────

    /// <summary>A key of the config, by its path: <c>fathom["Watch:Interval"]</c>. Setting it is <see cref="Set(string, object?)"/>.</summary>
    /// <param name="key">The key, sections joined by <c>:</c>.</param>
    /// <remarks>A key that reads a <c>[Secret]</c> value gives it as <see cref="Options"/> does; <see cref="GetSection"/> is the config's own face, for a binder.</remarks>
    public string? this[string key]
    {
        get => _configuration[key] is { } value && FathomConfig.IsSecretKey(key) ? FathomConfig.Mask(value, Redactor) : _configuration[key];
        set => Set(key, value);
    }

    /// <summary>A section of the config: <c>fathom.GetSection("Scopes")</c>.</summary>
    /// <param name="key">The section's key.</param>
    public IConfigurationSection GetSection(string key) => _configuration.GetSection(key);

    /// <summary>The config's top-level sections.</summary>
    public IEnumerable<IConfigurationSection> GetChildren() => _configuration.GetChildren();

    /// <summary>Raised when the config changes — a write, a source added, a file on disk saved.</summary>
    public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => ((IConfiguration)_configuration).GetReloadToken();

    /// <summary>
    /// The config's sources, live: add one and it is loaded and layered at once, everything bound to the
    /// host following. The framework's own memory source comes first, then the config the host was
    /// built from; the last is the writable layer <see cref="Set(string, object?)"/> writes.
    /// </summary>
    public IList<IConfigurationSource> Sources => _configuration.Sources;

    /// <summary>
    /// The files its config was read from, each as a full path, in the order they were read (a later one wins):
    /// the file <c>From(path)</c> or <c>Set-FathomConfig -Path</c> named, and any beside it the config layers.
    /// Empty when the config was given in code or in the session. A followed file is still listed after it is
    /// deleted, as the host keeps its targets.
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
    /// Stop what was started and end every poll, close every socket, release the config's sources. A borrowed
    /// host releases nothing: closing a console over a server never disposes the server.
    /// </summary>
    public ValueTask DisposeAsync() => new(Change(Transition.Dispose, CancellationToken.None));

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    // A Fathom host is embedded: a shell, a test or an application host owns the process's signals. The host's
    // default lifetime would hook Ctrl+C and SIGTERM for every host; this one hooks nothing.
    private sealed class EmbeddedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>
/// The host a container belongs to, from inside that container — what an HTTP endpoint mounted in it uses
/// to write the config: the one <c>FathomHost.From</c> built, or the one over a host composed with
/// <c>builder.AddFathom()</c>, held as the accessor is made. <see langword="null"/> in a host composed with
/// <c>services.AddFathom()</c>, which has no writable config of its own.
/// </summary>
public sealed class FathomHostAccessor
{
    /// <summary>The host, once it exists.</summary>
    public FathomHost? Host { get; internal set; }
}
