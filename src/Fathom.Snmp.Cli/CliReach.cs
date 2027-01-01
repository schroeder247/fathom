// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace Fathom.Cli;

/// <summary>How much of the host's log a command writes to stderr, and whether in colour.</summary>
/// <param name="Verbose">The wire and the reads too: what was asked, what was answered, what was sent again.</param>
/// <param name="Quiet">Nothing: stderr carries a failure's line and no more.</param>
/// <param name="Colour">Whether the lines are coloured: stderr is a terminal, and <c>NO_COLOR</c> is not set.</param>
/// <param name="Error">The command's stderr, for what is said before the log is up (what <c>--mibs</c> import said); the process's when null.</param>
/// <param name="Telemetry">Where the log is sent besides stderr, <see cref="Quiet"/> or not: the collector the environment names, when it names one.</param>
internal readonly record struct CliLog(bool Verbose, bool Quiet, bool Colour, TextWriter? Error = null, CliTelemetry? Telemetry = null);

/// <summary>
/// <b>Where one command reads</b>: the host — the config's, or an empty one — the MIB it resolves names
/// through, and the device or tree node a word on the command line denotes, with the reach the options say.
/// </summary>
/// <remarks>
/// <para>
/// Every command runs in a host because the host is what mints a channel the way the SDK mints one
/// everywhere else: through its channel factory, which resolves a host name before anything is sent. The module
/// reads a device by the same factory, so <c>fathom get localhost:1161</c> and <c>Get-SnmpValue localhost:1161</c>
/// are one path.
/// </para>
/// <para>
/// How a target is reached is said in three places, and the nearer wins: an option on the command line, then the
/// environment (<c>FATHOM_COMMUNITY</c>, the passphrase variables), then the config. So
/// <c>fathom get core-1 sysName --timeout 500ms</c> reads the config's <c>core-1</c> with the command's
/// timeout and every other word the config's.
/// </para>
/// </remarks>
internal sealed class CliReach : IAsyncDisposable
{
    /// <summary>The variable a community is read from when <c>--community</c> does not give one: kept out of the process list and the shell's history.</summary>
    public const string CommunityVariable = "FATHOM_COMMUNITY";

    /// <summary>The variable that names the config when <c>--config</c> does not.</summary>
    public const string ConfigurationVariable = "FATHOM_CONFIG";

    private readonly CliSyntax _syntax;
    private readonly ParseResult _parse;
    private readonly Func<string, string?> _environment;
    private readonly Func<string, CancellationToken, Task<string?>>? _askSecret;
    private readonly Func<IAsyncEnumerable<string>> _listed;
    private readonly List<SnmpTarget> _reached = [];
    private readonly List<IAsyncDisposable> _minted = [];
    private Task<UsmUser?>? _user;
    private bool _discovered;

    private CliReach(CliSyntax syntax, ParseResult parse, string? configuration, FathomHost fathom, Func<string, string?> environment, Func<string, CancellationToken, Task<string?>>? askSecret, Func<IAsyncEnumerable<string>> listed)
    {
        _syntax = syntax;
        Configuration = configuration;
        _parse = parse;
        Fathom = fathom;
        Mib = fathom.Mib;
        _environment = environment;
        _askSecret = askSecret;
        _listed = listed;
    }

    /// <summary>
    /// The MIB the command resolves and renders through, which is the host's: the embedded set, the MIB text the
    /// config's <c>Mibs:</c> names, what <c>fathom mib import</c> compiled, and whatever <c>--mibs</c> added.
    /// </summary>
    public SnmpMib Mib { get; }

    /// <summary>The command's host.</summary>
    public FathomHost Fathom { get; }

    /// <summary>The config, when there is one: <c>--config</c>'s, else <c>FATHOM_CONFIG</c>'s, else the per-user file.</summary>
    public string? Configuration { get; }

    /// <summary>The config a command reads when <c>--config</c> names none: <c>FATHOM_CONFIG</c>'s, else the per-user file, else none.</summary>
    /// <param name="environment">The environment.</param>
    /// <param name="userConfiguration">The folder the per-user config is looked for in.</param>
    public static string? DefaultConfiguration(Func<string, string?> environment, string userConfiguration)
        => environment(ConfigurationVariable) is { Length: > 0 } named
            ? named
            : FathomConfigFile.InFolder(userConfiguration);

