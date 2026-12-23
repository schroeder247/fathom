// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The session's root: one <see cref="FathomContext"/> per runspace.</b> A session has a context from the
/// moment it asks for one — an empty configuration, realised — and <c>Set-FathomContext</c> replaces it. Keyed by
/// the runspace rather than a cmdlet's <c>SessionState</c> because that key reaches every site the module
/// has: an argument completer and a binding-time transform hold no session state, while the engine sets
/// <see cref="Runspace.DefaultRunspace"/> for all of them. Two runspaces — two hosted sessions, jobs,
/// <c>ForEach-Object -Parallel</c> — cannot see or dispose each other's context, and a closed runspace
/// releases its own.
/// </summary>
internal static class FathomContexts
{
    private static readonly ConditionalWeakTable<Runspace, FathomContext> Contexts = [];

    /// <summary>The runspace's context, realised from the empty configuration the first time it is asked for.</summary>
    public static FathomContext Current(Runspace? runspace)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        if (Contexts.TryGetValue(runspace, out FathomContext? context)) return context;

        context = Started(Read(DefaultPath()));
        Contexts.Add(runspace, context);
        Hook(runspace);
        return context;
    }

    private static readonly string[] DefaultNames = ["fathom.yaml", "fathom.yml", "fathom.json"];

    /// <summary>
    /// The file a session starts from: <c>$env:FATHOM_CONFIG</c> when it is set, otherwise
    /// <c>fathom.yaml</c> (or <c>.yml</c>, <c>.json</c>) in the user's configuration folder — <c>~/.config/fathom</c> on
    /// Linux and macOS, <c>%APPDATA%\Fathom</c> on Windows — when one is there.
    /// </summary>
    public static string? DefaultPath()
    {
        if (Environment.GetEnvironmentVariable("FATHOM_CONFIG") is { Length: > 0 } named) return named;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), OperatingSystem.IsWindows() ? "Fathom" : "fathom");
        return DefaultNames.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>A new context, not yet started: from <paramref name="path"/>, followed as it is saved, or empty when there is none.</summary>
    public static FathomContext Read(string? path)
    {
        if (path is null) return FathomContext.From(new FathomConfiguration(), PowerShellLog.Compose);
        IConfigurationRoot read = FathomConfigurationFiles.Read(path, reloadOnChange: true);
        try
        {
            FathomContext context = FathomContext.From(read, PowerShellLog.Compose);
            Ending(context, ((IDisposable)read).Dispose);
            return context;
        }
        catch
        {
            (read as IDisposable)?.Dispose();
            throw;
        }
    }

    /// <summary>The context, started: what its configuration declares — the plane, the agents, the receivers — runs from here on.</summary>
    public static FathomContext Started(FathomContext context)
    {
        try
        {
            context.StartAsync().GetAwaiter().GetResult();
            return context;
        }
        catch
        {
            End(context);
            throw;
        }
    }

    /// <summary>
    /// Do this when the context ends, whoever ends it: this module, or a script's own <c>$ctx.Dispose()</c>. A file's
    /// configuration is followed by a watcher for each folder it reads, an inotify instance on Linux, until it is disposed,
    /// and a script that made context after context from files held one for every file it ever read.
    /// </summary>
    private static void Ending(FathomContext context, Action ended) => context.Services.GetRequiredService<FathomContextEnding>().Add(ended);

    /// <summary>End a context: its polls, its sockets, and the configuration it was read from.</summary>
    public static void End(FathomContext context) => context.DisposeAsync().AsTask().GetAwaiter().GetResult();

    // The runspaces whose closing ends their contexts: hooked once each.
    private static readonly ConditionalWeakTable<Runspace, object> Hooked = [];

    private static void Hook(Runspace runspace)
    {
        if (Hooked.TryAdd(runspace, Hooked)) runspace.StateChanged += Release;
    }

    // The contexts a runspace made beside its own (New-FathomContext): ended with it, unless something ends them first.
    private static readonly ConditionalWeakTable<Runspace, List<FathomContext>> Beside = [];

    /// <summary>A context made in this runspace that is not its own: it ends when the runspace closes.</summary>
    public static void Track(Runspace? runspace, FathomContext context)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        List<FathomContext> beside = Beside.GetOrCreateValue(runspace);
        lock (beside) beside.Add(context);
        Ending(context, () => { lock (beside) beside.Remove(context); });
        Hook(runspace);
    }

    /// <summary>
    /// Make, start and set the runspace's context. One that listens where the present one does cannot start beside it, so then the
    /// present one closes its agents and receivers first, and opens them again if the new one still cannot start (beta PSA-007).
    /// </summary>
    public static FathomContext Replace(Runspace? runspace, Func<FathomContext> made)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        FathomContext next;
        try
        {
            next = Started(made());
        }
        catch (Exception held) when (InUse(held) && Contexts.TryGetValue(runspace, out _))
        {
            Contexts.TryGetValue(runspace, out FathomContext? present);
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

    /// <summary>Make this the runspace's context; the previous one ends its polls first.</summary>
    public static void Set(Runspace? runspace, FathomContext context)
    {
        ArgumentNullException.ThrowIfNull(runspace, nameof(runspace));
        if (Beside.TryGetValue(runspace, out List<FathomContext>? made)) lock (made) made.Remove(context);   // the runspace's own now
        if (Contexts.TryGetValue(runspace, out FathomContext? previous))
        {
            if (ReferenceEquals(previous, context)) return;
            Contexts.Remove(runspace);
            End(previous);                                                               // the old root ends its polls before the new one starts
        }

        Hook(runspace);
        Contexts.Add(runspace, context);
    }

    private static void Release(object? sender, RunspaceStateEventArgs e)
    {
        if (sender is not Runspace runspace || e.RunspaceStateInfo.State is not (RunspaceState.Closed or RunspaceState.Broken)) return;
        runspace.StateChanged -= Release;
        Hooked.Remove(runspace);
        if (Beside.TryGetValue(runspace, out List<FathomContext>? made))
        {
            Beside.Remove(runspace);
            FathomContext[] ending;
            lock (made) ending = [.. made];
            foreach (FathomContext other in ending) End(other);
        }

        if (!Contexts.TryGetValue(runspace, out FathomContext? context)) return;
        Contexts.Remove(runspace);
        End(context);
    }
}

