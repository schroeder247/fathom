// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Globalization;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>
/// <b>What fathom's command line says, as System.CommandLine's tree</b> — the commands, their arguments and
/// options, the help each one prints with its examples, and the old Net-SNMP spellings refused with the word
/// that replaced them. Parsing, help, <c>--version</c>, typo hints and the <c>--</c> separator are the
/// framework's; this class only declares the words and checks what a word alone cannot say.
/// </summary>
/// <remarks>
/// System.CommandLine is the parser the .NET SDK itself is built on (<c>dotnet</c>'s own commands), shipped by
/// Microsoft, stable since 2.0 and versioned with the .NET 10 band this repository pins — so a hand-rolled
/// argument loop had no reason to survive it. Response files are switched off: a community or a value that
/// starts with <c>@</c> is a value, never a file to expand.
/// </remarks>
internal sealed class CliSyntax
{
    // ── how a device is reached: one set of instances, added to every command that reaches one ─────

    public Option<string> Community { get; } = new("--community")
    {
        Description = "The community string, for an address given here.",
        HelpName = "text",
        DefaultValueFactory = _ => "public",
    };

    public Option<SnmpVersion?> SnmpVersion { get; } = new("--snmp-version")
    {
        Description = "1, 2c or 3 (default: 2c; --user implies 3).",
        HelpName = "1|2c|3",
        CustomParser = ParseVersion,
    };

    // No DefaultValueFactory where the help would print the default as the type does (00:00:05, Text): the
    // description says it as an operator writes it, and the command applies it.
    public Option<TimeSpan?> Timeout { get; } = new("--timeout")
    {
        Description = "How long one exchange may take: 2s, 500ms, 00:00:02, or seconds (default: 5s).",
        HelpName = "duration",
        CustomParser = ParseTimeout,
    };

    public Option<int> Retries { get; } = new("--retries")
    {
        Description = "How many times a request is sent again after the first.",
        HelpName = "n",
        CustomParser = result => ParseCount(result, "--retries", minimum: 0),
        DefaultValueFactory = _ => 2,
    };

    public Option<string?> User { get; } = new("--user")
    {
        Description = "The SNMPv3 user; implies --snmp-version 3. A user the configuration's Security section declares is used as declared.",
        HelpName = "name",
    };

    public Option<AuthProtocol?> AuthProtocol { get; } = new("--auth-protocol")
    {
        Description = "SNMPv3 authentication: HmacMd5 (MD5), HmacSha1 (SHA), HmacSha256 (SHA-256), HmacSha384 (SHA-384), HmacSha512 (SHA-512). Its passphrase comes from FATHOM_AUTH_PASSPHRASE or a prompt.",
        HelpName = "protocol",
        CustomParser = ParseAuth,
    };

    public Option<PrivProtocol?> PrivProtocol { get; } = new("--priv-protocol")
    {
        Description = "SNMPv3 privacy: Des (DES), Aes128 (AES), Aes192, Aes256, Aes192Reeder (AES-192C), Aes256Reeder (AES-256C). Its passphrase comes from FATHOM_PRIV_PASSPHRASE or a prompt.",
        HelpName = "protocol",
        CustomParser = ParsePriv,
    };

    public Option<string?> EngineId { get; } = new("--engine-id")
    {
        Description = "The agent's SNMPv3 engine ID, as hex, when known (skips discovery).",
        HelpName = "hex",
    };

    // ── what the command reads names from ──────────────────────────────────────────────────────────

    public Option<string?> Config { get; } = new("--config")
    {
        Description = "The configuration (fathom.yaml or .json): targets by name, scopes by path, users by name.",
        HelpName = "file",
    };

    public Option<string?> ShowTarget { get; } = new("--target")
    {
        Description = "One target's settled words, each with the level of the tree or the policy that settled it: a name or a path (lab/dc-a/core-1).",
        HelpName = "name",
    };

    public Option<string[]> Mibs { get; } = new("--mibs")
    {
        Description = "A MIB file or directory to load first; repeat for more.",
        HelpName = "path",
        Arity = ArgumentArity.OneOrMore,
        AllowMultipleArgumentsPerToken = false,
    };

