// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Management.Automation;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The module is a builder.</b> The configuration (<see cref="FathomConfiguration"/>) is the same object the
/// fluent chain and the file describe, and these cmdlets write it a verb at a time, down the pipeline:
/// <c>New-FathomConfiguration | Add-FathomEnvironment acme | Add-FathomWatch system -Objects sysName.0 | Set-FathomContext</c>.
/// Targets come from anywhere that has a name and an address — an API, a CSV, a CMDB —
/// <c>Invoke-RestMethod … | Add-SnmpTarget -Configuration $configuration -Environment acme</c>.
/// </summary>
[Cmdlet(VerbsCommon.New, "FathomConfiguration")]
[OutputType(typeof(FathomConfiguration))]
public sealed class NewFathomConfigurationCommand : PSCmdlet
{
    /// <summary>What to start from: a hashtable in the configuration's shape, or nothing.</summary>
    [Parameter(Position = 0, ValueFromPipeline = true)]
    [ConfigurationTransformation]
    public IConfiguration? Properties { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
        => WriteObject(Properties is null ? new FathomConfiguration() : FathomConfiguration.Bind(Properties));
}

/// <summary>A verb that writes the configuration and hands it on.</summary>
public abstract class FathomConfigurationCmdlet : PSCmdlet
{
    /// <summary>Only this module's cmdlets derive from it: a base open to other assemblies is an extension point nobody designed.</summary>
    private protected FathomConfigurationCmdlet()
    {
    }

    /// <summary>The configuration to write — a hashtable is one; a new one when none is given.</summary>
    [Parameter(ValueFromPipeline = true)]
    [FathomConfigurationTransformation]
    public FathomConfiguration? Configuration { get; set; }

    /// <summary>The configuration, written.</summary>
    protected FathomConfiguration Written => Configuration ??= new FathomConfiguration();

    /// <summary>The reach words a level may carry, applied where they were given.</summary>
    internal static void Reach(IFathomScopeWords level, string? community, SnmpVersion? version, string? user, TimeSpan? timeout, int? retries, TimeSpan? interval)
    {
        if (community is not null) level.Community = community;
        if (version is not null) level.Version = version;
        if (user is not null) level.User = user;
        if (timeout is not null) level.Timeout = timeout;
        if (retries is not null) level.Retries = retries;
        if (interval is not null) level.Interval = interval;
    }

    /// <summary>The scope a path names under an environment, made along the way: <c>hq</c>, <c>hq/rack-4</c>.</summary>
    internal static IFathomScopeWords At(FathomConfiguration configuration, string environment, string? scope)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.Environments.TryGetValue(environment, out FathomEnvironmentOptions? level))
            configuration.Environments[environment] = level = new FathomEnvironmentOptions();
        IFathomScopeWords at = level;
        if (string.IsNullOrWhiteSpace(scope)) return at;
        foreach (string segment in scope.Split(['/', '\\', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!at.Scopes.TryGetValue(segment, out FathomScopeOptions? next)) at.Scopes[segment] = next = new FathomScopeOptions();
            at = next;
        }

        return at;
    }

    internal static Dictionary<string, string> Strings(IDictionary? table)
    {
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (table is null) return strings;
        foreach (DictionaryEntry entry in table) strings[entry.Key.ToString()!] = entry.Value?.ToString() ?? string.Empty;
        return strings;
    }
}

/// <summary>An environment: an address space, and the reach words everything beneath it inherits.</summary>
[Cmdlet(VerbsCommon.Add, "FathomEnvironment")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddFathomEnvironmentCommand : FathomConfigurationCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>The community string, for v1 and v2c.</summary>
    [Parameter]
    [SecretTextTransformation]
    public string? Community { get; set; }
    /// <summary>Which protocol version.</summary>
    [Parameter]
    public SnmpVersion? Version { get; set; }
    /// <summary>The USM user, for v3.</summary>
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? User { get; set; }
    /// <summary>How long to wait for an answer.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Timeout { get; set; }
    /// <summary>How many times to ask again.</summary>
    [Parameter]
    public int? Retries { get; set; }
    /// <summary>How often to poll.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Interval { get; set; }
    /// <summary>The address the environment's own sockets bind to, for an address space of its own.</summary>
    [Parameter]
    public string? Bind { get; set; }
    /// <summary>What every target in the environment pulls, one variable per object name or OID: <c>sysUpTime</c>, <c>ifTable</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public object[]? Variables { get; set; }
    /// <summary>The policies assigned here, by name: in force for everything in the environment.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Policies { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        var environment = (FathomEnvironmentOptions)At(configuration, Name, null);
        Reach(environment, Community, Version, User, Timeout, Retries, Interval);
        foreach (object variable in Variables ?? []) environment.Variables.Add(FathomVariableArgument.Of(variable));
        foreach (string policy in Policies ?? []) environment.Policies.Add(policy);
        if (Bind is not null) (environment.Exchange ??= new SnmpExchangeOptions()).Bind = Bind;
        WriteObject(configuration);
    }
}

