// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;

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

    // The configuration each context was read from, where reading it made one: ended with the context.
    private static readonly ConditionalWeakTable<FathomContext, IDisposable> ReadFrom = [];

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
            return Owning(FathomContext.From(read, PowerShellLog.Compose), (IDisposable)read);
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
    /// The context ends the configuration it was read from: a file's is followed by a watcher for each folder it reads,
    /// an inotify instance on Linux, until it is disposed, and a session that sets context after context from files
    /// would otherwise hold one for every file it ever read.
    /// </summary>
    public static FathomContext Owning(FathomContext context, IDisposable configuration)
    {
        ReadFrom.AddOrUpdate(context, configuration);
        return context;
    }

    /// <summary>End a context: its polls, its sockets, and the configuration it was read from.</summary>
    public static void End(FathomContext context)
    {
        try
        {
            context.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            if (ReadFrom.TryGetValue(context, out IDisposable? configuration))
            {
                ReadFrom.Remove(context);
                configuration.Dispose();
            }
        }
    }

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
        Hook(runspace);
    }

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
/// <b>Set the session's root context.</b> Given a configuration — a hashtable through <c>-Properties</c>, the
/// escape hatch that takes the whole tree at once, the same tree a YAML or JSON file is; a file through
/// <c>-Path</c>; or a context through the pipeline — it becomes the session's root, the previous one disposed.
/// Given only keys — <c>-Name</c>, <c>-Interval</c>, <c>-Scopes</c>, <c>-Targets</c>, <c>-Watch</c>… are the
/// configuration's own top-level keys, offered by tab completion, typed as the keys are — the <i>current</i> context
/// is written in place: the keys go into its configuration, validated as it would then stand, and everything bound
/// to it follows. <c>$ctx = Get-FathomContext; Set-FathomContext -Interval 30s</c> leaves <c>$ctx</c> the same object
/// with a new interval. Keys given beside a configuration apply to the new context the same way.
/// </summary>
/// <example>
///   <code>Set-FathomContext -Name lab -Interval 30s -Targets @{ Name = 'core-1'; Address = '10.0.0.1' } -Watch @{ Objects = 'sysUpTime.0' }</code>
/// </example>
[Cmdlet(VerbsCommon.Set, "FathomContext", DefaultParameterSetName = "Configuration")]
[OutputType(typeof(FathomContext))]
public sealed class SetFathomContextCommand : PSCmdlet, IDynamicParameters
{
    private RuntimeDefinedParameterDictionary? _keys;

    /// <summary>The configuration, as a hashtable — or a context to build on.</summary>
    [Parameter(Position = 0, ParameterSetName = "Configuration", ValueFromPipeline = true)]
    [ConfigurationTransformation]
    public IConfiguration? Properties { get; set; }

    /// <summary>The configuration, as a JSON or YAML file (<c>fathom.yaml</c>) with a <c>Fathom</c> root.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "File", ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// The configuration as JSON text: its own shape, as <c>Get-FathomConfiguration -AsHashtable | ConvertTo-Json</c> writes
    /// it, or a whole file's, its <c>Fathom</c> root and all.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = "Json")]
    public string Json { get; set; } = string.Empty;

    /// <summary>Also write the context to the pipeline.</summary>
    [Parameter]
    public SwitchParameter PassThru { get; set; }

    /// <inheritdoc/>
    public object GetDynamicParameters() => _keys ??= FathomConfigurationParameters.Define();

    // The parameters named on the command line: at BeginProcessing the bound set holds only those, before any
    // pipeline record binds more.
    private HashSet<string> _named = [];

    /// <inheritdoc/>
    protected override void BeginProcessing()
        => _named = new HashSet<string>(MyInvocation.BoundParameters.Keys, StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        // A file is watched: save it, and the context's tree follows -- the same reload the framework gives a host's appsettings.
        IConfiguration? given = ParameterSetName switch
        {
            "File" => FathomConfigurationFiles.Read(GetUnresolvedProviderPathFromPSPath(Path), reloadOnChange: true),
            "Json" => FathomConfigurationFiles.FromJson(Json),
            _ => Properties,
        };
        System.Collections.IDictionary keys = _keys is null ? new Dictionary<string, object?>() : FathomConfigurationParameters.Given(_keys);

        // A configuration piped in also binds its own sections to the key parameters, by property name -- the same
        // sections, as option objects. It already is those sections, and a section written replaces the
        // section, so only the keys named on the command line apply to it.
        if (given is not null && !_named.Contains(nameof(Properties)) && !_named.Contains(nameof(Path)) && !_named.Contains(nameof(Json)))
            keys = keys.Keys.Cast<string>().Where(_named.Contains).ToDictionary(key => key, key => keys[key], StringComparer.OrdinalIgnoreCase);

        FathomContext context;
        if (given is null)
        {
            // Keys alone: the current context, written in place. Nothing is disposed; what follows the configuration follows.
            context = FathomContexts.Current(Runspace.DefaultRunspace);
            if (keys.Count > 0) context.Set(keys);
        }
        else
        {
            try
            {
                context = FathomContext.From(given, PowerShellLog.Compose);
            }
            catch
            {
                if (ParameterSetName == "File") (given as IDisposable)?.Dispose();
                throw;
            }

            if (ParameterSetName == "File" && given is IDisposable read) FathomContexts.Owning(context, read);   // the file's root: the session's now
            try
            {
                if (keys.Count > 0) context.Set(keys);
            }
            catch
            {
                FathomContexts.End(context);
                throw;
            }

            FathomContexts.Set(Runspace.DefaultRunspace, FathomContexts.Started(context));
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
        FathomContext context = FathomContexts.Started(FathomContexts.Read(Path is null ? null : GetUnresolvedProviderPathFromPSPath(Path)));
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

        if (!ShouldProcess(path, "Write the context's configuration, credentials included")) return;
        try
        {
            FathomConfigurationFiles.Write(context.Options, path, FathomConfigurationFiles.FormatOf(path), includeSecret: true);
        }
        catch (Exception refused) when (refused is ArgumentException or IOException or FormatException or NotSupportedException)
        {
            ThrowTerminatingError(new ErrorRecord(refused, "ConfigurationNotWritten", ErrorCategory.WriteError, path));
        }

        if (followed is not null && string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(followed), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            context.Reload();                                                            // the file is the whole configuration again
    }
}