    public Option<CliOutputFormat> Output { get; } = new("--output")
    {
        Description = "text (name = value, as the MIB renders it; the default), table (aligned columns), json (one array of objects) or csv (with a header).",
        HelpName = "text|table|json|csv",
        CustomParser = ParseOutput,
    };

    // ── one command's own words ────────────────────────────────────────────────────────────────────

    public Option<bool> Next { get; } = new("--next") { Description = "Read each object's successor (one GETNEXT) rather than the object." };

    public Option<int?> PageSize { get; } = new("--page-size")
    {
        Description = $"How many objects each GETBULK of the walk asks for (default: {SnmpChannel.BulkRepetitions}). SNMPv1 walks with GETNEXT.",
        HelpName = "n",
        CustomParser = result => ParseCount(result, "--page-size", minimum: 1),
    };

    public Option<bool> Yes { get; } = new("--yes") { Description = "Write without asking." };

    public Option<bool> WhatIf { get; } = new("--what-if") { Description = "Say what would be written, and send nothing." };

    public Option<string> Format { get; } = new("--format")
    {
        Description = "The template's system: zabbix or prometheus.",
        HelpName = "zabbix|prometheus",
        DefaultValueFactory = _ => "zabbix",
    };

    public Option<string?> TemplateName { get; } = new("--template-name")
    {
        Description = "The template's name (default: Fathom for a scope, the target for a Zabbix device, its sysName for Prometheus).",
        HelpName = "name",
    };

    // ── the arguments ──────────────────────────────────────────────────────────────────────────────

    public Argument<string> Target { get; } = new("target") { Description = "An address (host, host:port, [v6]:port), or with --config a target's name or a scope's path (acme, acme/hq, *)." };

    public Argument<string[]> Objects { get; } = new("object") { Description = "Object names (sysName reads its one instance, ifDescr every row), instances (ifDescr.2) or OIDs.", Arity = ArgumentArity.OneOrMore };

    public Argument<string> Subtree { get; } = new("subtree") { Description = "The subtree to walk, by name or OID (system, ifTable, 1.3.6.1.2.1)." };

    public Argument<string> Table { get; } = new("table") { Description = "The conceptual table, by name or OID (ifTable, 1.3.6.1.2.1.2.2)." };

    public Argument<string[]> Assignments { get; } = new("object value") { Description = "Pairs of an object and the value to write, typed by the MIB.", Arity = ArgumentArity.OneOrMore };

    public Argument<string[]> Targets { get; } = new("target") { Description = "Addresses, or with --config target names and scope paths.", Arity = ArgumentArity.OneOrMore };

    public Argument<string> Name { get; } = new("name") { Description = "A name (sysName, sysName.0, ifTable) or an OID." };

    public Argument<string> Scope { get; } = new("scope") { Description = "A scope's path in the configuration (acme, acme/hq); every target when omitted.", Arity = ArgumentArity.ZeroOrOne, DefaultValueFactory = _ => "*" };

    public Argument<string> Neighbor { get; } = new("target") { Description = "A target's name or a scope's path in the configuration." };

    public Argument<string?> Predicate { get; } = new("predicate") { Description = "Which samples to print, as a LINQ predicate over a sample (Object.Name == \"ifOperStatus\").", Arity = ArgumentArity.ZeroOrOne };

    public Argument<string?> ExportTarget { get; } = new("target") { Description = "An address to walk, or with --config a target or scope (every target when omitted).", Arity = ArgumentArity.ZeroOrOne };

    public Argument<string?> ExportSubtree { get; } = new("subtree") { Description = "For a device: the subtree to walk (default: mib-2).", Arity = ArgumentArity.ZeroOrOne };

    public Argument<string?> SnapshotSubtree { get; } = new("subtree") { Description = "The subtree to record (default: everything beneath internet, 1.3.6.1).", Arity = ArgumentArity.ZeroOrOne };

    public Option<string?> SnapshotOut { get; } = new("--out") { Description = "The .snmprec file to write; standard output when omitted." };