/// <summary>A scope under an environment: the same words, narrowed.</summary>
[Cmdlet(VerbsCommon.Add, "FathomScope")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddFathomScopeCommand : FathomConfigurationCmdlet
{
    /// <summary>The environment.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The scope's path under the environment: <c>hq</c>, <c>hq/rack-4</c>.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    public string Path { get; set; } = string.Empty;

    /// <summary>The community string, for v1 and v2c.</summary>
    [Parameter]
    [SecretTextTransformation]
    public string? Community { get; set; }
    /// <summary>Which protocol version.</summary>
    [Parameter]
    public SnmpVersion? Version { get; set; }
    /// <summary>The USM user, for v3.</summary>
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? User { get; set; }
    /// <summary>How long to wait for an answer.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Timeout { get; set; }
    /// <summary>How many times to ask again.</summary>
    [Parameter]
    public int? Retries { get; set; }
    /// <summary>How often to poll.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Interval { get; set; }
    /// <summary>What to pull here, one variable per object name or OID: <c>ifTable</c>, <c>sysUpTime</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public object[]? Variables { get; set; }
    /// <summary>The policies assigned here, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Policies { get; set; }
    /// <summary>A service to discover targets from: <c>10.40.0.0/22</c>, <c>lldp://core-1</c>, a hostname.</summary>
    [Parameter]
    public string? Discover { get; set; }

    /// <summary>
    /// The networks a <c>-Discover</c> source may discover into, in CIDR notation — <c>10.0.0.0/8</c>, or
    /// <c>0.0.0.0/0</c> and <c>::/0</c> together for every address there is — membership is per family. A neighbour source (<c>lldp://</c>) must name at least one:
    /// it is the one source with no extent of its own, so what it reaches is stated here rather than found out.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Networks { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        IFathomScopeWords scope = At(configuration, Environment, Path);
        Reach(scope, Community, Version, User, Timeout, Retries, Interval);
        foreach (object variable in Variables ?? []) scope.Variables.Add(FathomVariableArgument.Of(variable));
        foreach (string policy in Policies ?? []) scope.Policies.Add(policy);
        if (Discover is not null)
        {
            scope.Discover = new FathomDiscoverOptions { Service = Discover, Community = Community, Version = Version, User = User };
            foreach (string network in Networks ?? []) scope.Discover.Networks.Add(network);
        }

        WriteObject(configuration);
    }
}

