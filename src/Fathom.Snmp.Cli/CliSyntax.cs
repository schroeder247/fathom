// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Globalization;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>What <c>set --type</c> says a value is, for an object no loaded MIB types.</summary>
internal enum CliValueType
{
    /// <summary>INTEGER (Integer32).</summary>
    Integer,

    /// <summary>Unsigned32.</summary>
    Unsigned,

    /// <summary>Counter32.</summary>
    Counter32,

    /// <summary>Counter64.</summary>
    Counter64,

    /// <summary>Gauge32, which Unsigned32 shares its tag with.</summary>
    Gauge,

    /// <summary>TimeTicks, in hundredths of a second.</summary>
    TimeTicks,

    /// <summary>OCTET STRING, the word's text as UTF-8.</summary>
    String,

    /// <summary>OCTET STRING, the word read as hexadecimal octets (<c>001A2B</c>, <c>00:1a:2b</c>).</summary>
    Hex,

    /// <summary>OBJECT IDENTIFIER, dotted or by name.</summary>
    Oid,

    /// <summary>IpAddress.</summary>
    IpAddress,
}

/// <summary>
/// <b>What fathom's command line says, as System.CommandLine's tree</b> — the commands, their arguments and
/// options, the help each one prints with its examples, and the old Net-SNMP spellings refused with the word
/// that replaced them. Parsing, help, <c>--version</c>, typo hints, completions and the <c>--</c> separator are the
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

    // No DefaultValueFactory where the help would print the default as the type does (00:00:05, Text), or would print
    // what the environment holds: the description says it as an operator writes it, and the command applies it.
    public Option<string?> Community { get; } = new("--community")
    {
        Description = $"The community string (default: {CliReach.CommunityVariable} when set, else public). An argument is seen in the process list and kept in shell history; the variable is not.",
        HelpName = "text",
    };

    public Option<SnmpVersion?> SnmpVersion { get; } = new("--snmp-version")
    {
        Description = "1, 2c or 3 (default: 2c; --user implies 3).",
        HelpName = "1|2c|3",
        CustomParser = ParseVersion,
    };

    public Option<TimeSpan?> Timeout { get; } = new("--timeout")
    {
        Description = "How long one exchange may take: 2s, 500ms, 00:00:02, or seconds (default: 5s).",
        HelpName = "duration",
        CustomParser = ParseTimeout,
    };

    public Option<int?> Retries { get; } = new("--retries")
    {
        Description = "How many times a request is sent again after the first (default: 2).",
        HelpName = "n",
        CustomParser = result => ParseCount(result, "--retries", minimum: 0),
    };

    public Option<string?> User { get; } = new("--user")
    {
        Description = "The SNMPv3 user; implies --snmp-version 3. A user the config's Security section declares is used as declared.",
        HelpName = "name",
    };

    public Option<AuthProtocol?> AuthProtocol { get; } = new("--auth-protocol")
    {
        Description = "SNMPv3 authentication: HmacMd5 (MD5), HmacSha1 (SHA), HmacSha224 (SHA-224), HmacSha256 (SHA-256), HmacSha384 (SHA-384), HmacSha512 (SHA-512). Its passphrase comes from FATHOM_AUTH_PASSPHRASE or a prompt.",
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
        Description = $"The config (fathom.yaml or .json): targets by name, scopes by path, users by name, MIBs by path. Without it, the file {CliReach.ConfigurationVariable} names, else fathom.yaml in the per-user config folder. A scope that discovers from a network (Discover: 10.0.0.0/24) is scanned by each command that reads its devices.",
        HelpName = "file",
    };

    public Option<bool> Resolve { get; } = new("--resolve")
    {
        Description = "Also read every secret the config refers to (secret://store/path), from the stores it names: files, environment and the operating system's own here.",
    };

    public Option<string?> ShowTarget { get; } = new("--target")
    {
        Description = "One target's settled words, each with the level of the tree or the policy that settled it: a name or a path (lab/dc-a/core-1).",
        HelpName = "name",
    };

    public Option<string[]> Mibs { get; } = new("--mibs")
    {
        Description = "A MIB file or directory to load first; repeat for more. What fathom mib import compiled and the config's Mibs: are loaded without it.",
        HelpName = "path",
        Arity = ArgumentArity.OneOrMore,
        AllowMultipleArgumentsPerToken = false,
    };

    public Option<CliOutputFormat> Output { get; } = new("--output")
    {
        Description = "text (name = value, as the MIB renders it; the default), table (aligned columns), json (one array of objects), jsonl (one object a line, written as it arrives: the form for a stream) or csv (with a header).",
        HelpName = "text|table|json|jsonl|csv",
        CustomParser = ParseOutput,
    };

    public Option<bool> Verbose { get; } = new("--verbose")
    {
        Description = "Log the wire and the reads to stderr: each request, each answer, each retransmit.",
        Recursive = true,
    };

    public Option<bool> Quiet { get; } = new("--quiet")
    {
        Description = "Write no log and no notes to stderr: only a failure's line.",
        Recursive = true,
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

    /// <summary>Whom <c>find</c> looks for.</summary>
    public Argument<string> Machine { get; } = new("machine") { Description = "A MAC address, however it is written (a4:5e:60:01:00:0c, a45e.6001.000c), or an IP address." };

    /// <summary>Whether <c>find</c> shows the ports on the way.</summary>
    public Option<bool> Path { get; } = new("--path") { Description = "Show the ports on the way to it too; 'here' says which one it is on." };

    /// <summary>What <c>config add</c> adds.</summary>
    public Argument<string[]> Added { get; } = new("device") { Description = "Addresses (host, host:port), or networks to scan: 10.0.0.0/24 sends every address a request with the community in it, the empty ones too.", Arity = ArgumentArity.OneOrMore };

    /// <summary>Where <c>config add</c> puts it.</summary>
    public Option<string?> Into { get; } = new("--to") { Description = "The environment or the scope to put it in (campus, campus/hq), made when it is not there. The config's only environment when omitted.", HelpName = "scope" };

    /// <summary>What <c>config add</c> calls the one device it is given.</summary>
    public Option<string?> AddedName { get; } = new("--name") { Description = "What to call the device; the host part of its sysName when omitted.", HelpName = "name" };

    /// <summary>Whether <c>config add</c> adds without asking the device.</summary>
    public Option<bool> Unasked { get; } = new("--no-probe") { Description = "Add the addresses as given, without asking whether an agent answers there." };

    /// <summary>Whether <c>config add</c> leaves the file as it is; unlike <see cref="WhatIf"/>, the addresses are asked.</summary>
    public Option<bool> AddedWhatIf { get; } = new("--what-if") { Description = "Say what would be added, and leave the file as it is. The addresses are still asked, so a network is still scanned." };

    /// <summary>The environment <c>config init</c> starts with.</summary>
    public Argument<string> FirstEnvironment { get; } = new("environment") { Description = "The first environment's name: a site, a customer, a network.", Arity = ArgumentArity.ZeroOrOne, DefaultValueFactory = static _ => "network" };

    public Option<bool> WhatIf { get; } = new("--what-if") { Description = "Say what would be written, and send nothing." };

    public Option<CliValueType?> ValueType { get; } = new("--type")
    {
        Description = "The type of a value written to an object no loaded MIB defines: integer (i), unsigned (u), counter32 (c), counter64, gauge, timeticks (t), string (s), hex (x), oid (o) or ipaddress (a). The MIB types every object it defines.",
        HelpName = "type",
        CustomParser = ParseValueType,
    };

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

    public Argument<string> Target { get; } = new("target") { Description = "An address (host, host:port, [v6]:port; port 161 unless given), with a config a target's name or a scope's path (acme, acme/hq, *), or - for the targets standard input lists, one a line." };

    public Argument<string[]> Objects { get; } = new("object") { Description = "Object names (sysName reads its one instance, ifDescr every row), instances (ifDescr.2) or OIDs.", Arity = ArgumentArity.OneOrMore };

    public Argument<string> Subtree { get; } = new("subtree") { Description = "The subtree to walk, by name or OID (system, ifTable, 1.3.6.1.2.1)." };

    public Argument<string> Table { get; } = new("table") { Description = "The conceptual table, by name or OID (ifTable, 1.3.6.1.2.1.2.2)." };

    public Argument<string[]> Assignments { get; } = new("object value") { Description = "Pairs of an object and the value to write, typed by the MIB.", Arity = ArgumentArity.OneOrMore };

    public Argument<string[]> Targets { get; } = new("target") { Description = "Addresses (port 161 unless given), with a config target names and scope paths, or - for the targets standard input lists.", Arity = ArgumentArity.OneOrMore };

    public Argument<string> Name { get; } = new("name") { Description = "A name (sysName, sysName.0, ifTable) or an OID." };

    public Argument<string> Scope { get; } = new("scope") { Description = "A scope's path in the config (acme, acme/hq); every target when omitted.", Arity = ArgumentArity.ZeroOrOne, DefaultValueFactory = _ => "*" };

    // ── ports ──────────────────────────────────────────────────────────────────────────────────────

    public Option<TimeSpan?> Over { get; } = new("--over")
    {
        Description = "Watch the counters this long and say how busy each port is: 5s, 1m, or seconds. Switches refresh their counters every few seconds, so much less than 5s reads as idle.",
        HelpName = "duration",
        CustomParser = result => ParseDuration(result, "--over"),
    };

    public Option<bool> Down { get; } = new("--down")
    {
        Description = "Only the ports that are down and should not be: enabled, with no link.",
    };

    public Option<bool> Errors { get; } = new("--errors")
    {
        Description = "Only the ports losing packets, to errors or discards: during --over, or ever without it.",
    };

    public Option<int?> Busy { get; } = new("--busy")
    {
        Description = "Only the ports at this percentage of their speed or more, either way; watches for 5s unless --over says.",
        HelpName = "percent",
        CustomParser = result => ParseCount(result, "--busy", minimum: 0),
    };

    public Argument<string> Neighbor { get; } = new("target") { Description = "A target's name or a scope's path in the config." };

    public Argument<string?> Predicate { get; } = new("target or predicate")
    {
        Description = "Followed by objects, what to watch: an address, or with a config a target or scope. Alone, which of the config's samples to print, as a LINQ predicate (Object.Name == \"ifOperStatus\").",
        Arity = ArgumentArity.ZeroOrOne,
    };

    public Argument<string[]> Watched { get; } = new("object")
    {
        Description = "The objects to read from the target at every --interval: scalars, instances, columns or tables, by name or OID.",
        Arity = ArgumentArity.ZeroOrMore,
    };

    public Option<TimeSpan?> Interval { get; } = new("--interval")
    {
        Description = "With objects, how often to read them: 5s, 500ms, 1m; 5s when omitted.",
        HelpName = "duration",
        CustomParser = result => ParseDuration(result, "--interval"),
    };

    public Option<string[]> Columns { get; } = new("--columns")
    {
        Description = "Only these columns, in this order; only they are read (ifDescr,ifOperStatus).",
        HelpName = "names",
        AllowMultipleArgumentsPerToken = false,
        CustomParser = result => [.. result.Tokens.SelectMany(token => token.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))],
    };

    public Argument<string> Before { get; } = new("before") { Description = "The earlier side: a recording (a .snmprec file), or a device read now." };

    public Argument<string> After { get; } = new("after") { Description = "The later side: a recording, or a device read now." };

    public Option<string?> CompareSubtree { get; } = new("--subtree")
    {
        Description = "Compare only what is beneath this object (default: what the recording holds, or everything beneath internet, 1.3.6.1).",
        HelpName = "object",
    };

    public Option<bool> ExcludeCounters { get; } = new("--exclude-counters") { Description = "Leave out the counters, which always differ, so what is left is what changed." };

    public Argument<string?> TemplateTarget { get; } = new("target") { Description = "An address to walk, or with a config a target or scope (every target when omitted).", Arity = ArgumentArity.ZeroOrOne };

    public Argument<string?> TemplateSubtree { get; } = new("subtree") { Description = "For a device: the subtree to walk (default: mib-2).", Arity = ArgumentArity.ZeroOrOne };

    public Argument<string?> RecordSubtree { get; } = new("subtree") { Description = "The subtree to record (default: everything beneath internet, 1.3.6.1).", Arity = ArgumentArity.ZeroOrOne };

    public Option<string?> WatchName { get; } = new("--watch") { Description = "One of the config's watches, by name: only the samples its Where lets through (Watch-SnmpValue -Watch).", HelpName = "name" };

    public Option<string?> RecordOut { get; } = new("--out") { Description = "The .snmprec file to write; standard output when omitted." };

    public Argument<string> Recording { get; } = new("recording") { Description = "A .snmprec file: fathom record's, snmpsim's or LibreNMS's." };

    public Option<string> Listen { get; } = new("--listen") { Description = "Where to answer, address:port.", DefaultValueFactory = _ => "127.0.0.1:1161" };

    public Argument<string> Manager { get; } = new("manager") { Description = "Where the notification goes: an address (host, host:port, [v6]:port; port 162 unless given), or with a config a target's name." };

    public Argument<string> Notification { get; } = new("notification") { Description = "The notification, by its MIB name (linkDown, coldStart) or a dotted OID: its snmpTrapOID.0." };

    public Argument<string[]> Payload { get; } = new("object value") { Description = "Pairs of an object and the value it carries, typed by the MIB (ifIndex.2 2 ifOperStatus.2 down).", Arity = ArgumentArity.ZeroOrMore };

    public Option<bool> Inform { get; } = new("--inform") { Description = "Send an InformRequest, which the manager acknowledges (retransmitted up to --retries), rather than a trap." };

    public Argument<string?> Receiver { get; } = new("receiver") { Description = "With a config, one of its Receivers: by name; the only one it declares when omitted.", Arity = ArgumentArity.ZeroOrOne };

    public Option<string?> TrapListen { get; } = new("--listen") { Description = "Where to listen, address:port (0.0.0.0:162 when the config declares no receiver; port 162 unless given).", HelpName = "address" };

    public Option<int?> First { get; } = new("--first")
    {
        Description = "Stop after this many samples or notifications; at Ctrl-C when omitted.",
        HelpName = "n",
        CustomParser = result => ParseCount(result, "--first", minimum: 1),
    };

    public Option<string?> ServeCommunity { get; } = new("--community") { Description = $"The community it answers (default: {CliReach.CommunityVariable} when set, else public).", HelpName = "text" };

    public Option<string?> AgentXMaster { get; } = new("--agentx-master")
    {
        Description = "Also be an AgentX master (RFC 2741): subagents -- snmpd -X, a vendor's daemon -- register their subtrees with the served device. Where they connect, as snmpd.conf's agentXSocket says it: unix:/var/agentx/master when omitted (tcp:127.0.0.1:705 on Windows).",
        HelpName = "address",
        Arity = ArgumentArity.ZeroOrOne,
    };

    public Option<string?> SubagentOf { get; } = new("--subagent-of")
    {
        Description = "Serve into an AgentX master's tree instead of a port: the recording becomes subtrees of snmpd's (or another master's) agent. unix:/var/agentx/master, tcp:host:705.",
        HelpName = "address",
    };

    public Option<string[]> SubagentSubtree { get; } = new("--subtree")
    {
        Description = "A subtree --subagent-of registers with the master, by name or OID; repeat for more.",
        HelpName = "oid",
    };

    public Argument<string> MibSource { get; } = new("path") { Description = "A MIB file, or a directory of them." };

    public Argument<string> MibFile { get; } = new("file") { Description = "A MIB file." };

    /// <summary><c>fathom secret</c>, whose commands read no secret to compose the config.</summary>
    public Command Secret { get; }

    public Argument<string> NewSecretStore { get; } = new("store") { Description = "The store's name, which references say: ops, for secret://ops/core-routers/auth." };

    // Takes every word there is, so a secret typed after the name is refused by this command and not repeated by the parser.
    public Argument<string[]> SecretToSet { get; } = new("secret") { Description = "Where it is kept: store/name, or the reference as the config has it. The secret itself is asked for, or read from a pipe.", Arity = ArgumentArity.OneOrMore, HelpName = "store/name" };

    public Argument<string> SecretToRemove { get; } = new("secret") { Description = "Where it is kept: store/name, or the reference as the config has it.", HelpName = "store/name" };

    public Argument<string?> SecretStoreOnly { get; } = new("store") { Description = "One store; every one of the operating system's the config declares when not given.", Arity = ArgumentArity.ZeroOrOne };

    public Option<string?> SecretKind { get; } = new("--kind")
    {
        Description = "The store's kind: dpapi on Windows, keychain on macOS, secret-service on Linux. This machine's own when not given.",
        HelpName = "kind",
    };

    public Argument<string> MibModule { get; } = new("module") { Description = "A compiled module's name (ACME-MIB)." };

    public Option<string> MibScope { get; } = new("--scope")
    {
        Description = "Whose cache: current-user (yours, the default) or all-users (the machine's; writing it needs elevation).",
        HelpName = "current-user|all-users",
        DefaultValueFactory = _ => "current-user",
    };

    // list, verify and remove look in both caches unless told which, so theirs has no default to print.
    public Option<string?> MibScopeOnly { get; } = new("--scope")
    {
        Description = "Whose cache: current-user (yours) or all-users (the machine's); both when omitted.",
        HelpName = "current-user|all-users",
    };

    public Argument<string[]> HelpTopic { get; } = new("command") { Description = "The command to explain.", Arity = ArgumentArity.ZeroOrMore };

    public Argument<string> Shell { get; } = new("shell") { Description = "The shell the script is for: bash, zsh, fish or pwsh." };

    public Option<int?> Position { get; } = new("--position") { Description = "Where the cursor is in the line, in characters; its end when omitted." };

    public Argument<string[]> Line { get; } = new("line") { Description = "The command line being completed, as the shell holds it.", Arity = ArgumentArity.ZeroOrMore };

    private readonly CliApp _verbs;

    /// <summary>The root: <c>fathom</c>, with every command beneath it.</summary>
    public Command Root { get; }

    /// <summary>How fathom parses: no response files, so <c>@</c> starts a value rather than naming a file.</summary>
    public ParserConfiguration Parser { get; } = new() { ResponseFileTokenReplacer = null };

    /// <summary>Build the tree, each command running <paramref name="verbs"/>' action for it.</summary>
    /// <param name="verbs">What each command does.</param>
    public CliSyntax(CliApp verbs)
    {
        ArgumentNullException.ThrowIfNull(verbs);
        _verbs = verbs;
        Option[] reach = [Community, SnmpVersion, Timeout, Retries, User, AuthProtocol, PrivProtocol, EngineId];
        // The config nobody named on the command line is the environment's, else the per-user file's: the
        // option's own default, so every command reads it the same way and its help shows which file that is.
        Config.DefaultValueFactory = _ => verbs.DefaultConfiguration;

        Command get = Define("get", "Read objects from a target (Get-SnmpValue).", verbs.GetAsync,
            [Target, Objects], [Next, .. reach, Config, Mibs, Output],
            "fathom get 10.0.0.1 sysName sysUpTime",
            "fathom get 10.0.0.1 ifDescr.1 --next",
            "fathom get 10.0.0.9 sysName --user ops --auth-protocol SHA-256 --priv-protocol AES",
            "fathom get core-1 sysName --config fathom.yaml");
        Command walk = Define("walk", "Read every object beneath a subtree (Invoke-SnmpWalk).", verbs.WalkAsync,
            [Target, Subtree], [PageSize, .. reach, Config, Mibs, Output],
            "fathom walk 10.0.0.1 system",
            "fathom walk 10.0.0.1 ifTable --page-size 50",
            "fathom walk 10.0.0.1 ifTable --output jsonl | jq .value",
            "fathom walk acme/hq system --config fathom.yaml");
        Command table = Define("table", "Read a conceptual table as rows and columns (Get-SnmpTable).", verbs.TableAsync,
            [Target, Table], [Columns, .. reach, Config, Mibs, Output],
            "fathom table 10.0.0.1 ifTable",
            "fathom table 10.0.0.1 ifTable --columns ifDescr,ifOperStatus --output table",
            "fathom table core-1 ifXTable --config fathom.yaml");
        Command set = Define("set", "Write values, typed by the MIB, in one request a device; a scope is every device beneath it (Set-SnmpValue). Asks first on a terminal, for each device.", verbs.SetAsync,
            [Target, Assignments], [Yes, WhatIf, ValueType, .. reach, Config, Mibs, Output],
            "fathom set 10.0.0.1 sysLocation \"rack 9\" --community private",
            "fathom set 10.0.0.1 ifAdminStatus.3 down --community private --yes",
            "fathom set 10.0.0.1 sysContact noc@example.net sysLocation \"rack 9\" --what-if",
            "fathom set 10.0.0.1 1.3.6.1.4.1.9999.1.0 42 --type integer --yes",
            "fathom set campus/hq sysContact noc@example.net --what-if --config fathom.yaml");
        Command probe = Define("probe", "Is it up, and is it an agent? A ping, then one read (Test-SnmpTarget).", verbs.ProbeAsync,
            [Targets], [.. reach, Config, Mibs, Output],
            "fathom probe 10.0.0.1 10.0.0.2",
            "fathom probe - < hosts.txt",
            "fathom probe acme --config fathom.yaml");
        Command describe = Define("describe", "What the MIB says of an object: kind, syntax, access, units, enumeration, description (Get-SnmpMibNode).", verbs.DescribeAsync,
            [Name], [Config, Mibs, Output],
            "fathom describe ifOperStatus",
            "fathom describe 1.3.6.1.2.1.1.3");
        Command resolve = Define("resolve", "A name to its OID, or an OID to its name (Resolve-SnmpName).", verbs.ResolveAsync,
            [Name], [Config, Mibs, Output],
            "fathom resolve sysName",
            "fathom resolve 1.3.6.1.2.1.1.5.0");
        Command identify = Define("identify", "What every target of a scope is: vendor, model, version, serial number, and the MIBs it implements (Get-SnmpIdentity).", verbs.IdentifyAsync,
            [Scope], [Config, Mibs, Output],
            "fathom identify --config fathom.yaml",
            "fathom identify acme/hq --config fathom.yaml");
        Command ports = Define("ports", "A device's ports: up or down and since when, speed, errors, and with --over how busy (Get-SnmpPort).", verbs.PortsAsync,
            [Target], [Down, Errors, Busy, Over, .. reach, Config, Mibs, Output],
            "fathom ports 10.0.0.1",
            "fathom ports 10.0.0.1 --over 5s --output table",
            "fathom ports campus --down --config fathom.yaml",
            "fathom ports core-1 --busy 80 --config fathom.yaml");
        Command neighbors = Define("neighbors", "Who is on each port, as LLDP hears it, or CDP on a Cisco device without LLDP (Get-SnmpNeighbor).", verbs.NeighborsAsync,
            [Neighbor], [Config, Mibs, Output],
            "fathom neighbors core-1 --config fathom.yaml",
            "fathom neighbors acme/hq --config fathom.yaml");
        Command links = Define("links", "The cables between a scope's targets (Get-SnmpLink).", verbs.LinksAsync,
            [Scope], [Config, Mibs, Output],
            "fathom links --config fathom.yaml",
            "fathom links acme --config fathom.yaml");
        Command find = Define("find", "Which switch and port a machine is on, by its MAC or IP address (Find-SnmpMachine).", verbs.FindAsync,
            [Machine, Scope], [Path, Config, Mibs, Output],
            "fathom find 10.0.0.12 --config fathom.yaml",
            "fathom find a45e.6001.000c campus/hq --config fathom.yaml",
            "fathom find 10.0.0.12 --path --config fathom.yaml");
        Command watch = Define("watch", "Print a device's objects as they are read, over and over, or every sample the config's variables pull, until Ctrl-C (Watch-SnmpValue).", verbs.WatchAsync,
            [Predicate, Watched], [Interval, First, WatchName, .. reach, Config, Mibs, Output],
            "fathom watch 10.0.0.1 ifOperStatus --interval 5s",
            "fathom watch core-1 ifHCInOctets.3 ifHCOutOctets.3 --interval 1s --config fathom.yaml",
            "fathom watch --config fathom.yaml",
            "fathom watch --watch core-ifs --config fathom.yaml",
            "fathom watch --config fathom.yaml --output jsonl | jq 'select(.object == \"ifOperStatus.2\")'",
            "fathom watch 'Object.Name == \"ifOperStatus\"' --config fathom.yaml");
        Command template = Define("template", "A monitoring template: from what a device implements, or from what the config says of a scope (Export-SnmpTemplate).", verbs.TemplateAsync,
            [TemplateTarget, TemplateSubtree], [Format, TemplateName, .. reach, Config, Mibs],
            "fathom template 10.0.0.1 > template.yaml",
            "fathom template 10.0.0.1 --format prometheus --template-name edge",
            "fathom template acme --config fathom.yaml --template-name Acme");

        Command compare = Define("compare", "What differs between two recordings, or a recording and the device now (Compare-SnmpValue).", verbs.CompareAsync,
            [Before, After], [CompareSubtree, ExcludeCounters, .. reach, Config, Mibs, Output],
            "fathom compare monday.snmprec tuesday.snmprec",
            "fathom compare core-1.snmprec core-1 --exclude-counters --config fathom.yaml",
            "fathom compare 10.0.0.1 10.0.0.2 --subtree ifTable");
        Command record = Define("record", "Record what a device answers, as a .snmprec file that fathom serve, snmpsim or LibreNMS plays back.", verbs.RecordAsync,
            [Target, RecordSubtree], [RecordOut, .. reach, Config, Mibs],
            "fathom record 10.0.0.1 --out edge-1.snmprec",
            "fathom record 10.0.0.1 1.3.6.1.2.1.2 > interfaces.snmprec");
        Command serve = Define("serve", "Answer as a recorded device until Ctrl-C: a .snmprec file served over SNMP, for tests and demos -- on a port, as an AgentX master snmpd's subagents register with, or as a subagent of a running snmpd.", verbs.ServeAsync,
            [Recording], [Listen, ServeCommunity, AgentXMaster, SubagentOf, SubagentSubtree],
            "fathom serve edge-1.snmprec",
            "fathom serve edge-1.snmprec --listen 0.0.0.0:16100 --community lab",
            "fathom serve edge-1.snmprec --agentx-master tcp:127.0.0.1:7705",
            "fathom serve ups.snmprec --subagent-of unix:/var/agentx/master --subtree 1.3.6.1.2.1.33");

        Command send = Define("send", "Send a trap, or with --inform an acknowledged inform, to a manager: the notification by its MIB name, its payload typed by the MIB (Send-SnmpTrap).", verbs.TrapSendAsync,
            [Manager, Notification, Payload], [Inform, ValueType, .. reach, Config, Mibs],
            "fathom trap send 10.0.0.5 linkDown ifIndex.2 2 ifAdminStatus.2 up ifOperStatus.2 down",
            "fathom trap send 10.0.0.5:1162 coldStart --community lab",
            "fathom trap send nms-1 linkUp ifIndex.2 2 --inform --config fathom.yaml",
            "fathom trap send 10.0.0.5 1.3.6.1.4.1.9999.0.1 1.3.6.1.4.1.9999.1.0 42 --type integer --user ops --auth-protocol SHA-256");
        Command listen = Define("listen", "Print every trap and inform a receiver hears, acknowledging each inform, until Ctrl-C or --first have arrived (Receive-SnmpTrap).", verbs.TrapListenAsync,
            [Receiver], [TrapListen, First, Config, Mibs, Output],
            "sudo fathom trap listen",
            "fathom trap listen --listen 0.0.0.0:1162 --output jsonl | jq .notification",
            "fathom trap listen --listen 127.0.0.1:1162 --first 1",
            "fathom trap listen nms --config fathom.yaml");

        Command trap = new("trap", "Send a trap or an inform to a manager, or be the manager and listen for them.") { send, listen };
        Examples[trap] = ["fathom trap send 10.0.0.5 linkDown ifIndex.2 2", "fathom trap listen --listen 0.0.0.0:1162"];

        Command show = Define("show", "The config in force: every key with the source that supplied it, or one target's settled words with where each came from (Get-FathomConfig).", verbs.ConfigShowAsync,
            [], [ShowTarget, Config, Mibs, Output],
            "fathom config show --config fathom.yaml",
            "fathom config show --target core-1 --config fathom.yaml",
            "fathom config show --output json --config fathom.yaml");
        Command validate = Define("validate", "Whether a config composes: exit 0, or 2 with what is wrong and where.", verbs.ConfigValidateAsync,
            [], [Resolve, Config, Mibs],
            "fathom config validate --config fathom.yaml",
            "fathom config validate --config fathom.yaml --resolve");
        Command init = Define("init", "Start a config: a fathom.yaml with one environment, ready for config add.", verbs.ConfigInitAsync,
            [FirstEnvironment], [Community, Config],
            "fathom config init campus --config fathom.yaml",
            "fathom config init campus --community secret://files/campus --config fathom.yaml");
        Command add = Define("add", "Put devices in the config: the ones that answer, by the name each gives itself; the rest of the file stays as it is (Add-SnmpTarget). Given a network, it scans it.", verbs.ConfigAddAsync,
            [Added], [Into, AddedName, Unasked, AddedWhatIf, .. reach, Config, Mibs, Output],
            "fathom config add 10.0.0.1 --config fathom.yaml",
            "fathom config add 10.0.0.0/24 --to campus/hq --config fathom.yaml",
            "fathom config add 10.0.0.0/24 --what-if --config fathom.yaml",
            "fathom config add 10.0.0.9 --name spare --no-probe --config fathom.yaml");
        Command config = new("config", "Build a Fathom config and read it back: start one, add devices, what is in force and where it came from, and whether it composes.") { init, add, show, validate };

        Command import = Define("import", "Compile MIB text into a signed assembly of its types, in a scope's cache: its names resolve in every later run, and a config that names the text has its types (Import-SnmpMib).", verbs.MibImportAsync,
            [MibSource], [MibScope],
            "fathom mib import ./vendor-mibs/ACME-MIB.mib",
            "fathom mib import ./vendor-mibs",
            "sudo fathom mib import /usr/share/acme/mibs --scope all-users");
        Command list = Define("list", "The compiled MIB assemblies in the caches: their modules, whether each still holds, and what it was compiled from.", verbs.MibListAsync,
            [], [MibScopeOnly, Output],
            "fathom mib list",
            "fathom mib list --scope all-users --output json");
        Command verify = Define("verify", "Check every compiled MIB assembly: exit 0 when all hold, 1 with each one that is stale or refused and why.", verbs.MibVerifyAsync,
            [], [MibScopeOnly],
            "fathom mib verify");
        Command remove = Define("remove", "Remove a compiled module from a cache. Asks first on a terminal.", verbs.MibRemoveAsync,
            [MibModule], [MibScopeOnly, Yes, WhatIf],
            "fathom mib remove ACME-MIB",
            "fathom mib remove ACME-MIB --scope all-users --yes");
        Command mib = new("mib", "Compile MIB text into the types every later run uses, and look after the caches.") { import, list, verify, remove };
        Examples[mib] = ["fathom mib import ./vendor-mibs", "fathom mib list", "fathom mib verify"];
        MibScope.AcceptOnlyFromAmong("current-user", "all-users");
        MibScopeOnly.AcceptOnlyFromAmong("current-user", "all-users");
        Examples[config] = ["fathom config init campus --config fathom.yaml", "fathom config add 10.0.0.0/24 --config fathom.yaml", "fathom config show --config fathom.yaml", "fathom config validate --config fathom.yaml"];

        Command secretInit = Define("init", "Declare a secret store in the config: the operating system's own, ready for secret set (Add-FathomSecretStore).", verbs.SecretInitAsync,
            [NewSecretStore], [SecretKind, Config],
            "fathom secret init ops --config fathom.yaml");
        Command secretSet = Define("set", "Save a secret, or replace it: typed twice on a terminal, unseen, or one line from a pipe; never a word of the command (Set-FathomSecret).", verbs.SecretSetAsync,
            [SecretToSet], [Config, Mibs],
            "fathom secret set ops/core-routers/auth --config fathom.yaml",
            "pass show snmp/core-routers | fathom secret set ops/core-routers/auth --config fathom.yaml");
        Command secretList = Define("list", "The secrets saved and the ones the config refers to: in use, not referred to, or missing. Never what they are (Get-FathomSecret).", verbs.SecretListAsync,
            [SecretStoreOnly], [Config, Mibs, Output],
            "fathom secret list --config fathom.yaml",
            "fathom secret list ops --output json --config fathom.yaml");
        Command secretRemove = Define("remove", "Remove a secret from its store. Asks first on a terminal (Remove-FathomSecret).", verbs.SecretRemoveAsync,
            [SecretToRemove], [Yes, WhatIf, Config, Mibs],
            "fathom secret remove ops/core-routers/auth --config fathom.yaml",
            "fathom secret remove ops/core-routers/auth --yes --config fathom.yaml");
        Secret = new("secret", "Keep the config's secrets in the operating system's own store: DPAPI on Windows, the Keychain on macOS, the Secret Service on Linux.") { secretInit, secretSet, secretList, secretRemove };
        Examples[Secret] = ["fathom secret init ops --config fathom.yaml", "fathom secret set ops/core-routers/auth --config fathom.yaml", "fathom secret list --config fathom.yaml"];
        SecretKind.AcceptOnlyFromAmong([.. FathomSystemSecrets.Kinds]);
        SecretToSet.Validators.Add(OnlyTheName);

        Command completion = Define("completion", "Print the script that completes fathom's commands, options, option values and MIB names in a shell.", verbs.CompletionAsync,
            [Shell], [],
            "fathom completion bash > ~/.local/share/bash-completion/completions/fathom",
            "fathom completion zsh > \"${fpath[1]}/_fathom\"",
            "fathom completion fish > ~/.config/fish/completions/fathom.fish",
            "fathom completion pwsh >> $PROFILE");
        Shell.AcceptOnlyFromAmong("bash", "zsh", "fish", "pwsh");
        // What the scripts call back into: the line as the shell holds it, answered through the parser's own completions.
        Command complete = Define("complete", "The completions for a command line, one a line: what fathom completion's scripts ask.", verbs.CompleteAsync,
            [Line], [Position]);
        complete.Hidden = true;

        foreach (Command needsConfiguration in new[] { identify, neighbors, links, find, show, validate, add, secretInit, secretSet, secretList, secretRemove })
            needsConfiguration.Validators.Add(result => RequireConfiguration(result));
        watch.Validators.Add(result =>
        {
            if (result.GetValue(Watched) is not { Length: > 0 } && Configured(result) is null)
                result.AddError("watch reads the config's tree; give it with --config fathom.yaml, or say what to read from one device: fathom watch <target> <object>...");
            else if (result.GetValue(Watched) is { Length: > 0 } && result.GetValue(WatchName) is not null)
                result.AddError("--watch reads one of the config's watches, and a target with objects is a watch of its own: give one or the other");
            else if (result.GetValue(Watched) is not { Length: > 0 } && result.GetValue(Interval) is not null)
                result.AddError("--interval says how often to read a target's objects, fathom watch <target> <object>...; what the config polls says its own (Variables: Interval:)");
        });
        template.Validators.Add(result =>
        {
            if (result.GetValue(TemplateTarget) is null && Configured(result) is null)
                result.AddError("template needs a target to walk, or a config to write one from: fathom template <target>, or --config fathom.yaml");
        });
        // A watch never ends, and the two formats that are written whole -- one array, one aligned table -- are
        // written when their last record is known: never, for a stream.
        foreach (Command stream in new[] { watch, listen })
        {
            stream.Validators.Add(result =>
            {
                if (Read(result, Output) is CliOutputFormat.Json or CliOutputFormat.Table && Read(result, First) is null)
                    result.AddError($"{Usage(stream)[7..]} is a stream with no last record, which --output json (one array) and table (aligned to the widest row) wait for: use --output jsonl, csv or text, or end it with --first");
            });
        }

        foreach (Command reaching in new[] { get, walk, table, set, probe, ports, watch, compare, template, record, send, add })
            reaching.Validators.Add(CheckSecurity);
        foreach (Argument<string[]> words in new[] { Objects, Targets, Added, Watched })
            words.Validators.Add(NoOptions);
        foreach (Argument<string> word in new[] { Target, Subtree, Table, Name, Neighbor, Machine, Recording, Before, After, Manager, Notification })
            word.Validators.Add(NoOptions);
        Assignments.Validators.Add(NoOptionsInObjects);
        Payload.Validators.Add(NoOptionsInObjects);
        Format.AcceptOnlyFromAmong("zabbix", "prometheus");

        // What a word may be, for a shell to offer: the enumerated values of the options whose parsers read them, and
        // the names the embedded MIBs and the imported ones define wherever an object is written.
        // An enumeration's option offers its members' names on its own, which are not the words these parsers read
        // (V2c for 2c, None for a protocol): what is offered is what is taken.
        Offer(Output, "text", "table", "json", "jsonl", "csv");
        Offer(SnmpVersion, "1", "2c", "3");
        Offer(AuthProtocol, [.. Enum.GetNames<AuthProtocol>().Where(name => name != nameof(Snmp.AuthProtocol.None))]);
        Offer(PrivProtocol, [.. Enum.GetNames<PrivProtocol>().Where(name => name != nameof(Snmp.PrivProtocol.None))]);
        Offer(ValueType, [.. ValueTypes.Keys.Where(name => name.Length > 1)]);
        foreach (Argument named in new Argument[] { Objects, Watched, Subtree, Table, Name, Assignments, Notification, Payload })
            named.CompletionSources.Add(context => CliApp.Names(context.WordToComplete));

        Command explain = new("help", "Explain a command, with examples: fathom help <command>.");
        explain.Add(HelpTopic);
        explain.SetAction(verbs.HelpAsync);
        Examples[explain] = ["fathom help walk"];

        Root = new Command("fathom", "SNMP from the command line: read, walk and write devices, and work a Fathom config.")
        {
            get, walk, table, set, probe, describe, resolve, identify, ports, neighbors, links, find, watch, trap, template, compare, record, serve, config, Secret, mib, completion, explain, complete,
            Removed("getnext", "getnext is not a command; use fathom get --next"),
            Removed("bulkget", "bulkget is not a command; use fathom walk --page-size"),
            Removed("traps", "traps is not a command; use fathom trap listen"),
            Removed("export", "export is not a command; use fathom template"),
            Removed("snapshot", "snapshot is not a command; use fathom record"),
            Removed("translate", "translate is not a command; use fathom resolve"),
        };
        Examples[Root] =
        [
            "fathom get 10.0.0.1 sysName sysUpTime",
            "fathom walk 10.0.0.1 ifTable --output jsonl",
            "fathom get 10.0.0.9 sysName --user ops --auth-protocol SHA-256 --priv-protocol AES",
            "fathom set 10.0.0.1 sysLocation \"rack 9\" --community private",
            "fathom probe - < hosts.txt",
            "fathom help walk",
        ];

        var helpOption = new HelpOption();
        helpOption.Action = new ExamplesHelpAction((HelpAction)helpOption.Action!, this);
        Root.Add(helpOption);
        Root.Add(new VersionOption { Action = new VersionAction() });
        Root.Add(Verbose);
        Root.Add(Quiet);
        Root.Validators.Add(OneLoudness);
        foreach (Command command in Commands(Root)) command.Validators.Add(OneLoudness);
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

    private static void Offer(Option option, params string[] words)
    {
        option.CompletionSources.Clear();
        option.CompletionSources.Add(words);
    }

    private static IEnumerable<Command> Commands(Command command)
        => command.Subcommands.SelectMany(child => Commands(child).Prepend(child));

    // ── what the words alone cannot say ────────────────────────────────────────────────────────────

    // An option's default is not yet its value while the parse is being checked, so the default is asked for here.
    private string? Configured(CommandResult result) => Read(result, Config) ?? _verbs.DefaultConfiguration;

    private void RequireConfiguration(CommandResult result)
    {
        if (Configured(result) is null)
            result.AddError($"{Usage(result.Command)[7..]} reads the config's tree; give it with --config fathom.yaml, name it in {CliReach.ConfigurationVariable}, or keep one as fathom.yaml in the per-user config folder");
    }

    private void OneLoudness(CommandResult result)
    {
        if (result.GetValue(Verbose) && result.GetValue(Quiet))
            result.AddError("--verbose and --quiet ask for opposite things; give one");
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
    // has -- refused as an option, rather than looked up as an object and refused as a typo of one. A dash alone is
    // standard input, as it is to every shell tool.
    private static void NoOptions(ArgumentResult result)
    {
        foreach (Token token in result.Tokens)
            if (LooksLikeAnOption(token.Value)) result.AddError(NotAnOption(token.Value));
    }

    // Said without the words themselves: what is there by mistake is the secret, and this goes to a terminal or a build's log.
    private static void OnlyTheName(ArgumentResult result)
    {
        if (result.Tokens.Count > 1 || result.Tokens.Any(token => LooksLikeAnOption(token.Value)))
            result.AddError("secret set takes the secret's name and nothing after it: it asks for the secret, or reads it from a pipe. If you typed the secret here, the shell's history has it; change it");
        else if (result.Tokens is [{ Value: var name }] && !name.Contains('/', StringComparison.Ordinal))
            result.AddError("secret set takes where the secret is kept, store/name");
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
        ["-v"] = "-v is not an option; use --snmp-version (and --version for fathom's own version, --verbose for the wire's log)",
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
            case "JSONL": return CliOutputFormat.Jsonl;
            case "CSV": return CliOutputFormat.Csv;
            default:
                result.AddError($"--output takes text, table, json, jsonl or csv, not '{text}'");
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

    /// <summary>
    /// The types a value may be said to have, by name and by the letter Net-SNMP's <c>snmpset</c> gave each, which an
    /// administrator's hands know: <c>i u c s x o a t</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, CliValueType> ValueTypes { get; } = new Dictionary<string, CliValueType>(StringComparer.Ordinal)
    {
        ["integer"] = CliValueType.Integer,
        ["unsigned"] = CliValueType.Unsigned,
        ["counter32"] = CliValueType.Counter32,
        ["counter64"] = CliValueType.Counter64,
        ["gauge"] = CliValueType.Gauge,
        ["timeticks"] = CliValueType.TimeTicks,
        ["string"] = CliValueType.String,
        ["hex"] = CliValueType.Hex,
        ["oid"] = CliValueType.Oid,
        ["ipaddress"] = CliValueType.IpAddress,
        ["i"] = CliValueType.Integer,
        ["u"] = CliValueType.Unsigned,
        ["c"] = CliValueType.Counter32,
        ["s"] = CliValueType.String,
        ["x"] = CliValueType.Hex,
        ["o"] = CliValueType.Oid,
        ["a"] = CliValueType.IpAddress,
        ["t"] = CliValueType.TimeTicks,
    };

    private static CliValueType? ParseValueType(ArgumentResult result)
    {
        string text = result.Tokens[0].Value;
        // The letters are case-sensitive, as snmpset's are; the names are not.
        if (ValueTypes.TryGetValue(text.Length == 1 ? text : text.ToLowerInvariant(), out CliValueType type)) return type;
        result.AddError($"--type takes integer, unsigned, counter32, counter64, gauge, timeticks, string, hex, oid or ipaddress (or snmpset's i, u, c, s, x, o, a, t), not '{text}'");
        return null;
    }

    /// <summary>A duration the way the module binds one: bare seconds, a unit (<c>2s</c>, <c>500ms</c>), or <c>00:00:02</c> — <see cref="FathomDuration"/>'s rule.</summary>
    private static TimeSpan? ParseTimeout(ArgumentResult result) => ParseDuration(result, "--timeout");

    private static TimeSpan? ParseDuration(ArgumentResult result, string option)
    {
        string text = result.Tokens[0].Value;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0)
            return TimeSpan.FromSeconds(seconds);
        if (FathomDuration.TryParse(text) is { } duration) return duration;
        result.AddError($"{option} takes a duration such as 2s, 500ms or 00:00:02, not '{text}'");
        return null;
    }

    private static int? ParseCount(ArgumentResult result, string option, int minimum)
    {
        string text = result.Tokens[0].Value;
        if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int count) && count >= minimum) return count;
        result.AddError($"{option} takes a whole number of {minimum} or more, not '{text}'");
        return null;
    }

    // The names every face reads (SnmpAuthProtocolNames, SnmpPrivProtocolNames): net-snmp's and the enumeration's.
    private static AuthProtocol? ParseAuth(ArgumentResult result)
    {
        string text = result.Tokens[0].Value;
        if (Snmp.AuthProtocol.TryParseName(text, out AuthProtocol named)) return named;
        result.AddError(Snmp.AuthProtocol.ParseNameMessage(text));
        return null;
    }

    private static PrivProtocol? ParsePriv(ArgumentResult result)
    {
        string text = result.Tokens[0].Value;
        if (Snmp.PrivProtocol.TryParseName(text, out PrivProtocol named)) return named;
        result.AddError(Snmp.PrivProtocol.ParseNameMessage(text));
        return null;
    }

    // ── help and version ───────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The framework's help, and then what a reader copies first and a script depends on: the command's examples,
    /// and under <c>fathom --help</c> the exit codes, the environment's variables and which of three places wins.
    /// </summary>
    private sealed class ExamplesHelpAction(HelpAction help, CliSyntax syntax) : SynchronousCommandLineAction
    {
        public override bool ClearsParseErrors => true;

        public override int Invoke(ParseResult parseResult)
        {
            help.Invoke(parseResult);
            Command command = parseResult.CommandResult.Command;
            TextWriter output = parseResult.InvocationConfiguration.Output;
            if (syntax.Examples.TryGetValue(command, out string[]? lines) && lines.Length > 0) Section(output, "Examples:", lines);
            if (command.Options.Contains(syntax.Community))
                Section(output, "How a target is reached:", ["An option given here, else the environment's variable, else the config's word for the target."]);
            if (command != syntax.Root) return 0;

            Section(output, "Exit codes:", CliExit.Help);
            Section(output, "Environment:",
            [
                $"{CliReach.CommunityVariable}        the community, when --community is not given",
                "FATHOM_AUTH_PASSPHRASE  the SNMPv3 authentication passphrase; asked for on a terminal when not set",
                "FATHOM_PRIV_PASSPHRASE  the SNMPv3 privacy passphrase; asked for on a terminal when not set",
                $"{CliReach.ConfigurationVariable}           the config, when --config is not given; then fathom.yaml in {FathomConfigFile.UserFolder}",
                "FATHOM_MIBS_HOME        where the compiled MIB caches are, when not the platform's folders",
                "NO_COLOR                no colour in the log on stderr",
            ]);
            Section(output, "Precedence:", ["An option on the command line, then the environment, then the config file."]);
            return 0;
        }

        private static void Section(TextWriter output, string title, IEnumerable<string> lines)
        {
            output.WriteLine(title);
            foreach (string line in lines) output.WriteLine($"  {line}");
            output.WriteLine();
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