    public Argument<string> Recording { get; } = new("recording") { Description = "A .snmprec file: fathom snapshot's, snmpsim's or LibreNMS's." };

    public Option<string> Listen { get; } = new("--listen") { Description = "Where to answer, address:port.", DefaultValueFactory = _ => "127.0.0.1:1161" };

    public Option<string> ServeCommunity { get; } = new("--community") { Description = "The community it answers.", DefaultValueFactory = _ => "public" };

    public Argument<string> MibSource { get; } = new("path") { Description = "A MIB file, or a directory of them." };

    public Argument<string> MibFile { get; } = new("file") { Description = "A MIB file." };

    public Argument<string> MibModule { get; } = new("module") { Description = "A compiled module's name (ACME-MIB)." };

    public Option<string> MibScope { get; } = new("--scope")
    {
        Description = "Whose cache: current-user (yours, the default) or all-users (the machine's; writing it needs elevation).",
        HelpName = "current-user|all-users",
        DefaultValueFactory = _ => "current-user",
    };

    public Option<string> KeyOut { get; } = new("--out") { Description = "Where to write the private key (PEM). It is never overwritten.", Required = true };

    public Option<string> BuildOut { get; } = new("--out") { Description = "The folder to write the assembly, its manifest and signature to.", Required = true };

    public Option<string> SigningKey { get; } = new("--key") { Description = "The private key to sign with, as fathom mib key wrote it (PEM).", Required = true };

    public Argument<string[]> HelpTopic { get; } = new("command") { Description = "The command to explain.", Arity = ArgumentArity.ZeroOrMore };

    /// <summary>The root: <c>fathom</c>, with every command beneath it.</summary>
    public Command Root { get; }

    /// <summary>How fathom parses: no response files, so <c>@</c> starts a value rather than naming a file.</summary>
    public ParserConfiguration Parser { get; } = new() { ResponseFileTokenReplacer = null };