/// <summary>
/// A device, from anything that has a name and an address: <c>@{ Name = 'core-1'; Address = '10.0.0.1' }</c>,
/// a CSV row, a CMDB record. Bound by property name, so an API's own field names work through aliases.
/// </summary>
[Cmdlet(VerbsCommon.Add, "SnmpTarget")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddSnmpTargetCommand : PSCmdlet
{
    /// <summary>The configuration to write.</summary>
    [Parameter(Mandatory = true)]
    [FathomConfigurationTransformation]
    public FathomConfiguration Configuration { get; set; } = null!;

    /// <summary>The environment.</summary>
    [Parameter(Mandatory = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The scope's path under the environment, when the device is not directly beneath it.</summary>
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Scope { get; set; }

    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [Alias("Hostname", "DisplayName", "ComputerName", "Device")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Where the device is: host, host:port, [::1]:161.</summary>
    [Parameter(Mandatory = true, Position = 1, ValueFromPipelineByPropertyName = true)]
    [Alias("IPAddress", "Ip", "Host", "PrimaryIp", "primary_ip4", "ManagementAddress")]
    public string Address { get; set; } = string.Empty;

    /// <summary>The community string, for v1 and v2c.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [SecretTextTransformation]
    public string? Community { get; set; }
    /// <summary>Which protocol version.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public SnmpVersion? Version { get; set; }
    /// <summary>The USM user, for v3.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? User { get; set; }
    /// <summary>Labels: <c>@{ role = 'core'; site = 'dc-a' }</c>, or <c>role=core</c>, <c>poe</c>.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public object? Tags { get; set; }
    /// <summary>What to pull here, one variable per object name or OID: <c>ifTable</c>, <c>sysUpTime</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public object[]? Variables { get; set; }
    /// <summary>The policies assigned here, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Policies { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        IFathomScopeWords at = FathomConfigurationCmdlet.At(Configuration, Environment, Scope);
        // An address an API hands over may carry a prefix length (10.0.0.1/24); the device is the address.
        string address = Address.Contains('/', StringComparison.Ordinal) && !Address.StartsWith('[') ? Address[..Address.IndexOf('/', StringComparison.Ordinal)] : Address;
        // The name is the key; an address the same as the name is left unsaid, as a file leaves it.
        var target = new SnmpTargetOptions { Address = string.Equals(address, Name, StringComparison.OrdinalIgnoreCase) ? string.Empty : address, Community = Community, Version = Version, User = User };
        foreach ((string key, string value) in Labels(Tags)) target.Tags[key] = value;
        foreach (object variable in Variables ?? []) target.Variables.Add(FathomVariableArgument.Of(variable));
        foreach (string policy in Policies ?? []) target.Policies.Add(policy);
        at.Targets[Name] = target;
    }

    /// <inheritdoc/>
    protected override void EndProcessing() => WriteObject(Configuration);

    private static IEnumerable<(string Key, string Value)> Labels(object? tags)
    {
        switch (tags is PSObject wrapped ? wrapped.BaseObject : tags)
        {
            case null: yield break;
            case IDictionary table:
                foreach (DictionaryEntry entry in table) yield return (entry.Key.ToString()!, entry.Value?.ToString() ?? string.Empty);
                break;
            case string one:
                yield return Label(one);
                break;
            case IEnumerable many:
                foreach (object? item in many) if (item?.ToString() is { Length: > 0 } text) yield return Label(text);
                break;
            default:
                yield return Label(tags?.ToString() ?? string.Empty);
                break;
        }

        static (string, string) Label(string text)
        {
            int eq = text.IndexOf('=', StringComparison.Ordinal);
            return eq < 0 ? (text.Trim(), string.Empty) : (text[..eq].Trim(), text[(eq + 1)..].Trim());
        }
    }
}

/// <summary>
/// Write an SNMPv3 user into the configuration: the entry <c>Security:Users</c> a target's <c>User</c> and a read's
/// <c>-User</c> name. Every secret is a <c>SecureString</c> -- or the user's name and authentication passphrase
/// together as a <c>PSCredential</c> -- so none is typed where the shell's history, a transcript or script-block
/// logging would keep it.
/// </summary>
/// <example>
///   <code>New-FathomConfiguration | Add-SnmpUser -Credential (Get-Credential -UserName ops) -Auth HmacSha256 -Priv Aes128 -PrivPassword (Read-Host -Prompt 'privacy' -AsSecureString) | Set-FathomContext</code>
/// </example>
[Cmdlet(VerbsCommon.Add, "SnmpUser", DefaultParameterSetName = "Name")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddSnmpUserCommand : FathomConfigurationCmdlet
{
    /// <summary>The USM user name. Writing a name the configuration already has replaces that user whole.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>The user's name and authentication passphrase as one credential (<c>Get-Credential</c>).</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Credential")]
    public PSCredential Credential { get; set; } = null!;

    /// <summary>The authentication protocol; <c>None</c> (noAuthNoPriv) when not given.</summary>
    [Parameter]
    [AuthProtocolTransformation]
    public AuthProtocol Auth { get; set; } = AuthProtocol.None;

    /// <summary>The authentication passphrase.</summary>
    [Parameter(ParameterSetName = "Name")]
    public System.Security.SecureString? AuthPassword { get; set; }

    /// <summary>The authentication key as hex (<c>ConvertTo-SnmpUsmKey</c>), instead of the passphrase.</summary>
    [Parameter(ParameterSetName = "Name")]
    public System.Security.SecureString? AuthKey { get; set; }

    /// <summary>The privacy protocol; <c>None</c> (authNoPriv) when not given.</summary>
    [Parameter]
    [PrivProtocolTransformation]
    public PrivProtocol Priv { get; set; } = PrivProtocol.None;

    /// <summary>The privacy passphrase.</summary>
    [Parameter]
    public System.Security.SecureString? PrivPassword { get; set; }

    /// <summary>The privacy key as hex, instead of the passphrase.</summary>
    [Parameter]
    public System.Security.SecureString? PrivKey { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        string name = ParameterSetName == "Credential" ? Credential.UserName : Name;
        var user = new SnmpUserOptions
        {
            Name = name,
            Auth = Auth,
            AuthPassword = ParameterSetName == "Credential" ? SecretTextTransformationAttribute.Reveal(Credential) : SecretTextTransformationAttribute.Reveal(AuthPassword),
            AuthKey = SecretTextTransformationAttribute.Reveal(AuthKey),
            Priv = Priv,
            PrivPassword = SecretTextTransformationAttribute.Reveal(PrivPassword),
            PrivKey = SecretTextTransformationAttribute.Reveal(PrivKey),
        };

        // A user name is a key (RFC 3414 §2.4, compared octet for octet): the same name again is that user, replaced whole.
        IList<SnmpUserOptions> users = (configuration.Security ??= new SnmpSecurityOptions()).Users;
        for (int i = users.Count - 1; i >= 0; i--)
            if (string.Equals(users[i].Name, name, StringComparison.Ordinal)) users.RemoveAt(i);
        users.Add(user);
        WriteObject(configuration);
    }
}

/// <summary>A watch: a named subscription to what the environment pulls — which samples, the sinks they feed, the rules on them. It never polls.</summary>
[Cmdlet(VerbsCommon.Add, "FathomWatch")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddFathomWatchCommand : FathomConfigurationCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Which samples, in the sample grammar: <c>Object.Name == "ifOperStatus" &amp;&amp; Scope == "hq"</c>. Every sample when unset.</summary>
    [Parameter(Position = 1)]
    public string? Where { get; set; }
    /// <summary>The sinks the watch feeds, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Sinks { get; set; }
    /// <summary>Rules on the data: <c>@{ When = 'Value == 2'; Level = 'Warning'; Message = 'port is down' }</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public Hashtable[]? Rules { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        if (!configuration.Watches.TryGetValue(Name, out FathomWatchOptions? watch)) configuration.Watches[Name] = watch = new FathomWatchOptions();
        if (Where is not null) watch.Where = Where;
        foreach (string sink in Sinks ?? []) if (!watch.Sinks.Contains(sink)) watch.Sinks.Add(sink);
        foreach (Hashtable rule in Rules ?? [])
        {
            watch.Rules.Add(new FathomLogRuleOptions
            {
                When = rule["When"]?.ToString() ?? string.Empty,
                Level = rule["Level"] is { } level && Enum.TryParse(level.ToString(), ignoreCase: true, out LogLevel parsed) ? parsed : LogLevel.Information,
                Message = rule["Message"]?.ToString() ?? string.Empty,
            });
        }

        WriteObject(configuration);
    }
}

/// <summary>A policy: a condition and an effect, defined here and assigned in the path.</summary>
[Cmdlet(VerbsCommon.Add, "FathomPolicy")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddFathomPolicyCommand : FathomConfigurationCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Which devices: <c>Implements("LLDP-MIB")</c>, <c>Tag("role") == "core"</c>, <c>In("10.0.0.0/8")</c>.</summary>
    [Parameter]
    public string? When { get; set; }
    /// <summary>Which samples put it in force, for a policy that reacts to what a device reports.</summary>
    [Parameter]
    public string? Observed { get; set; }
    /// <summary>How long an observed policy stays in force after its last matching sample.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Holds { get; set; }
    /// <summary>What happens to a device the condition selects.</summary>
    [Parameter]
    public FathomPolicyEffect Effect { get; set; } = FathomPolicyEffect.Modify;
    /// <summary>What Modify sets: <c>@{ Community = 'ops'; Interval = '30s' }</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    [Parameter]
    public Hashtable? Set { get; set; }
    /// <summary>What Append adds: <c>@{ Variables = 'cpmCPUTotalTable','lldpRemTable'; Tags = @{ detail = 'full' } }</c>, one variable per object.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    [Parameter]
    public Hashtable? Add { get; set; }
    /// <summary>What an audit says.</summary>
    [Parameter]
    public string? Message { get; set; }
    /// <summary>At what level.</summary>
    [Parameter]
    public LogLevel Level { get; set; } = LogLevel.Warning;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        var policy = new FathomPolicyOptions { When = When, Observed = Observed, Holds = Holds, Effect = Effect };
        if (Set is { } set)
        {
            var words = new FathomPolicySetOptions();
            foreach (DictionaryEntry entry in set) Word(words, entry.Key.ToString()!, entry.Value);
            policy.Set = words;
        }

        if (Add is { } add)
        {
            var added = new FathomPolicyAddOptions();
            foreach (object? variable in Items(add["Variables"])) added.Variables.Add(FathomVariableArgument.Of(variable));
            if (add["Tags"] is IDictionary tags) foreach (DictionaryEntry tag in tags) added.Tags[tag.Key.ToString()!] = tag.Value?.ToString() ?? string.Empty;
            policy.Add = added;
        }

        if (Message is not null || Effect is FathomPolicyEffect.Audit) policy.Log = new FathomPolicyLogOptions { Message = Message ?? string.Empty, Level = Level };
        configuration.Policies[Name] = policy;
        WriteObject(configuration);
    }

    private static IEnumerable<object?> Items(object? value) => (value is PSObject wrapped ? wrapped.BaseObject : value) switch
    {
        null => [],
        string or IDictionary => [value],
        IEnumerable many => many.Cast<object?>(),
        _ => [value],
    };

    private static IEnumerable<string> Many(object? value) => (value is PSObject wrapped ? wrapped.BaseObject : value) switch
    {
        null => [],
        string one => [one],
        IEnumerable many => many.Cast<object?>().Select(v => v?.ToString()).OfType<string>(),
        var other => [other.ToString()!],
    };

    private static void Word(FathomPolicySetOptions set, string key, object? value)
    {
        string? text = (value is PSObject wrapped ? wrapped.BaseObject : value)?.ToString();
        switch (key.ToUpperInvariant())
        {
            case "COMMUNITY": set.Community = text; break;
            case "USER": set.User = text; break;
            case "VERSION": set.Version = Enum.Parse<SnmpVersion>(text ?? "V2c", ignoreCase: true); break;
            case "TIMEOUT": set.Timeout = Duration(value); break;
            case "INTERVAL": set.Interval = Duration(value); break;
            case "STAGGER": set.Stagger = Duration(value); break;
            case "DEADLINE": set.Deadline = Duration(value); break;
            case "RETRIES": set.Retries = int.Parse(text ?? "0", System.Globalization.CultureInfo.InvariantCulture); break;
            case "INFLIGHT": set.InFlight = int.Parse(text ?? "0", System.Globalization.CultureInfo.InvariantCulture); break;
            case "RATE": set.Rate = double.Parse(text ?? "0", System.Globalization.CultureInfo.InvariantCulture); break;
            case "MAXREPETITIONS": set.MaxRepetitions = int.Parse(text ?? "0", System.Globalization.CultureInfo.InvariantCulture); break;
            case "BREAKER": set.Breaker = Breaker(value); break;
            default: throw new PSArgumentException($"'{key}' is not a word a policy sets: Community, Version, User, Timeout, Retries, MaxRepetitions, Breaker, Deadline, InFlight, Rate, Interval, Stagger");
        }
    }

    // The breaker is a section, so it arrives as a hashtable of its own words, each defaulting as the file's would.
    private static FathomBreakerOptions Breaker(object? value)
    {
        if ((value is PSObject wrapped ? wrapped.BaseObject : value) is not IDictionary table)
            throw new PSArgumentException("Breaker is a section: give it as a hashtable of FailureRatio, MinimumThroughput, SamplingDuration, BreakDuration");

        var breaker = new FathomBreakerOptions();
        foreach (DictionaryEntry entry in table)
        {
            string? text = (entry.Value is PSObject inner ? inner.BaseObject : entry.Value)?.ToString();
            switch (entry.Key.ToString()!.ToUpperInvariant())
            {
                case "FAILURERATIO": breaker.FailureRatio = double.Parse(text ?? "0", System.Globalization.CultureInfo.InvariantCulture); break;
                case "MINIMUMTHROUGHPUT": breaker.MinimumThroughput = int.Parse(text ?? "0", System.Globalization.CultureInfo.InvariantCulture); break;
                case "SAMPLINGDURATION": breaker.SamplingDuration = Duration(entry.Value); break;
                case "BREAKDURATION": breaker.BreakDuration = Duration(entry.Value); break;
                default: throw new PSArgumentException($"'{entry.Key}' is not a breaker word: FailureRatio, MinimumThroughput, SamplingDuration, BreakDuration");
            }
        }

        return breaker;
    }

    private static TimeSpan Duration(object? value) => (value is PSObject wrapped ? wrapped.BaseObject : value) switch
    {
        TimeSpan span => span,
        string text => TimeSpan.Parse(IntervalTransformationAttribute.Suffixed(text) ?? text, System.Globalization.CultureInfo.InvariantCulture),
        var other => TimeSpan.Parse(other?.ToString() ?? "0", System.Globalization.CultureInfo.InvariantCulture),
    };
}

/// <summary>A sink: where the data goes, and which of it.</summary>
[Cmdlet(VerbsCommon.Add, "FathomSink")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddFathomSinkCommand : FathomConfigurationCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>A registered kind: <c>log</c>, <c>store</c>, <c>spikes</c>.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Kind { get; set; } = string.Empty;

    /// <summary>Which samples, in the plane's grammar.</summary>
    [Parameter]
    public string? Where { get; set; }
    /// <summary>The kind's own words.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    [Parameter]
    public Hashtable? Settings { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        var sink = new FathomSinkOptions { Kind = Kind, Where = Where };
        foreach ((string key, string value) in Strings(Settings)) sink.Settings[key] = value;
        configuration.Sinks[Name] = sink;
        WriteObject(configuration);
    }
}

/// <summary>When the tree asks its devices what they are: at start, on a period, that many hops out.</summary>
[Cmdlet(VerbsCommon.Set, "SnmpIdentify")]
[OutputType(typeof(FathomConfiguration))]
public sealed class SetSnmpIdentifyCommand : FathomConfigurationCmdlet
{
    /// <summary>How often to ask again.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Every { get; set; }
    /// <summary>How many cables out to follow: 1 to 16.</summary>
    [Parameter]
    [ValidateRange(1, 16)]
    public int Hops { get; set; } = 1;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        configuration.Identify = new SnmpIdentifyOptions { Every = Every, Hops = Hops };
        WriteObject(configuration);
    }
}

/// <summary>
/// The configuration as a file in any format .NET's configuration reads — YAML, JSON and INI by extension, an environment
/// file (<c>.env</c>: <c>Fathom__…=value</c>, as <c>docker run --env-file</c> and systemd's <c>EnvironmentFile</c> take it),
/// or a key-per-file directory (<c>-Format KeyPerFile</c>, as Docker and Kubernetes mount secrets) — the session's own
/// configuration when none is given. <b>Credentials are redacted unless you ask for them.</b>
/// </summary>
/// <remarks>
/// A file is a thing that gets committed, pasted into a ticket and attached to an email, so the safe form is
/// the one that composes and the round-trippable one is asked for by name (<c>-IncludeSecret</c>). This is
/// the same rule the <c>/configuration</c> endpoint follows; defect id C1 named this cmdlet as "the same leak by
/// another door", and for a while it still was.
/// </remarks>
[Cmdlet(VerbsData.Export, "FathomConfiguration", SupportsShouldProcess = true)]
public sealed class ExportFathomConfigurationCommand : PSCmdlet
{
    /// <summary>The configuration to write — a hashtable is one; the session's own when none is given.</summary>
    [Parameter(ValueFromPipeline = true)]
    [FathomConfigurationTransformation]
    public FathomConfiguration? Configuration { get; set; }

    /// <summary>The file, or for <c>-Format KeyPerFile</c> the directory.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Path { get; set; } = string.Empty;

    /// <summary>The format; by default the file's extension says it (<c>.yaml</c>, <c>.yml</c>, <c>.json</c>, <c>.ini</c>, <c>.env</c>).</summary>
    [Parameter]
    public FathomConfigurationFormat? Format { get; set; }

    /// <summary>
    /// Write the credentials as they are, so the file can be read back by <c>Import-FathomConfiguration</c> and
    /// compose the same tree. Without it every secret is written as <c>***</c> and the file is a description
    /// of the estate rather than a working configuration.
    /// </summary>
    [Parameter]
    public SwitchParameter IncludeSecret { get; set; }

    /// <summary>Refuse to replace a file that is already there, as <c>Export-Csv -NoClobber</c> does.</summary>
    [Parameter]
    public SwitchParameter NoClobber { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = GetUnresolvedProviderPathFromPSPath(Path);
        FathomConfiguration configuration = Configuration ?? FathomContexts.Current(System.Management.Automation.Runspaces.Runspace.DefaultRunspace).Options;
        if (NoClobber && File.Exists(path))
        {
            ThrowTerminatingError(new ErrorRecord(
                new IOException($"'{path}' already exists, and -NoClobber says not to replace it"), "ConfigurationExists", ErrorCategory.ResourceExists, path));
            return;
        }

        if (!ShouldProcess(path, IncludeSecret ? "Write the configuration, credentials included" : "Write the configuration, credentials redacted")) return;
        try
        {
            FathomConfigurationFiles.Write(configuration, path, Format ?? FathomConfigurationFiles.FormatOf(path), IncludeSecret.IsPresent);
        }
        catch (Exception refused) when (refused is ArgumentException or IOException or FormatException)
        {
            ThrowTerminatingError(new ErrorRecord(refused, "ConfigurationNotWritten", ErrorCategory.WriteError, path));
        }
    }
}

/// <summary>
/// <b>A configuration from wherever it is</b> — a file in any format .NET's configuration reads (YAML, JSON or INI by
/// extension, or a key-per-file directory), read where it lies with <c>Fathom__…</c> environment variables over it as a
/// host reads its own; a hashtable declared in the shell; or JSON text. Each is read by its provider into the one
/// <see cref="IConfiguration"/>, and bound and checked as a file is.
/// </summary>
[Cmdlet(VerbsData.Import, "FathomConfiguration", DefaultParameterSetName = "Path")]
[OutputType(typeof(FathomConfiguration))]
public sealed class ImportFathomConfigurationCommand : PSCmdlet
{
    /// <summary>The file, or a key-per-file directory.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "Path", ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <summary>The configuration as a hashtable, in the shape <c>Set-FathomContext -Properties</c> takes.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Properties")]
    [ConfigurationTransformation]
    public IConfiguration Properties { get; set; } = null!;

    /// <summary>
    /// The configuration as JSON text: its own shape, as <c>Get-FathomConfiguration -AsHashtable | ConvertTo-Json</c> writes
    /// it, or a whole file's, its <c>Fathom</c> root and all.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = "Json")]
    public string Json { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        try
        {
            IConfiguration section = ParameterSetName switch
            {
                "Properties" => Properties,
                "Json" => FathomConfigurationFiles.FromJson(Json),
                _ => FathomConfigurationFiles.Read(GetUnresolvedProviderPathFromPSPath(Path), reloadOnChange: false).GetSection(FathomConfiguration.Section),   // a snapshot: an object, not a following
            };
            WriteObject(FathomConfiguration.Bind(section));
        }
        catch (Exception unreadable) when (unreadable is FormatException or ArgumentException or InvalidDataException)
        {
            ThrowTerminatingError(new ErrorRecord(unreadable, "ConfigurationUnreadable", ErrorCategory.InvalidData, ParameterSetName == "Json" ? Json : Path));
        }
    }
}

/// <summary>
/// <b>The session's configuration — as written, or as in force with where each value came from.</b> Without a
/// switch, the configuration the context was made from and written to since, its secrets withheld (the context's
/// <c>Options</c>). With <c>-Effective</c>, every key in force with the source that supplied it — the file, the
/// environment, a key set in place, a default. With <c>-Target</c>, one target's settled words, each with the level
/// of the tree or the policy that settled it.
/// </summary>
/// <example>
///   <code>Get-FathomConfiguration -Target core-1</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "FathomConfiguration", DefaultParameterSetName = "Configuration")]
[OutputType(typeof(FathomConfiguration), ParameterSetName = ["Configuration"])]
[OutputType(typeof(FathomEffectiveValue), ParameterSetName = ["Effective"])]
[OutputType(typeof(FathomEffectiveSetting), ParameterSetName = ["Target"])]
[OutputType(typeof(System.Collections.Specialized.OrderedDictionary), ParameterSetName = ["Hashtable"])]
public sealed class GetFathomConfigurationCommand : PSCmdlet
{
    /// <summary>
    /// The configuration as an ordered hashtable — the shape <c>Set-FathomContext -Properties</c> takes and a person writes
    /// in the shell, so <c>ConvertTo-Json</c> and <c>ConvertFrom-Json -AsHashtable</c> carry it. Its secrets are <c>***</c>
    /// unless <c>-IncludeSecret</c>.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = "Hashtable")]
    public SwitchParameter AsHashtable { get; set; }

    /// <summary>With <c>-AsHashtable</c>, the credentials as they are, so the hashtable sets the same context again.</summary>
    [Parameter(ParameterSetName = "Hashtable")]
    public SwitchParameter IncludeSecret { get; set; }

    /// <summary>Every key in force, with the source that supplied it.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Effective")]
    [Parameter(ParameterSetName = "Target")]
    public SwitchParameter Effective { get; set; }

    /// <summary>One target's settled words, each with where it came from: a name in the context or its path.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Target")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public string Target { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = FathomContexts.Current(System.Management.Automation.Runspaces.Runspace.DefaultRunspace);
        switch (ParameterSetName)
        {
            case "Target":
                try
                {
                    WriteObject(context.GetEffectiveSettings(Target), enumerateCollection: true);
                }
                catch (KeyNotFoundException unknown)
                {
                    WriteError(new ErrorRecord(unknown, "TargetNotDeclared", ErrorCategory.ObjectNotFound, Target));
                }

                break;
            case "Effective":
                WriteObject(context.GetEffectiveConfiguration(), enumerateCollection: true);
                break;
            case "Hashtable":
                WriteObject(FathomConfigurationFiles.Ordered(IncludeSecret
                    ? FathomConfiguration.ToDictionary(context.Options)
                    : FathomConfiguration.ToRedactedDictionary(context.Options)));
                break;
            default:
                WriteObject(context.Options);
                break;
        }
    }
}

