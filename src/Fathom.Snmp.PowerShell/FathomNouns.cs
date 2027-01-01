// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Globalization;
using System.Management.Automation;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The config, a noun at a time.</b> Every section of the config has its noun — <c>FathomEnvironment</c>,
/// <c>FathomScope</c>, <c>SnmpTarget</c>, <c>SnmpUser</c>, <c>FathomWatch</c>, <c>FathomPolicy</c>, <c>FathomSink</c>, <c>FathomSecretStore</c> — and
/// the same verbs: <c>Get</c> lists what the config holds, <c>Add</c> puts a new one in, <c>Set</c> changes the words
/// given and leaves the rest, <c>Remove</c> takes it out. Each writes the config in place, as one change for the whole
/// pipeline (<see cref="FathomHost.Set(IDictionary)"/>): validated as the config would then stand, announced
/// once, so the tree, the plane, the agents and the receivers follow and <c>$config</c> stays the same object. A change to
/// a config read from a file is held over the file until <c>Save-FathomConfig</c> writes it there.
/// </summary>
/// <remarks>
/// The verbs edit a copy of the config with the same options graph the fluent chain and a file describe, and
/// write the keys that differ: the graph decides what an edit means, and the config sees only keys. Each hands back
/// the item as the config now holds it, its credentials withheld, with its <c>Name</c> (and where it lives) and the
/// <c>Config</c> it lives in, so the next verb binds those by property name.
/// </remarks>
public abstract class FathomConfigCmdlet : FathomCmdlet, IDisposable
{
    private readonly List<(Func<FathomConfig, PSObject?> Item, string Said)> _results = [];
    private FathomConfig? _copy;
    private IReadOnlyDictionary<string, object?>? _before;

    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomConfigCmdlet()
    {
    }

    /// <summary>The config this pipeline is writing: a copy of the config's, credentials and all, written back when it ends.</summary>
    private protected FathomConfig Written
    {
        get
        {
            if (_copy is null)
            {
                Take();
                _copy = FathomConfig.Bind((IDictionary)FathomConfig.ToDictionary(Session.Options));
                _before = FathomConfig.ToDictionary(_copy);
            }

            return _copy;
        }
    }

    // One change at a time to a config, from the copy it is made on to its commit: two sessions sharing one through -Config
    // each wrote over what the other had added since (beta PSX-026). A pipeline that writes twice is one thread, and takes it twice.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FathomHost, object> Changing = [];
    private object? _changing;

    private void Take()
    {
        object gate = Changing.GetValue(Session, static _ => new object());
        while (!Monitor.TryEnter(gate, TimeSpan.FromMilliseconds(100)))
            if (Stopping) throw new PipelineStoppedException();
        _changing = gate;
    }

    /// <summary>Let the next change in: the shell disposes a cmdlet when its pipeline ends, however it ends.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Let the next change in.</summary>
    /// <param name="disposing">Whether it is disposed, as a cmdlet always is.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing && _changing is { } gate && Monitor.IsEntered(gate)) Monitor.Exit(gate);
        _changing = null;
    }

    /// <summary>An item to hand on once the change is in: read from the config as it then stands.</summary>
    private protected void Result(string said, Func<FathomConfig, PSObject?> item) => _results.Add((item, said));

    /// <summary>
    /// Why the config, having taken the change, cannot run it (an agent whose port is taken); <see langword="null"/> when
    /// it can. A refused change is taken back whole, so an Add that fails leaves the config as it was (beta PS-003).
    /// </summary>
    /// <param name="now">The config as the config now holds it.</param>
    private protected virtual Exception? Unrunnable(FathomConfig now) => null;

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        if (_copy is null || _before is null) return;
        var changes = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        FathomConfigChanges.Between(_before, FathomConfig.ToDictionary(_copy), null, changes);
        if (changes.Count > 0)
        {
            try
            {
                Session.Set(changes);
            }
            catch (Exception refused) when (refused is OptionsValidationException or InvalidOperationException or ArgumentException or FormatException)
            {
                ThrowTerminatingError(new ErrorRecord(refused, "ConfigRefused", ErrorCategory.InvalidData, null));
            }

            if (Unrunnable(Session.Options) is { } unrunnable)
            {
                var undo = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                FathomConfigChanges.Between(FathomConfig.ToDictionary(_copy), _before, null, undo);
                Session.Set(undo);
                this.WriteLog(Session);
                ThrowTerminatingError(new ErrorRecord(unrunnable, "ChangeNotRunnable", ErrorCategory.ResourceUnavailable, null));
            }
        }

        this.WriteLog(Session);
        FathomConfig now = Session.Options;
        Dispose();                                                                       // it is in: what reads the results may take its time
        foreach ((Func<FathomConfig, PSObject?> result, string said) in _results)
        {
            if (result(now) is { } item) WriteObject(item);
            // A config has no empty sections: what says nothing yet is not held until it has words or something beneath it.
            else WriteWarning($"{said} says nothing yet, so the config holds nothing for it; it appears once it has words or something beneath it");
        }
    }

    /// <summary>That nothing by this name is there yet: Add puts in, Set changes.</summary>
    private protected bool Absent(bool exists, string noun, string name)
    {
        if (!exists) return true;
        WriteError(new ErrorRecord(
            new InvalidOperationException($"the config already has {Article(noun)} {noun} '{name}'; Set-{Noun(noun)} changes it, Remove-{Noun(noun)} takes it out"),
            "AlreadyExists", ErrorCategory.ResourceExists, name));
        return false;
    }

    /// <summary>That something by this name is there: Set and Remove need it.</summary>
    private protected bool Present(bool exists, string noun, string name)
    {
        if (exists) return true;
        WriteError(new ErrorRecord(
            new ItemNotFoundException($"the config has no {noun} '{name}'; Add-{Noun(noun)} puts one in"),
            "NotFound", ErrorCategory.ObjectNotFound, name));
        return false;
    }

    private static string Article(string noun) => noun is "environment" or "agent" ? "an" : "a";

    private static string Noun(string noun) => noun switch
    {
        "environment" => "FathomEnvironment",
        "scope" => "FathomScope",
        "target" => "SnmpTarget",
        "user" => "SnmpUser",
        "watch" => "FathomWatch",
        "policy" => "FathomPolicy",
        "sink" => "FathomSink",
        "secret store" => "FathomSecretStore",
        "agent" => "SnmpAgent",
        _ => noun,
    };

    /// <summary>
    /// A value of a hashtable as the config's text: a config is read in the invariant culture, so it is
    /// written in it, whatever the shell's is — a German shell's 2.5 is <c>2.5</c> and not <c>2,5</c>, which reads as 25.
    /// </summary>
    /// <param name="value">What the hashtable holds.</param>
    private protected static string? InvariantText(object? value)
        => value is null ? null : Convert.ToString(value is PSObject wrapped ? wrapped.BaseObject : value, CultureInfo.InvariantCulture);

    /// <summary>An item as the shell holds it: the options as the config has them, with where they live and the config.</summary>
    private protected PSObject Item(object options, string typeName, params (string Name, object? Value)[] where)
        => FathomItems.Of(options, typeName, Session, where);
}

/// <summary>A noun's Get and Remove: they read or take out, and write nothing else.</summary>
public abstract class FathomNounCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomNounCmdlet()
    {
    }

    /// <summary>The names that match the patterns given (<c>core-*</c>), every name when none is.</summary>
    private protected static IEnumerable<string> Matching(IEnumerable<string> names, string[]? patterns)
        => patterns is null or { Length: 0 }
            ? names
            : names.Where(name => patterns.Any(pattern => WildcardPattern.Get(pattern, WildcardOptions.IgnoreCase).IsMatch(name)));
}