    /// <summary>Build the tree, each command running <paramref name="verbs"/>' action for it.</summary>
    /// <param name="verbs">What each command does.</param>
    public CliSyntax(CliApp verbs)
    {
        ArgumentNullException.ThrowIfNull(verbs);
        Option[] reach = [Community, SnmpVersion, Timeout, Retries, User, AuthProtocol, PrivProtocol, EngineId];

        Command get = Define("get", "Read objects from a target (Get-SnmpValue).", verbs.GetAsync,
            [Target, Objects], [Next, .. reach, Config, Mibs, Output],
            "fathom get 10.0.0.1 sysName sysUpTime",
            "fathom get 10.0.0.1 ifDescr.1 --next",
            "fathom get core-1 sysName --config fathom.yaml");
        Command walk = Define("walk", "Read every object beneath a subtree (Invoke-SnmpWalk).", verbs.WalkAsync,
            [Target, Subtree], [PageSize, .. reach, Config, Mibs, Output],
            "fathom walk 10.0.0.1 system",
            "fathom walk 10.0.0.1 ifTable --page-size 50",
            "fathom walk acme/hq system --config fathom.yaml");
        Command table = Define("table", "Read a conceptual table as rows and columns (Get-SnmpTable).", verbs.TableAsync,
            [Target, Table], [.. reach, Config, Mibs, Output],
            "fathom table 10.0.0.1 ifTable",
            "fathom table core-1 ifXTable --config fathom.yaml");
        Command set = Define("set", "Write values, typed by the MIB, in one request (Set-SnmpValue). Asks first on a terminal.", verbs.SetAsync,
            [Target, Assignments], [Yes, WhatIf, .. reach, Config, Mibs, Output],
            "fathom set 10.0.0.1 sysLocation \"rack 9\" --community private",
            "fathom set 10.0.0.1 ifAdminStatus.3 down --community private --yes",
            "fathom set 10.0.0.1 sysContact noc@example.net sysLocation \"rack 9\" --what-if");
        Command probe = Define("probe", "Is it up, and is it an agent? A ping, then one read (Test-SnmpTarget).", verbs.ProbeAsync,
            [Targets], [.. reach, Config, Mibs, Output],
            "fathom probe 10.0.0.1 10.0.0.2",
            "fathom probe acme --config fathom.yaml");
        Command describe = Define("describe", "What the MIB says of an object: kind, syntax, access, units, enumeration, description (Get-SnmpMibNode).", verbs.DescribeAsync,
            [Name], [Mibs, Output],
            "fathom describe ifOperStatus",
            "fathom describe 1.3.6.1.2.1.1.3");
        Command resolve = Define("resolve", "A name to its OID, or an OID to its name (Resolve-SnmpName).", verbs.ResolveAsync,
            [Name], [Mibs, Output],
            "fathom resolve sysName",
            "fathom resolve 1.3.6.1.2.1.1.5.0");
        Command identify = Define("identify", "Ask every target of a scope what it is and implements (Get-SnmpIdentity).", verbs.IdentifyAsync,
            [Scope], [Config, Mibs, Output],
            "fathom identify --config fathom.yaml",
            "fathom identify acme/hq --config fathom.yaml");
        Command neighbors = Define("neighbors", "Who is on each port, as LLDP hears it (Get-SnmpNeighbor).", verbs.NeighborsAsync,
            [Neighbor], [Config, Mibs, Output],
            "fathom neighbors core-1 --config fathom.yaml",
            "fathom neighbors acme/hq --config fathom.yaml");
        Command links = Define("links", "The cables between a scope's targets (Get-SnmpLink).", verbs.LinksAsync,
            [Scope], [Config, Mibs, Output],
            "fathom links --config fathom.yaml",
            "fathom links acme --config fathom.yaml");
        Command watch = Define("watch", "Run the configuration's watches and print every sample until Ctrl-C (Watch-SnmpValue).", verbs.WatchAsync,
            [Predicate], [Config, Mibs, Output],
            "fathom watch --config fathom.yaml",
            "fathom watch 'Object.Name == \"ifOperStatus\"' --config fathom.yaml");
        Command export = Define("export", "A monitoring template: from what a device implements, or from what the configuration says of a scope (Export-SnmpTemplate).", verbs.ExportAsync,
            [ExportTarget, ExportSubtree], [Format, TemplateName, .. reach, Config, Mibs],
            "fathom export 10.0.0.1 > template.yaml",
            "fathom export 10.0.0.1 --format prometheus --template-name edge",
            "fathom export acme --config fathom.yaml --template-name Acme");

        Command snapshot = Define("snapshot", "Record what a device answers, as a .snmprec file that fathom serve, snmpsim or LibreNMS plays back.", verbs.SnapshotAsync,
            [Target, SnapshotSubtree], [SnapshotOut, .. reach, Config, Mibs],
            "fathom snapshot 10.0.0.1 --out edge-1.snmprec",
            "fathom snapshot 10.0.0.1 1.3.6.1.2.1.2 > interfaces.snmprec");
        Command serve = Define("serve", "Answer as a recorded device until Ctrl-C: a .snmprec file served over SNMP, for tests and demos.", verbs.ServeAsync,
            [Recording], [Listen, ServeCommunity],
            "fathom serve edge-1.snmprec",
            "fathom serve edge-1.snmprec --listen 0.0.0.0:16100 --community lab");

        Command show = Define("show", "The configuration in force: every key with the source that supplied it, or one target's settled words with where each came from (Get-FathomConfiguration).", verbs.ConfigShowAsync,
            [], [ShowTarget, Config, Mibs, Output],
            "fathom config show --config fathom.yaml",
            "fathom config show --target core-1 --config fathom.yaml",
            "fathom config show --output json --config fathom.yaml");
        Command validate = Define("validate", "Whether a configuration composes: exit 0, or 2 with what is wrong and where.", verbs.ConfigValidateAsync,
            [], [Config, Mibs],
            "fathom config validate --config fathom.yaml");
        Command config = new("config", "Read a Fathom configuration back: what is in force and where it came from, and whether it composes.") { show, validate };

        Command import = Define("import", "Compile MIB text into a signed assembly of its types, in a scope's cache, for every later run (Import-SnmpMib).", verbs.MibImportAsync,
            [MibSource], [MibScope],
            "fathom mib import ./vendor-mibs/ACME-MIB.mib",
            "fathom mib import ./vendor-mibs",
            "sudo fathom mib import /usr/share/acme/mibs --scope all-users");
        Command list = Define("list", "The compiled MIB assemblies in the caches: their modules, whether each still holds, and what it was compiled from.", verbs.MibListAsync,
            [], [MibScope, Output],
            "fathom mib list",
            "fathom mib list --scope all-users --output json");
        Command verify = Define("verify", "Check every compiled MIB assembly: exit 0 when all hold, 1 with each one that is stale or refused and why.", verbs.MibVerifyAsync,
            [], [MibScope],
            "fathom mib verify");
        Command remove = Define("remove", "Remove a compiled module from a cache. Asks first on a terminal.", verbs.MibRemoveAsync,
            [MibModule], [MibScope, Yes, WhatIf],
            "fathom mib remove ACME-MIB",
            "fathom mib remove ACME-MIB --scope all-users --yes");
        Command key = Define("key", "Make a signing key for MIB assemblies built to ship: the private key to a file, the public key (for Mibs:TrustedKeys) printed.", verbs.MibKeyAsync,
            [], [KeyOut],
            "fathom mib key --out ci-signing.pem");
        Command build = Define("build", "Build a MIB into a folder to ship, signed with your key; a machine that trusts the key loads it without the MIB text.", verbs.MibBuildAsync,
            [MibFile], [BuildOut, SigningKey],
            "fathom mib build ./mibs/ACME-MIB.mib --out ./dist/acme --key ci-signing.pem");
        Command mib = new("mib", "Compile MIB text into the types every later run uses, look after the caches, and build MIB assemblies to ship.") { import, list, verify, remove, key, build };
        Examples[mib] = ["fathom mib import ./vendor-mibs", "fathom mib list", "fathom mib verify"];
        MibScope.AcceptOnlyFromAmong("current-user", "all-users");
        Examples[config] = ["fathom config show --config fathom.yaml", "fathom config validate --config fathom.yaml"];

        foreach (Command needsConfiguration in new[] { identify, neighbors, links, watch, show, validate })
            needsConfiguration.Validators.Add(result => RequireConfiguration(result, needsConfiguration.Name));
        export.Validators.Add(result =>
        {
            if (result.GetValue(ExportTarget) is null && result.GetResult(Config) is null)
                result.AddError("export needs a target to walk, or a configuration to export from: fathom export <target>, or --config fathom.yaml");
        });
        foreach (Command reaching in new[] { get, walk, table, set, probe, export, snapshot })
            reaching.Validators.Add(CheckSecurity);
        foreach (Argument<string[]> words in new[] { Objects, Targets })
            words.Validators.Add(NoOptions);
        foreach (Argument<string> word in new[] { Target, Subtree, Table, Name, Neighbor, Recording })
            word.Validators.Add(NoOptions);
        Assignments.Validators.Add(NoOptionsInObjects);
        Format.AcceptOnlyFromAmong("zabbix", "prometheus");

        Command explain = new("help", "Explain a command, with examples: fathom help <command>.");
        explain.Add(HelpTopic);
        explain.SetAction(verbs.HelpAsync);
        Examples[explain] = ["fathom help walk"];

        Root = new Command("fathom", "SNMP from the command line: read, walk and write devices, and work a Fathom configuration.")
        {
            get, walk, table, set, probe, describe, resolve, identify, neighbors, links, watch, export, snapshot, serve, config, mib, explain,
            Removed("getnext", "getnext is not a command; use fathom get --next"),
            Removed("bulkget", "bulkget is not a command; use fathom walk --page-size"),
            Removed("translate", "translate is not a command; use fathom resolve"),
        };

        var helpOption = new HelpOption();
        helpOption.Action = new ExamplesHelpAction((HelpAction)helpOption.Action!, Examples);
        Root.Add(helpOption);
        Root.Add(new VersionOption { Action = new VersionAction() });
        foreach ((string spelling, string message) in RemovedOptions) Root.Add(Refused(spelling, message));
    }

