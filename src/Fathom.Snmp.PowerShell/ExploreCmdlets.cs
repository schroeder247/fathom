// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>What a device says it is, or what every device in the context says: <c>sysObjectID</c>, the enterprise, the modules it implements.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpIdentity", DefaultParameterSetName = "All")]
[OutputType(typeof(PSObject))]
public sealed class GetSnmpIdentityCommand : PSCmdlet
{
    /// <summary>One device, by name in the context; every device when omitted — and the tree composes again with the answers.</summary>
    [Parameter(Position = 0, ParameterSetName = "One", ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("Name")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public string? Target { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = FathomContexts.Current(Runspace.DefaultRunspace);
        if (Target is { } name)
        {
            if (!context.Environments.TryGet(name, out IFathomTargetNode? node)) throw new PSArgumentException($"'{name}' is not a target in the context");
            try
            {
                SnmpDeviceIdentity who = SnmpProgress.Run(this, $"Identifying {name}", 1, (progress, stopping) =>
                {
                    progress.Report(new ProgressRecord(1, $"Identifying {name}", "reading sysObjectID, sysDescr and sysORTable"));
                    return node.IdentifyAsync(context.Mib, stopping).AsTask().GetAwaiter().GetResult();
                });
                WriteObject(View(name, who));
            }
            catch (SnmpException failure)
            {
                // Non-terminating, as every read is: a piped list of names carries on past the one that is dark.
                WriteError(new ErrorRecord(failure, SnmpCmdletBase.ErrorId(failure), SnmpCmdletBase.Category(failure), name));
            }

            return;
        }

        int count = context.Environments.Targets.Count;
        string activity = $"Identifying {count:N0} targets";
        SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "reading each target's sysObjectID, sysDescr and sysORTable, side by side"));
            context.Environments.IdentifyAsync(stopping).AsTask().GetAwaiter().GetResult();
            return count;
        });
        this.WriteLog(context);                                                          // who answered and who did not, as the context logged it
        foreach (SnmpTarget target in context.Environments.Targets.Select(node => node.Target))
            WriteObject(View(target.Name, target.Identity));
    }

    internal static PSObject View(string target, SnmpDeviceIdentity? who)
    {
        var view = new PSObject();
        view.Properties.Add(new PSNoteProperty("Target", target));
        view.Properties.Add(new PSNoteProperty("Model", who?.Model));
        view.Properties.Add(new PSNoteProperty("Vendor", who?.Vendor));
        view.Properties.Add(new PSNoteProperty("Enterprise", who?.Enterprise));
        view.Properties.Add(new PSNoteProperty("Modules", who is null ? Array.Empty<string>() : who.Modules.ToArray()));
        view.Properties.Add(new PSNoteProperty("Description", who?.Description));
        view.Properties.Add(new PSNoteProperty("ObjectId", who?.ObjectId.ToString()));
        view.TypeNames.Insert(0, "Fathom.SnmpIdentityView");
        return view;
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
        object target = Target is PSObject wrapped ? wrapped.BaseObject : Target;
        ISnmpQueryable device = target is string name && Context.Environments.TryGet(name, out IFathomTargetNode? node) ? node : Open();
        // Non-terminating, like every read: one dark switch in a piped list must not end the walk of the rest.
        CancellationToken stopping = StoppingToken;
        if (!TryRun(async () => await device.NeighborsAsync(stopping).ConfigureAwait(false), out IReadOnlyList<SnmpNeighbor>? neighbors)) return;
        foreach (SnmpNeighbor neighbor in neighbors) WriteObject(neighbor);
    }
}

/// <summary>The cables between the devices of a scope: every device's neighbours joined to the scope's own devices.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpLink")]
[OutputType(typeof(SnmpLink))]
public sealed class GetSnmpLinkCommand : PSCmdlet
{
    /// <summary>The scope: an environment, or a path <c>acme/hq</c>; the whole context when omitted.</summary>
    [Parameter(Position = 0)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Scope { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = FathomContexts.Current(Runspace.DefaultRunspace);
        IFathomScope at = SnmpPaths.Scope(context, Scope);
        string activity = $"Reading LLDP neighbours of {at.Targets.Count:N0} targets";
        IReadOnlyList<SnmpLink> links = SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "walking lldpRemTable on each target, side by side"));
            return at.LinksAsync(stopping).AsTask().GetAwaiter().GetResult();
        });
        foreach (SnmpLink link in links) WriteObject(link);
    }
}

