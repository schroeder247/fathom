// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom.Cli;

/// <summary>
/// <b>Where one command reads</b>: the context — the configuration's, or an empty one — the MIB it resolves names
/// through, and the device or tree node a word on the command line denotes, with the reach the options say.
/// </summary>
/// <remarks>
/// Every command runs in a context because the context is what mints a channel the way the SDK mints one
/// everywhere else: through its channel factory, which resolves a host name before anything is sent. The module
/// reads a device by the same factory, so <c>fathom get localhost:1161</c> and <c>Get-SnmpValue localhost:1161</c>
/// are one path.
/// </remarks>
internal sealed class CliReach : IAsyncDisposable
{
    private readonly CliSyntax _syntax;
    private readonly ParseResult _parse;
    private readonly Func<string, string?> _environment;
    private readonly Func<string, string?>? _askSecret;
    private readonly Lazy<UsmUser?> _user;

    private CliReach(CliSyntax syntax, ParseResult parse, SnmpMib mib, string? configuration, FathomContext context, Func<string, string?> environment, Func<string, string?>? askSecret)
    {
        _syntax = syntax;
        Configuration = configuration;
        _parse = parse;
        Mib = mib;
        Context = context;
        _environment = environment;
        _askSecret = askSecret;
        // Once per command: a prompted passphrase is asked for once, however many targets the command reaches.
        _user = new Lazy<UsmUser?>(User);
    }

    /// <summary>The MIB the command resolves and renders through: the embedded set and whatever <c>--mibs</c> added.</summary>
    public SnmpMib Mib { get; }

    /// <summary>The command's context.</summary>
    public FathomContext Context { get; }

    /// <summary>The configuration, when <c>--config</c> gave one.</summary>
    public string? Configuration { get; }

    /// <summary>Open the command's reach: its MIB loaded, its context realised.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the context is owned by the reach, which the caller disposes")]
    public static async Task<CliReach> OpenAsync(CliSyntax syntax, ParseResult parse, SnmpMib mib, Func<string, string?> environment, Func<string, string?>? askSecret, CancellationToken cancellationToken)
    {
        foreach (string path in parse.GetValue(syntax.Mibs) ?? [])
        {
            mib = mib.With(Directory.Exists(path)
                ? MibDirectoryLoader.Load(path, mib)
                : SmiImporter.Import([(Path.GetFileName(path), await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false))], mib));
        }

        string? configuration = parse.CommandResult.Command.Options.Contains(syntax.Config) ? parse.GetValue(syntax.Config) : null;
        return new CliReach(syntax, parse, mib, configuration, Realise(configuration, mib), environment, askSecret);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => Context.DisposeAsync();

    /// <summary>
    /// The context a configuration describes -- JSON or YAML, by extension -- or, with no configuration, an empty one: no
    /// tree, but the same channel factory, MIB and resolution a configuration's context has.
    /// </summary>
    private static FathomContext Realise(string? configuration, SnmpMib mib)
    {
        void Compose(IServiceCollection services)
        {
            // The MIB the options loaded, and the framework's console provider writing every level to stderr, one
            // line a record -- so a rule, an audit or the log sink is seen beside the samples, and a pipe of stdout
            // stays samples only. The configuration's Logging words filter it; the context redacts, so a secret
            // arrives erased.
            services.AddSingleton(mib);
            // A configuration's MIB text compiles into the user's cache at start, as in the shell (Mibs:Compile).
            services.AddSnmpMibCompiler();
            services.AddLogging(logging => logging
                .AddSimpleConsole(console => console.SingleLine = true)
                .Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(console => console.LogToStandardErrorThreshold = LogLevel.Trace));

            // Quiet, as the module's provider is, for what the command already reports as its own outcome: a
            // read's wire (a retransmit, an error-status), its span and the resilience pipeline's telemetry are
            // the output or the `fathom:` error, said again. The configuration's provider words are longer categories
            // and so win: Logging: { Console: { LogLevel: { Fathom.Wire: Debug } } } turns them on.
            services.Configure<LoggerFilterOptions>(filters =>
            {
                foreach (string category in (string[])[SnmpLogKind.Category(SnmpLogKind.Wire, null), SnmpLogKind.Category(SnmpLogKind.Reads, null), "Polly"])
                    filters.Rules.Add(new LoggerFilterRule(typeof(Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider).FullName, category, LogLevel.None, null));
            });
        }

        if (configuration is null) return FathomContext.From(new FathomConfiguration(), Compose);
        if (!File.Exists(configuration)) throw new FileNotFoundException($"the configuration '{configuration}' does not exist", configuration);
        var builder = new ConfigurationBuilder().SetBasePath(Path.GetDirectoryName(Path.GetFullPath(configuration)) ?? ".");
        IConfigurationRoot root = (Path.GetExtension(configuration).ToUpperInvariant() switch
        {
            ".YAML" or ".YML" => builder.AddYamlFile(Path.GetFileName(configuration)),
            _ => builder.AddJsonFile(Path.GetFileName(configuration), optional: false, reloadOnChange: false),
        }).Build();
        IConfigurationSection section = root.GetSection(FathomConfiguration.Section);

        // A configuration with no Fathom: at its root describes nothing: refused naming the file, never run as an empty one.
        if (!section.Exists())
            throw new InvalidDataException($"the configuration '{configuration}' has no '{FathomConfiguration.Section}:' section at its root, so it describes no context; put it under '{FathomConfiguration.Section}:'");
        return FathomContext.From(root, Compose);                                       // the root, so each key can name the file it came from
    }