/// <summary>The formats .NET's configuration reads, as <c>Export-FathomConfiguration</c> writes them.</summary>
public enum FathomConfigurationFormat
{
    /// <summary>YAML (<c>.yaml</c>, <c>.yml</c>), read with <c>Fathom.Snmp.Configuration</c>.</summary>
    Yaml,

    /// <summary>JSON (<c>.json</c>).</summary>
    Json,

    /// <summary>INI (<c>.ini</c>): a section per parent key, <c>Key=value</c> beneath it.</summary>
    Ini,

    /// <summary>An environment file (<c>.env</c>): <c>Fathom__…=value</c>, for <c>docker run --env-file</c> or systemd's <c>EnvironmentFile</c>.</summary>
    Environment,

    /// <summary>A directory of one file per key, named <c>Fathom__…</c>: how Docker and Kubernetes mount secrets.</summary>
    KeyPerFile,
}

/// <summary>
/// Reading and writing the configuration as a file. Reading is the framework's own providers, one per format, with the
/// environment over the file as a host has it; writing is the inverse of each, so what is written reads back the same.
/// </summary>
internal static class FathomConfigurationFiles
{
    private static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The configuration in a file, read the one way every face reads one (<see cref="FathomConfigurationFile.Read"/>): the
    /// file in any format, its environment's overlay, the environment's variables and the credentials directory, followed
    /// as they change. The root, so a context made from it names each key's source.
    /// </summary>
    /// <param name="path">The file, or the key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved.</param>
    public static IConfigurationRoot Read(string path, bool reloadOnChange = true) => FathomConfigurationFile.Read(path, reloadOnChange);

