// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.PowerShell;

/// <summary>Look up what the MIB says about an object, or browse a branch of it.</summary>
/// <example>
///   <code>Get-SnmpMibNode ifTable | Format-Table Name, Oid, Syntax</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "SnmpMibNode", DefaultParameterSetName = "ByName")]
[OutputType(typeof(MibNode))]
public sealed class GetSnmpMibNodeCommand : FathomCmdlet
{
    /// <summary>The descriptor or dotted OID to look up; an object that has an <c>Oid</c> (a value, a node) is that OID.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "ByName", ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("Oid")]
    [ObjectNameTransformation]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>A branch to list instead of one object.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Subtree")]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Subtree { get; set; } = string.Empty;

    /// <summary>
    /// A module to list instead of one object: <c>IF-MIB</c>, <c>SNMPv2-MIB</c>. The axis an operator
    /// actually thinks in — "what does IF-MIB define?" — which the OID tree cannot answer, because a module's
    /// objects are scattered across it rather than gathered under one arc.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = "Module")]
    [ArgumentCompleter(typeof(MibModuleCompleter))]
    public string Module { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        SnmpMib mib = Mib;
        if (ParameterSetName == "Subtree")
        {
            foreach (MibNode node in mib.Subtree(Subtree)) WriteObject(node);
            return;
        }

        if (ParameterSetName == "Module")
        {
            if (!mib.Modules.TryGetValue(Module, out MibModule? module))
            {
                WriteError(new ErrorRecord(
                    new ItemNotFoundException($"no loaded module is called '{Module}'; the corpus holds {mib.Modules.Count} module(s)"),
                    "UnknownMibModule", ErrorCategory.ObjectNotFound, Module));
                return;
            }

            foreach (MibNode node in module.OrderBy(node => node.Oid)) WriteObject(node);
            return;
        }

        MibNode? found = mib.Find(Name) ?? (Oid.TryParse(Name, out Oid oid) ? mib.Find(oid) : null);

        if (found is null)
        {
            // A name nothing defines is the caller's typo, and the shell's way of saying so is an error
            // record naming what was not found -- not an empty result that reads like an empty MIB.
            WriteError(SnmpCmdletBase.Record(mib.Unknown(Name), Name));
            return;
        }

        WriteObject(found);
    }
}

/// <summary>
/// Add MIB modules to the session, from a file or a directory — as names, and compiled into types. Each file is
/// compiled by the same emitter the SDK's build uses into a signed assembly in the scope's cache (parse, generate,
/// compile, sign — reported as progress), and the import is then words in the configuration: <c>Mibs.Modules</c> or
/// <c>Mibs.Directories</c> gains the path, and the context follows it in place — so Get-SnmpTable, Get-SnmpModule and group reads hand back the module's own types, and
/// the next session, or a service reading the same configuration, loads the cached assembly without compiling.
/// </summary>
/// <example>
///   <code>Get-ChildItem ./mibs -Filter *.mib | Import-SnmpMib</code>
/// </example>
[Cmdlet(VerbsData.Import, "SnmpMib", SupportsShouldProcess = true, DefaultParameterSetName = "Path")]
[OutputType(typeof(MibNode))]
public sealed class ImportSnmpMibCommand : FathomConfigurationCmdlet
{
    private const string Activity = "Importing MIB modules";

    /// <summary>A <c>.mib</c> file, or a directory of them; wildcards are expanded (<c>./mibs/*.mib</c>).</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ParameterSetName = "Path")]
    [SupportsWildcards]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a PowerShell parameter: the shell binds a list of paths to an array, as Get-ChildItem -Path does")]
    public string[] Path { get; set; } = [];