    /// <summary>Open the command's reach: its host realised, its MIB loaded.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the host is owned by the reach, which the caller disposes")]
    public static CliReach Open(
        CliSyntax syntax, ParseResult parse, CliLog log, Func<string, string?> environment, Func<string, CancellationToken, Task<string?>>? askSecret, Func<IAsyncEnumerable<string>> listed)
    {
        string? configuration = parse.CommandResult.Command.Options.Contains(syntax.Config) ? parse.GetValue(syntax.Config) : null;
        return new CliReach(syntax, parse, configuration, Realise(configuration, parse.GetValue(syntax.Mibs) ?? [], log, Unread(syntax, parse)), environment, askSecret, listed);
    }

    // config show shows a reference and never what it refers to, and config validate asks no store unless it is told to:
    // a build that checks a file has no way into the vault it names, nor need this command know the vault's kind. fathom
    // secret is for a config whose secrets are not all there yet.
    private static bool Unread(CliSyntax syntax, ParseResult parse)
        => parse.CommandResult.Command.Options is var options
            && (syntax.Secret.Subcommands.Contains(parse.CommandResult.Command) || options.Contains(syntax.ShowTarget) || (options.Contains(syntax.Resolve) && !parse.GetValue(syntax.Resolve)));

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (IAsyncDisposable minted in _minted) await minted.DisposeAsync().ConfigureAwait(false);
        await Fathom.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The host a config describes -- JSON or YAML, by extension -- or, with no config, an empty one: no
    /// tree, but the same channel factory, MIB and resolution a config's host has.
    /// </summary>
    private static FathomHost Realise(string? configuration, IReadOnlyList<string> mibs, CliLog log, bool unread)
    {
        void Composed(IServiceCollection services)
        {
            Compose(services, mibs, log);
            if (unread) services.AddUnreadFathomSecrets();
        }

        if (configuration is null) return FathomHost.From(new FathomConfig(), Composed);
        if (!File.Exists(configuration) && !Directory.Exists(configuration))
            throw new FileNotFoundException($"the config '{configuration}' does not exist", configuration);
        // The one way a config file is read: the file in any format, its environment's overlay, the environment's
        // variables and the credentials directory, followed as they change -- as the module and a host read it. A file
        // with no Fathom: at its root is refused naming what it holds, never run as an empty host.
        IConfigurationRoot root = FathomConfigFile.Read(configuration);
        return FathomHost.From(root, Composed);                                       // the root, so each key can name the file it came from
    }

    /// <summary>What the command line adds to a host: the MIBs it names and has imported, and the log on stderr.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="mibs">The <c>--mibs</c> paths, in order.</param>
    /// <param name="log">How much is logged, and how.</param>
    internal static void Compose(IServiceCollection services, IReadOnlyList<string> mibs, CliLog log)
    {
        // A config's MIB text compiles into the user's cache at start, as in the shell (Mibs:Compile).
        services.AddSnmpMibCompiler();
        // The operating system's own store is a place a config's secrets may be: fathom secret writes it.
        services.AddFathomSystemSecrets();
        // The corpus is the host's own -- the embedded set and the config's Mibs: text -- and after it, as
        // code is folded after files, what fathom mib import compiled and then what --mibs names: the nearest last.
        services.AddSnmpMib(corpus => Named(Imported(corpus), mibs, log));

        Logging(services, log);
    }