/// <summary>What an item answers for a word it has nothing to say for: a target under no scope, an agent that was not refused. The module's types file reads it.</summary>
public static class FathomItemView
{
    /// <summary>Nothing, as <c>$null</c>.</summary>
    /// <param name="item">The item.</param>
    public static object? Unsaid(PSObject item) => null;
}

/// <summary>Items as the noun cmdlets hand them on.</summary>
internal static class FathomItems
{
    public static PSObject Of(object options, string typeName, FathomHost fathom, params (string Name, object? Value)[] where)
    {
        var item = new PSObject(options);
        item.TypeNames.Insert(0, typeName);
        // An instance member is read before the options' own property of the same name: the key, where the options say none.
        foreach ((string name, object? value) in where) Say(item, name, value);
        item.Properties.Add(new PSNoteProperty("Config", fathom));
        return item;
    }

    /// <summary>
    /// Says a word beside the options. One with nothing to say is left to the type's own member (Fathom.types.ps1xml), which
    /// answers <c>$null</c>: the shell's XML serializer, meeting these options again inside the config, fails on an
    /// instance member that holds null (beta PSB-016). One with a value is read before the type's.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="name">The word.</param>
    /// <param name="value">What it says, or nothing.</param>
    public static void Say(PSObject item, string name, object? value)
    {
        if (value is not null) item.Properties.Add(new PSNoteProperty(name, value), preValidated: true);
    }
}

/// <summary>The keys that differ between two configs, as <see cref="FathomHost.Set(IDictionary)"/> writes them.</summary>
internal static class FathomConfigChanges
{
    /// <summary>
    /// What turns <paramref name="before"/> into <paramref name="after"/>: a section only one side has is written whole or
    /// removed, a list that changed is written whole (its items are one value), a leaf that changed is written.
    /// </summary>
    public static void Between(object? before, object? after, string? at, IDictionary<string, object?> changes)
    {
        switch (before, after)
        {
            case (IReadOnlyDictionary<string, object?> was, IReadOnlyDictionary<string, object?> now):
                foreach ((string key, object? value) in now)
                    Between(Find(was, key), value, Join(at, key), changes);
                foreach ((string key, _) in was)
                    if (Find(now, key) is null) changes[Join(at, key)] = null;
                break;
            case (_, null):
                if (at is not null) changes[at] = null;
                break;
            case (IList was, IList now) when Same(was, now):
                break;
            default:
                if (at is not null && !Same(before, after)) changes[at] = after;
                break;
        }
    }

    private static object? Find(IReadOnlyDictionary<string, object?> map, string key)
        => map.TryGetValue(key, out object? value) ? value : map.FirstOrDefault(pair => string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    private static string Join(string? at, string key) => at is null ? key : $"{at}:{key}";

    private static bool Same(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (IReadOnlyDictionary<string, object?> x, IReadOnlyDictionary<string, object?> y)
            => x.Count == y.Count && x.All(pair => Same(pair.Value, Find(y, pair.Key))),
        (IList x, IList y) => x.Count == y.Count && Enumerable.Range(0, x.Count).All(i => Same(x[i], y[i])),
        (null, _) or (_, null) => false,
        _ => string.Equals(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.Ordinal),
    };
}

/// <summary>Where a level is in the config: an environment, and a scope by its path beneath it.</summary>
internal static class FathomLevels
{
    /// <summary>A path as segments, whichever separator it was written with.</summary>
    public static string[] Segments(string? path)
        => (path ?? string.Empty).Split(['/', '\\', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The path a <c>-Path</c> names, in the one spelling; one that names no scope is refused, and never read as the environment.</summary>
    /// <param name="path">What was given.</param>
    public static string Path(string path)
        => Segments(path) is { Length: > 0 } segments
            ? string.Join('/', segments)
            : throw FathomRefusals.Refused($"-Path '{path}' names no scope: give its path under the environment (hq, hq/rack-4)", "InvalidScopePath", ErrorCategory.InvalidArgument, path);

    /// <summary>
    /// The scope a path names under an environment — through the keys the config already has, so a scope a file
    /// keys by path (<c>london/bldg-a</c>) is found under that key — or <see langword="null"/> when there is none.
    /// </summary>
    public static IFathomScopeWords? Find(FathomConfig configuration, string environment, string? path)
    {
        if (!configuration.Environments.TryGetValue(environment, out FathomEnvironmentOptions? root)) return null;
        IFathomScopeWords at = root;
        string[] segments = Segments(path);
        for (int i = 0; i < segments.Length;)
        {
            if (Step(at, segments, i) is not { } step) return null;
            (at, i) = (step.Scope, i + step.Taken);
        }

        return at;
    }

    /// <summary>The scope a path names under an environment, made along the way where it is not there yet.</summary>
    public static IFathomScopeWords Make(FathomConfig configuration, string environment, string? path)
    {
        if (!configuration.Environments.TryGetValue(environment, out FathomEnvironmentOptions? root))
            configuration.Environments[environment] = root = new FathomEnvironmentOptions();
        IFathomScopeWords at = root;
        string[] segments = Segments(path);
        for (int i = 0; i < segments.Length;)
        {
            if (Step(at, segments, i) is { } step)
            {
                at = step.Scope;
                i += step.Taken;
                continue;
            }

            var made = new FathomScopeOptions();
            at.Scopes[segments[i]] = made;
            at = made;
            i++;
        }

        return at;
    }

    /// <summary>The scopes beneath a level, with their paths from it.</summary>
    public static IEnumerable<(string Path, IFathomScopeWords Scope, IFathomScopeWords Parent, string Key)> Beneath(IFathomScopeWords parent, string? at = null)
    {
        foreach ((string key, FathomScopeOptions scope) in parent.Scopes)
        {
            string path = at is null ? key : $"{at}/{key}";
            yield return (path, scope, parent, key);
            foreach (var deeper in Beneath(scope, path)) yield return deeper;
        }
    }

    /// <summary>Every target in the config, with the environment and scope path that hold it.</summary>
    public static IEnumerable<(string Name, string Environment, string? Scope, IFathomScopeWords Level, SnmpTargetOptions Target)> Targets(FathomConfig configuration)
    {
        foreach ((string environment, FathomEnvironmentOptions root) in configuration.Environments)
        {
            foreach ((string name, SnmpTargetOptions target) in root.Targets) yield return (name, environment, null, root, target);
            foreach ((string path, IFathomScopeWords scope, _, _) in Beneath(root))
                foreach ((string name, SnmpTargetOptions target) in scope.Targets) yield return (name, environment, path, scope, target);
        }
    }

    // The longest run of segments a level has as one key.
    private static (IFathomScopeWords Scope, int Taken)? Step(IFathomScopeWords at, string[] segments, int i)
    {
        for (int length = segments.Length - i; length > 0; length--)
        {
            string joined = string.Join('/', segments[i..(i + length)]);
            if (at.Scopes.Keys.FirstOrDefault(key => string.Equals(key, joined, StringComparison.OrdinalIgnoreCase)) is { } found)
                return (at.Scopes[found], length);
        }

        return null;
    }
}

/// <summary>
/// The words every level of the tree says — an environment, a scope, a target — and what it pulls and which policies it
/// assigns, in force for everything beneath it. Add says them on a new level; Set says them over what the level said,
/// and a list given (<c>-Variables</c>, <c>-Policies</c>) is the level's whole list.
/// </summary>
public abstract class FathomLevelCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomLevelCmdlet()
    {
    }

    /// <summary>The community string, for v1 and v2c. Never bound from a piped item: an item the config hands back withholds it.</summary>
    [Parameter]
    [SecretTextTransformation]
    public string? Community { get; set; }

    /// <summary>Which protocol version.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [SnmpVersionTransformation]
    public SnmpVersion? Version { get; set; }

    /// <summary>The USM user, for v3: a name <c>Add-SnmpUser</c> gave.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? User { get; set; }

    /// <summary>How long to wait for an answer.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Timeout { get; set; }

    /// <summary>How many times to ask again.</summary>
    [Parameter]
    public int? Retries { get; set; }

    /// <summary>How often to poll, for a variable that names no cadence of its own.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Interval { get; set; }

    /// <summary>What to pull here and beneath, one variable per object name or OID (<c>sysUpTime</c>, <c>ifTable</c>), or a hashtable of a variable's keys.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public object[]? Variables { get; set; }

    /// <summary>The policies assigned here, by name: in force for everything beneath.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [NameTransformation]
    public string[]? Policies { get; set; }

    /// <summary>The words given, said on a level.</summary>
    private protected void Say(IFathomLevelWords level)
    {
        if (Community is not null) level.Community = Community;
        if (Version is not null) level.Version = Version;
        if (User is not null) level.User = User;
        if (Timeout is not null) level.Timeout = Timeout;
        if (Retries is not null) level.Retries = Retries;
        if (Interval is not null) level.Interval = Interval;
        if (Variables is not null)
        {
            level.Variables.Clear();
            try { foreach (object variable in Variables) level.Variables.Add(FathomVariableArgument.Of(variable)); }
            catch (Exception wrong) when (wrong is ArgumentException or ArgumentTransformationMetadataException)
            {
                throw FathomRefusals.Refused($"-Variables: {wrong.Message}", "InvalidVariable", ErrorCategory.InvalidArgument, Variables, wrong);
            }
        }

        if (Policies is not null)
        {
            level.Policies.Clear();
            foreach (string policy in Policies) level.Policies.Add(policy);
        }
    }
}

/// <summary>
/// <b>A name parameter takes the item it names.</b> <c>-Policies $audit</c> and <c>-Policies audit</c> are the same: an
/// item a noun cmdlet handed back is its <c>Name</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class NameTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData) => inputData switch
    {
        PSObject { Properties: var properties } when properties["Name"]?.Value is string name => name,
        object[] many => many.Select(item => Transform(engineIntrinsics, item)).ToArray(),
        _ => inputData,
    };
}

// ── environments ────────────────────────────────────────────────────────────────────────────────────

/// <summary>The words an environment says: a level's, and the address its own sockets bind to.</summary>
public abstract class FathomEnvironmentCmdlet : FathomLevelCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomEnvironmentCmdlet()
    {
    }

    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>The address the environment's own sockets bind to, for an address space of its own.</summary>
    [Parameter]
    public string? Bind { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        bool exists = configuration.Environments.ContainsKey(Name);
        if (!(Adding ? Absent(exists, "environment", Name) : Present(exists, "environment", Name))) return;
        if (!exists) configuration.Environments[Name] = new FathomEnvironmentOptions();
        FathomEnvironmentOptions environment = configuration.Environments[Name];
        Say(environment);
        if (Bind is not null) (environment.Exchange ??= new SnmpExchangeOptions()).Bind = Bind;
        string name = Name;
        Result($"the environment '{name}'", now => now.Environments.TryGetValue(name, out FathomEnvironmentOptions? held) ? Item(held, "Fathom.FathomEnvironment", ("Name", name)) : null);
    }
}

