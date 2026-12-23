// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The session's root: one <see cref="FathomHost"/> per runspace.</b> A session has a config from the
/// moment it asks for one — an empty config, realised — and <c>Set-FathomConfig</c> replaces it. Keyed by
/// the runspace rather than a cmdlet's <c>SessionState</c> because that key reaches every site the module
/// has: an argument completer and a binding-time transform hold no session state, while the engine sets
/// <see cref="Runspace.DefaultRunspace"/> for all of them. Two runspaces — two hosted sessions, jobs,
/// <c>ForEach-Object -Parallel</c> — cannot see or dispose each other's config, and a closed runspace
/// releases its own.
/// </summary>
internal static class FathomHosts
{
    private static readonly ConditionalWeakTable<Runspace, FathomHost> Hosts = [];

    /// <summary>The runspace's config, realised from the empty config the first time it is asked for.</summary>
    public static FathomHost Current(Runspace? runspace)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        if (Hosts.TryGetValue(runspace, out FathomHost? fathom)) return fathom;

        fathom = Started(Read(DefaultPath()));
        Hosts.Add(runspace, fathom);
        Hook(runspace);
        return fathom;
    }

    /// <summary>
    /// The file a session starts from: <c>$env:FATHOM_CONFIG</c> when it is set, otherwise
    /// <c>fathom.yaml</c> (or <c>.yml</c>, <c>.json</c>) in the user's config folder
    /// (<see cref="FathomConfigFile.UserFolder"/>, the one the command line reads), when one is there.
    /// </summary>
    public static string? DefaultPath()
    {
        if (Environment.GetEnvironmentVariable("FATHOM_CONFIG") is { Length: > 0 } named) return named;
        return FathomConfigFile.InFolder(FathomConfigFile.UserFolder);
    }

    /// <summary>A new config, not yet started: from <paramref name="path"/>, followed as it is saved, or empty when there is none.</summary>
    public static FathomHost Read(string? path)
    {
        if (path is null) return FathomHost.From(new FathomConfig(), PowerShellLog.Compose);
        IConfigurationRoot read = FathomConfigFiles.Read(path, reloadOnChange: true);
        try
        {
            FathomHost fathom = FathomHost.From(read, PowerShellLog.Compose);
            Ending(fathom, ((IDisposable)read).Dispose);
            return fathom;
        }
        catch
        {
            (read as IDisposable)?.Dispose();
            throw;
        }
    }

    /// <summary>The config, started: what its config declares — the plane, the agents, the receivers — runs from here on.</summary>
    public static FathomHost Started(FathomHost fathom)
    {
        try
        {
            fathom.StartAsync().GetAwaiter().GetResult();
            return fathom;
        }
        catch
        {
            End(fathom);
            throw;
        }
    }

    /// <summary>
    /// Do this when the config ends, whoever ends it: this module, or a script's own <c>$config.Dispose()</c>. A file's
    /// config is followed by a watcher for each folder it reads, an inotify instance on Linux, until it is disposed,
    /// and a script that made config after config from files held one for every file it ever read.
    /// </summary>
    private static void Ending(FathomHost fathom, Action ended) => fathom.Services.GetRequiredService<FathomHostEnding>().Add(ended);

    /// <summary>End a config: its polls, its sockets, and the config it was read from.</summary>
    public static void End(FathomHost fathom) => fathom.DisposeAsync().AsTask().GetAwaiter().GetResult();

    // The runspaces whose closing ends their configs: hooked once each.
    private static readonly ConditionalWeakTable<Runspace, object> Hooked = [];

    private static void Hook(Runspace runspace)
    {
        if (Hooked.TryAdd(runspace, Hooked)) runspace.StateChanged += Release;
    }

    // The configs a runspace made beside its own (New-FathomConfig): ended with it, unless something ends them first.
    private static readonly ConditionalWeakTable<Runspace, List<FathomHost>> Beside = [];

    /// <summary>A config made in this runspace that is not its own: it ends when the runspace closes.</summary>
    public static void Track(Runspace? runspace, FathomHost fathom)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        List<FathomHost> beside = Beside.GetOrCreateValue(runspace);
        lock (beside) beside.Add(fathom);
        Ending(fathom, () => { lock (beside) beside.Remove(fathom); });
        Hook(runspace);
    }

    /// <summary>
    /// Make, start and set the runspace's config. One that listens where the present one does cannot start beside it, so then the
    /// present one closes its agents and receivers first, and opens them again if the new one still cannot start (beta PSA-007).
    /// </summary>
    public static FathomHost Replace(Runspace? runspace, Func<FathomHost> made)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        FathomHost next;
        try
        {
            next = Started(made());
        }
        catch (Exception held) when (InUse(held) && Hosts.TryGetValue(runspace, out _))
        {
            Hosts.TryGetValue(runspace, out FathomHost? present);
            IDisposable released = present!.ReleaseListeners();
            try
            {
                next = Started(made());
            }
            catch
            {
                released.Dispose();
                throw;
            }
        }

        Set(runspace, next);
        return next;
    }

    private static bool InUse(Exception? failure) => failure switch
    {
        null => false,
        System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse } => true,
        AggregateException several => several.InnerExceptions.Any(InUse),
        _ => InUse(failure.InnerException),
    };

    /// <summary>Make this the runspace's config; the previous one ends its polls first.</summary>
    public static void Set(Runspace? runspace, FathomHost fathom)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        if (Beside.TryGetValue(runspace, out List<FathomHost>? made)) lock (made) made.Remove(fathom);   // the runspace's own now
        if (Hosts.TryGetValue(runspace, out FathomHost? previous))
        {
            if (ReferenceEquals(previous, fathom)) return;
            Hosts.Remove(runspace);
            End(previous);                                                               // the old root ends its polls before the new one starts
        }

        Hook(runspace);
        Hosts.Add(runspace, fathom);
    }

    private static void Release(object? sender, RunspaceStateEventArgs e)
    {
        if (sender is not Runspace runspace || e.RunspaceStateInfo.State is not (RunspaceState.Closed or RunspaceState.Broken)) return;
        runspace.StateChanged -= Release;
        Hooked.Remove(runspace);
        if (Beside.TryGetValue(runspace, out List<FathomHost>? made))
        {
            Beside.Remove(runspace);
            FathomHost[] ending;
            lock (made) ending = [.. made];
            foreach (FathomHost other in ending) End(other);
        }

        if (!Hosts.TryGetValue(runspace, out FathomHost? fathom)) return;
        Hosts.Remove(runspace);
        End(fathom);
    }
}