    /// <summary>A file or directory taken exactly as written, wildcard characters included; what a piped file binds to.</summary>
    [Parameter(Mandatory = true, ValueFromPipelineByPropertyName = true, ParameterSetName = "LiteralPath")]
    [Alias("PSPath", "FullName", "LP")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a PowerShell parameter: the shell binds a list of paths to an array, as Get-ChildItem -LiteralPath does")]
    public string[] LiteralPath { get; set; } = [];

    /// <summary>Write the nodes that were imported, rather than staying quiet.</summary>
    [Parameter]
    public SwitchParameter PassThru { get; set; }

    /// <summary>
    /// Whose cache the compiled assembly goes to, after <c>Install-Module -Scope</c>: <c>CurrentUser</c> (the default)
    /// or <c>AllUsers</c>, the machine's, which needs elevation.
    /// </summary>
    [Parameter]
    public MibAssemblyScope Scope { get; set; } = MibAssemblyScope.CurrentUser;

    // What every path piped in adds, taken once, at the end: a corpus is folded whole, and `Get-ChildItem ./mibs |
    // Import-SnmpMib` folded it once per file.
    private readonly List<string> _modules = [];
    private readonly List<string> _directories = [];
    private SnmpMib? _before;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        foreach (string path in Paths())
        {
            if (!ShouldProcess(path, "Import MIB modules")) continue;
            if (Compile(path) is not null) (Directory.Exists(path) ? _directories : _modules).Add(path);
        }
    }

    /// <summary>
    /// The configuration with more words, written in place as every noun's is: the context stays the object it was, with
    /// its file, its polls and what waits in its receivers, and its corpus, types and tree follow. The words are sets of
    /// paths: the same file imported twice is one word, collapsed by Distinct, and its text is read again.
    /// </summary>
    protected override void EndProcessing()
    {
        if (_modules.Count == 0 && _directories.Count == 0) return;
        _before = Mib;
        bool said = false;
        Written.WithMibs(mibs => said = Add(mibs.Modules, _modules) | Add(mibs.Directories, _directories));
        if (!said)
        {
            Session.Services.GetRequiredService<SnmpMibSource>().Reload();
            if (Unrunnable(Session.Options) is { } kept)
            {
                this.WriteLog(Session);
                ThrowTerminatingError(new ErrorRecord(kept, "MibImportFailed", ErrorCategory.InvalidData, null));
            }
        }

        base.EndProcessing();
        if (PassThru) foreach (MibNode node in Mib.Except(_before)) WriteObject(node);
    }

    // A corpus that would not fold leaves the one before in place, and the reason in the context's log.
    private protected override Exception? Unrunnable(FathomConfiguration now)
        => ReferenceEquals(Mib, _before) ? new InvalidDataException("the modules compiled, and the context could not import them; the warning above says why") : null;

    // The paths this record names: -LiteralPath as written, -Path with its wildcards expanded. A path that is not
    // there is the shell's own error, and the next one still imports (M7).
    private IEnumerable<string> Paths()
    {
        if (ParameterSetName == "LiteralPath")
        {
            foreach (string literal in LiteralPath)
            {
                string path = GetUnresolvedProviderPathFromPSPath(literal);
                if (File.Exists(path) || Directory.Exists(path)) yield return path;
                else NotFound(literal, path);
            }

            yield break;
        }

        foreach (string pattern in Path)
        {
            IReadOnlyList<string> resolved;
            try { resolved = [.. GetResolvedProviderPathFromPSPath(pattern, out _)]; }
            catch (ItemNotFoundException) { resolved = []; }
            if (resolved.Count == 0) NotFound(pattern, GetUnresolvedProviderPathFromPSPath(pattern));
            foreach (string path in resolved) yield return path;
        }
    }

    private void NotFound(string said, string path)
        => WriteError(new ErrorRecord(
            new ItemNotFoundException($"Cannot find path '{path}' because it does not exist."), "PathNotFound", ErrorCategory.ObjectNotFound, said));