/// <summary>
/// <b>Put an environment in the config:</b> an address space, and the words everything in it inherits — how to reach
/// its devices, what they pull, which policies are in force.
/// </summary>
/// <example>
///   <code>Add-FathomEnvironment lab -Community public -Interval 30s -Variables sysUpTime</code>
/// </example>
[Cmdlet(VerbsCommon.Add, "FathomEnvironment")]
[OutputType(typeof(FathomEnvironmentOptions))]
public sealed class AddFathomEnvironmentCommand : FathomEnvironmentCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change an environment's words</b>, leaving the ones not given as they are.</summary>
[Cmdlet(VerbsCommon.Set, "FathomEnvironment")]
[OutputType(typeof(FathomEnvironmentOptions))]
public sealed class SetFathomEnvironmentCommand : FathomEnvironmentCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The environments the config holds</b>, by name or pattern.</summary>
[Cmdlet(VerbsCommon.Get, "FathomEnvironment")]
[OutputType(typeof(FathomEnvironmentOptions))]
public sealed class GetFathomEnvironmentCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every environment when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig options = Session.Options;
        foreach (string name in Matching(options.Environments.Keys, Name))
            WriteObject(Item(options.Environments[name], "Fathom.FathomEnvironment", ("Name", name)));
    }
}

/// <summary><b>Take an environment out of the config</b>, with everything in it.</summary>
[Cmdlet(VerbsCommon.Remove, "FathomEnvironment", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveFathomEnvironmentCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        if (!Present(configuration.Environments.ContainsKey(Name), "environment", Name)) return;
        if (ShouldProcess(Name, "Remove the environment and everything in it")) configuration.Environments.Remove(Name);
    }
}

// ── scopes ──────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The words a scope says: a level's, and a service to discover targets from.</summary>
public abstract class FathomScopeCmdlet : FathomLevelCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomScopeCmdlet()
    {
    }

    /// <summary>The environment.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The scope's path under the environment: <c>hq</c>, <c>hq/rack-4</c>.</summary>
    [Parameter(Mandatory = true, Position = 1, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Path { get; set; } = string.Empty;

    /// <summary>A service to discover targets from: <c>10.40.0.0/22</c> (a network, which is scanned), <c>lldp://core-1</c>, <c>arp://core-1</c>, a hostname.</summary>
    [Parameter]
    public string? Discover { get; set; }

    /// <summary>
    /// The networks a <c>-Discover</c> source may discover into, in CIDR notation — <c>10.0.0.0/8</c>, or
    /// <c>0.0.0.0/0</c> and <c>::/0</c> together for every address there is — membership is per family. A neighbour source
    /// (<c>lldp://</c>, <c>arp://</c>) must name at least one: it is the one source with no extent of its own.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Networks { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = FathomLevels.Path(Path);
        FathomConfig configuration = Written;
        bool exists = FathomLevels.Find(configuration, Environment, path) is not null;
        if (!(Adding ? Absent(exists, "scope", $"{Environment}/{path}") : Present(exists, "scope", $"{Environment}/{path}"))) return;
        IFathomScopeWords scope = FathomLevels.Make(configuration, Environment, path);
        Say(scope);
        if (Discover is not null)
        {
            scope.Discover = new FathomDiscoverOptions { Service = Discover, Community = Community, Version = Version, User = User };
            foreach (string network in Networks ?? []) scope.Discover.Networks.Add(network);
        }

        string environment = Environment;
        Result($"the scope '{environment}/{path}'", now => FathomLevels.Find(now, environment, path) is { } held
            ? Item(held, "Fathom.FathomScope", ("Name", FathomLevels.Segments(path)[^1]), ("Environment", environment), ("Path", path))
            : null);
    }
}

/// <summary>
/// <b>Put a scope in the config:</b> a site, a rack, a group of devices that share a credential, a cadence, the policies
/// in force — narrower than its environment, and said again only where it differs.
/// </summary>
[Cmdlet(VerbsCommon.Add, "FathomScope")]
[OutputType(typeof(FathomScopeOptions))]
public sealed class AddFathomScopeCommand : FathomScopeCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change a scope's words</b>, leaving the ones not given as they are.</summary>
[Cmdlet(VerbsCommon.Set, "FathomScope")]
[OutputType(typeof(FathomScopeOptions))]
public sealed class SetFathomScopeCommand : FathomScopeCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The scopes the config holds</b>, at every depth, by environment and path pattern.</summary>
[Cmdlet(VerbsCommon.Get, "FathomScope")]
[OutputType(typeof(FathomScopeOptions))]
public sealed class GetFathomScopeCommand : FathomNounCmdlet
{
    /// <summary>The environment; every environment when not given.</summary>
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Environment { get; set; }