/// <summary>
/// What ends with a config: a singleton of its container, which disposes what it made when the config is disposed.
/// </summary>
internal sealed class FathomHostEnding : IDisposable
{
    private readonly Stack<Action> _ended = [];

    public void Add(Action ended)
    {
        lock (_ended) _ended.Push(ended);
    }

    public void Dispose()
    {
        lock (_ended) while (_ended.TryPop(out Action? ended)) ended();
    }
}

/// <summary>
/// <b>A cmdlet that works in a config.</b> Every Fathom cmdlet takes <c>-Config</c>: the session's own when it is not
/// given, and any other — one <c>New-FathomConfig</c> made, or the one an item came from, bound by property name — when
/// it is. So a second config is used without being made the session's.
/// </summary>
public abstract class FathomCmdlet : PSCmdlet
{
    /// <summary>Only this module's cmdlets derive from it: a base open to other assemblies is an extension point nobody designed.</summary>
    private protected FathomCmdlet()
    {
    }

    /// <summary>The config to work in; the session's when not given.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public FathomHost? Config { get; set; }

    /// <summary>The config this invocation works in: the one given, or the session's.</summary>
    protected internal FathomHost Session => Config ?? FathomHosts.Current(Runspace.DefaultRunspace);

    /// <summary>The MIB the config resolves names against.</summary>
    protected internal SnmpMib Mib => Session.Mib;
}