    /// <summary>The log on stderr, as every command has it: the console provider, one line a record, and how much it says.</summary>
    /// <param name="services">Where the logging goes.</param>
    /// <param name="log">How much is logged, and how.</param>
    internal static void Logging(IServiceCollection services, CliLog log)
    {
        // The framework's console provider writing to stderr, one line a record -- so a rule, an audit or the log sink
        // is seen beside the samples, and a pipe of stdout stays samples only. The config's Logging words filter
        // it; the host redacts, so a secret arrives erased. Colour is stderr's to decide, since stderr is where it
        // goes: the provider's own default asks stdout.
        if (!log.Quiet)
        {
            services.AddLogging(logging => logging
                .AddSimpleConsole(console =>
                {
                    console.SingleLine = true;
                    console.ColorBehavior = log.Colour ? LoggerColorBehavior.Enabled : LoggerColorBehavior.Disabled;
                })
                .Services.Configure<ConsoleLoggerOptions>(console => console.LogToStandardErrorThreshold = LogLevel.Trace));
        }

        if (log.Telemetry is { } telemetry) services.AddLogging(telemetry.Export);

        // Quiet, as the module's provider is, for what the command already reports as its own outcome: a
        // read's wire (a retransmit, an error-status), its span and the resilience pipeline's telemetry are
        // the output or the `fathom:` error, said again -- unless --verbose asks for exactly that, the wire and the
        // reads at Debug (the pipeline's telemetry stays out: the wire already says each retransmit). The
        // config's provider words are longer categories and so win:
        // Logging: { Console: { LogLevel: { Fathom.Wire: Debug } } } turns them on.
        services.Configure<LoggerFilterOptions>(filters =>
        {
            string provider = typeof(ConsoleLoggerProvider).FullName!;
            foreach (string category in (string[])[FathomLogKind.Category(FathomLogKind.Wire, null), FathomLogKind.Category(FathomLogKind.Reads, null)])
                filters.Rules.Add(new LoggerFilterRule(provider, category, log.Verbose ? LogLevel.Debug : LogLevel.None, null));
            filters.Rules.Add(new LoggerFilterRule(provider, "Polly", LogLevel.None, null));

            // A served agent's own end of the wire (fathom serve, a config's Agents:): each request it answered
            // or declined (1604, 1605) under --verbose; its warnings -- a datagram it could not read, a USM refusal --
            // always, since nothing else the command says reports them.
            filters.Rules.Add(new LoggerFilterRule(provider, "Fathom.Agent", log.Verbose ? LogLevel.Debug : LogLevel.Warning, null));

            // fathom trap send and listen say their own outcome: an inform nobody acknowledged is the command's failure line,
            // where the receiver listens its note. The receiver's warnings -- a datagram it could not read, a USM
            // refusal -- are said always, as an agent's are.
            filters.Rules.Add(new LoggerFilterRule(provider, typeof(SnmpNotificationSender).FullName, log.Verbose ? LogLevel.Debug : LogLevel.None, null));
            filters.Rules.Add(new LoggerFilterRule(provider, "Fathom.Notifications", log.Verbose ? LogLevel.Debug : LogLevel.Warning, null));
        });
    }

    // What fathom mib import compiled, in the machine's cache and then the user's, as names. Each entry is checked as
    // every compiled assembly is -- its signature, its hash, its MIB text unchanged -- and one that no longer holds is
    // left out, which fathom mib list says of it. The names are the module's own nodes, so nothing is parsed again.
    // All of it at once (beta MIB-001): one compose over every entry and one fold into the corpus. An entry at a time
    // re-folded the whole corpus per entry, some 170 ms each, so a cache of a hundred modules cost every command seconds.
    internal static SnmpMib Imported(SnmpMib corpus)
    {
        string[] entries = [.. ((MibAssemblyScope[])[MibAssemblyScope.AllUsers, MibAssemblyScope.CurrentUser]).SelectMany(MibAssemblyStore.Entries)];
        if (entries.Length == 0) return corpus;
        try
        {
            return corpus.With(Names(entries));
        }
        catch (IOException)
        {
            // The caches are shared with every other fathom on the machine: an entry another one removed between its
            // being listed and its being read is an entry that is not there. Then each is read alone, and that one left out.
            var nodes = new List<MibNode>();
            foreach (string entry in entries)
            {
                try { nodes.AddRange(Names([entry])); }
                catch (IOException) { }
            }

            return corpus.With(nodes);
        }
    }

    // The names compiled modules define: their own nodes, so nothing is parsed again; the SDK's own modules are the corpus already.
    private static MibNode[] Names(IEnumerable<string> entries)
    {
        using MibTypes types = MibTypes.FromEntries(entries);
        return [.. types.Values.Where(module => module.Class.Assembly != typeof(MibTypes).Assembly).SelectMany(module => module.Module)];
    }

