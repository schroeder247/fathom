// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Management.Automation;
using Fathom.Snmp;
using Fathom.Cli;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The module is a builder.</b> The configuration (<see cref="FathomConfiguration"/>) is the same object the
/// fluent chain and the file describe, and these cmdlets write it a verb at a time, down the pipeline:
/// <c>New-FathomConfiguration | Add-SnmpEnvironment acme | Add-SnmpWatch system -Objects sysName.0 | Set-FathomContext</c>.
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
    /// <summary>The configuration to write; a new one when none is given.</summary>
    [Parameter(ValueFromPipeline = true)]
    public FathomConfiguration? Configuration { get; set; }

    /// <summary>The configuration, written.</summary>
    protected FathomConfiguration Written => Configuration ??= new FathomConfiguration();

    /// <summary>The reach words a level may carry, applied where they were given.</summary>
    internal static void Reach(ISnmpScopeWords level, string? community, SnmpVersion? version, string? user, TimeSpan? timeout, int? retries, TimeSpan? interval)
    {
        if (community is not null) level.Community = community;
        if (version is not null) level.Version = version;
        if (user is not null) level.User = user;
        if (timeout is not null) level.Timeout = timeout;
        if (retries is not null) level.Retries = retries;
        if (interval is not null) level.Interval = interval;
    }

    /// <summary>The scope a path names under an environment, made along the way: <c>hq</c>, <c>hq/rack-4</c>.</summary>
    internal static ISnmpScopeWords At(FathomConfiguration configuration, string environment, string? scope)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.Environments.TryGetValue(environment, out SnmpEnvironmentOptions? level))
            configuration.Environments[environment] = level = new SnmpEnvironmentOptions();
        ISnmpScopeWords at = level;
        if (string.IsNullOrWhiteSpace(scope)) return at;
        foreach (string segment in scope.Split(['/', '\\', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!at.Scopes.TryGetValue(segment, out SnmpScopeOptions? next)) at.Scopes[segment] = next = new SnmpScopeOptions();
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
[Cmdlet(VerbsCommon.Add, "SnmpEnvironment")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddSnmpEnvironmentCommand : FathomConfigurationCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>The community string, for v1 and v2c.</summary>
    [Parameter]
    public string? Community { get; set; }
    /// <summary>Which protocol version.</summary>
    [Parameter]
    public SnmpVersion? Version { get; set; }
    /// <summary>The USM user, for v3.</summary>
    [Parameter]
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

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        var environment = (SnmpEnvironmentOptions)At(configuration, Name, null);
        Reach(environment, Community, Version, User, Timeout, Retries, Interval);
        if (Bind is not null) (environment.Exchange ??= new SnmpExchangeOptions()).Bind = Bind;
        WriteObject(configuration);
    }
}

/// <summary>A scope under an environment: the same words, narrowed.</summary>
[Cmdlet(VerbsCommon.Add, "SnmpScope")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddSnmpScopeCommand : FathomConfigurationCmdlet
{
    /// <summary>The environment.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The scope's path under the environment: <c>hq</c>, <c>hq/rack-4</c>.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    public string Path { get; set; } = string.Empty;

    /// <summary>The community string, for v1 and v2c.</summary>
    [Parameter]
    public string? Community { get; set; }
    /// <summary>Which protocol version.</summary>
    [Parameter]
    public SnmpVersion? Version { get; set; }
    /// <summary>The USM user, for v3.</summary>
    [Parameter]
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
    /// <summary>The watches assigned here, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Watches { get; set; }
    /// <summary>The policies assigned here, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Policies { get; set; }
    /// <summary>A service to discover targets from: <c>10.40.0.0/22</c>, <c>_snmp._udp.site</c>, <c>lldp://core-1</c>.</summary>
    [Parameter]
    public string? Discover { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        ISnmpScopeWords scope = At(configuration, Environment, Path);
        Reach(scope, Community, Version, User, Timeout, Retries, Interval);
        foreach (string watch in Watches ?? []) scope.Watches.Add(watch);
        foreach (string policy in Policies ?? []) scope.Policies.Add(policy);
        if (Discover is not null) scope.Discover = new SnmpDiscoverOptions { Service = Discover, Community = Community, Version = Version, User = User };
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
    public FathomConfiguration Configuration { get; set; } = null!;

    /// <summary>The environment.</summary>
    [Parameter(Mandatory = true)]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The scope's path under the environment, when the device is not directly beneath it.</summary>
    [Parameter]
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
    public string? Community { get; set; }
    /// <summary>Which protocol version.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public SnmpVersion? Version { get; set; }
    /// <summary>The USM user, for v3.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public string? User { get; set; }
    /// <summary>Labels: <c>@{ role = 'core'; site = 'dc-a' }</c>, or <c>role=core</c>, <c>poe</c>.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public object? Tags { get; set; }
    /// <summary>The watches assigned here, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Watches { get; set; }
    /// <summary>The policies assigned here, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Policies { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        ISnmpScopeWords at = FathomConfigurationCmdlet.At(Configuration, Environment, Scope);
        // An address an API hands over may carry a prefix length (10.0.0.1/24); the device is the address.
        string address = Address.Contains('/', StringComparison.Ordinal) && !Address.StartsWith('[') ? Address[..Address.IndexOf('/', StringComparison.Ordinal)] : Address;
        var target = new SnmpTargetOptions { Name = Name, Address = address, Community = Community, Version = Version, User = User };
        foreach ((string key, string value) in Labels(Tags)) target.Tags[key] = value;
        foreach (string watch in Watches ?? []) target.Watches.Add(watch);
        foreach (string policy in Policies ?? []) target.Policies.Add(policy);
        at.Targets.Add(target);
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

/// <summary>A watch: what to collect, how often, and the rules on what comes back.</summary>
[Cmdlet(VerbsCommon.Add, "SnmpWatch")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddSnmpWatchCommand : FathomConfigurationCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>What to collect: object names or OIDs.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Mandatory = true, Position = 1)]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string[] Objects { get; set; } = [];

    /// <summary>How often to poll.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Interval { get; set; }
    /// <summary>How widely to spread the first ticks.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Stagger { get; set; }
    /// <summary>Which devices, in the policy grammar: <c>Tag("role") == "core"</c>.</summary>
    [Parameter]
    public string? Where { get; set; }
    /// <summary>Rules on the data: <c>@{ When = 'Value.ToInt64() == 2'; Level = 'Warning'; Message = 'port is down' }</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public Hashtable[]? Rules { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfiguration configuration = Written;
        if (!configuration.Watches.TryGetValue(Name, out SnmpWatchOptions? watch)) configuration.Watches[Name] = watch = new SnmpWatchOptions();
        foreach (string o in Objects) if (!watch.Objects.Contains(o)) watch.Objects.Add(o);
        if (Interval is not null) watch.Interval = Interval;
        if (Stagger is not null) watch.Stagger = Stagger;
        if (Where is not null) watch.Where = Where;
        foreach (Hashtable rule in Rules ?? [])
        {
            watch.Rules.Add(new SnmpLogRuleOptions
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
[Cmdlet(VerbsCommon.Add, "SnmpPolicy")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddSnmpPolicyCommand : FathomConfigurationCmdlet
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
    public SnmpPolicyEffect Effect { get; set; } = SnmpPolicyEffect.Modify;
    /// <summary>What Modify sets: <c>@{ Community = 'ops'; Interval = '30s' }</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    [Parameter]
    public Hashtable? Set { get; set; }
    /// <summary>What Append adds: <c>@{ Watches = 'cisco-cpu','neighbours'; Tags = @{ detail = 'full' } }</c>.</summary>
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
        var policy = new SnmpPolicyOptions { When = When, Observed = Observed, Holds = Holds, Effect = Effect };
        if (Set is { } set)
        {
            var words = new SnmpPolicySetOptions();
            foreach (DictionaryEntry entry in set) Word(words, entry.Key.ToString()!, entry.Value);
            policy.Set = words;
        }

        if (Add is { } add)
        {
            var added = new SnmpPolicyAddOptions();
            foreach (string watch in Many(add["Watches"])) added.Watches.Add(watch);
            if (add["Tags"] is IDictionary tags) foreach (DictionaryEntry tag in tags) added.Tags[tag.Key.ToString()!] = tag.Value?.ToString() ?? string.Empty;
            policy.Add = added;
        }

        if (Message is not null || Effect is SnmpPolicyEffect.Audit) policy.Log = new SnmpPolicyLogOptions { Message = Message ?? string.Empty, Level = Level };
        configuration.Policies[Name] = policy;
        WriteObject(configuration);
    }

    private static IEnumerable<string> Many(object? value) => (value is PSObject wrapped ? wrapped.BaseObject : value) switch
    {
        null => [],
        string one => [one],
        IEnumerable many => many.Cast<object?>().Select(v => v?.ToString()).OfType<string>(),
        var other => [other.ToString()!],
    };

    private static void Word(SnmpPolicySetOptions set, string key, object? value)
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
    private static SnmpBreakerOptions Breaker(object? value)
    {
        if ((value is PSObject wrapped ? wrapped.BaseObject : value) is not IDictionary table)
            throw new PSArgumentException("Breaker is a section: give it as a hashtable of FailureRatio, MinimumThroughput, SamplingDuration, BreakDuration");

        var breaker = new SnmpBreakerOptions();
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
[Cmdlet(VerbsCommon.Add, "SnmpSink")]
[OutputType(typeof(FathomConfiguration))]
public sealed class AddSnmpSinkCommand : FathomConfigurationCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>A registered kind: <c>log</c>, <c>store</c>, <c>spikes</c>.</summary>
    [Parameter(Mandatory = true, Position = 1)]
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
        var sink = new SnmpSinkOptions { Kind = Kind, Where = Where };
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
/// The configuration as a file: JSON or YAML by extension. <b>Credentials are redacted unless you ask for them.</b>
/// </summary>
/// <remarks>
/// A file is a thing that gets committed, pasted into a ticket and attached to an email, so the safe form is
/// the one that composes and the round-trippable one is asked for by name (<c>-IncludeSecret</c>). This is
/// the same rule the <c>/configuration</c> endpoint follows; defect id C1 named this cmdlet as "the same leak by
/// another door", and for a while it still was.
/// </remarks>
[Cmdlet(VerbsData.Export, "FathomConfiguration")]
public sealed class ExportFathomConfigurationCommand : PSCmdlet
{
    /// <summary>The configuration to write.</summary>
    [Parameter(Mandatory = true, ValueFromPipeline = true)]
    public FathomConfiguration Configuration { get; set; } = null!;

    /// <summary>The file.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Write the credentials as they are, so the file can be read back by <c>Import-FathomConfiguration</c> and
    /// compose the same tree. Without it every secret is written as <c>***</c> and the file is a description
    /// of the estate rather than a working configuration.
    /// </summary>
    [Parameter]
    public SwitchParameter IncludeSecret { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = GetUnresolvedProviderPathFromPSPath(Path);
        File.WriteAllText(path, FathomConfigurationFiles.Render(Configuration, path, IncludeSecret.IsPresent));
    }
}

/// <summary>A configuration from a file: JSON or YAML by extension — the same file the SDK and the CLI read.</summary>
[Cmdlet(VerbsData.Import, "FathomConfiguration")]
[OutputType(typeof(FathomConfiguration))]
public sealed class ImportFathomConfigurationCommand : PSCmdlet
{
    /// <summary>The file.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
        => WriteObject(FathomConfiguration.Bind(FathomConfigurationFiles.Read(GetUnresolvedProviderPathFromPSPath(Path)).GetSection(FathomConfiguration.Section)));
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
public sealed class GetFathomConfigurationCommand : PSCmdlet
{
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
            default:
                WriteObject(context.Options);
                break;
        }
    }
}

/// <summary>Reading and writing the configuration as a file.</summary>
internal static class FathomConfigurationFiles
{
    private static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The configuration in a JSON or YAML file, by its extension: the root, whose <c>Fathom</c> section is checked to exist (a context made from the root names the file as each key's source).</summary>
    /// <param name="path">The file.</param>
    /// <param name="reloadOnChange">Whether the section follows the file as it is saved (YAML always does).</param>
    public static IConfigurationRoot Read(string path, bool reloadOnChange = false)
    {
        // A file that does not parse when it is first read is refused, as ever. One that stops parsing after a
        // save is the framework's to report through this handler, and it reloads to nothing: the context it
        // backs keeps its last good configuration and says so (M8), rather than an exception thrown on the watcher.
        bool loaded = false;
        var builder = new ConfigurationBuilder()
            .SetBasePath(System.IO.Path.GetDirectoryName(path) ?? ".")
            .SetFileLoadExceptionHandler(context => context.Ignore = loaded);
        IConfigurationRoot root = (System.IO.Path.GetExtension(path).ToUpperInvariant() switch
        {
            ".YAML" or ".YML" => builder.AddYamlFile(System.IO.Path.GetFileName(path)),
            _ => builder.AddJsonFile(System.IO.Path.GetFileName(path), optional: false, reloadOnChange: reloadOnChange),
        }).Build();
        loaded = true;

        // A file with no Fathom: at its root is not a configuration that says nothing; it is not a configuration. Refused
        // naming the file and what its root does hold, rather than read as an empty context (an empty tree that
        // looks like a working one).
        IConfigurationSection section = root.GetSection(FathomConfiguration.Section);
        if (!section.Exists())
        {
            string[] found = [.. root.GetChildren().Select(child => child.Key)];
            throw new InvalidDataException(
                $"'{path}' has no '{FathomConfiguration.Section}:' section at its root, so it describes no context"
                + (found.Length == 0 ? " (the file is empty)" : $" (its root holds: {string.Join(", ", found)})")
                + $"; put the configuration under '{FathomConfiguration.Section}:'");
        }

        return root;
    }

    /// <summary>The Render; redacted unless the caller asked for the secrets.</summary>
    public static string Render(FathomConfiguration configuration, string path, bool includeSecret = false)
    {
        var whole = new Dictionary<string, object?>
        {
            [FathomConfiguration.Section] = includeSecret
                ? FathomConfiguration.ToDictionary(configuration)
                : FathomConfiguration.ToRedactedDictionary(configuration),
        };
        return System.IO.Path.GetExtension(path).ToUpperInvariant() switch
        {
            ".YAML" or ".YML" => new YamlDotNet.Serialization.SerializerBuilder().WithQuotingNecessaryStrings().Build().Serialize(whole),
            _ => System.Text.Json.JsonSerializer.Serialize(whole, Indented),
        };
    }
}