/// <summary>A device's neighbour cache (IP-MIB <c>ipNetToPhysicalTable</c>): which address is at which MAC, on which interface.</summary>
[Cmdlet(VerbsCommon.Get, "SnmpArpEntry")]
[OutputType(typeof(PSObject))]
public sealed class GetSnmpArpEntryCommand : SnmpCmdletBase
{
    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        object target = Target is PSObject wrapped ? wrapped.BaseObject : Target;
        ISnmpQueryable device = target is string name && Context.Environments.TryGet(name, out IFathomTargetNode? node) ? node : Open();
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
    /// <param name="device">What to read.</param>
    /// <param name="target">The device's name, for each entry's <c>Target</c>.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    public static IReadOnlyList<PSObject> Entries(ISnmpQueryable device, string target, CancellationToken cancellationToken)
    {
        List<PSObject> entries = [];
        foreach (IpMib.IpNetToPhysicalEntry row in device.TableAsync(IpMib.IpNetToPhysicalTable, cancellationToken).AsTask().GetAwaiter().GetResult().Values)
        {
            // INDEX { ipNetToPhysicalIfIndex, ipNetToPhysicalNetAddressType, ipNetToPhysicalNetAddress }: the
            // address is length-prefixed in the arcs, its family in the type before it.
            if (row.Index.Length < 3) continue;
            uint ifIndex = row.Index[0], family = row.Index[1], length = row.Index[2];
            if (row.Index.Length < 3 + length) continue;
            byte[] bytes = new byte[length];
            for (int i = 0; i < length; i++) bytes[i] = (byte)row.Index[3 + i];
            var entry = new PSObject();
            entry.Properties.Add(new PSNoteProperty("Target", target));
            entry.Properties.Add(new PSNoteProperty("Interface", (int)ifIndex));
            entry.Properties.Add(new PSNoteProperty("Address", family is 1 && length is 4 || family is 2 && length is 16 ? new System.Net.IPAddress(bytes).ToString() : Convert.ToHexString(bytes)));
            entry.Properties.Add(new PSNoteProperty("PhysicalAddress", row.IpNetToPhysicalPhysAddress?.ToString()));
            entry.Properties.Add(new PSNoteProperty("Type", row.IpNetToPhysicalType.ToString()));
            entry.Properties.Add(new PSNoteProperty("State", row.IpNetToPhysicalState.ToString()));
            entry.TypeNames.Insert(0, "Fathom.SnmpArpEntry");
            entries.Add(entry);
        }

        return entries;
    }
}

/// <summary>Follow the cables: identify every device, and make each <c>lldp://</c> seed's neighbours targets, that many hops out.</summary>
[Cmdlet(VerbsCommon.Find, "SnmpDevice")]
[OutputType(typeof(SnmpTarget))]
public sealed class FindSnmpDeviceCommand : PSCmdlet
{
    /// <summary>How many cables out to follow: 1 to 16.</summary>
    [Parameter(Position = 0)]
    [ValidateRange(1, 16)]
    public int Hops { get; set; } = 1;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = FathomContexts.Current(Runspace.DefaultRunspace);
        HashSet<string> before = [.. context.Environments.Targets.Select(t => t.Name)];
        string activity = $"Exploring {Hops} hop(s) out from {before.Count:N0} targets";
        int hops = Hops;
        SnmpProgress.Run(this, activity, 1, (progress, stopping) =>
        {
            progress.Report(new ProgressRecord(1, activity, "reading LLDP neighbours, then identifying what they reach"));
            context.Environments.ExploreAsync(hops, stopping).AsTask().GetAwaiter().GetResult();
            return hops;
        });
        this.WriteLog(context);
        foreach (SnmpTarget target in context.Environments.Targets.Select(node => node.Target))
            if (!before.Contains(target.Name)) WriteObject(target);
    }
}