    /// <summary>
    /// The corpus with what <c>--mibs</c> names folded on, and what the import said of it
    /// (beta MIB-008): each diagnostic under --verbose, otherwise one line counting them, and nothing under --quiet.
    /// It is said on <see cref="CliLog.Error"/>.
    /// </summary>
    internal static SnmpMib Named(SnmpMib corpus, IReadOnlyList<string> paths, CliLog log)
    {
        TextWriter error = log.Error ?? Console.Error;
        foreach (string path in paths)
        {
            MibImportResult imported = Directory.Exists(path)
                ? MibDirectoryLoader.LoadWithDiagnostics(path, corpus)
                : SmiImporter.Import([(Path.GetFileName(path), File.ReadAllText(path))], corpus);
            corpus = corpus.With(imported.Nodes);
            if (log.Quiet || imported.Diagnostics.Count == 0) continue;
            if (log.Verbose)
                foreach (SmiDiagnostic diagnostic in imported.Diagnostics) error.WriteLine($"fathom: --mibs {path}: {diagnostic}");
            else
                error.WriteLine($"fathom: --mibs {path}: {imported.ErrorCount} error(s), {imported.WarningCount} warning(s) importing it; --verbose says each");
        }

        return corpus;
    }

    // ── what a word on the command line denotes ────────────────────────────────────────────────────

    /// <summary>
    /// What a word reads: with a config, a target by name, a scope by path (<c>acme</c>, <c>acme/hq</c>) or the
    /// whole tree (<c>*</c>), read with the config's words under whatever the command line says instead;
    /// otherwise -- or when the config names nothing by that word -- the device at that address, on a channel
    /// the host's factory mints with the options' words. The order is the module's: a name in the host first,
    /// then an address. A dash is standard input: the targets it lists, one a line, each read as a word here is,
    /// together as one scope.
    /// </summary>
    /// <param name="word">The word as written.</param>
    /// <param name="cancellationToken">Ends a passphrase prompt.</param>
    /// <param name="maxRepetitions">The walk's page size, when <c>--page-size</c> gave one.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the minted channel is handed to the CliSource, which the caller disposes")]
    public async ValueTask<CliSource> AtAsync(string word, CancellationToken cancellationToken, int? maxRepetitions = null)
    {
        UsmUser? user = await UserAsync(cancellationToken).ConfigureAwait(false);
        await DiscoverAsync(cancellationToken).ConfigureAwait(false);
        if (word is "-") return Reached(new CliSource(await ListedAsync(user, maxRepetitions, cancellationToken).ConfigureAwait(false)) { Named = true });
        if (Configuration is not null && TryNamed(word, out IFathomScope? scope))
            return Reached(new CliSource(Says(user, maxRepetitions) ? Overridden(scope, user, maxRepetitions) : scope));

        try
        {
            return Reached(new CliSource(Fathom.Channels.Create(Addressed(word, user, maxRepetitions))));
        }
        catch (FormatException unresolved) when (Configuration is not null)
        {
            throw new InvalidOperationException(
                $"'{word}' is not a target, an environment or a scope path in the config, nor an address that resolves ({unresolved.Message}); "
                + $"the config declares {Declared()}",
                unresolved);
        }
    }

    /// <summary>
    /// The manager a notification goes to: a target the config names, as the command line says to reach it, or an
    /// address -- on port 162 unless it gives one (RFC 3417), since a manager listens there and not on an agent's 161.
    /// </summary>
    /// <param name="word">The word as written.</param>
    /// <param name="cancellationToken">Ends a passphrase prompt.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "a name's scope is the host's own, which the reach disposes")]
    public async ValueTask<(SnmpTarget Target, string? Path)> ManagerAsync(string word, CancellationToken cancellationToken)
    {
        UsmUser? user = await UserAsync(cancellationToken).ConfigureAwait(false);
        SnmpTarget manager;
        string? path = null;
        if (Configuration is not null && TryNamed(word, out IFathomScope? scope))
        {
            if (scope is not IFathomTargetNode node) throw new InvalidOperationException($"'{word}' is a scope; a notification goes to one manager, a target's name or an address");
            path = node.Path;
            manager = Says(user, null) ? Overridden(node.Target, user, null) : node.Target;
        }
        else
        {
            manager = Addressed(word, user, null, NotificationPort);
        }

        _reached.Add(manager);
        return (manager, path);
    }