/// <summary>
/// <b>Make a config the session's.</b> A file through <c>-Path</c>, read and followed as it is saved; or a config
/// through the pipeline, as <c>New-FathomConfig</c> makes one. It becomes the session's root, and the previous one ends
/// its polls first. What is in a config is written with the noun cmdlets (<c>Add-SnmpTarget</c>, <c>Set-FathomScope</c>…),
/// not here.
/// </summary>
/// <example>
///   <code>Set-FathomConfig -Path ./fathom.yaml</code>
/// </example>
[Cmdlet(VerbsCommon.Set, "FathomConfig", DefaultParameterSetName = "Config")]
[OutputType(typeof(FathomHost))]
public sealed class SetFathomConfigCommand : PSCmdlet
{
    /// <summary>The config file (<c>fathom.yaml</c>, JSON too) with a <c>Fathom</c> root.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "File", ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <summary>The config to make the session's, as <c>New-FathomConfig</c> made it.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Config", ValueFromPipeline = true)]
    public FathomHost Config { get; set; } = null!;

    /// <summary>Also write the config to the pipeline.</summary>
    [Parameter]
    public SwitchParameter PassThru { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom;
        if (ParameterSetName == "Config") FathomHosts.Set(Runspace.DefaultRunspace, fathom = Config);
        else
        {
            string path = GetUnresolvedProviderPathFromPSPath(Path);
            fathom = FathomHosts.Replace(Runspace.DefaultRunspace, () => FathomRefusals.Read(path, () => FathomHosts.Read(path)));
        }

        this.WriteLog(fathom);                                                          // what starting it said: a sink fed, a sink refused
        if (PassThru) WriteObject(fathom);
    }
}

/// <summary>
/// <b>The session's config, live — or what is in force in it, with where each value came from.</b> Without a switch, the
/// session's one config, realised: it reads by key path, and what it made (the tree, the plane, the MIB) is on it. With
/// <c>-Effective</c>, every key in force with the source that supplied it: the file, the environment, a key set in place, a
/// default. With <c>-Target</c>, one target's settled words, each with the level of the tree or the policy that settled it.
/// With <c>-AsHashtable</c>, what it says as a hashtable. Whichever is asked, what the config logged while no Fathom cmdlet
/// was running (rules that matched, audits, the <c>log</c> sink, polls that failed) is written to the streams.
/// </summary>
/// <example>
///   <code>Get-FathomConfig -Target core-1</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "FathomConfig", DefaultParameterSetName = "Config")]
[OutputType(typeof(FathomHost), ParameterSetName = ["Config"])]
[OutputType(typeof(FathomEffectiveValue), ParameterSetName = ["Effective"])]
[OutputType(typeof(FathomEffectiveSetting), ParameterSetName = ["Target"])]
[OutputType(typeof(System.Collections.Specialized.OrderedDictionary), ParameterSetName = ["Hashtable"])]
public sealed class GetFathomConfigCommand : FathomCmdlet
{
    /// <summary>
    /// The config as an ordered hashtable — the shape a person writes in the shell, so <c>ConvertTo-Json</c> and
    /// <c>ConvertFrom-Json -AsHashtable</c> carry it. Its secrets are <c>***</c> unless <c>-IncludeSecret</c>.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = "Hashtable")]
    public SwitchParameter AsHashtable { get; set; }

    /// <summary>With <c>-AsHashtable</c>, the credentials as they are, so the hashtable sets the same config again.</summary>
    [Parameter(ParameterSetName = "Hashtable")]
    public SwitchParameter IncludeSecret { get; set; }

    /// <summary>Every key in force, with the source that supplied it.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Effective")]
    [Parameter(ParameterSetName = "Target")]
    public SwitchParameter Effective { get; set; }