    /// <summary>Each command's examples, printed under its help.</summary>
    public Dictionary<Command, string[]> Examples { get; } = [];

    /// <summary>How the command a parse ended on is invoked: <c>fathom</c>, or <c>fathom get</c>.</summary>
    /// <param name="command">The command.</param>
    public string Usage(Command command) => command == Root || command.Hidden
        ? "fathom"
        : command.Parents.OfType<Command>().FirstOrDefault() is { } parent && parent != Root ? $"fathom {parent.Name} {command.Name}" : $"fathom {command.Name}";

    private Command Define(string name, string description, Func<ParseResult, CancellationToken, Task<int>> action, Argument[] arguments, Option[] options, params string[] examples)
    {
        var command = new Command(name, description);
        foreach (Argument argument in arguments) command.Add(argument);
        foreach (Option option in options) command.Add(option);
        command.SetAction(action);
        Examples[command] = examples;
        return command;
    }

    // ── what the words alone cannot say ────────────────────────────────────────────────────────────

    private void RequireConfiguration(CommandResult result, string command)
    {
        if (result.GetResult(Config) is null)
            result.AddError($"{Usage(result.Command)[7..]} reads the configuration's tree; give it with --config fathom.yaml");
    }

    /// <summary>A v3 request that cannot work is refused here, saying what is missing — never as the timeout a nameless request earns.</summary>
    private void CheckSecurity(CommandResult result)
    {
        string? user = Read(result, User);
        SnmpVersion? version = Read(result, SnmpVersion);
        if (user is not null && version is { } given and not Snmp.SnmpVersion.V3)
            result.AddError($"--user is an SNMPv3 user, and --snmp-version {Spelled(given)} has none: give --snmp-version 3, or drop it (--user implies 3)");
        if (user is null && version == Snmp.SnmpVersion.V3)
            result.AddError("SNMPv3 needs a user: --user <name> (with --auth-protocol and --priv-protocol as the user's security level asks)");
        if (Read(result, PrivProtocol) is not null && result.GetResult(AuthProtocol) is null)
            result.AddError("--priv-protocol needs --auth-protocol: USM encrypts only a message it authenticates (RFC 3414)");
    }