    /// <summary>
    /// How a device put into a scope would be reached: the scope's own words, settled as the config settles them, under what the
    /// command line says instead. A target is put there in this command's host, which nothing else reads, and looked at.
    /// </summary>
    /// <param name="scope">The environment, or a scope's path beneath one; made when it is not there.</param>
    /// <param name="cancellationToken">Ends a passphrase prompt.</param>
    public async ValueTask<SnmpTarget> IntoAsync(string scope, CancellationToken cancellationToken)
    {
        const string Stand = "fathom-config-add";
        UsmUser? user = await UserAsync(cancellationToken).ConfigureAwait(false);
        string[] path = scope.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string key = $"Environments:{string.Join(":Scopes:", path)}:Targets:{Stand}";
        Fathom.Set($"{key}:Address", "192.0.2.1");                                       // RFC 5737: no device's address
        SnmpTarget settled = ((IFathomTargetNode)Named($"{string.Join('/', path)}/{Stand}")).Target;
        Fathom.Set(key, null);
        return Says(user, null) ? Overridden(settled, user, null) : settled;
    }

    /// <summary>Whether the config's Security section declares this user, which a target may then name.</summary>
    /// <param name="user">The user's name.</param>
    public bool Declares(string user) => (Fathom.Options.Security?.Users ?? []).Any(one => string.Equals(one.Name, user, StringComparison.Ordinal));

    /// <summary>Where a manager listens for notifications when its address names no port (RFC 3417 §3).</summary>
    public const int NotificationPort = 162;

    /// <summary>Whether a scope of the config says where its targets are found: a network, a service.</summary>
    public bool Discovers => Configuration is not null && Fathom.Options.Environments.Values.Any(Finds);

    /// <summary>
    /// The targets the config's <c>Discover</c> finds, as a started host has them. A command reads the tree without
    /// starting the host -- nothing polls, no port opens -- and discovery is what a start does first, so it is asked for
    /// here; without it <c>get campus</c> over a network read nothing and called that done. A config with no
    /// <c>Discover</c> asks nothing: its targets' names are looked up as each is reached. A neighbour source is
    /// learned by exploring from its seed, never resolved.
    /// </summary>
    /// <param name="cancellationToken">Stops the resolution.</param>
    public async Task DiscoverAsync(CancellationToken cancellationToken)
    {
        if (_discovered || !Discovers) return;
        _discovered = true;
        await Fathom.Services.GetRequiredService<FathomDiscovery>().RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool Finds(IFathomScopeWords level)
        => (level.Discover is { Service: { Length: > 0 } service } && !service.StartsWith(FathomDiscoverOptions.NeighborScheme, StringComparison.OrdinalIgnoreCase))
            || level.Scopes.Values.Any(Finds);

    // With a config every record says which target it came from, as a list's do: a word may then be many targets.
    private CliSource Reached(CliSource source)
    {
        _reached.AddRange(source.Targets);
        return source with { Named = source.Named || Configuration is not null };
    }

    /// <summary>What a name in the config denotes: a target by name, a scope by path, or the whole tree (<c>*</c>).</summary>
    /// <param name="name">The name as written.</param>
    public IFathomScope Named(string name)
        => TryNamed(name, out IFathomScope? scope)
            ? scope
            : throw new InvalidOperationException($"'{name}' is not a target, an environment or a scope path in the config; the config declares {Declared()}");

    /// <summary>Whether a word names something in the config: a target, a scope's path or the whole tree.</summary>
    /// <param name="word">The word as written.</param>
    public bool Holds(string word) => Configuration is not null && TryNamed(word, out _);

    private string Declared() => string.Join(", ", Fathom.Environments.Scopes.OfType<FathomEnvironment>().Select(e => e.Name));

    /// <summary>
    /// The scope a name in the config denotes, or <see langword="false"/> when its first step names nothing
    /// there. A path whose first step is an environment but whose later step is not is the caller's typo, and
    /// throws saying which step -- it is plainly not an address.
    /// </summary>
    private bool TryNamed(string name, [NotNullWhen(true)] out IFathomScope? scope)
    {
        string[] path = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        scope = null;
        if (name is "*" || path.Length == 0) scope = Fathom.Environments;
        else if (Fathom.Environments.TryGet(name, out IFathomTargetNode? target)) scope = target;
        else if (Fathom.Environments.Any(node => string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))) scope = Fathom.Environments.Targets[name];   // several: it says where each is
        else if (Fathom.Environments.TryGetValue(path[0], out FathomEnvironment? environment))
        {
            IFathomScope at = environment;
            for (int i = 1; i < path.Length; i++)
            {
                if (at.Scopes.TryGet(path[i], out IFathomScope? inner)) at = inner;
                else if (at.TryGet(path[i], out IFathomTargetNode? leaf)) at = leaf;
                else throw new InvalidOperationException($"'{name}': '{path[i]}' is not a scope or a target under {string.Join('/', path[..i])}");
            }

            scope = at;
        }

        return scope is not null;
    }