    /// <summary>
    /// JSON text, read by the framework's JSON provider: the configuration's own shape, or a whole file's with its
    /// <c>Fathom</c> root, read as that section (<c>Fathom</c> is never a key of the configuration, so the two cannot be confused).
    /// </summary>
    /// <param name="json">The text.</param>
    /// <exception cref="FormatException">The text is not JSON.</exception>
    public static IConfiguration FromJson(string json)
    {
        IConfigurationRoot root = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();
        return root.GetSection(FathomConfiguration.Section) is { } section && section.Exists() ? section : root;
    }

    /// <summary>The format a path's extension says; a path with none, or one no format has, is refused naming the formats.</summary>
    /// <param name="path">The file.</param>
    public static FathomConfigurationFormat FormatOf(string path) => System.IO.Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".YAML" or ".YML" => FathomConfigurationFormat.Yaml,
        ".JSON" => FathomConfigurationFormat.Json,
        ".INI" => FathomConfigurationFormat.Ini,
        ".ENV" => FathomConfigurationFormat.Environment,
        _ => throw new ArgumentException(
            $"'{path}': the extension says no format; use .yaml, .yml, .json, .ini or .env, or say -Format (KeyPerFile for a directory)", nameof(path)),
    };

    /// <summary>Write the configuration in a format, redacted unless the caller asked for the secrets.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="path">The file, or for <see cref="FathomConfigurationFormat.KeyPerFile"/> the directory.</param>
    /// <param name="format">The format.</param>
    /// <param name="includeSecret">Whether the credentials are written as they are.</param>
    public static void Write(FathomConfiguration configuration, string path, FathomConfigurationFormat format, bool includeSecret)
    {
        IReadOnlyDictionary<string, object?> said = includeSecret
            ? FathomConfiguration.ToDictionary(configuration)
            : FathomConfiguration.ToRedactedDictionary(configuration);
        var whole = new Dictionary<string, object?> { [FathomConfiguration.Section] = said };
        switch (format)
        {
            case FathomConfigurationFormat.Yaml:
                WriteText(path, new YamlDotNet.Serialization.SerializerBuilder().WithQuotingNecessaryStrings().Build().Serialize(whole), includeSecret);
                break;
            case FathomConfigurationFormat.Json:
                WriteText(path, System.Text.Json.JsonSerializer.Serialize(whole, Indented), includeSecret);
                break;
            case FathomConfigurationFormat.Ini:
                WriteText(path, Ini(Keys(whole)), includeSecret);
                break;
            case FathomConfigurationFormat.Environment:
                WriteText(path, string.Concat(Keys(whole).Select(key => $"{string.Join("__", key.Path)}={OneLine(key)}{Environment.NewLine}")), includeSecret);
                break;
            case FathomConfigurationFormat.KeyPerFile:
                KeyPerFile(path, Keys(whole), includeSecret);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "not a format the configuration is written in");
        }
    }

    /// <summary>The configuration's dictionary as the shell's own ordered hashtables and arrays.</summary>
    /// <param name="value">The dictionary, or any value in it.</param>
    public static object? Ordered(object? value)
    {
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> map:
                var ordered = new System.Collections.Specialized.OrderedDictionary(StringComparer.OrdinalIgnoreCase);
                foreach ((string key, object? item) in map) ordered[key] = Ordered(item);
                return ordered;
            case IDictionary dictionary:
                var copy = new System.Collections.Specialized.OrderedDictionary(StringComparer.OrdinalIgnoreCase);
                foreach (DictionaryEntry entry in dictionary) copy[entry.Key] = Ordered(entry.Value);
                return copy;
            case string text:
                return text;
            case IEnumerable items:
                return items.Cast<object?>().Select(Ordered).ToArray();
            default:
                return value;
        }
    }

    // Every leaf, in order, with its path and its text as the providers read it back: a boolean as .NET writes one.
    private static IEnumerable<(string[] Path, string Value)> Keys(object? node, string[]? path = null)
    {
        path ??= [];
        switch (node)
        {
            case IEnumerable<KeyValuePair<string, object?>> map:
                foreach ((string key, object? item) in map)
                    foreach ((string[] Path, string Value) leaf in Keys(item, [.. path, key])) yield return leaf;
                break;
            case string text:
                yield return (path, text);
                break;
            case IEnumerable items:
                int index = 0;
                foreach (object? item in items)
                    foreach ((string[] Path, string Value) leaf in Keys(item, [.. path, (index++).ToString(System.Globalization.CultureInfo.InvariantCulture)])) yield return leaf;
                break;
            case IFormattable formattable:
                yield return (path, formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case { } other:
                yield return (path, other.ToString() ?? string.Empty);
                break;
        }
    }

    // INI as Microsoft's provider reads it: a section per parent path, Key=value beneath it; a value the provider would
    // trim or unquote is quoted once, which it takes off again.
    private static string Ini(IEnumerable<(string[] Path, string Value)> keys)
    {
        var text = new System.Text.StringBuilder();
        string? section = null;
        foreach ((string[] Path, string Value) key in keys)
        {
            string parent = string.Join(':', key.Path[..^1]);
            if (parent != section)
            {
                if (section is not null) text.Append('\n');
                text.Append('[').Append(parent).Append("]\n");
                section = parent;
            }

            string value = OneLine(key);
            bool quoted = value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || (value.Length > 1 && value[0] == '"' && value[^1] == '"'));
            text.Append(key.Path[^1]).Append('=').Append(quoted ? $"\"{value}\"" : value).Append('\n');
        }

        return text.ToString();
    }

    // A directory of one file per key, as Docker and Kubernetes mount secrets: new, or empty, so no key from before stays.
    private static void KeyPerFile(string directory, IEnumerable<(string[] Path, string Value)> keys, bool secret)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException($"'{directory}' is not empty; a key-per-file directory is written whole, so name a new or empty one");
        Directory.CreateDirectory(directory);
        if (secret && !OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach ((string[] Path, string Value) key in keys)
        {
            string name = string.Join("__", key.Path);
            if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException($"{string.Join(':', key.Path)}: the key cannot be a file name; write this configuration as YAML, JSON or INI", nameof(keys));
            WriteText(System.IO.Path.Combine(directory, name), key.Value, secret);
        }
    }

    // A file holding credentials is its owner's alone on a system with modes (0600), however the umask is set and
    // whether or not the file was there before; one without credentials is written as any other file. On Windows a
    // file takes its folder's permissions, which in a user's profile are the user's.
    // Created with that mode, and an existing file narrowed before the credentials go in, so they never sit in a file
    // anyone else may read, even for the moment between writing and narrowing.
    private static void WriteText(string path, string text, bool secret)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (secret && !OperatingSystem.IsWindows())
        {
            const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            options.UnixCreateMode = OwnerOnly;
            if (File.Exists(path)) File.SetUnixFileMode(path, OwnerOnly);
        }

        using var writer = new StreamWriter(path, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), options);
        writer.Write(text);
    }

    // A line-based format holds a value of one line; a value of more is refused naming its key.
    private static string OneLine((string[] Path, string Value) key)
        => key.Value.AsSpan().ContainsAny('\r', '\n')
            ? throw new FormatException($"{string.Join(':', key.Path)}: a value of more than one line cannot be written as INI or an environment file; write YAML or JSON")
            : key.Value;
}