    // A value its own parser refused has already said so; reading it again here would throw that refusal a second
    // time, so a refused value is simply not one this check can reason about.
    private static T? Read<T>(CommandResult result, Option<T> option)
    {
        try
        {
            return result.GetValue(option);
        }
        catch (InvalidOperationException)
        {
            return default;
        }
    }

    private static string Spelled(SnmpVersion version) => version switch
    {
        Snmp.SnmpVersion.V1 => "1",
        Snmp.SnmpVersion.V2c => "2c",
        _ => "3",
    };

    // An object, a target or a name never starts with a dash, so a dash word that reached one is an option nobody
    // has -- refused as an option, rather than looked up as an object and refused as a typo of one.
    private static void NoOptions(ArgumentResult result)
    {
        foreach (Token token in result.Tokens)
            if (LooksLikeAnOption(token.Value)) result.AddError(NotAnOption(token.Value));
    }

    // set's objects are at the even places; its values may be anything, a negative number included.
    private static void NoOptionsInObjects(ArgumentResult result)
    {
        for (int i = 0; i < result.Tokens.Count; i += 2)
            if (LooksLikeAnOption(result.Tokens[i].Value)) result.AddError(NotAnOption(result.Tokens[i].Value));
    }

    private static bool LooksLikeAnOption(string word)
        => word.Length > 1 && word[0] == '-' && !double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    /// <summary>What a dash word that is no option of fathom's is told: the replacement, for an old Net-SNMP spelling.</summary>
    /// <param name="word">The word as written.</param>
    public static string NotAnOption(string word) => word switch
    {
        _ when word.StartsWith("-Cn", StringComparison.Ordinal) => RemovedOptions["-Cn"],
        _ when word.StartsWith("-Cr", StringComparison.Ordinal) => RemovedOptions["-Cr"],
        _ when RemovedOptions.TryGetValue(word, out string? message) => message,
        _ => $"'{word}' is not an option; see fathom --help, or fathom <command> --help",
    };