    // ── how it is reached: the command line, then the environment, then the config ────────────────

    // The community an option gave, else the environment's: a community typed as an argument is in the process list and
    // the shell's history for whoever looks, so the variable is where one that matters belongs.
    private string? Community => _parse.GetValue(_syntax.Community) ?? (_environment(CommunityVariable) is { Length: > 0 } exported ? exported : null);

    /// <summary>Whether the command line says anything about how a target is reached, which a config's target then heeds.</summary>
    private bool Says(UsmUser? user, int? maxRepetitions)
        => user is not null || maxRepetitions is not null || Community is not null
            || _parse.GetValue(_syntax.SnmpVersion) is not null || _parse.GetValue(_syntax.Timeout) is not null || _parse.GetValue(_syntax.Retries) is not null;

    /// <summary>The device an address names, with the options' words: unresolved, as written -- the channel factory resolves it.</summary>
    private SnmpTarget Addressed(string address, UsmUser? user, int? maxRepetitions, int port = SnmpAddress.DefaultPort) => new()
    {
        Name = address,
        EndPoint = SnmpAddress.Parse(address, port),
        Community = Community ?? "public",
        Version = _parse.GetValue(_syntax.SnmpVersion) ?? (user is null ? SnmpVersion.V2c : SnmpVersion.V3),
        User = user,
        Timeout = _parse.GetValue(_syntax.Timeout) ?? TimeSpan.FromSeconds(5),
        Retries = _parse.GetValue(_syntax.Retries) ?? 2,
        MaxRepetitions = maxRepetitions ?? SnmpChannel.BulkRepetitions,
    };

    /// <summary>A config's target as the command line says to reach it: each word given here over the config's, the rest as declared.</summary>
    private SnmpTarget Overridden(SnmpTarget declared, UsmUser? user, int? maxRepetitions) => declared with
    {
        Community = Community ?? declared.Community,
        Version = _parse.GetValue(_syntax.SnmpVersion) ?? (user is null ? declared.Version : SnmpVersion.V3),
        User = user ?? declared.User,
        Timeout = _parse.GetValue(_syntax.Timeout) ?? declared.Timeout,
        Retries = _parse.GetValue(_syntax.Retries) ?? declared.Retries,
        MaxRepetitions = maxRepetitions ?? declared.MaxRepetitions,
    };