/// <summary>
/// What ends with a context: a singleton of its container, which disposes what it made when the context is disposed.
/// </summary>
internal sealed class FathomContextEnding : IDisposable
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
/// <b>A cmdlet that works in a context.</b> Every Fathom cmdlet takes <c>-Context</c>: the session's own when it is not
/// given, and any other — one <c>New-FathomContext</c> made, or the one an item came from, bound by property name — when
/// it is. So a second context is used without being made the session's.
/// </summary>
public abstract class FathomCmdlet : PSCmdlet
{
    /// <summary>Only this module's cmdlets derive from it: a base open to other assemblies is an extension point nobody designed.</summary>
    private protected FathomCmdlet()
    {
    }

    /// <summary>The context to work in; the session's when not given.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public FathomContext? Context { get; set; }

    /// <summary>The context this invocation works in: the one given, or the session's.</summary>
    protected internal FathomContext Session => Context ?? FathomContexts.Current(Runspace.DefaultRunspace);

    /// <summary>The MIB the context resolves names against.</summary>
    protected internal SnmpMib Mib => Session.Mib;
}

/// <summary>
/// <b>Make a context the session's.</b> A file through <c>-Path</c>, read and followed as it is saved; or a context
/// through the pipeline, as <c>New-FathomContext</c> makes one. It becomes the session's root, and the previous one ends
/// its polls first. What is in a context is written with the noun cmdlets (<c>Add-SnmpTarget</c>, <c>Set-FathomScope</c>…),
/// not here.
/// </summary>
/// <example>
///   <code>Set-FathomContext -Path ./fathom.yaml</code>
/// </example>
[Cmdlet(VerbsCommon.Set, "FathomContext", DefaultParameterSetName = "Context")]
[OutputType(typeof(FathomContext))]
public sealed class SetFathomContextCommand : PSCmdlet
{
    /// <summary>The configuration file (<c>fathom.yaml</c>, JSON too) with a <c>Fathom</c> root.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "File", ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <summary>The context to make the session's, as <c>New-FathomContext</c> made it.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Context", ValueFromPipeline = true)]
    public FathomContext Context { get; set; } = null!;

    /// <summary>Also write the context to the pipeline.</summary>
    [Parameter]
    public SwitchParameter PassThru { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context;
        if (ParameterSetName == "Context") FathomContexts.Set(Runspace.DefaultRunspace, context = Context);
        else
        {
            string path = GetUnresolvedProviderPathFromPSPath(Path);
            context = FathomContexts.Replace(Runspace.DefaultRunspace, () => FathomRefusals.Read(path, () => FathomContexts.Read(path)));
        }

        this.WriteLog(context);                                                          // what starting it said: a sink fed, a sink refused
        if (PassThru) WriteObject(context);
    }
}

/// <summary>
/// The session's root context — the empty configuration, realised, until <c>Set-FathomContext</c> says otherwise —
/// and, on the streams, what it logged while no Fathom cmdlet was running: rules that matched, audits, the
/// <c>log</c> sink, polls that failed.
/// </summary>
[Cmdlet(VerbsCommon.Get, "FathomContext")]
[OutputType(typeof(FathomContext))]
public sealed class GetFathomContextCommand : FathomCmdlet
{
    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = Session;
        this.WriteLog(context);                                                          // what it logged since a Fathom cmdlet last reported
        // A followed file's bad save is not taken; the session is told here, where it looks at its context (M8).
        if (context.ConfigurationError is { } refused) WriteWarning($"The followed configuration's latest change was not taken; the last good configuration stays live: {refused.Message}");
        WriteObject(context);
    }
}