    /// <summary>The Net-SNMP-shaped spellings fathom no longer takes, and what each one is told instead.</summary>
    public static IReadOnlyDictionary<string, string> RemovedOptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["-c"] = "-c is not an option; use --community",
        ["-v"] = "-v is not an option; use --snmp-version (and --version for fathom's own version)",
        ["-V"] = "-V is not an option; use --version",
        ["-t"] = "-t is not an option; use --timeout (2s, 500ms)",
        ["-u"] = "-u is not an option; use --user",
        ["-l"] = "-l is not an option; the security level follows from --auth-protocol and --priv-protocol",
        ["-a"] = "-a is not an option; use --auth-protocol",
        ["-x"] = "-x is not an option; use --priv-protocol",
        ["-A"] = "-A is not an option; a passphrase is never an argument, which shell history and process lists keep: set FATHOM_AUTH_PASSPHRASE, or fathom asks for it on a terminal",
        ["-X"] = "-X is not an option; a passphrase is never an argument, which shell history and process lists keep: set FATHOM_PRIV_PASSPHRASE, or fathom asks for it on a terminal",
        ["-e"] = "-e is not an option; use --engine-id",
        ["-Cn"] = "-Cn is not an option; fathom walk reads with GETBULK on its own, and --page-size says how many objects each request asks for",
        ["-Cr"] = "-Cr is not an option; use fathom walk --page-size",
        ["-p"] = "-p is not an option; use --config",
        ["--document"] = "--document is not an option; use --config",
        ["--plan"] = "--plan is not an option; use --config",
        ["-f"] = "-f is not an option; use --format",
        ["-T"] = "-T is not an option; use --template-name",
        ["--template"] = "--template is not an option; use --template-name",
        ["-m"] = "-m is not an option; use --mibs",
    };

    // A removed spelling is an option of the parser's own, hidden from help, whose only effect is its refusal: the
    // parser then consumes its value as it would have (so `-c public` is one mistake, not two) and reports it
    // with every other parse error. It is not an alias -- it never binds anything.
    private static Option<string> Refused(string spelling, string message)
    {
        var refused = new Option<string>(spelling) { Hidden = true, Recursive = true, Arity = ArgumentArity.ZeroOrOne };
        refused.Validators.Add(result => result.AddError(message));
        return refused;
    }

    private static Command Removed(string name, string message)
    {
        var removed = new Command(name) { Hidden = true };
        removed.Add(new Argument<string[]>("rest") { Arity = ArgumentArity.ZeroOrMore });
        removed.Validators.Add(result => result.AddError(message));
        return removed;
    }

    // ── values that need reading ───────────────────────────────────────────────────────────────────

    private static CliOutputFormat ParseOutput(ArgumentResult result)
    {
        string text = result.Tokens.Count > 0 ? result.Tokens[0].Value : string.Empty;
        switch (text.ToUpperInvariant())
        {
            case "TEXT": return CliOutputFormat.Text;
            case "TABLE": return CliOutputFormat.Table;
            case "JSON": return CliOutputFormat.Json;
            case "CSV": return CliOutputFormat.Csv;
            default:
                result.AddError($"--output takes text, table, json or csv, not '{text}'");
                return default;
        }
    }

    private static SnmpVersion? ParseVersion(ArgumentResult result)
    {
        string text = result.Tokens[0].Value;
        switch (text)
        {
            case "1": return Snmp.SnmpVersion.V1;
            case "2c" or "2": return Snmp.SnmpVersion.V2c;
            case "3": return Snmp.SnmpVersion.V3;
            default:
                result.AddError($"unknown SNMP version '{text}'; try 1, 2c or 3");
                return null;
        }
    }

    /// <summary>A duration the way the module binds one: bare seconds, a unit (<c>2s</c>, <c>500ms</c>), or <c>00:00:02</c> — <see cref="FathomDuration"/>'s rule.</summary>
    private static TimeSpan? ParseTimeout(ArgumentResult result)
    {
        string text = result.Tokens[0].Value;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0)
            return TimeSpan.FromSeconds(seconds);
        if (FathomDuration.TryParse(text) is { } duration) return duration;
        result.AddError($"--timeout takes a duration such as 2s, 500ms or 00:00:02, not '{text}'");
        return null;
    }

    private static int ParseCount(ArgumentResult result, string option, int minimum)
    {
        string text = result.Tokens[0].Value;
        if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int count) && count >= minimum) return count;
        result.AddError($"{option} takes a whole number of {minimum} or more, not '{text}'");
        return default;
    }

    private static AuthProtocol? ParseAuth(ArgumentResult result)
    {
        string text = result.Tokens[0].Value;
        AuthProtocol? named = text.ToUpperInvariant() switch
        {
            "MD5" => Snmp.AuthProtocol.HmacMd5,
            "SHA" or "SHA1" or "SHA-1" => Snmp.AuthProtocol.HmacSha1,
            "SHA-256" or "SHA256" => Snmp.AuthProtocol.HmacSha256,
            "SHA-384" or "SHA384" => Snmp.AuthProtocol.HmacSha384,
            "SHA-512" or "SHA512" => Snmp.AuthProtocol.HmacSha512,
            _ when Enum.TryParse(text, ignoreCase: true, out AuthProtocol parsed) && parsed is not Snmp.AuthProtocol.None && Enum.IsDefined(parsed) && !char.IsDigit(text[0]) => parsed,
            _ => null,
        };
        if (named is null) result.AddError($"unknown authentication protocol '{text}'; try HmacMd5 (MD5), HmacSha1 (SHA), HmacSha256 (SHA-256), HmacSha384 (SHA-384) or HmacSha512 (SHA-512)");
        return named;
    }

    private static PrivProtocol? ParsePriv(ArgumentResult result)
    {
        string text = result.Tokens[0].Value;
        PrivProtocol? named = text.ToUpperInvariant() switch
        {
            "DES" => Snmp.PrivProtocol.Des,
            "AES" or "AES128" or "AES-128" => Snmp.PrivProtocol.Aes128,
            "AES-192" => Snmp.PrivProtocol.Aes192,
            "AES-256" => Snmp.PrivProtocol.Aes256,
            "AES192C" or "AES-192C" => Snmp.PrivProtocol.Aes192Reeder,
            "AES256C" or "AES-256C" => Snmp.PrivProtocol.Aes256Reeder,
            _ when Enum.TryParse(text, ignoreCase: true, out PrivProtocol parsed) && parsed is not Snmp.PrivProtocol.None && Enum.IsDefined(parsed) && !char.IsDigit(text[0]) => parsed,
            _ => null,
        };
        if (named is null) result.AddError($"unknown privacy protocol '{text}'; try Des (DES), Aes128 (AES), Aes192, Aes256, Aes192Reeder (AES-192C) or Aes256Reeder (AES-256C)");
        return named;
    }

    // ── help and version ───────────────────────────────────────────────────────────────────────────

    /// <summary>The framework's help, and then the command's examples: what a reader copies first.</summary>
    private sealed class ExamplesHelpAction(HelpAction help, IReadOnlyDictionary<Command, string[]> examples) : SynchronousCommandLineAction
    {
        public override bool ClearsParseErrors => true;

        public override int Invoke(ParseResult parseResult)
        {
            help.Invoke(parseResult);
            if (!examples.TryGetValue(parseResult.CommandResult.Command, out string[]? lines)) return 0;
            TextWriter output = parseResult.InvocationConfiguration.Output;
            output.WriteLine("Examples:");
            foreach (string line in lines) output.WriteLine($"  {line}");
            output.WriteLine();
            return 0;
        }
    }

    /// <summary>The build's informational version, not the entry assembly's: the tests' host is not fathom.</summary>
    private sealed class VersionAction : SynchronousCommandLineAction
    {
        public override int Invoke(ParseResult parseResult)
        {
            parseResult.InvocationConfiguration.Output.WriteLine(CliApp.InformationalVersion);
            return 0;
        }
    }
}
