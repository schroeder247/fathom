// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.PowerShell;

/// <summary>What a device says it is, or what every device in the config says: <c>sysObjectID</c>, the enterprise, the modules it implements.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpIdentity", DefaultParameterSetName = "All")]
[OutputType(typeof(PSObject))]
public sealed class GetSnmpIdentityCommand : FathomCmdlet
{
    /// <summary>One device, by name in the config; every device when omitted — and the tree composes again with the answers.</summary>
    [Parameter(Position = 0, ParameterSetName = "One", ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("Name")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public string? Target { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        if (Target is { } name)
        {
            IFathomTargetNode? node;
            try { node = SnmpPaths.Target(fathom, name); }
            catch (InvalidOperationException shared)
            {
                WriteError(new ErrorRecord(shared, "AmbiguousTarget", ErrorCategory.InvalidArgument, name));
                return;
            }

            // Non-terminating, as in every read: the names piped after it are still identified.
            if (node is null)
            {
                WriteError(new ErrorRecord(new ItemNotFoundException($"'{name}' is not a target in the config"), "TargetNotFound", ErrorCategory.ObjectNotFound, name));
                return;
            }

            try
            {
                (SnmpDeviceIdentity who, SnmpHardware hardware) = SnmpProgress.Run(this, $"Identifying {name}", 1, (progress, stopping) =>
                {
                    progress.Report(new ProgressRecord(1, $"Identifying {name}", "reading sysObjectID, sysDescr, sysORTable and its hardware"));
                    return (node.IdentifyAsync(fathom.Mib, stopping).AsTask().GetAwaiter().GetResult(), node.HardwareAsync(stopping).AsTask().GetAwaiter().GetResult());
                });
                WriteObject(View(name, who, hardware));
            }
            catch (SnmpException failure)
            {
                // Non-terminating, as every read is: a piped list of names carries on past the one that is dark.
                WriteError(new ErrorRecord(failure, SnmpCmdletBase.ErrorId(failure), SnmpCmdletBase.Category(failure), name));
            }

            return;
        }

        int count = fathom.Environments.Targets.Count;
        string activity = $"Identifying {count:N0} targets";
        (SnmpTarget Target, SnmpHardware? Hardware)[] said = SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "reading each target's sysObjectID, sysDescr, sysORTable and hardware, side by side"));
            return IdentifiedAsync(fathom, stopping).GetAwaiter().GetResult();
        });
        this.WriteLog(fathom);                                                          // who answered and who did not, as the config logged it
        foreach ((SnmpTarget target, SnmpHardware? hardware) in said) WriteObject(View(target.Name, target.Identity, hardware));
    }

    // The tree composes again with who answered, and those are asked what is on their label.
    private static async Task<(SnmpTarget Target, SnmpHardware? Hardware)[]> IdentifiedAsync(FathomHost fathom, CancellationToken stopping)
    {
        await fathom.Environments.IdentifyAsync(stopping).ConfigureAwait(false);
        return await Task.WhenAll(fathom.Environments.Targets.Select(async node =>
        {
            if (node.Target.Identity is null) return (node.Target, null);
            try { return (node.Target, (SnmpHardware?)await node.HardwareAsync(stopping).ConfigureAwait(false)); }
            catch (SnmpException) { return (node.Target, null); }                           // it said who it is a moment ago: that stands
        })).ConfigureAwait(false);
    }

    internal static PSObject View(string target, SnmpDeviceIdentity? who, SnmpHardware? hardware = null)
    {
        var view = new PSObject();
        view.Properties.Add(new PSNoteProperty("Target", target));
        view.Properties.Add(new PSNoteProperty("Vendor", hardware?.Vendor ?? who?.Vendor));
        view.Properties.Add(new PSNoteProperty("Model", hardware?.Model ?? who?.Model));
        view.Properties.Add(new PSNoteProperty("Version", hardware?.Version));
        view.Properties.Add(new PSNoteProperty("Serial", hardware?.Serial));
        view.Properties.Add(new PSNoteProperty("Enterprise", who?.Enterprise));
        view.Properties.Add(new PSNoteProperty("Modules", who is null ? Array.Empty<string>() : who.Modules.ToArray()));
        view.Properties.Add(new PSNoteProperty("Description", who?.Description));
        view.Properties.Add(new PSNoteProperty("ObjectId", who?.ObjectId.ToString()));
        view.TypeNames.Insert(0, "Fathom.SnmpIdentityView");
        return SnmpShownText.Safe(view);
    }
}