    /// <summary>The paths or patterns (<c>dc-a</c>, <c>dc-a/*</c>); every scope when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 1)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Path { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig options = Session.Options;
        foreach ((string environment, FathomEnvironmentOptions root) in options.Environments)
        {
            if (Environment is not null && !string.Equals(environment, Environment, StringComparison.OrdinalIgnoreCase)) continue;
            var scopes = FathomLevels.Beneath(root).ToList();
            foreach (string path in Matching(scopes.Select(scope => scope.Path), Path))
            {
                var (_, scope, _, key) = scopes.First(each => each.Path == path);
                WriteObject(Item(scope, "Fathom.FathomScope", ("Name", key), ("Environment", environment), ("Path", path)));
            }
        }
    }
}

/// <summary><b>Take a scope out of the config</b>, with everything beneath it.</summary>
[Cmdlet(VerbsCommon.Remove, "FathomScope", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveFathomScopeCommand : FathomNounCmdlet
{
    /// <summary>The environment.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The scope's path under the environment.</summary>
    [Parameter(Mandatory = true, Position = 1, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Path { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = FathomLevels.Path(Path);
        FathomConfig configuration = Written;
        if (!configuration.Environments.TryGetValue(Environment, out FathomEnvironmentOptions? root)) { Present(false, "scope", $"{Environment}/{path}"); return; }
        var found = FathomLevels.Beneath(root).FirstOrDefault(scope => string.Equals(scope.Path, path, StringComparison.OrdinalIgnoreCase));
        if (!Present(found.Scope is not null, "scope", $"{Environment}/{path}")) return;
        if (ShouldProcess($"{Environment}/{path}", "Remove the scope and everything beneath it"))
        {
            // Everything beneath it, however it is written: dc-a/rack-4 is a key beside dc-a, and is the scope rack-4 inside
            // it. Left behind, its targets were polled with another level's credentials (beta PSX-020).
            foreach (var gone in FathomLevels.Beneath(root).Where(scope => Within(scope.Path, path)).ToList()) gone.Parent.Scopes.Remove(gone.Key);
        }

        static bool Within(string scope, string of)
            => scope.StartsWith(of, StringComparison.OrdinalIgnoreCase) && (scope.Length == of.Length || scope[of.Length] == '/');
    }
}

// ── targets ─────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The words a target says: a level's, where it is, and its labels.</summary>
public abstract class SnmpTargetCmdlet : FathomLevelCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected SnmpTargetCmdlet()
    {
    }

    /// <summary>The name: the target's key, and its address when it states none.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [Alias("Hostname", "DisplayName", "ComputerName", "Device")]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>Where the device is: host, host:port, [::1]:161. The name, when not given.</summary>
    [Parameter(Position = 1, ValueFromPipelineByPropertyName = true)]
    [Alias("IPAddress", "Ip", "Host", "PrimaryIp", "primary_ip4", "ManagementAddress")]
    public string? Address { get; set; }

    /// <summary>The environment.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Environment { get; set; }

    /// <summary>The scope's path under the environment, when the device is not directly beneath it.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Scope { get; set; }

    /// <summary>Labels: <c>@{ role = 'core'; site = 'dc-a' }</c>, or <c>role=core</c>, <c>poe</c>.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public object? Tags { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        var there = FathomLevels.Targets(configuration).Where(target => string.Equals(target.Name, Name, StringComparison.OrdinalIgnoreCase)
            && (Environment is null || string.Equals(target.Environment, Environment, StringComparison.OrdinalIgnoreCase))).ToList();
        IFathomScopeWords level;
        SnmpTargetOptions target;
        if (Adding)
        {
            if (Environment is null)
            {
                ThrowTerminatingError(new ErrorRecord(new PSArgumentException("a target goes in an environment: give -Environment (and -Scope, for a scope beneath it)"), "NoEnvironment", ErrorCategory.InvalidArgument, Name));
                return;
            }

            // A name is one device in its environment, wherever beneath it the device is held.
            if (!Absent(there.Count > 0, "target", Name)) return;
            level = FathomLevels.Make(configuration, Environment, Scope);
            level.Targets[Name] = target = new SnmpTargetOptions();
        }
        else
        {
            if (!Present(there.Count > 0, "target", Name)) return;
            if (there.Count > 1)
            {
                WriteError(new ErrorRecord(new InvalidOperationException($"the config has {there.Count} targets named '{Name}' (in {string.Join(", ", there.Select(each => each.Environment))}); give -Environment"), "Ambiguous", ErrorCategory.InvalidArgument, Name));
                return;
            }

            (level, target) = (there[0].Level, there[0].Target);
        }

        if (Address is not null)
        {
            // An address an API hands over may carry a prefix length (10.0.0.1/24); the device is the address.
            string address = Address.Contains('/', StringComparison.Ordinal) && !Address.StartsWith('[') ? Address[..Address.IndexOf('/', StringComparison.Ordinal)] : Address;
            // The name is the key; an address the same as the name is left unsaid, as a file leaves it.
            target.Address = string.Equals(address, Name, StringComparison.OrdinalIgnoreCase) ? string.Empty : address;
        }

        Say(target);
        if (Tags is not null)
        {
            target.Tags.Clear();
            foreach ((string key, string value) in Labels(Tags)) target.Tags[key] = value;
        }

        string name = Name;
        string? environment = Adding ? Environment : there[0].Environment;
        Result($"the target '{name}'", now => FathomLevels.Targets(now).Where(each => string.Equals(each.Name, name, StringComparison.OrdinalIgnoreCase) && string.Equals(each.Environment, environment, StringComparison.OrdinalIgnoreCase))
            .Select(each => Item(each.Target, "Fathom.SnmpTarget", ("Name", each.Name), ("Environment", each.Environment), ("Scope", each.Scope)))
            .FirstOrDefault());
    }

    private static IEnumerable<(string Key, string Value)> Labels(object? tags)
    {
        switch (tags is PSObject wrapped ? wrapped.BaseObject : tags)
        {
            case null: yield break;
            case IDictionary table:
                foreach (DictionaryEntry entry in table) yield return (entry.Key.ToString()!, InvariantText(entry.Value) ?? string.Empty);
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
/// <b>Put a device in the config</b>, in an environment or a scope beneath it, from anything that has a name and an
/// address: <c>@{ Name = 'core-1'; Address = '10.0.0.1' }</c>, a CSV row, a CMDB record. Bound by property name, so an
/// API's own field names work through aliases.
/// </summary>
[Cmdlet(VerbsCommon.Add, "SnmpTarget")]
[OutputType(typeof(SnmpTargetOptions))]
public sealed class AddSnmpTargetCommand : SnmpTargetCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change a target's words</b>, wherever the tree holds it, leaving the ones not given as they are.</summary>
[Cmdlet(VerbsCommon.Set, "SnmpTarget")]
[OutputType(typeof(SnmpTargetOptions))]
public sealed class SetSnmpTargetCommand : SnmpTargetCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The targets the config declares</b>, at every depth, by name or pattern, environment and scope.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpTarget")]
[OutputType(typeof(SnmpTargetOptions))]
public sealed class GetSnmpTargetCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every target when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <summary>Only the targets in this environment.</summary>
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Environment { get; set; }

    /// <summary>Only the targets in this scope and beneath it: its path under the environment.</summary>
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Scope { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string scope = string.Join('/', FathomLevels.Segments(Scope));
        var targets = FathomLevels.Targets(Session.Options)
            .Where(target => Environment is null || string.Equals(target.Environment, Environment, StringComparison.OrdinalIgnoreCase))
            .Where(target => Scope is null || (target.Scope is { } at && (string.Equals(at, scope, StringComparison.OrdinalIgnoreCase) || at.StartsWith(scope + "/", StringComparison.OrdinalIgnoreCase))))
            .ToList();
        var names = Matching(targets.Select(target => target.Name).Distinct(StringComparer.OrdinalIgnoreCase), Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets.Where(target => names.Contains(target.Name)))
            WriteObject(Item(target.Target, "Fathom.SnmpTarget", ("Name", target.Name), ("Environment", target.Environment), ("Scope", target.Scope)));
    }
}

/// <summary><b>Take a target out of the config</b>, wherever the tree holds it.</summary>
[Cmdlet(VerbsCommon.Remove, "SnmpTarget", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveSnmpTargetCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>The environment, when more than one has a target by this name.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Environment { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        var there = FathomLevels.Targets(Written).Where(target => string.Equals(target.Name, Name, StringComparison.OrdinalIgnoreCase)
            && (Environment is null || string.Equals(target.Environment, Environment, StringComparison.OrdinalIgnoreCase))).ToList();
        if (!Present(there.Count > 0, "target", Name)) return;
        foreach (var target in there)
        {
            string key = target.Level.Targets.Keys.First(each => string.Equals(each, target.Name, StringComparison.OrdinalIgnoreCase));
            if (ShouldProcess($"{target.Environment}{(target.Scope is null ? "" : "/" + target.Scope)}/{key}", "Remove the target")) target.Level.Targets.Remove(key);
        }
    }
}

// ── users ───────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The words an SNMPv3 user says. Every secret is a <c>SecureString</c> — or the user's name and authentication passphrase
/// together as a <c>PSCredential</c> — so none is typed where the shell's history, a transcript or script-block logging
/// would keep it; a reference to one (<c>secret://ops/core-routers/auth</c>) is not a secret, and is text. A user is said whole: Set replaces what the user said with what is given.
/// </summary>
public abstract class SnmpUserCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected SnmpUserCmdlet()
    {
    }

    /// <summary>The USM user name.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "Name", ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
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
    [SecretReferenceTransformation]
    public System.Security.SecureString? AuthPassword { get; set; }

    /// <summary>The authentication key as hex (<c>ConvertTo-SnmpUsmKey</c>), instead of the passphrase.</summary>
    [Parameter(ParameterSetName = "Name")]
    [SecretReferenceTransformation]
    public System.Security.SecureString? AuthKey { get; set; }

    /// <summary>The privacy protocol; <c>None</c> (authNoPriv) when not given.</summary>
    [Parameter]
    [PrivProtocolTransformation]
    public PrivProtocol Priv { get; set; } = PrivProtocol.None;

    /// <summary>The privacy passphrase.</summary>
    [Parameter]
    [SecretReferenceTransformation]
    public System.Security.SecureString? PrivPassword { get; set; }

    /// <summary>The privacy key as hex, instead of the passphrase.</summary>
    [Parameter]
    [SecretReferenceTransformation]
    public System.Security.SecureString? PrivKey { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        string name = ParameterSetName == "Credential" ? Credential.UserName : Name;
        IList<SnmpUserOptions> users = (configuration.Security ??= new SnmpSecurityOptions()).Users;
        // A user name is a key (RFC 3414 §2.4, compared octet for octet).
        int at = Enumerable.Range(0, users.Count).FirstOrDefault(i => string.Equals(users[i].Name, name, StringComparison.Ordinal), -1);
        if (!(Adding ? Absent(at >= 0, "user", name) : Present(at >= 0, "user", name))) return;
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
        if (at >= 0) users[at] = user;
        else users.Add(user);
        Result($"the user '{name}'", now => now.Security?.Users.FirstOrDefault(each => string.Equals(each.Name, name, StringComparison.Ordinal)) is { } held ? Item(held, "Fathom.SnmpUser") : null);
    }
}

/// <summary><b>Put an SNMPv3 user in the config:</b> the entry a level's <c>-User</c> and a read's <c>-User</c> name.</summary>
/// <example>
///   <code>Add-SnmpUser -Credential (Get-Credential -UserName ops) -Auth HmacSha256 -Priv Aes128 -PrivPassword (Read-Host -Prompt 'privacy' -AsSecureString)</code>
/// </example>
[Cmdlet(VerbsCommon.Add, "SnmpUser", DefaultParameterSetName = "Name")]
[OutputType(typeof(SnmpUserOptions))]
public sealed class AddSnmpUserCommand : SnmpUserCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Say an SNMPv3 user again</b>, whole: its protocols and secrets are what is given now.</summary>
[Cmdlet(VerbsCommon.Set, "SnmpUser", DefaultParameterSetName = "Name")]
[OutputType(typeof(SnmpUserOptions))]
public sealed class SetSnmpUserCommand : SnmpUserCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The SNMPv3 users the config holds</b>, their secrets withheld.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpUser")]
[OutputType(typeof(SnmpUserOptions))]
public sealed class GetSnmpUserCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every user when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        IList<SnmpUserOptions> users = Session.Options.Security?.Users ?? [];
        var names = Matching(users.Select(user => user.Name), Name).ToHashSet(StringComparer.Ordinal);
        foreach (SnmpUserOptions user in users.Where(user => names.Contains(user.Name))) WriteObject(Item(user, "Fathom.SnmpUser"));
    }
}

/// <summary><b>Take an SNMPv3 user out of the config.</b></summary>
[Cmdlet(VerbsCommon.Remove, "SnmpUser", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveSnmpUserCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        IList<SnmpUserOptions> users = Written.Security?.Users ?? [];
        int at = Enumerable.Range(0, users.Count).FirstOrDefault(i => string.Equals(users[i].Name, Name, StringComparison.Ordinal), -1);
        if (!Present(at >= 0, "user", Name)) return;
        if (ShouldProcess(Name, "Remove the SNMPv3 user")) users.RemoveAt(at);
    }
}

// ── watches ─────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The words a watch says: which samples, the sinks they feed, the rules on them. It never polls.</summary>
public abstract class FathomWatchCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomWatchCmdlet()
    {
    }

    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>Which samples, in the sample grammar: <c>Object.Name == "ifOperStatus" &amp;&amp; Scope == "hq"</c>. Every sample when unset.</summary>
    [Parameter(Position = 1)]
    [PredicateTransformation]
    public string? Where { get; set; }

    /// <summary>The sinks the watch feeds, by name.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [NameTransformation]
    public string[]? Sinks { get; set; }

    /// <summary>Rules on the data: <c>@{ When = 'Value == "down"'; Level = 'Warning'; Message = 'port is down'; For = '5m' }</c>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public Hashtable[]? Rules { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        bool exists = configuration.Watches.TryGetValue(Name, out FathomWatchOptions? watch);
        if (!(Adding ? Absent(exists, "watch", Name) : Present(exists, "watch", Name))) return;
        if (watch is null) configuration.Watches[Name] = watch = new FathomWatchOptions();
        if (Where is not null) watch.Where = Where;
        if (Sinks is not null)
        {
            watch.Sinks.Clear();
            foreach (string sink in Sinks) watch.Sinks.Add(sink);
        }

        if (Rules is not null)
        {
            watch.Rules.Clear();
            foreach (Hashtable? rule in Rules) watch.Rules.Add(Rule(rule));
        }

        string name = Name;
        Result($"the watch '{name}'", now => now.Watches.TryGetValue(name, out FathomWatchOptions? held) ? Item(held, "Fathom.FathomWatch", ("Name", name)) : null);
    }

    // A rule as the hashtable says it. What it cannot mean is refused naming it: a level read as Information, or a word
    // skipped, is a rule that never warns (beta PSB-011, PSB-012).
    private FathomLogRuleOptions Rule(Hashtable? said)
    {
        if (said is null) throw Refused("a rule is a hashtable of When, Level and Message; not $null", said);
        var rule = new FathomLogRuleOptions();
        foreach (DictionaryEntry entry in said)
        {
            object? value = entry.Value is PSObject wrapped ? wrapped.BaseObject : entry.Value;
            switch (entry.Key.ToString()!.ToUpperInvariant())
            {
                case "WHEN": rule.When = value is ScriptBlock when ? FathomPredicateText.Of(when, SessionState) : value?.ToString() ?? string.Empty; break;
                case "MESSAGE": rule.Message = value?.ToString() ?? string.Empty; break;
                case "FOR": rule.For = Length(value, "For"); break;
                case "REPEAT": rule.Repeat = Length(value, "Repeat"); break;
                case "LEVEL" when value is null: break;
                case "LEVEL" when Enum.TryParse(value.ToString(), ignoreCase: true, out LogLevel level) && Enum.IsDefined(level): rule.Level = level; break;
                case "LEVEL": throw Refused($"'{value}' is not a level: {string.Join(", ", Enum.GetNames<LogLevel>())}", said);
                default: throw Refused($"'{entry.Key}' is not a word a rule says: When, Level, Message, For, Repeat", said);
            }
        }

        return rule;

        TimeSpan? Length(object? length, string word)
        {
            // No wait is a thing to say here, where an interval of nothing is a mistake.
            if ((length is PSObject wrapped ? wrapped.BaseObject : length) is string text && FathomDuration.TryParse(text, orZero: true) is { } written) return written;
            try { return length is null ? null : (TimeSpan)new IntervalTransformationAttribute().Transform(null!, length)!; }
            catch (ArgumentTransformationMetadataException refused) { throw Refused($"{word}: {refused.Message}", said); }
            catch (InvalidCastException) { throw Refused($"{word}: '{length}' is not a length of time", said); }
        }

        static RuntimeException Refused(string message, object? item)
            => FathomRefusals.Refused($"-Rules: {message}", "InvalidRule", ErrorCategory.InvalidArgument, item);
    }
}