    /// <summary>One target's settled words, each with where it came from: a name in the config or its path.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Target")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public string Target { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        this.WriteLog(fathom);                                                           // what it logged since a Fathom cmdlet last reported
        // A followed file's bad save is not taken; the session is told here, where it looks at its config (M8).
        if (fathom.ConfigError is { } refused) WriteWarning($"The followed config's latest change was not taken; the last good config stays live: {refused.Message}");
        switch (ParameterSetName)
        {
            case "Target":
                try
                {
                    WriteObject(fathom.GetEffectiveSettings(Target), enumerateCollection: true);
                }
                catch (KeyNotFoundException unknown)
                {
                    WriteError(new ErrorRecord(unknown, "TargetNotDeclared", ErrorCategory.ObjectNotFound, Target));
                }

                break;
            case "Effective":
                WriteObject(fathom.GetEffectiveConfig(), enumerateCollection: true);
                break;
            case "Hashtable":
                WriteObject(FathomConfigFiles.Ordered(IncludeSecret
                    ? FathomConfig.ToDictionary(fathom.Options)
                    : FathomConfig.ToRedactedDictionary(fathom.Options)));
                break;
            default:
                WriteObject(fathom);
                break;
        }
    }
}

/// <summary>
/// <b>Is this file a config that would load?</b> Reads it and binds it as <c>Set-FathomConfig -Path</c> would, and starts
/// nothing: no poll, no socket, and the session's own config is left as it is. <see langword="true"/> when it holds;
/// <see langword="false"/>, with the reason on the error stream, when it does not.
/// </summary>
/// <example>
///   <code>if (Test-FathomConfig ./fathom.yaml) { Set-FathomConfig -Path ./fathom.yaml }</code>
/// </example>
[Cmdlet(VerbsDiagnostic.Test, "FathomConfig")]
[OutputType(typeof(bool))]
public sealed class TestFathomConfigCommand : PSCmdlet
{
    /// <summary>The file to check.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = GetUnresolvedProviderPathFromPSPath(Path);
        try
        {
            FathomHosts.End(FathomRefusals.Read(path, () =>
            {
                FathomHost read = FathomHosts.Read(path);
                try
                {
                    _ = read.Environments.Targets.Count;                                 // the tree composed, as fathom config validate does
                    // Known without starting it: a sink this session cannot make is what Set-FathomConfig would refuse.
                    if (read.GetUnregisteredSinks() is [string unregistered, ..]) throw new InvalidOperationException(unregistered);
                    return read;
                }
                catch
                {
                    FathomHosts.End(read);
                    throw;
                }
            }));
            WriteObject(true);
        }
        catch (RuntimeException refused)
        {
            WriteError(refused.ErrorRecord);
            WriteObject(false);
        }
    }
}

/// <summary>
/// <b>A config beside the session's.</b> Read from a file (<c>-Path</c>) and followed as it is saved, or empty; started,
/// so what it declares runs; and not the session's — give it to any cmdlet with <c>-Config</c>, or make it the session's
/// with <c>Set-FathomConfig</c>. A second lab, a test, a comparison side by side. It ends when the session does.
/// </summary>
/// <example>
///   <code>$test = New-FathomConfig ./test.yaml; Get-SnmpValue -Config $test -Target core-1 -Object sysName</code>
/// </example>
[Cmdlet(VerbsCommon.New, "FathomConfig")]
[OutputType(typeof(FathomHost))]
public sealed class NewFathomConfigCommand : PSCmdlet
{
    /// <summary>The file to read it from; an empty config when not given.</summary>
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string? Path { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string? path = Path is null ? null : GetUnresolvedProviderPathFromPSPath(Path);
        FathomHost fathom = FathomRefusals.Read(path, () => FathomHosts.Started(FathomHosts.Read(path)));
        FathomHosts.Track(Runspace.DefaultRunspace, fathom);                         // ended with the runspace, if nobody ends it first
        this.WriteLog(fathom);
        WriteObject(fathom);
    }
}