/// <summary>
/// Find devices: follow the cables -- identify every device, and make each <c>lldp://</c> seed's neighbours and
/// the machines in each <c>arp://</c> seed's ARP table targets, that many
/// hops out -- or scan a network, asking every address its name.
/// </summary>
[Cmdlet(VerbsCommon.Find, "SnmpDevice", DefaultParameterSetName = "Hops")]
[OutputType(typeof(SnmpTarget), ParameterSetName = ["Hops"])]
[OutputType(typeof(SnmpFoundDevice), ParameterSetName = ["Network"])]
public sealed class FindSnmpDeviceCommand : FathomCmdlet
{
    /// <summary>How many hops out to follow: 1 to 16.</summary>
    [Parameter(Position = 0, ParameterSetName = "Hops")]
    [ValidateRange(1, 16)]
    public int Hops { get; set; } = 1;

    /// <summary>The networks to scan, asking every address (<c>10.0.0.0/24</c>), or addresses.</summary>
    [Parameter(Mandatory = true, ValueFromPipeline = true, ParameterSetName = "Network")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    public string[] Network { get; set; } = [];

    /// <summary>The community to ask with; <c>public</c> when not given.</summary>
    [Parameter(ParameterSetName = "Network")]
    [SecretTextTransformation(Blank = "public")]
    public string Community { get; set; } = "public";

    /// <summary>For SNMPv3: a user the config declares, to ask as.</summary>
    [Parameter(ParameterSetName = "Network")]
    [Alias("UserName")]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? User { get; set; }

    /// <summary>How long to wait for each address; 1 second when not given, since most of a network is empty.</summary>
    [Parameter(ParameterSetName = "Network")]
    [IntervalTransformation]
    public TimeSpan Timeout { get; set; } = SnmpSweep.DefaultTimeout;

    /// <summary>How many times an address that did not answer is asked again; 1 when not given.</summary>
    [Parameter(ParameterSetName = "Network")]
    [ValidateRange(0, 100)]
    public int Retries { get; set; } = 1;

    // Silent addresses are no error: nothing is known of them but that nobody answered.
    private void Sweep(FathomHost fathom)
    {
        UsmUser? user = null;
        if (User is { Length: > 0 } && !fathom.Services.GetRequiredService<IUsmUserStore>().GetUsers().TryGetValue(User, out user))
            throw FathomRefusals.Refused($"'{User}' is not a user the config declares; declare it with Add-SnmpUser", "UserNotDeclared", ErrorCategory.ObjectNotFound, User);
        List<SnmpTarget> asked = [];
        foreach (string word in Network)
        {
            try
            {
                asked.AddRange(SnmpSweep.Addresses(word, out _).Select(address => new SnmpTarget
                {
                    Name = address,
                    EndPoint = SnmpAddress.Parse(address),
                    Community = Community,
                    Timeout = Timeout,
                    Retries = Retries,
                    User = user,
                    Version = user is null ? SnmpVersion.V2c : SnmpVersion.V3,
                }));
            }
            catch (Exception refused) when (refused is FormatException or ArgumentOutOfRangeException)
            {
                WriteError(new ErrorRecord(refused, "NotANetwork", ErrorCategory.InvalidArgument, word));
            }
        }

        string activity = $"Asking {asked.Count:N0} addresses";
        foreach (SnmpFoundDevice device in SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "waiting for the devices to answer"));
            return SnmpSweep.SweepAsync(asked, fathom.Channels, cancellationToken: stopping).GetAwaiter().GetResult();
        }))
            WriteObject(device);
    }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        if (ParameterSetName == "Network")
        {
            Sweep(fathom);
            return;
        }

        HashSet<string> before = [.. fathom.Environments.Targets.Select(t => t.Name)];
        string activity = $"Exploring {Hops} hop(s) out from {before.Count:N0} targets";
        int hops = Hops;
        SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "reading the seeds' neighbours, then identifying what they reach"));
            fathom.Environments.ExploreAsync(hops, stopping).AsTask().GetAwaiter().GetResult();
            return hops;
        });
        this.WriteLog(fathom);
        foreach (SnmpTarget target in fathom.Environments.Targets.Select(node => node.Target))
            if (!before.Contains(target.Name)) WriteObject(target);
    }
}

