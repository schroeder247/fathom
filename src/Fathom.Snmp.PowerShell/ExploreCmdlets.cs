// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Net;
using System.Net.NetworkInformation;
using Fathom.Mibs;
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

/// <summary>A device's ports (IF-MIB): up or down and since when, how fast, what has gone wrong on them and, watched a while, how busy they are.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpPort")]
[OutputType(typeof(SnmpInterface))]
public sealed class GetSnmpPortCommand : SnmpCmdletBase
{
    /// <summary>Only the ports that are down and should not be: enabled, with no link.</summary>
    [Parameter]
    public SwitchParameter Down { get; set; }

    /// <summary>Only the ports losing packets, to errors or discards: during -Over, or ever without it.</summary>
    [Parameter]
    public SwitchParameter Errors { get; set; }

    /// <summary>Only the ports at this percentage of their speed or more, in either direction; watches for five seconds unless -Over says.</summary>
    [Parameter]
    [ValidateRange(0, int.MaxValue)]
    public int? Busy { get; set; }

    /// <summary>Watch the counters this long, for the rates and the utilization.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Over { get; set; }

    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        ISnmpChannel device = Open();
        TimeSpan? over = Over ?? (Busy is null ? null : SnmpInterfaces.DefaultOver);
        CancellationToken stopping = StoppingToken;
        // Non-terminating, like every read: one dark switch in a piped list must not end the walk of the rest.
        if (!TryRun(async () => await device.InterfacesAsync(over, cancellationToken: stopping).ConfigureAwait(false), out IReadOnlyList<SnmpInterface>? ports)) return;
        foreach (SnmpInterface port in ports)
        {
            if ((Down && !port.IsDown) || (Errors && !port.HasErrors) || (Busy is { } least && !(port.Utilization >= least))) continue;
            WriteObject(SnmpShownText.Safe(new PSObject(port)));
        }
    }
}

/// <summary>Who is on each port of a device (LLDP), and how they are reached.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpNeighbor")]
[OutputType(typeof(SnmpNeighbor))]
public sealed class GetSnmpNeighborCommand : SnmpCmdletBase
{
    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        ISnmpChannel device = Open();                                                    // the device as its name says it is, with this call's words over it (beta PSB-007)
        // Non-terminating, like every read: one dark switch in a piped list must not end the walk of the rest.
        CancellationToken stopping = StoppingToken;
        if (!TryRun(async () => await device.NeighborsAsync(stopping).ConfigureAwait(false), out IReadOnlyList<SnmpNeighbor>? neighbors)) return;
        foreach (SnmpNeighbor neighbor in neighbors) WriteObject(SnmpShownText.Safe(new PSObject(neighbor)));
    }
}

/// <summary>The cables between the devices of a scope: every device's neighbours joined to the scope's own devices.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpLink")]
[OutputType(typeof(SnmpLink))]
public sealed class GetSnmpLinkCommand : FathomCmdlet
{
    /// <summary>The scope: an environment, or a path <c>acme/hq</c>; the whole config when omitted.</summary>
    [Parameter(Position = 0)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Scope { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        IFathomScope at = SnmpPaths.Scope(fathom, Scope);
        string activity = $"Reading LLDP neighbours of {at.Targets.Count:N0} targets";
        IReadOnlyList<SnmpLink> links = SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "walking lldpRemTable on each target, side by side"));
            return at.LinksAsync(stopping).AsTask().GetAwaiter().GetResult();
        });
        foreach (SnmpLink link in links) WriteObject(link);
    }
}

/// <summary>A device's neighbour cache (IP-MIB <c>ipNetToPhysicalTable</c>, or the older <c>ipNetToMediaTable</c>): which address is at which MAC, on which interface.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpArpEntry")]
[OutputType(typeof(PSObject))]
public sealed class GetSnmpArpEntryCommand : SnmpCmdletBase
{
    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        ISnmpChannel device = Open();                                                    // the device as its name says it is, with this call's words over it (beta PSB-007)
        string named = Device.Name;
        CancellationToken stopping = StoppingToken;
        if (!TryRun(() => Task.FromResult(SnmpArp.Entries(device, named, stopping)), out IReadOnlyList<PSObject>? entries)) return;
        foreach (PSObject entry in entries) WriteObject(entry);
    }
}