    // The tree's own channels reach a target as the config says, so what the command line says instead is a
    // channel minted for this command, per target -- and those channels are a scope of their own, so a read of them is
    // still a scope's: every target at once, a dark one named while the rest print (PHILOSOPHY-APPLIED §5.9ai).
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the scope owns its nodes and the reach owns the scope, which the caller disposes")]
    private FathomScope Overridden(IFathomScope named, UsmUser? user, int? maxRepetitions)
    {
        FathomScope minted = named is IFathomTargetNode one
            ? Minted(Overridden(one.Target, user, maxRepetitions), one)
            : new FathomScope(named.Name, [.. named.Targets.Select(node => Minted(Overridden(node.Target, user, maxRepetitions), node))]);
        _minted.Add(minted);
        return minted;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the node owns its channel, and the scope it joins owns the node")]
    private FathomTargetNode Minted(SnmpTarget target, IFathomTargetNode? node = null)
        => new(target, node is null ? Fathom.Channels.Create(target) : Fathom.Channels.Create(node, target),
            path: node?.Path)
        { Resilience = node?.Resilience ?? FathomTargetResilience.None };

    // The targets standard input lists, as one scope: each line a word as the command line's own would be -- a name in
    // the config, a scope's path (every target beneath it), or an address -- so a list reads as a scope does,
    // every target at once, a dark one named while the rest print.
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "a name's scope is the host's own; the nodes minted here join the scope the reach owns and disposes")]
    private async ValueTask<IFathomScope> ListedAsync(UsmUser? user, int? maxRepetitions, CancellationToken cancellationToken)
    {
        List<FathomTargetNode> nodes = [];
        await foreach (string word in _listed().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (Configuration is not null && TryNamed(word, out IFathomScope? named))
            {
                IEnumerable<IFathomTargetNode> beneath = named is IFathomTargetNode one ? [one] : named.Targets;
                nodes.AddRange(beneath.Select(node => Minted(Overridden(node.Target, user, maxRepetitions), node)));
            }
            else
            {
                nodes.Add(Minted(Addressed(word, user, maxRepetitions)));
            }
        }

        if (nodes.Count == 0) throw new ArgumentException("standard input lists no targets: - reads them from it, one a line");
        var listed = new FathomScope("-", nodes);
        _minted.Add(listed);
        return listed;
    }

    // ── SNMPv3 ─────────────────────────────────────────────────────────────────────────────────────

    // Once per command: a prompted passphrase is asked for once, however many targets the command reaches.
    private Task<UsmUser?> UserAsync(CancellationToken cancellationToken) => _user ??= ResolveUserAsync(cancellationToken);

    /// <summary>
    /// The v3 user <c>--user</c> names: the one the config's Security section declares, as declared; otherwise
    /// at the level the protocols given say, its passphrases from the environment or a hidden prompt -- never from
    /// an argument. A credential that cannot work is refused here, before anything is sent.
    /// </summary>
    private async Task<UsmUser?> ResolveUserAsync(CancellationToken cancellationToken)
    {
        if (_parse.GetValue(_syntax.User) is not { Length: > 0 } name) return null;
        string? engineId = _parse.GetValue(_syntax.EngineId);
        AuthProtocol auth = _parse.GetValue(_syntax.AuthProtocol) ?? AuthProtocol.None;
        PrivProtocol priv = _parse.GetValue(_syntax.PrivProtocol) ?? PrivProtocol.None;

        UsmUser user;
        if (Configuration is not null && Declared(name) is { } declared)
        {
            if (auth is not AuthProtocol.None || priv is not PrivProtocol.None)
                throw new ArgumentException($"'{name}' is declared in the config's Security section, which says its protocols and passphrases; drop --auth-protocol and --priv-protocol");
            user = engineId is null ? declared : declared with { EngineId = engineId };
        }
        else
        {
            user = new UsmUser
            {
                UserName = name,
                Auth = auth,
                AuthPassword = auth is AuthProtocol.None ? null : await PassphraseAsync("FATHOM_AUTH_PASSPHRASE", $"authentication passphrase for {name}", cancellationToken).ConfigureAwait(false),
                Priv = priv,
                PrivPassword = priv is PrivProtocol.None ? null : await PassphraseAsync("FATHOM_PRIV_PASSPHRASE", $"privacy passphrase for {name}", cancellationToken).ConfigureAwait(false),
                EngineId = engineId ?? string.Empty,
            };
        }

        user.Validate();
        return user;
    }

    // The credentials themselves, deliberately -- the store an agent and a receiver read, which opens an encrypted one.
    private UsmUser? Declared(string name)
        => Fathom.Services.GetRequiredService<IUsmUserStore>().GetUsers().GetValueOrDefault(name);

    private async ValueTask<string> PassphraseAsync(string variable, string what, CancellationToken cancellationToken)
    {
        if (_environment(variable) is { Length: > 0 } passphrase) return passphrase;
        if (_askSecret is null)
            throw new ArgumentException($"the {what} comes from {variable} or from a prompt on a terminal, and there is neither: set {variable}");
        return await _askSecret(what, cancellationToken).ConfigureAwait(false) is { Length: > 0 } typed
            ? typed
            : throw new ArgumentException($"no {what} was given");
    }

    // ── what a failure does not say of itself ──────────────────────────────────────────────────────

    /// <summary>
    /// A failure's line: its own message, and after it what an operator would not guess from it. SNMP is silent where
    /// other protocols refuse -- a wrong community, an access list and a wrong privacy passphrase are each answered
    /// with nothing, exactly as a host that is down answers -- so the line says which of those the silence may be.
    /// </summary>
    /// <param name="failure">Why the target could not be read.</param>
    /// <param name="target">The target's name, when the failure came stamped with one; the one target reached, otherwise.</param>
    public string Explain(Exception failure, string? target = null)
    {
        SnmpTarget? reached = target is null
            ? (_reached.Count == 1 ? _reached[0] : null)
            : _reached.FirstOrDefault(candidate => string.Equals(candidate.Name, target, StringComparison.OrdinalIgnoreCase));
        return failure switch
        {
            SnmpUnreachableException when reached is { Version: not SnmpVersion.V3 }
                => $"{failure.Message}; a wrong community or an access list on the agent looks the same as a host that is down: check --community (or {CommunityVariable}) and which managers the agent allows",
            SnmpUnreachableException when reached is { User: { Auth: not AuthProtocol.None } user } && Engine(reached) is { } engine && (engine.IsAuthenticated || string.IsNullOrEmpty(user.EngineId))
                => engine.IsAuthenticated
                    ? $"{failure.Message}; the agent is alive -- it answered engine discovery and authenticated '{user.UserName}' -- but did not answer the request itself: "
                      + (user.Priv is PrivProtocol.None ? "it may require privacy of this user (--priv-protocol)" : "the privacy passphrase or protocol (--priv-protocol, FATHOM_PRIV_PASSPHRASE) is the likely cause")
                    : $"{failure.Message}; the agent is alive -- it answered engine discovery -- but did not answer as '{user.UserName}': check the user's passphrases and protocols",
            SnmpErrorException { ErrorStatus: SnmpErrorStatus.AuthorizationError } when reached is { User: { Priv: PrivProtocol.None } user }
                => $"{failure.Message}; the agent may require {(user.Auth is AuthProtocol.None ? "authentication and privacy" : "privacy")} of '{user.UserName}': "
                   + $"give {(user.Auth is AuthProtocol.None ? "--auth-protocol and --priv-protocol" : "--priv-protocol")}, or raise the user's level in the config's Security section",
            _ => CliExit.Describe(failure),
        };
    }

    // What the host's engine cache holds for the target: an engine that answered discovery is in it, and
    // one the user names by ID, which has answered nothing until a message it signed was taken.
    private EngineEntry? Engine(SnmpTarget target)
        => target.TryGetResolvedEndPoint(out IPEndPoint? endPoint)
           && Fathom.Services.GetRequiredService<UsmEngineCache>().TryGetValue(endPoint, target.User, out EngineEntry? engine)
            ? engine
            : null;
}