/// <summary>
/// The data plane, live: every sample the plan's watches produce, until you stop it, filtered in the plane's
/// grammar — and what the config logs meanwhile on the shell's streams: a rule at Warning is a warning record.
/// </summary>
[Cmdlet(VerbsCommon.Watch, "SnmpValue", DefaultParameterSetName = Plane)]
[OutputType(typeof(SnmpVariableSample))]
public sealed class WatchSnmpValueCommand : FathomCmdlet
{
    private const string Plane = "Plane", Read = "Target";

    /// <summary>
    /// What to watch without a word of it in the config: a device it holds, a scope's path or a wildcard, or an address, which
    /// is read with <see cref="Community"/>.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = Read)]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public string Target { get; set; } = string.Empty;

    /// <summary>The objects to read from it, over and over: scalars, instances, columns or tables, by name or OID.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = Read)]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "A PowerShell parameter binds arrays.")]
    public string[] Object { get; set; } = [];

    /// <summary>How often: <c>5s</c>, <c>500ms</c>, <c>1m</c>; 5 seconds when not given.</summary>
    [Parameter(ParameterSetName = Read)]
    [IntervalTransformation]
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The community string, for an address given here; <c>public</c> when not given.</summary>
    [Parameter(ParameterSetName = Read)]
    [SecretTextTransformation(Blank = "public")]
    public string Community { get; set; } = "public";

    /// <summary>Which samples: <c>Object.Name == "ifOperStatus.1" &amp;&amp; Value == 2</c>.</summary>
    [Parameter(Position = 0, ParameterSetName = Plane)]
    [Parameter(ParameterSetName = Read)]
    [PredicateTransformation]
    public string? Where { get; set; }