/// <summary>
/// <b>Put a watch in the config:</b> a named subscription to what it pulls — which samples, the sinks they feed,
/// the rules on them. <c>Watch-SnmpValue -Watch</c> reads it in the shell.
/// </summary>
[Cmdlet(VerbsCommon.Add, "FathomWatch")]
[OutputType(typeof(FathomWatchOptions))]
public sealed class AddFathomWatchCommand : FathomWatchCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change a watch</b>: a list given (<c>-Sinks</c>, <c>-Rules</c>) is its whole list.</summary>
[Cmdlet(VerbsCommon.Set, "FathomWatch")]
[OutputType(typeof(FathomWatchOptions))]
public sealed class SetFathomWatchCommand : FathomWatchCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The watches the config holds.</b></summary>
[Cmdlet(VerbsCommon.Get, "FathomWatch")]
[OutputType(typeof(FathomWatchOptions))]
public sealed class GetFathomWatchCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every watch when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig options = Session.Options;
        foreach (string name in Matching(options.Watches.Keys, Name)) WriteObject(Item(options.Watches[name], "Fathom.FathomWatch", ("Name", name)));
    }
}

/// <summary><b>Take a watch out of the config.</b></summary>
[Cmdlet(VerbsCommon.Remove, "FathomWatch", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveFathomWatchCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        if (!Present(configuration.Watches.ContainsKey(Name), "watch", Name)) return;
        if (ShouldProcess(Name, "Remove the watch")) configuration.Watches.Remove(Name);
    }
}

