// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// Record what a device answers as a <c>.snmprec</c> file: snmpsim's format, which <c>fathom serve</c>, snmpsim and
/// LibreNMS play back, so a real device becomes a fixture.
/// </summary>
/// <example>
///   <code>Export-SnmpSnapshot -Target core-1 -Path ./core-1.snmprec</code>
/// </example>
[Cmdlet(VerbsData.Export, "SnmpSnapshot", SupportsShouldProcess = true)]
[OutputType(typeof(void))]
public sealed class ExportSnmpSnapshotCommand : SnmpCmdletBase
{
    /// <summary>The file to write; replaced if it exists.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    public string Path { get; set; } = string.Empty;

    /// <summary>The subtree to record: everything beneath <c>internet</c> (<c>1.3.6.1</c>) by default.</summary>
    [Parameter]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Subtree { get; set; } = "1.3.6.1";

    private string? _recorded;

    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        string path = GetUnresolvedProviderPathFromPSPath(Path);
        SnmpTarget device = Device;

        // One file holds one device's recording. A second device would replace the first's file without a word,
        // so it is refused naming both: several devices are several calls, each with its own -Path.
        if (_recorded is { } first)
        {
            ThrowTerminatingError(new ErrorRecord(
                new PSArgumentException($"-Path '{Path}' holds one device's recording, and '{first}' was written there; record '{device.Name}' with a call and a -Path of its own"),
                "OneRecordingPerPath", ErrorCategory.InvalidArgument, device.Name));
            return;
        }

        if (!ShouldProcess(path, $"Record what {device.Name} answers beneath {Subtree}")) return;
        _recorded = device.Name;

        ISnmpChannel channel = Context.Channels.Create(device);
        SnmpMib mib = Mib;                                    // read on the pipeline thread: the runspace is thread-static
        SnmpObjectReference subtree = mib.Resolve(Subtree);
        CancellationToken stopping = StoppingToken;
        IProgress<SnmpReadProgress> progress = Bridge(Reporter, 1, -1, device.Name);
        bool read = TryRun(async () => await channel.SnapshotAsync(subtree, mib, progress, stopping).ConfigureAwait(false), out SnmpVariableSet? walked);
        WriteProgress(new ProgressRecord(1, $"Walking {subtree.Name} on {device.Name}", "done") { RecordType = ProgressRecordType.Completed });
        if (!read || walked is null) return;

        walked.SaveSnmprec(path);
        WriteVerbose($"{walked.Count} object(s) from {device.Name} recorded in {path}");
    }
}

/// <summary>
/// Read a <c>.snmprec</c> recording -- Export-SnmpSnapshot's, snmpsim's or LibreNMS's -- as the variables it holds,
/// one SnmpVariableSet, ready to read by name or to serve.
/// </summary>
/// <example>
///   <code>$recorded = Import-SnmpSnapshot ./core-1.snmprec</code>
/// </example>
[Cmdlet(VerbsData.Import, "SnmpSnapshot")]
[OutputType(typeof(SnmpVariableSet))]
public sealed class ImportSnmpSnapshotCommand : PSCmdlet
{
    /// <summary>The recording.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [Alias("FullName")]
    public string Path { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = GetUnresolvedProviderPathFromPSPath(Path);
        if (!File.Exists(path))
        {
            WriteError(new ErrorRecord(new ItemNotFoundException($"Cannot find path '{path}' because it does not exist."), "PathNotFound", ErrorCategory.ObjectNotFound, Path));
            return;
        }

        try { WriteObject(SnmpRecording.LoadSnmprec(path, SnmpCmdletBase.Mib)); }
        catch (FormatException bad) { WriteError(new ErrorRecord(bad, "RecordingNotReadable", ErrorCategory.InvalidData, Path)); }
    }
}