    // ── what a word on the command line denotes ────────────────────────────────────────────────────

    /// <summary>
    /// What a word reads: with a configuration, a target by name, a scope by path (<c>acme</c>, <c>acme/hq</c>) or the
    /// whole tree (<c>*</c>), read with the configuration's words; otherwise -- or when the configuration names nothing by
    /// that word -- the device at that address, on a channel the context's factory mints with the options' words.
    /// The order is the module's: a name in the context first, then an address.
    /// </summary>
    /// <param name="word">The word as written.</param>
    /// <param name="maxRepetitions">The walk's page size, when <c>--page-size</c> gave one.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the minted channel is handed to the CliSource, which the caller disposes")]
    public CliSource At(string word, int? maxRepetitions = null)
    {
        if (Configuration is null) return new CliSource(Context.Channels.Create(Target(word, maxRepetitions)));
        if (TryNamed(word, out ISnmpScope? scope)) return new CliSource(scope);

        try
        {
            return new CliSource(Context.Channels.Create(Target(word, maxRepetitions)));
        }
        catch (FormatException unresolved)
        {
            throw new InvalidOperationException(
                $"'{word}' is not a target, an environment or a scope path in the configuration, nor an address that resolves ({unresolved.Message}); "
                + $"the configuration declares {Declared()}",
                unresolved);
        }
    }

    /// <summary>What a name in the configuration denotes: a target by name, a scope by path, or the whole tree (<c>*</c>).</summary>
    /// <param name="name">The name as written.</param>
    public ISnmpScope Named(string name)
        => TryNamed(name, out ISnmpScope? scope)
            ? scope
            : throw new InvalidOperationException($"'{name}' is not a target, an environment or a scope path in the configuration; the configuration declares {Declared()}");

    private string Declared() => string.Join(", ", Context.Environments.Scopes.OfType<SnmpEnvironment>().Select(e => e.Name));

    /// <summary>
    /// The scope a name in the configuration denotes, or <see langword="false"/> when its first step names nothing
    /// there. A path whose first step is an environment but whose later step is not is the caller's typo, and
    /// throws saying which step -- it is plainly not an address.
    /// </summary>
    private bool TryNamed(string name, [NotNullWhen(true)] out ISnmpScope? scope)
    {
        string[] path = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        scope = null;
        if (name is "*" || path.Length == 0) scope = Context.Environments;
        else if (Context.Environments.TryGet(name, out ISnmpTargetNode? target)) scope = target;
        else if (Context.Environments.TryGetValue(path[0], out SnmpEnvironment? environment))
        {
            ISnmpScope at = environment;
            for (int i = 1; i < path.Length; i++)
            {
                if (at.Scopes.TryGet(path[i], out ISnmpScope? inner)) at = inner;
                else if (at.TryGet(path[i], out ISnmpTargetNode? leaf)) at = leaf;
                else throw new InvalidOperationException($"'{name}': '{path[i]}' is not a scope or a target under {string.Join('/', path[..i])}");
            }

            scope = at;
        }

        return scope is not null;
    }