/// <summary>The neighbour cache as objects: shared by the cmdlet and the drive's <c>arp</c> folder.</summary>
internal static class SnmpArp
{
    /// <summary>
    /// The device's neighbour cache, one object per entry, each naming the device it came from: several devices piped
    /// in (<c>'core-1', 'core-2' | Get-SnmpArpEntry</c>) are one list, and an entry without its device says nothing.
    /// </summary>
    /// <remarks>
    /// RFC 4293 deprecated <c>ipNetToMediaTable</c> for <c>ipNetToPhysicalTable</c>, which adds IPv6; a device that never
    /// followed answers only the older one, so it is read when the newer one holds nothing.
    /// </remarks>
    /// <param name="device">What to read.</param>
    /// <param name="target">The device's name, for each entry's <c>Target</c>.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    public static IReadOnlyList<PSObject> Entries(ISnmpQueryable device, string target, CancellationToken cancellationToken)
    {
        // INDEX { ipNetToPhysicalIfIndex, ipNetToPhysicalNetAddressType, ipNetToPhysicalNetAddress }: each row's key,
        // typed; the address is its octets, written as its type says (10.0.0.1, fe80::1%4).
        PSObject[] entries = [.. device.GetAsync(IpMib.IpNetToPhysicalTable, cancellationToken).AsTask().GetAwaiter().GetResult()
            .Select(row => Entry(target, row.Key.Item1, row.Key.Item3.ToString(), row.Value.IpNetToPhysicalPhysAddress, row.Value.IpNetToPhysicalType.ToString(), row.Value.IpNetToPhysicalState.ToString()))];
        return entries.Length > 0 ? entries
            : [.. device.GetAsync(IpMib.IpNetToMediaTable, cancellationToken).AsTask().GetAwaiter().GetResult()
                .Select(row => Entry(target, row.Key.Item1, row.Key.Item2.ToString(), row.Value.IpNetToMediaPhysAddress, row.Value.IpNetToMediaType.ToString(), state: null))];
    }

    private static PSObject Entry(string target, int ifIndex, string address, PhysicalAddress? physical, string? type, string? state)
    {
        var entry = new PSObject();
        entry.Properties.Add(new PSNoteProperty("Target", target));
        entry.Properties.Add(new PSNoteProperty("Interface", ifIndex));
        entry.Properties.Add(new PSNoteProperty("Address", address));
        entry.Properties.Add(new PSNoteProperty("PhysicalAddress", physical?.ToString()));
        entry.Properties.Add(new PSNoteProperty("Type", type));
        entry.Properties.Add(new PSNoteProperty("State", state));
        entry.TypeNames.Insert(0, "Fathom.SnmpArpEntry");
        return entry;
    }
}

/// <summary>Which switch and port a machine is on, by its MAC or IP address: ARP tables, then every switch's bridge table, and the port that is not on the way to another switch.</summary>
[Cmdlet(VerbsCommon.Find, "SnmpMachine")]
[OutputType(typeof(SnmpMachine))]
public sealed class FindSnmpMachineCommand : FathomCmdlet
{
    /// <summary>The machine's MAC address, however it is written, or its IP address.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("Mac", "PhysicalAddress", "IPAddress")]
    public string Address { get; set; } = string.Empty;

    /// <summary>The devices to ask: an environment, or a path <c>acme/hq</c>; the whole config when omitted.</summary>
    [Parameter(Position = 1)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Scope { get; set; }

    /// <summary>The ports on the way to it too; <c>IsHere</c> says which one it is on.</summary>
    [Parameter]
    public SwitchParameter Path { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        if (!SnmpMachines.TryParse(Address, out _, out IPAddress? address))
        {
            WriteError(new ErrorRecord(new FormatException($"'{Address}' is neither a MAC address nor an IP address"), "NotAMachine", ErrorCategory.InvalidArgument, Address));
            return;
        }

        FathomHost fathom = Session;
        IFathomScope at = SnmpPaths.Scope(fathom, Scope);
        string activity = $"Looking for {Address} on {at.Targets.Count:N0} targets";
        SnmpMachineSearch found = SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "asking each target's ARP and bridge tables, side by side"));
            return at.LocateAsync(Address, fathom.Channels, stopping).AsTask().GetAwaiter().GetResult();
        });
        foreach ((string target, SnmpException failure) in found.Failures) WriteWarning($"{target} could not be asked, and the machine may be behind it: {SnmpText.Escape(failure.Message)}");
        foreach (SnmpMachine seen in found.Seen.Where(seen => Path || seen.IsHere)) WriteObject(SnmpShownText.Safe(new PSObject(seen)));
        if (found.Seen.Count == 0)
            WriteError(new ErrorRecord(new ItemNotFoundException(found.Known.Count > 0
                ? $"{found.Known.First().Value} has '{SnmpMachine.Written(found.Known.First().Key)}' for '{Address}', but no switch here has that on a port"
                : $"'{Address}' is in no {(address is null ? "bridge" : "ARP")} table here"), "MachineNotFound", ErrorCategory.ObjectNotFound, Address));
    }
}

/// <summary>
/// Find devices: follow the cables -- identify every device, and make each <c>lldp://</c> seed's neighbours targets, that many
/// hops out -- or scan a network, asking every address its name.
/// </summary>
[Cmdlet(VerbsCommon.Find, "SnmpDevice", DefaultParameterSetName = "Hops")]
[OutputType(typeof(SnmpTarget), ParameterSetName = ["Hops"])]
[OutputType(typeof(SnmpFoundDevice), ParameterSetName = ["Network"])]
public sealed class FindSnmpDeviceCommand : FathomCmdlet
{
    /// <summary>How many cables out to follow: 1 to 16.</summary>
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
            progress.Report(new ProgressRecord(1, activity, "reading LLDP neighbours, then identifying what they reach"));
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