    // One path compiled: its assemblies, or null when a file did not compile (the error is written). In a directory one
    // bad file is a warning and the rest still compile -- a directory is a corpus, and its other modules are still names.
    private List<string>? Compile(string path)
    {
        bool directory = Directory.Exists(path);
        string[] files = directory ? [.. MibDirectoryLoader.Files(path)] : [path];
        var compiler = new MibAssemblyCompiler();
        MibAssemblyScope scope = Scope;

        // Compiled off the pipeline thread with its stages as progress: a module that does not compile is a designed
        // error naming it, and the session keeps the context it had.
        var compiled = new List<string>();
        var refused = new List<MibCompileException>();
        var said = new List<(string File, SmiDiagnostic Diagnostic)>();
        SnmpProgress.Run(this, Activity, 1, (progress, stopping) =>
        {
            for (int i = 0; i < files.Length; i++)
            {
                string file = files[i];
                int done = i;
                try
                {
                    var diagnostics = new List<SmiDiagnostic>();
                    MibAssemblyManifest manifest = compiler.Compile(file, scope, new Stages(progress, done, files.Length), search: directory ? files : null, diagnostics: diagnostics, cancellationToken: stopping);
                    said.AddRange(diagnostics.Select(diagnostic => (file, diagnostic)));
                    if (manifest.Modules.Count > 0) compiled.Add(System.IO.Path.Combine(MibAssemblyStore.Entry(scope, file), manifest.Assembly));
                }
                catch (MibCompileException failed) { refused.Add(failed); }
            }

            progress.Report(new ProgressRecord(1, Activity, "loading into the session") { PercentComplete = 99 });
            return compiled.Count;
        });

        // What compiled but deserves a look (beta MIB-008): a warning each, at the file and line, written on the pipeline thread.
        foreach ((string file, SmiDiagnostic diagnostic) in said)
            WriteWarning($"{System.IO.Path.GetFileName(file)}{(diagnostic.Line is int line ? $" line {line}" : "")}: "
                + (diagnostic.Symbol is null ? diagnostic.Message : $"{diagnostic.Symbol}: {diagnostic.Message}"));

        foreach (MibCompileException failed in refused)
        {
            if (directory) WriteWarning(failed.Message);
            else
            {
                WriteError(new ErrorRecord(failed, "MibCompileFailed", ErrorCategory.InvalidData, failed.Module));
                return null;
            }
        }

        return compiled;
    }

    // The words with these among them; whether any was new.
    private static bool Add(IList<string> words, IEnumerable<string> added)
    {
        string[] fresh = [.. added.Distinct(StringComparer.Ordinal).Except(words, StringComparer.Ordinal)];
        foreach (string word in fresh) words.Add(word);
        return fresh.Length > 0;
    }

    /// <summary>A compile's stages as one bar over every file: the file, its modules, and where it is.</summary>
    private sealed class Stages(IProgress<ProgressRecord> progress, int file, int files) : IProgress<MibCompileProgress>
    {
        public void Report(MibCompileProgress value)
            => progress.Report(new ProgressRecord(1, Activity, $"{System.IO.Path.GetFileName(value.Source)}: {value.Stage} {string.Join(", ", value.Modules)}")
            {
                PercentComplete = Math.Min(98, ((file * 100) + value.PercentComplete) / files),
                CurrentOperation = $"{file + 1} of {files}",
            });
    }
}

/// <summary>Turn an OID into the name it means, or a name into its OID.</summary>
[Cmdlet(VerbsDiagnostic.Resolve, "SnmpName")]
[OutputType(typeof(string))]
public sealed class ResolveSnmpNameCommand : FathomCmdlet
{
    /// <summary>A descriptor, an instance name, or a dotted OID; an object that has an <c>Oid</c> (a value, a node) is that OID.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [ObjectNameTransformation]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        SnmpMib mib = Mib;
        if (Oid.TryParse(Name, out Oid oid))
        {
            WriteObject(mib.Describe(oid));
            return;
        }

        if (mib.TryResolve(Name, out Oid resolved))
        {
            WriteObject(resolved.ToString());
            return;
        }

        WriteError(SnmpCmdletBase.Record(mib.Unknown(Name), Name));
    }
}