    /// <summary>The device an address names, with the options' words: unresolved, as written -- the channel factory resolves it.</summary>
    /// <param name="address"><c>host</c>, <c>host:port</c> or <c>[v6]:port</c>.</param>
    /// <param name="maxRepetitions">The walk's page size, when given.</param>
    public SnmpTarget Target(string address, int? maxRepetitions = null)
    {
        UsmUser? user = _user.Value;
        return new SnmpTarget
        {
            Name = address,
            EndPoint = SnmpAddress.Parse(address),
            Community = _parse.GetValue(_syntax.Community) ?? "public",
            Version = _parse.GetValue(_syntax.SnmpVersion) ?? (user is null ? SnmpVersion.V2c : SnmpVersion.V3),
            User = user,
            Timeout = _parse.GetValue(_syntax.Timeout) ?? TimeSpan.FromSeconds(5),
            Retries = _parse.GetValue(_syntax.Retries),
            MaxRepetitions = maxRepetitions ?? SnmpChannel.BulkRepetitions,
        };
    }

    // ── SNMPv3 ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The v3 user <c>--user</c> names: the one the configuration's Security section declares, as declared; otherwise
    /// at the level the protocols given say, its passphrases from the environment or a hidden prompt -- never from
    /// an argument. A credential that cannot work is refused here, before anything is sent.
    /// </summary>
    private UsmUser? User()
    {
        if (_parse.GetValue(_syntax.User) is not { Length: > 0 } name) return null;
        string? engineId = _parse.GetValue(_syntax.EngineId);
        AuthProtocol auth = _parse.GetValue(_syntax.AuthProtocol) ?? AuthProtocol.None;
        PrivProtocol priv = _parse.GetValue(_syntax.PrivProtocol) ?? PrivProtocol.None;

        UsmUser user;
        if (Configuration is not null && Declared(name) is { } declared)
        {
            if (auth is not AuthProtocol.None || priv is not PrivProtocol.None)
                throw new FormatException($"'{name}' is declared in the configuration's Security section, which says its protocols and passphrases; drop --auth-protocol and --priv-protocol");
            user = engineId is null ? declared : declared with { EngineId = engineId };
        }
        else
        {
            user = new UsmUser
            {
                UserName = name,
                Auth = auth,
                AuthPassword = auth is AuthProtocol.None ? null : Passphrase("FATHOM_AUTH_PASSPHRASE", $"authentication passphrase for {name}"),
                Priv = priv,
                PrivPassword = priv is PrivProtocol.None ? null : Passphrase("FATHOM_PRIV_PASSPHRASE", $"privacy passphrase for {name}"),
                EngineId = engineId ?? string.Empty,
            };
        }

        try { user.Validate(); }
        catch (ArgumentException refused) { throw new FormatException(refused.Message, refused); }
        return user;
    }

    // The credentials themselves, deliberately -- what the module reads too: the options monitor withholds them.
    private UsmUser? Declared(string name)
        => SnmpEnvironmentComposition.Users(Context.Services.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Security)
            .TryGetValue(name, out UsmUser? user) ? user : null;

    private string Passphrase(string variable, string what)
    {
        if (_environment(variable) is { Length: > 0 } passphrase) return passphrase;
        if (_askSecret is null)
            throw new FormatException($"the {what} comes from {variable} or from a prompt on a terminal, and there is neither: set {variable}");
        return _askSecret(what) is { Length: > 0 } typed
            ? typed
            : throw new FormatException($"no {what} was given");
    }
}

/// <summary>What a command reads -- a node of the configuration's tree, or a device on a channel minted for this command -- and the channel to close after.</summary>
/// <param name="Source">What answers the reads.</param>
/// <param name="Minted">The channel minted for an address, closed with the source.</param>
internal readonly record struct CliSource(ISnmpQueryable Source, ISnmpChannel? Minted = null) : IAsyncDisposable
{
    public CliSource(ISnmpChannel minted) : this(minted, minted)
    {
    }

    /// <summary>The targets the source reaches: the device, the node's target, or every target of the scope.</summary>
    public IReadOnlyList<SnmpTarget> Targets => Source switch
    {
        ISnmpChannel minted => [minted.Target],
        ISnmpTargetNode node => [node.Target],
        ISnmpScope scope => [.. scope.Targets.Select(node => node.Target)],
        _ => [],
    };

    public ValueTask DisposeAsync() => Minted?.DisposeAsync() ?? ValueTask.CompletedTask;
}