// ── policies ────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The words a policy says: a condition over the device and an effect.</summary>
public abstract class FathomPolicyCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomPolicyCmdlet()
    {
    }

    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>Which devices: <c>Implements("LLDP-MIB")</c>, <c>Tag("role") == "core"</c>, <c>In("10.0.0.0/8")</c>.</summary>
    [Parameter]
    [PredicateTransformation(typeof(SnmpTarget))]
    public string? When { get; set; }

    /// <summary>Which samples put it in force, for a policy that reacts to what a device reports.</summary>
    [Parameter]
    [PredicateTransformation]
    public string? Observed { get; set; }

    /// <summary>How long an observed policy stays in force after its last matching sample.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Holds { get; set; }

    /// <summary>What happens to a device the condition selects: Modify, Append, Deny or Audit.</summary>
    [Parameter]
    public FathomPolicyEffect? Effect { get; set; }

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

    /// <summary>At what level an audit says it; Warning when not given.</summary>
    [Parameter]
    public LogLevel? Level { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        bool exists = configuration.Policies.TryGetValue(Name, out FathomPolicyOptions? policy);
        if (!(Adding ? Absent(exists, "policy", Name) : Present(exists, "policy", Name))) return;
        if (policy is null) configuration.Policies[Name] = policy = new FathomPolicyOptions { Effect = FathomPolicyEffect.Modify };
        if (When is not null) policy.When = When;
        if (Observed is not null) policy.Observed = Observed;
        if (Holds is not null) policy.Holds = Holds;
        if (Effect is { } effect) policy.Effect = effect;
        if (Set is { } set)
        {
            var words = new FathomPolicySetOptions();
            foreach (DictionaryEntry entry in set)
            {
                try { Word(words, entry.Key.ToString()!, entry.Value); }
                catch (Exception wrong) when (wrong is ArgumentException or FormatException or OverflowException or PSArgumentException or ArgumentTransformationMetadataException)
                {
                    throw FathomRefusals.Refused(wrong is PSArgumentException ? wrong.Message : $"-Set: {entry.Key}: {wrong.Message}", "InvalidPolicyWord", ErrorCategory.InvalidArgument, set, wrong);
                }
            }

            policy.Set = words;
        }

        if (Add is { } add)
        {
            var added = new FathomPolicyAddOptions();
            try { foreach (object? variable in Items(add["Variables"])) added.Variables.Add(FathomVariableArgument.Of(variable)); }
            catch (Exception wrong) when (wrong is ArgumentException or ArgumentTransformationMetadataException)
            {
                throw FathomRefusals.Refused($"-Add: Variables: {wrong.Message}", "InvalidVariable", ErrorCategory.InvalidArgument, add, wrong);
            }

            if (add["Tags"] is IDictionary tags) foreach (DictionaryEntry tag in tags) added.Tags[tag.Key.ToString()!] = InvariantText(tag.Value) ?? string.Empty;
            policy.Add = added;
        }

        if (Message is not null || Level is not null || (policy.Effect is FathomPolicyEffect.Audit && policy.Log is null))
            policy.Log = new FathomPolicyLogOptions { Message = Message ?? policy.Log?.Message ?? string.Empty, Level = Level ?? policy.Log?.Level ?? LogLevel.Warning };
        string name = Name;
        Result($"the policy '{name}'", now => now.Policies.TryGetValue(name, out FathomPolicyOptions? held) ? Item(held, "Fathom.FathomPolicy", ("Name", name)) : null);
    }

    private static IEnumerable<object?> Items(object? value) => (value is PSObject wrapped ? wrapped.BaseObject : value) switch
    {
        null => [],
        string or IDictionary => [value],
        IEnumerable many => many.Cast<object?>(),
        _ => [value],
    };

    private static void Word(FathomPolicySetOptions set, string key, object? value)
    {
        string? text = InvariantText(value);
        switch (key.ToUpperInvariant())
        {
            case "COMMUNITY": set.Community = text; break;
            case "USER": set.User = text; break;
            case "VERSION": set.Version = SnmpVersion.ParseName(text ?? "2c"); break;
            case "TIMEOUT": set.Timeout = Duration(value); break;
            case "INTERVAL": set.Interval = Duration(value); break;
            case "STAGGER": set.Stagger = Duration(value); break;
            case "DEADLINE": set.Deadline = Duration(value); break;
            case "RETRIES": set.Retries = int.Parse(text ?? "0", CultureInfo.InvariantCulture); break;
            case "INFLIGHT": set.InFlight = int.Parse(text ?? "0", CultureInfo.InvariantCulture); break;
            case "RATE": set.Rate = double.Parse(text ?? "0", CultureInfo.InvariantCulture); break;
            case "MAXREPETITIONS": set.MaxRepetitions = int.Parse(text ?? "0", CultureInfo.InvariantCulture); break;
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
            string? text = InvariantText(entry.Value);
            switch (entry.Key.ToString()!.ToUpperInvariant())
            {
                case "FAILURERATIO": breaker.FailureRatio = double.Parse(text ?? "0", CultureInfo.InvariantCulture); break;
                case "MINIMUMTHROUGHPUT": breaker.MinimumThroughput = int.Parse(text ?? "0", CultureInfo.InvariantCulture); break;
                case "SAMPLINGDURATION": breaker.SamplingDuration = Duration(entry.Value); break;
                case "BREAKDURATION": breaker.BreakDuration = Duration(entry.Value); break;
                default: throw new PSArgumentException($"'{entry.Key}' is not a breaker word: FailureRatio, MinimumThroughput, SamplingDuration, BreakDuration");
            }
        }

        return breaker;
    }

    // As every interval parameter reads one: a bare number is seconds.
    private static TimeSpan Duration(object? value) => (value is PSObject wrapped ? wrapped.BaseObject : value) switch
    {
        TimeSpan span => span,
        _ => IntervalTransformationAttribute.Parse(InvariantText(value) ?? string.Empty),
    };
}