/// <summary>
/// <b>One <c>-Variables</c> item</b>: an object's name or OID, which is a variable of that one object named after it, or a
/// hashtable of the variable's own keys -- <c>@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' }</c> --
/// bound as the file's <c>Variables:</c> entry is, so an unknown key is refused by its name.
/// </summary>
internal static class FathomVariableArgument
{
    public static SnmpVariableOptions Of(object? item) => (item is PSObject wrapped ? wrapped.BaseObject : item) switch
    {
        string @object => new SnmpVariableOptions { Name = @object, Objects = { @object } },
        IDictionary keys => Bound(keys),
        null => throw new ArgumentException("a variable is an object's name, or a hashtable of its keys (Name, Objects, Interval, Stagger); not $null"),
        var other => throw new ArgumentException($"a variable is an object's name, or a hashtable of its keys (Name, Objects, Interval, Stagger); not a {other.GetType().Name}"),
    };

    // The keys that are lists: one value is a list of one, as the shell treats a lone item everywhere else.
    private static readonly string[] Lists = [nameof(SnmpVariableOptions.Objects), nameof(SnmpVariableOptions.Policies), nameof(SnmpVariableOptions.Exempt)];

    private static SnmpVariableOptions Bound(IDictionary said)
    {
        var keys = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in said)
        {
            object? value = entry.Value is PSObject wrapped ? wrapped.BaseObject : entry.Value;
            keys[entry.Key.ToString()!] = value is string one && Lists.Contains(entry.Key.ToString(), StringComparer.OrdinalIgnoreCase) ? new object[] { one } : value;
        }

        var variable = new SnmpVariableOptions();
        try
        {
            FathomConfiguration.ToConfiguration(keys).Bind(variable, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException refused)
        {
            throw new ArgumentException($"the variable {{ {string.Join("; ", said.Keys.Cast<object>())} }} does not bind: {refused.Message}", refused);
        }

        if (variable.Objects.Count == 0) throw new ArgumentException("a variable names the objects it pulls: Objects = 'sysUpTime', 'ifTable'");
        variable.Name ??= variable.Objects[0];
        return variable;
    }
}