/// <summary>
/// <b>Write the config to its file.</b> Everything written in place goes into the file the config follows — or into
/// <c>-Path</c> — with its credentials; the config then reads the file again, so the file is the whole config
/// and nothing is left written over it.
/// </summary>
/// <example>
///   <code>Save-FathomConfig</code>
/// </example>
[Cmdlet(VerbsData.Save, "FathomConfig", SupportsShouldProcess = true)]
public sealed class SaveFathomConfigCommand : FathomCmdlet
{
    /// <summary>The file to write; the one the config follows when not given. Its extension chooses the format.</summary>
    [Parameter(Position = 0)]
    public string? Path { get; set; }

    /// <summary>
    /// Write over the followed file even when it has changed in a way the config did not take: what somebody else saved
    /// there is lost.
    /// </summary>
    [Parameter]
    public SwitchParameter Force { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        string? followed = fathom.Files.Count > 0 ? fathom.Files[0] : null; // the file named; later ones are layers over it
        string? path = Path is null ? followed : GetUnresolvedProviderPathFromPSPath(Path);
        if (path is null)
        {
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException("this config was not read from a file; give -Path to say where to write it"),
                "NoFile", ErrorCategory.InvalidOperation, fathom));
            return;
        }

        bool over = followed is not null && string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(followed), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (over && !Force && File.Exists(path) && Lost(fathom) is { } lost)
        {
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException($"'{path}' was changed by somebody else, and saving would lose that change: {lost}. Save to another -Path, or -Force to write over it"),
                "ConfigChanged", ErrorCategory.ResourceExists, path));
        }

        if (!ShouldProcess(path, "Write the config, credentials included")) return;
        // What the environment, a credentials directory or an overlay supplies is theirs: writing it here would move a secret
        // into the very file it was kept out of (beta PSX-003).
        FathomConfig saved = fathom.GetConfigToSave(out IReadOnlyList<FathomEffectiveValue> elsewhere);
        foreach (FathomEffectiveValue left in elsewhere) WriteVerbose($"{left.Key} is not written: it comes from {left.Source}");
        // The file it follows is read with them again. Another file is not, so what it lacks is said.
        if (!over && elsewhere.Count > 0)
            WriteWarning($"{elsewhere.Count} key(s) are not in '{path}', because another source supplies them: "
                + string.Join(", ", elsewhere.Take(3).Select(left => $"{left.Key} ({left.Source})")) + (elsewhere.Count > 3 ? $" and {elsewhere.Count - 3} more (-Verbose names each)" : "")
                + ". Export-FathomConfig -IncludeSecret writes everything in force");
        try
        {
            FathomConfigFiles.Write(saved, path, FathomConfigFiles.FormatOf(path), includeSecret: true);
        }
        catch (Exception refused) when (refused is ArgumentException or IOException or UnauthorizedAccessException or FormatException or NotSupportedException)
        {
            ThrowTerminatingError(new ErrorRecord(refused, "ConfigNotWritten", ErrorCategory.WriteError, path));
        }

        if (over) fathom.Reload();                                                      // the file is the whole config again
    }

    // What of the followed file a save would write over that the config never took; null when nothing. The file is read
    // again first, so a change to anything the session did not write is in the config, and in what is saved.
    private static string? Lost(FathomHost fathom)
    {
        try
        {
            IReadOnlyList<string> conflicts = fathom.GetConflicts();
            if (fathom.ConfigError is { } refused) return $"the file as it stands is not a config ({refused.Message})";
            return conflicts.Count == 0 ? null : $"{string.Join(", ", conflicts.Take(3))}{(conflicts.Count > 3 ? $" and {conflicts.Count - 3} more" : "")} changed there and here";
        }
        catch (Exception unread) when (unread is InvalidDataException or IOException or FormatException or UnauthorizedAccessException)
        {
            return $"the file as it stands cannot be read: {unread.Message}";
        }
    }
}