/// <summary>
/// <b>Put a policy in the config:</b> a condition over the device and an effect — Modify its words, Append variables or
/// tags, Deny it, Audit it. It is in force only where a level assigns it (<c>-Policies</c>).
/// </summary>
[Cmdlet(VerbsCommon.Add, "FathomPolicy")]
[OutputType(typeof(FathomPolicyOptions))]
public sealed class AddFathomPolicyCommand : FathomPolicyCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change a policy</b>: the words given, over what it said.</summary>
[Cmdlet(VerbsCommon.Set, "FathomPolicy")]
[OutputType(typeof(FathomPolicyOptions))]
public sealed class SetFathomPolicyCommand : FathomPolicyCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The policies the config holds</b>, assigned or not.</summary>
[Cmdlet(VerbsCommon.Get, "FathomPolicy")]
[OutputType(typeof(FathomPolicyOptions))]
public sealed class GetFathomPolicyCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every policy when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig options = Session.Options;
        foreach (string name in Matching(options.Policies.Keys, Name)) WriteObject(Item(options.Policies[name], "Fathom.FathomPolicy", ("Name", name)));
    }
}

/// <summary><b>Take a policy out of the config</b>, and out of every level that assigns it.</summary>
[Cmdlet(VerbsCommon.Remove, "FathomPolicy", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveFathomPolicyCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        if (!Present(configuration.Policies.ContainsKey(Name), "policy", Name)) return;
        if (!ShouldProcess(Name, "Remove the policy and every assignment of it")) return;
        configuration.Policies.Remove(Name);
        // An assignment of a policy that is gone would not validate: it goes with the policy.
        foreach (FathomEnvironmentOptions environment in configuration.Environments.Values)
        {
            Unassign(environment);
            foreach (var scope in FathomLevels.Beneath(environment)) Unassign(scope.Scope);
        }

        foreach (var target in FathomLevels.Targets(configuration)) Unassign(target.Target);
    }

    private void Unassign(IFathomLevelWords level)
    {
        foreach (IList<string> names in new[] { level.Policies, level.Exempt })
            for (int i = names.Count - 1; i >= 0; i--)
                if (string.Equals(names[i], Name, StringComparison.OrdinalIgnoreCase)) names.RemoveAt(i);
    }
}

// ── sinks ───────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The words a sink says: its kind, which samples, and the kind's own settings.</summary>
public abstract class FathomSinkCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomSinkCmdlet()
    {
    }

    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>A registered kind: <c>log</c>, <c>store</c>, <c>spikes</c>.</summary>
    [Parameter(Position = 1)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Kind { get; set; }

    /// <summary>Which samples, in the plane's grammar.</summary>
    [Parameter]
    [PredicateTransformation]
    public string? Where { get; set; }

    /// <summary>How many samples may wait for the sink while it is busy; 1,048,576 when not said.</summary>
    [Parameter]
    [ValidateRange(1, int.MaxValue)]
    public int? Buffer { get; set; }

    /// <summary>The kind's own words; on Set, the whole of them.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    [Parameter]
    public Hashtable? Settings { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        bool exists = configuration.Sinks.TryGetValue(Name, out FathomSinkOptions? sink);
        if (!(Adding ? Absent(exists, "sink", Name) : Present(exists, "sink", Name))) return;
        if (sink is null)
        {
            if (Kind is null)
            {
                WriteError(new ErrorRecord(new PSArgumentException("a new sink needs its -Kind: log, store, spikes, or one registered"), "NoKind", ErrorCategory.InvalidArgument, Name));
                return;
            }

            configuration.Sinks[Name] = sink = new FathomSinkOptions { Kind = Kind };
        }

        if (Kind is not null) sink.Kind = Kind;
        if (Where is not null) sink.Where = Where;
        if (Buffer is not null) sink.Buffer = Buffer;
        if (Settings is not null)
        {
            sink.Settings.Clear();
            foreach (DictionaryEntry entry in Settings) sink.Settings[entry.Key.ToString()!] = InvariantText(entry.Value) ?? string.Empty;
        }

        string name = Name;
        Result($"the sink '{name}'", now => now.Sinks.TryGetValue(name, out FathomSinkOptions? held) ? Item(held, "Fathom.FathomSink", ("Name", name)) : null);
    }
}

/// <summary><b>Put a sink in the config:</b> where the data goes, fed by the watches that name it.</summary>
[Cmdlet(VerbsCommon.Add, "FathomSink")]
[OutputType(typeof(FathomSinkOptions))]
public sealed class AddFathomSinkCommand : FathomSinkCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change a sink</b>: the words given, over what it said.</summary>
[Cmdlet(VerbsCommon.Set, "FathomSink")]
[OutputType(typeof(FathomSinkOptions))]
public sealed class SetFathomSinkCommand : FathomSinkCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The sinks the config holds.</b></summary>
[Cmdlet(VerbsCommon.Get, "FathomSink")]
[OutputType(typeof(FathomSinkOptions))]
public sealed class GetFathomSinkCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every sink when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig options = Session.Options;
        foreach (string name in Matching(options.Sinks.Keys, Name)) WriteObject(Item(options.Sinks[name], "Fathom.FathomSink", ("Name", name)));
    }
}

/// <summary><b>Take a sink out of the config</b>, and out of every watch that feeds it.</summary>
[Cmdlet(VerbsCommon.Remove, "FathomSink", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveFathomSinkCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        if (!Present(configuration.Sinks.ContainsKey(Name), "sink", Name)) return;
        if (!ShouldProcess(Name, "Remove the sink")) return;
        configuration.Sinks.Remove(Name);
        foreach (FathomWatchOptions watch in configuration.Watches.Values)
            for (int i = watch.Sinks.Count - 1; i >= 0; i--)
                if (string.Equals(watch.Sinks[i], Name, StringComparison.OrdinalIgnoreCase)) watch.Sinks.RemoveAt(i);
    }
}