/// <summary>
/// <b>A context beside the session's.</b> Read from a file (<c>-Path</c>) and followed as it is saved, or empty; started,
/// so what it declares runs; and not the session's — give it to any cmdlet with <c>-Context</c>, or make it the session's
/// with <c>Set-FathomContext</c>. A second lab, a test, a comparison side by side. It ends when the session does.
/// </summary>
/// <example>
///   <code>$test = New-FathomContext ./test.yaml; Get-SnmpValue -Context $test -Target core-1 -Object sysName</code>
/// </example>
[Cmdlet(VerbsCommon.New, "FathomContext")]
[OutputType(typeof(FathomContext))]
public sealed class NewFathomContextCommand : PSCmdlet
{
    /// <summary>The file to read it from; an empty context when not given.</summary>
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string? Path { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string? path = Path is null ? null : GetUnresolvedProviderPathFromPSPath(Path);
        FathomContext context = FathomRefusals.Read(path, () => FathomContexts.Started(FathomContexts.Read(path)));
        FathomContexts.Track(Runspace.DefaultRunspace, context);                         // ended with the runspace, if nobody ends it first
        this.WriteLog(context);
        WriteObject(context);
    }
}

/// <summary>
/// <b>Write the context to its file.</b> Everything written in place goes into the file the context follows — or into
/// <c>-Path</c> — with its credentials; the context then reads the file again, so the file is the whole configuration
/// and nothing is left written over it.
/// </summary>
/// <example>
///   <code>Save-FathomContext</code>
/// </example>
[Cmdlet(VerbsData.Save, "FathomContext", SupportsShouldProcess = true)]
public sealed class SaveFathomContextCommand : FathomCmdlet
{
    /// <summary>The file to write; the one the context follows when not given. Its extension chooses the format.</summary>
    [Parameter(Position = 0)]
    public string? Path { get; set; }

    /// <summary>
    /// Write over the followed file even when it has changed in a way the context did not take: what somebody else saved
    /// there is lost.
    /// </summary>
    [Parameter]
    public SwitchParameter Force { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = Session;
        string? followed = context.Files.Count > 0 ? context.Files[0] : null; // the file named; later ones are layers over it
        string? path = Path is null ? followed : GetUnresolvedProviderPathFromPSPath(Path);
        if (path is null)
        {
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException("this context was not read from a file; give -Path to say where to write it"),
                "NoFile", ErrorCategory.InvalidOperation, context));
            return;
        }

        bool over = followed is not null && string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(followed), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (over && !Force && File.Exists(path) && Lost(context) is { } lost)
        {
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException($"'{path}' was changed by somebody else, and saving would lose that change: {lost}. Save to another -Path, or -Force to write over it"),
                "ConfigurationChanged", ErrorCategory.ResourceExists, path));
        }

        if (!ShouldProcess(path, "Write the context's configuration, credentials included")) return;
        // What the environment, a credentials directory or an overlay supplies is theirs: writing it here would move a secret
        // into the very file it was kept out of (beta PSX-003).
        FathomConfiguration saved = context.GetConfigurationToSave(out IReadOnlyList<FathomEffectiveValue> elsewhere);
        foreach (FathomEffectiveValue left in elsewhere) WriteVerbose($"{left.Key} is not written: it comes from {left.Source}");
        // The file it follows is read with them again. Another file is not, so what it lacks is said.
        if (!over && elsewhere.Count > 0)
            WriteWarning($"{elsewhere.Count} key(s) are not in '{path}', because another source supplies them: "
                + string.Join(", ", elsewhere.Take(3).Select(left => $"{left.Key} ({left.Source})")) + (elsewhere.Count > 3 ? $" and {elsewhere.Count - 3} more (-Verbose names each)" : "")
                + ". Export-FathomConfiguration -IncludeSecret writes everything in force");
        try
        {
            FathomConfigurationFiles.Write(saved, path, FathomConfigurationFiles.FormatOf(path), includeSecret: true);
        }
        catch (Exception refused) when (refused is ArgumentException or IOException or UnauthorizedAccessException or FormatException or NotSupportedException)
        {
            ThrowTerminatingError(new ErrorRecord(refused, "ConfigurationNotWritten", ErrorCategory.WriteError, path));
        }

        if (over) context.Reload();                                                      // the file is the whole configuration again
    }

    // What of the followed file a save would write over that the context never took; null when nothing. The file is read
    // again first, so a change to anything the session did not write is in the context, and in what is saved.
    private static string? Lost(FathomContext context)
    {
        try
        {
            IReadOnlyList<string> conflicts = context.GetConflicts();
            if (context.ConfigurationError is { } refused) return $"the file as it stands is not a configuration ({refused.Message})";
            return conflicts.Count == 0 ? null : $"{string.Join(", ", conflicts.Take(3))}{(conflicts.Count > 3 ? $" and {conflicts.Count - 3} more" : "")} changed there and here";
        }
        catch (Exception unread) when (unread is InvalidDataException or IOException or FormatException or UnauthorizedAccessException)
        {
            return $"the file as it stands cannot be read: {unread.Message}";
        }
    }
}