    /// <summary>The config's watch to read, by name: what it lets through, rather than every sample pulled.</summary>
    [Parameter(ParameterSetName = Plane)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Watch { get; set; }

    /// <summary>Stop after this many samples; never when omitted.</summary>
    [Parameter]
    public int? First { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        if (ParameterSetName is Read)
        {
            Reading(fathom);
            return;
        }

        if (fathom.Plane is not { } plane) throw new PSInvalidOperationException("the config pulls nothing: give a level or target a variable (-Variables, or Variables: in the config) before watching its values");
        IAsyncEnumerable<SnmpVariableSample> watched = Watch is null ? plane : Watched(plane, Watch);
        IAsyncEnumerable<SnmpVariableSample> samples = string.IsNullOrWhiteSpace(Where) ? watched : Admitted(watched, Where);
        using FathomJudged judged = plane.Judging();
        SnmpPipelineStream.Write(this, fathom, samples.GetAsyncEnumerator(PipelineStopToken), First,
            "Watching the plane", "sample(s)", sample => $"{sample.Target}: {sample.Object.Name}", PipelineStopToken, judged.WaitAsync);
    }

    // A poll of its own, beside whatever the config's variables say, which nothing here starts.
    private void Reading(FathomHost fathom)
    {
        SnmpObjectReference[] objects = [.. Object.Select(name => Mib.Resolve(name))];
        var plan = new FathomPollPlan(objects, Interval) { IntervalFixed = true };
        FathomMonitor? monitor = null;
        ISnmpChannel? channel = null;
        try
        {
            IAsyncEnumerable<SnmpVariableSample> samples;
            if (SnmpPaths.Several(fathom, Target) is { } several)
            {
                if (several.Count == 0) throw FathomRefusals.Refused($"no target in the config matches '{Target}'", "TargetNotFound", ErrorCategory.ObjectNotFound, Target);
                samples = monitor = FathomMonitor.Merge(several.OfType<IFathomPollable>().Select(node => node.Watch(plan)));
            }
            else if (SnmpPaths.Target(fathom, Target) is IFathomPollable held)
            {
                samples = monitor = held.Watch(plan);
            }
            else
            {
                channel = fathom.Channels.Create(new SnmpTarget { Name = Target, EndPoint = SnmpCmdletBase.ParseAddress(Target), Community = Community });
                samples = channel.Watch(objects, Interval, PipelineStopToken);
            }

            if (!string.IsNullOrWhiteSpace(Where)) samples = Admitted(samples, Where);
            SnmpPipelineStream.Write(this, fathom, samples.GetAsyncEnumerator(PipelineStopToken), First,
                $"Watching {Target}", "sample(s)", sample => $"{sample.Target}: {sample.Object.Name}", PipelineStopToken);
        }
        finally
        {
            (monitor as IAsyncDisposable)?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            channel?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    // A name the config does not declare is the caller's argument, said with the names it does.
    private static IAsyncEnumerable<SnmpVariableSample> Watched(FathomDataPlane plane, string name)
    {
        try { return plane.Watch(name); }
        catch (KeyNotFoundException unknown) { throw FathomRefusals.Refused(unknown.Message, "WatchNotFound", ErrorCategory.ObjectNotFound, name, unknown); }
    }

    private static IAsyncEnumerable<SnmpVariableSample> Admitted(IAsyncEnumerable<SnmpVariableSample> samples, string where)
    {
        try { return samples.Where(where); }
        catch (ArgumentException wrong) { throw FathomRefusals.Refused(wrong.Message, "InvalidPredicate", ErrorCategory.InvalidArgument, where, wrong); }
    }
}

/// <summary>A scope path in the config: <c>acme</c>, <c>acme/hq</c>; the whole config for none.</summary>
internal static class SnmpPaths
{
    /// <summary>
    /// The target the config holds by that name or path (<c>core-1</c>, <c>globex/core-1</c>, <c>globex/hq/core-1</c>), or
    /// <see langword="null"/> when it holds none. A name two of them have says neither, and is refused naming where each
    /// is: the first would be another device's values, or another device's write.
    /// </summary>
    /// <exception cref="InvalidOperationException">Several targets have that name.</exception>
    public static IFathomTargetNode? Target(FathomHost fathom, string name)
    {
        FathomEnvironments root = fathom.Environments;
        if (root.TryGet(name, out IFathomTargetNode? only)) return only;
        if (root.Any(node => string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))) return root.Targets[name];
        string[] segments = name.Split('/');
        return segments.Length > 1 && root.TryGetValue(segments[0], out FathomEnvironment? environment) ? In(environment, segments.AsSpan(1..^1), segments[^1]) : null;
    }

    /// <summary>
    /// The targets a word names together: a scope's by its path (<c>acme</c>, <c>acme/hq</c>), every one for <c>*</c>, and
    /// with <c>*</c> or <c>?</c> in it the ones whose name matches, beneath the scopes whose names match the steps before it.
    /// <see langword="null"/> for a word that is one device's name, or no name of the config's at all.
    /// </summary>
    /// <param name="fathom">The config.</param>
    /// <param name="word">The word.</param>
    public static IReadOnlyList<IFathomTargetNode>? Several(FathomHost fathom, string word)
    {
        FathomEnvironments root = fathom.Environments;
        bool wild = word.AsSpan().ContainsAny('*', '?');                                   // not the shell's own test, which takes [::1] for a set
        if (word is "*") return [.. root.Targets];
        if (!wild && root.Any(node => string.Equals(node.Name, word, StringComparison.OrdinalIgnoreCase))) return null;
        string[] steps = word.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (steps.Length == 0) return null;
        IEnumerable<IFathomScope> at = [root];
        foreach (string step in steps[..^1]) at = at.SelectMany(scope => scope.Scopes.Where(each => Like(each.Name, step)));
        IFathomScope[] parents = [.. at];
        if (!wild) return parents.SelectMany(scope => scope.Scopes.Where(each => Like(each.Name, steps[^1]))).FirstOrDefault() is { } named ? [.. named.Targets] : null;
        return [.. parents.SelectMany(scope => scope.Targets.Where(node => Like(node.Name, steps[^1]))).Distinct()];

        static bool Like(string name, string pattern) => pattern.AsSpan().ContainsAny('*', '?')
            ? System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, name)
            : string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The target a row names with where it is: <c>Get-SnmpTarget</c>'s items say their environment and scope.</summary>
    /// <param name="fathom">The config.</param>
    /// <param name="name">The target's name.</param>
    /// <param name="environment">Its environment; a word the config has no environment by is the row's own, and says nothing here.</param>
    /// <param name="scope">Its scope's path under the environment.</param>
    public static IFathomTargetNode? Target(FathomHost fathom, string name, string? environment, string? scope)
        => environment is not null && fathom.Environments.TryGetValue(environment, out FathomEnvironment? at)
            ? In(at, scope?.Split('/', StringSplitOptions.RemoveEmptyEntries), name)
            : Target(fathom, name);

    private static IFathomTargetNode? In(FathomEnvironment environment, ReadOnlySpan<string> path, string name)
    {
        IFathomScope at = environment;
        foreach (string step in path)
        {
            if (!at.Scopes.TryGet(step, out IFathomScope? scope)) return null;
            at = scope;
        }

        return at.TryGet(name, out IFathomTargetNode? node) ? node
            : at.Any(each => string.Equals(each.Name, name, StringComparison.OrdinalIgnoreCase)) ? at.Targets[name]
            : null;
    }

    /// <summary>The scope.</summary>
    public static IFathomScope Scope(FathomHost fathom, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path is "*" or "/") return fathom.Environments;
        string[] segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (!fathom.Environments.TryGetValue(segments[0], out FathomEnvironment? environment))
            throw FathomRefusals.Refused($"'{segments[0]}' is not an environment in the config; it declares {string.Join(", ", fathom.Environments.Scopes.OfType<FathomEnvironment>().Select(e => e.Name))}", "ScopeNotFound", ErrorCategory.ObjectNotFound, path);
        IFathomScope at = environment;
        for (int i = 1; i < segments.Length; i++)
        {
            if (at.Scopes.TryGet(segments[i], out IFathomScope? scope)) at = scope;
            else if (at.TryGet(segments[i], out IFathomTargetNode? target)) at = target;
            else throw FathomRefusals.Refused($"'{path}': '{segments[i]}' is not a scope or a target under {string.Join('/', segments[..i])}", "ScopeNotFound", ErrorCategory.ObjectNotFound, path);
        }

        return at;
    }
}

/// <summary>
/// <b>What is in force at a device, and the level that put it there:</b> every variable it pulls and every policy
/// applied or armed there, each with where it was assigned — the answer to "why is this polled" and "why does this
/// read with these words".
/// </summary>
/// <example>
///   <code>Get-FathomAssignment -Target core-1</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "FathomAssignment")]
[OutputType(typeof(FathomInForce))]
public sealed class GetFathomAssignmentCommand : FathomCmdlet
{
    /// <summary>The devices, by name in the config; wildcards match; every device when omitted.</summary>
    [Parameter(Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("Name")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    [SupportsWildcards]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a PowerShell parameter: the shell binds a list of names to an array, as Get-Process -Name does")]
    public string[]? Target { get; set; }

    /// <summary>Only variables, or only policies.</summary>
    [Parameter]
    public FathomInForceKind? Kind { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        WildcardPattern[] patterns = [.. (Target ?? ["*"]).Select(name => WildcardPattern.Get(name, WildcardOptions.IgnoreCase))];
        bool any = false;
        foreach (IFathomTargetNode node in fathom.Environments.Targets.Where(node => patterns.Any(pattern => pattern.IsMatch(node.Name))).OrderBy(node => node.Name, StringComparer.Ordinal))
        {
            any = true;
            foreach (FathomInForce entry in node.InForce.Where(entry => Kind is null || entry.Kind == Kind))
            {
                var item = new PSObject(entry);
                item.Properties.Add(new PSNoteProperty("Target", node.Name));
                WriteObject(item);
            }
        }

        // A name with no wildcard that matches nothing is a mistake worth saying; a pattern that matches nothing is an answer.
        if (!any && Target is { } names && names.Any(name => !WildcardPattern.ContainsWildcardCharacters(name)))
            WriteError(new ErrorRecord(new ItemNotFoundException($"'{string.Join("', '", names)}' is not a target in the config"), "TargetNotFound", ErrorCategory.ObjectNotFound, names));
    }
}