/// <summary>
/// The data plane, live: every sample the plan's watches produce, until you stop it, filtered in the plane's
/// grammar — and what the context logs meanwhile on the shell's streams: a rule at Warning is a warning record.
/// </summary>
[Cmdlet(VerbsCommon.Watch, "SnmpValue")]
[OutputType(typeof(SnmpVariableSample))]
public sealed class WatchSnmpValueCommand : PSCmdlet
{
    /// <summary>Which samples: <c>Object.Name == "ifOperStatus.1" &amp;&amp; Value.ToInt64() == 2</c>.</summary>
    [Parameter(Position = 0)]
    public string? Where { get; set; }

    /// <summary>Stop after this many samples; never when omitted.</summary>
    [Parameter]
    public int? First { get; set; }


    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = FathomContexts.Current(Runspace.DefaultRunspace);
        if (context.Plane is not { } plane) throw new PSInvalidOperationException("the context watches nothing: give it a watch (Add-FathomWatch, or Watches: in the configuration) before watching its values");
        IAsyncEnumerable<SnmpVariableSample> samples = string.IsNullOrWhiteSpace(Where) ? plane : plane.Where(Where);
        IAsyncEnumerator<SnmpVariableSample> reading = samples.GetAsyncEnumerator(PipelineStopToken);
        PowerShellLoggerProvider? log = PowerShellLog.Of(context);
        Task<bool>? logged = null;
        int written = 0;
        long since = TimeProvider.System.GetTimestamp();
        try
        {
            while (true)
            {
                // The rules fire where the samples are watched: while the next sample is awaited, what the
                // context logs goes out as it arrives -- a stream is writable only from this thread, so the
                // wait is on both. One wait on the log is kept across samples, never one per sample.
                Task<bool> next = reading.MoveNextAsync().AsTask();
                while (log is not null)
                {
                    logged ??= log.Records.WaitToReadAsync(PipelineStopToken).AsTask();
                    if (Task.WhenAny(next, logged).GetAwaiter().GetResult() == next) break;
                    if (!logged.IsCompletedSuccessfully || !logged.Result) log = null;    // stopped, or the context ended: nothing more to wait for
                    logged = null;
                    this.WriteLog(context);
                }

                if (!next.GetAwaiter().GetResult()) break;
                this.WriteLog(context);
                WriteObject(reading.Current);
                ++written;
                // A watch has no end to measure against, so its bar is a count: how many samples, and the last.
                if (TimeProvider.System.GetElapsedTime(since) > TimeSpan.FromMilliseconds(250) || written == 1)
                {
                    since = TimeProvider.System.GetTimestamp();
                    WriteProgress(new ProgressRecord(1, "Watching the plane", $"{written:N0} sample(s), last {reading.Current.Target}: {reading.Current.Object.Name}")
                    {
                        PercentComplete = First is { } of ? (int)Math.Min(100, written * 100L / of) : -1,
                    });
                }

                if (First is { } limit && written >= limit) break;
            }
        }
        catch (OperationCanceledException) { /* stopped */ }
        finally
        {
            if (written > 0) WriteProgress(new ProgressRecord(1, "Watching the plane", $"{written:N0} sample(s)") { RecordType = ProgressRecordType.Completed });
            reading.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        this.WriteLog(context);
    }


}

/// <summary>A scope path in the context: <c>acme</c>, <c>acme/hq</c>; the whole context for none.</summary>
internal static class SnmpPaths
{
    /// <summary>The scope.</summary>
    public static IFathomScope Scope(FathomContext context, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path is "*" or "/") return context.Environments;
        string[] segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (!context.Environments.TryGetValue(segments[0], out FathomEnvironment? environment))
            throw new PSArgumentException($"'{segments[0]}' is not an environment in the context; it declares {string.Join(", ", context.Environments.Scopes.OfType<FathomEnvironment>().Select(e => e.Name))}");
        IFathomScope at = environment;
        for (int i = 1; i < segments.Length; i++)
        {
            if (at.Scopes.TryGet(segments[i], out IFathomScope? scope)) at = scope;
            else if (at.TryGet(segments[i], out IFathomTargetNode? target)) at = target;
            else throw new PSArgumentException($"'{path}': '{segments[i]}' is not a scope or a target under {string.Join('/', segments[..i])}");
        }

        return at;
    }
}