/// <summary>What a command reads -- a node of the config's tree, or a device on a channel minted for this command -- and the channel to close after.</summary>
/// <param name="Source">What answers the reads.</param>
/// <param name="Minted">The channel minted for an address, closed with the source.</param>
internal readonly record struct CliSource(ISnmpQueryable Source, ISnmpChannel? Minted = null) : IAsyncDisposable
{
    public CliSource(ISnmpChannel minted) : this(minted, minted)
    {
    }

    /// <summary>Whether its records say which target each came from: with a config, and for a list of targets.</summary>
    public bool Named { get; init; }

    /// <summary>The targets the source reaches: the device, the node's target, or every target of the scope.</summary>
    public IReadOnlyList<SnmpTarget> Targets => Source switch
    {
        ISnmpChannel minted => [minted.Target],
        IFathomTargetNode node => [node.Target],
        IFathomScope scope => [.. scope.Targets.Select(node => node.Target)],
        _ => [],
    };

    /// <summary>
    /// What a record calls the target a sample came from: its name, or its path where two of the targets reached have that
    /// name (<c>globex/core-1</c>), so one device's lines are never read as another's.
    /// </summary>
    public Func<SnmpVariableSample, string?> Naming()
    {
        HashSet<string> shared = Shared();
        return sample => sample.Target is { } target && shared.Contains(target)
            ? string.Join('/', new[] { sample.Environment, sample.Scope, target }.OfType<string>())
            : sample.Target;
    }

    /// <summary>What a target is called before it has answered anything: as <see cref="Naming"/> will call it.</summary>
    public Func<SnmpTarget, string> Calling()
    {
        HashSet<string> shared = Shared();
        Dictionary<SnmpTarget, string> paths = new(ReferenceEqualityComparer.Instance);
        if (shared.Count > 0 && Source is IFathomScope scope)
            foreach (FathomTargetNode node in scope.Targets.OfType<FathomTargetNode>()) paths[node.Target] = node.Path.Replace('.', '/');
        return target => shared.Contains(target.Name) && paths.TryGetValue(target, out string? path) ? path : target.Name;
    }

    private HashSet<string> Shared() => Targets.CountBy(target => target.Name, StringComparer.OrdinalIgnoreCase)
        .Where(name => name.Value > 1).Select(name => name.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public ValueTask DisposeAsync() => Minted?.DisposeAsync() ?? ValueTask.CompletedTask;
}