// ── agents ──────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The words an agent says: where it listens, what it serves, and who may read and write it.</summary>
public abstract class SnmpAgentCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected SnmpAgentCmdlet()
    {
    }

    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>Where it listens: <c>host</c>, <c>host:port</c>, <c>[::]:161</c>; port 0 takes any free port.</summary>
    [Parameter]
    public string? Bind { get; set; }

    /// <summary>What it serves: a recording (<c>.snmprec</c>, as <c>Export-SnmpRecording</c> writes one) or a saved variable set (<c>.json</c>).</summary>
    [Parameter]
    public string? Serves { get; set; }

    /// <summary>The least level it answers at: <c>AuthPriv</c> serves only signed and encrypted v3, and silences v1 and v2c.</summary>
    [Parameter]
    public SnmpSecurityLevel? SecurityLevel { get; set; }

    /// <summary>The USM users whose writes it applies, by name (<c>Add-SnmpUser</c>); every other user only reads. A list given is the whole list.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string[]? WriteUsers { get; set; }

    /// <summary>The community that may read it; anyone when not set. Never bound from a piped item.</summary>
    [Parameter]
    [SecretTextTransformation]
    public string? Community { get; set; }

    /// <summary>The community that may write it, and read it.</summary>
    [Parameter]
    [SecretTextTransformation]
    public string? WriteCommunity { get; set; }

    /// <summary>Where its engine identity is minted once and kept, with its count of starts: what serving v3 needs.</summary>
    [Parameter]
    public string? EngineIdFile { get; set; }

    /// <summary>A fixed engine identity, as hex, instead of one minted in <see cref="EngineIdFile"/>.</summary>
    [Parameter]
    public string? EngineId { get; set; }

    /// <summary>How many requests it may handle at once.</summary>
    [Parameter]
    [ValidateRange(1, 4096)]
    public int? Concurrency { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        bool exists = configuration.Agents.TryGetValue(Name, out SnmpAgentOptions? agent);
        if (!(Adding ? Absent(exists, "agent", Name) : Present(exists, "agent", Name))) return;
        if (agent is null) configuration.Agents[Name] = agent = new SnmpAgentOptions();
        if (Bind is not null) agent.Bind = Bind;
        // A path is the reader's, from where the shell stands; the config keeps it whole, so a save reads the same file.
        if (Serves is not null) agent.Serves = GetUnresolvedProviderPathFromPSPath(Serves);
        if (EngineIdFile is not null) agent.EngineIdFile = GetUnresolvedProviderPathFromPSPath(EngineIdFile);
        if (SecurityLevel is { } level) agent.SecurityLevel = level;
        if (WriteUsers is not null)
        {
            agent.WriteUsers.Clear();
            foreach (string user in WriteUsers) agent.WriteUsers.Add(user);
        }

        if (Community is not null) agent.Community = Community;
        if (WriteCommunity is not null) agent.WriteCommunity = WriteCommunity;
        if (EngineId is not null) agent.EngineId = EngineId;
        if (Concurrency is { } concurrency) agent.Concurrency = concurrency;
        string name = Name;
        _named.Add(name);
        Result($"the agent '{name}'", now => now.Agents.TryGetValue(name, out SnmpAgentOptions? held) ? SnmpAgentItems.Of(this, held, name) : null);
    }

    private readonly List<string> _named = [];

    // An agent that cannot bind (its port taken, its recording unreadable) is not kept: the change is taken back.
    private protected override Exception? Unrunnable(FathomConfig now)
    {
        foreach (string name in _named)
        {
            if (!now.Agents.ContainsKey(name)) continue;
            try
            {
                _ = Session.Agents.Create(name);
            }
            catch (Exception refused) when (SnmpAgentItems.Unbound(refused))
            {
                return new InvalidOperationException($"agent '{name}' could not be bound, so the change was taken back: {refused.Message}", refused);
            }
        }

        return null;
    }
}

/// <summary>An agent as the shell holds it: its words, and where it answers now.</summary>
internal static class SnmpAgentItems
{
    public static PSObject Of(FathomConfigCmdlet cmdlet, SnmpAgentOptions agent, string name)
    {
        PSObject item = FathomItems.Of(agent, "Fathom.SnmpAgent", cmdlet.Session, ("Name", name));
        // Bound as the config started it, or as the edit just bound it: the port a 0 took is what a target addresses.
        System.Net.IPEndPoint? endpoint = null;
        string? refused = null;
        // A Get never throws for an agent's bind: one that cannot bind is listed with why (beta PS-003).
        try { endpoint = cmdlet.Session.Agents.Create(name).EndPoint; }
        catch (Exception unbound) when (Unbound(unbound)) { refused = unbound.Message; }
        FathomItems.Say(item, "EndPoint", endpoint);
        FathomItems.Say(item, "Refused", refused);
        return item;
    }

    /// <summary>Whether binding an agent failed for a reason of the host's (its port, its files), not a defect.</summary>
    public static bool Unbound(Exception failure)
        => failure is InvalidOperationException or System.IO.IOException or FormatException or System.Net.Sockets.SocketException or UnauthorizedAccessException;
}

/// <summary>
/// <b>Put an agent in the config:</b> it serves from then on. What it serves is a recording, where it listens is
/// <c>-Bind</c>, and v3 is served to the config's users at <c>-SecurityLevel</c> and above.
/// </summary>
/// <example>
///   <code>Add-SnmpAgent lab-v3 -Bind 127.0.0.1:0 -Serves ./core-1.snmprec -EngineIdFile ./lab-v3.engine -SecurityLevel AuthPriv</code>
/// </example>
[Cmdlet(VerbsCommon.Add, "SnmpAgent")]
[OutputType(typeof(SnmpAgentOptions))]
public sealed class AddSnmpAgentCommand : SnmpAgentCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change an agent</b>: the words given, over what it said; it is bound again on them.</summary>
[Cmdlet(VerbsCommon.Set, "SnmpAgent")]
[OutputType(typeof(SnmpAgentOptions))]
public sealed class SetSnmpAgentCommand : SnmpAgentCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The agents the config serves</b>, and where each answers.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpAgent")]
[OutputType(typeof(SnmpAgentOptions))]
public sealed class GetSnmpAgentCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every agent when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig options = Session.Options;
        foreach (string name in Matching(options.Agents.Keys, Name)) WriteObject(SnmpAgentItems.Of(this, options.Agents[name], name));
    }
}

/// <summary><b>Take an agent out of the config</b>: its socket closes.</summary>
[Cmdlet(VerbsCommon.Remove, "SnmpAgent", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveSnmpAgentCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        if (!Present(configuration.Agents.ContainsKey(Name), "agent", Name)) return;
        if (ShouldProcess(Name, "Remove the agent and close its socket")) configuration.Agents.Remove(Name);
    }
}

// ── identify ────────────────────────────────────────────────────────────────────────────────────────

/// <summary><b>When the tree asks its devices what they are:</b> at start, on a period, that many hops out. A word not given keeps what the config says; <c>-Every $null</c> takes the period out.</summary>
[Cmdlet(VerbsCommon.Set, "SnmpIdentitySchedule")]
[OutputType(typeof(SnmpIdentifyOptions))]
public sealed class SetSnmpIdentityScheduleCommand : FathomConfigCmdlet
{
    /// <summary>How often to ask again.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Every { get; set; }

    /// <summary>How many cables out to follow: 1 to 16.</summary>
    [Parameter]
    [ValidateRange(1, 16)]
    public int? Hops { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        SnmpIdentifyOptions schedule = Written.Identify ??= new SnmpIdentifyOptions();
        if (MyInvocation.BoundParameters.ContainsKey(nameof(Every))) schedule.Every = Every;
        if (Hops is { } hops) schedule.Hops = hops;
        Result("Identify", now => now.Identify is { } held ? Item(held, "Fathom.SnmpIdentitySchedule") : null);
    }
}
