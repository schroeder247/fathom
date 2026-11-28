// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>Look up what the MIB says about an object, or browse a branch of it.</summary>
/// <example>
///   <code>Get-SnmpMibNode ifTable | Format-Table Name, Oid, Syntax</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "SnmpMibNode", DefaultParameterSetName = "ByName")]
[OutputType(typeof(MibNode))]
public sealed class GetSnmpMibNodeCommand : PSCmdlet
{
    /// <summary>The descriptor or dotted OID to look up.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "ByName", ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("Oid")]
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
        SnmpMib mib = SnmpCmdletBase.Mib;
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
            WriteError(new ErrorRecord(
                new SnmpUnknownObjectException(Name), "UnknownObject", ErrorCategory.ObjectNotFound, Name));
            return;
        }

        WriteObject(found);
    }
}

/// <summary>
/// Add MIB modules to the session, from a file or a directory. The import is a word in the configuration —
/// <c>Mibs.Modules</c> or <c>Mibs.Directories</c> gains the path — and the context is realised again from
/// it, so what the session resolves is always what its configuration says, and <c>Get-FathomContext</c> shows it.
/// </summary>
/// <example>
///   <code>Get-ChildItem ./mibs -Filter *.mib | Import-SnmpMib</code>
/// </example>
[Cmdlet(VerbsData.Import, "SnmpMib", SupportsShouldProcess = true)]
[OutputType(typeof(MibNode))]
public sealed class ImportSnmpMibCommand : PSCmdlet
{
    /// <summary>A <c>.mib</c> file, or a directory of them.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <summary>Write the nodes that were imported, rather than staying quiet.</summary>
    [Parameter]
    public SwitchParameter PassThru { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = GetUnresolvedProviderPathFromPSPath(Path);
        if (!ShouldProcess(path, "Import MIB modules")) return;

        // A path that is not there is the shell's own error, and the next path piped in still imports (M7).
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            WriteError(new ErrorRecord(
                new ItemNotFoundException($"Cannot find path '{path}' because it does not exist."), "PathNotFound", ErrorCategory.ObjectNotFound, Path));
            return;
        }

        FathomContext current = FathomContexts.Current(Runspace.DefaultRunspace);
        SnmpMib before = current.Mib;

        // The configuration with one more word, realised: a corpus is immutable and composed from the configuration,
        // so an import that fails leaves the session with the context it had.
        // The words are a set of paths: the same file imported twice is one word, collapsed by Distinct.
        FathomConfiguration next = FathomConfiguration.Bind(current).WithMibs(mibs =>
        {
            IList<string> words = Directory.Exists(path) ? mibs.Directories : mibs.Modules;
            string[] distinct = [.. words.Append(path).Distinct(StringComparer.Ordinal)];
            words.Clear();
            foreach (string word in distinct) words.Add(word);
        });
        FathomContexts.Set(Runspace.DefaultRunspace, FathomContexts.Started(FathomContext.From(next, PowerShellLog.Compose)));

        if (PassThru) foreach (MibNode node in SnmpCmdletBase.Mib.Except(before)) WriteObject(node);
    }
}

/// <summary>Turn an OID into the name it means, or a name into its OID.</summary>
[Cmdlet(VerbsDiagnostic.Resolve, "SnmpName")]
[OutputType(typeof(string))]
public sealed class ResolveSnmpNameCommand : PSCmdlet
{
    /// <summary>A descriptor, an instance name, or a dotted OID.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        SnmpMib mib = SnmpCmdletBase.Mib;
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

        WriteError(new ErrorRecord(
            new SnmpUnknownObjectException(Name), "UnknownObject", ErrorCategory.ObjectNotFound, Name));
    }
}
