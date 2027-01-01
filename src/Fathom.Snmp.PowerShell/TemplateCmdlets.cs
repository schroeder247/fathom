// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// Walk a device and export what it actually implements as a monitoring template.
/// </summary>
/// <example>
///   <code>Export-SnmpTemplate core-1 -Format zabbix | Set-Content acme.yaml</code>
/// </example>
[Cmdlet(VerbsData.Export, "SnmpTemplate", DefaultParameterSetName = "Device")]
[OutputType(typeof(string))]
public sealed class ExportSnmpTemplateCommand : SnmpCmdletBase
{
    /// <summary>A scope of the config to project — <c>acme</c>, <c>acme/hq</c>, <c>*</c>: hosts, groups, the templates their watches make, triggers from their rules.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Scope")]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Scope { get; set; } = string.Empty;

    /// <summary>Which format. The exporters name themselves, so this is what they answer to.</summary>
    [Parameter(Position = 1)]
    [ValidateSet("zabbix", "prometheus")]
    public string Format { get; set; } = "zabbix";

    /// <summary>The subtree to walk. The whole of mib-2 by default.</summary>
    [Parameter]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Subtree { get; set; } = "1.3.6.1.2.1";

    /// <summary>What to call the template. The target's own name when not given.</summary>
    [Parameter]
    public string? TemplateName { get; set; }

    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        if (ParameterSetName == "Scope")
        {
            IFathomScope at = SnmpPaths.Scope(Session, Scope);
            ISnmpTemplateExporter projection = Format switch
            {
                "prometheus" => new PrometheusTemplateExporter(TemplateName ?? at.Name),
                _ => new ZabbixTemplateExporter(TemplateName ?? "Fathom"),
            };
            WriteObject(projection.Export(at, Session.Options, Mib));
            return;
        }

        Selection selected = Destination;
        SnmpTarget device = selected.Target;
        ISnmpChannelFactory channels = Session.Channels;
        string name = TemplateName ?? device.Name;

        SnmpMib mib = Mib;                                    // read on the pipeline thread: the runspace is thread-static
        SnmpObjectReference subtree = mib.Resolve(Subtree);
        CancellationToken stopping = StoppingToken;                // Ctrl+C reaches the walk, not just the wait
        IProgress<SnmpReadProgress> progress = Bridge(Reporter, 1, -1, device.Name);
        bool read = TryRun(async () =>
        {
            ISnmpChannel channel = selected.Open(channels);
            await using (channel.ConfigureAwait(false))
                return await channel.GetSubtreeAsync(subtree, mib, progress, stopping).ConfigureAwait(false);
        }, out SnmpVariableSet? walked);
        WriteProgress(new ProgressRecord(1, $"Walking {subtree.Name} on {device.Name}", "done") { RecordType = ProgressRecordType.Completed });
        if (!read || walked is null) return;

        // A Prometheus module is named for what the device is, never where: -TemplateName, a target's name in the
        // config, else the device's own sysName.
        ISnmpTemplateExporter exporter = Format switch
        {
            "prometheus" => new PrometheusTemplateExporter(TemplateName
                ?? (Session.Environments.TryGet(device.Name, out _) ? device.Name : PrometheusTemplateExporter.ModuleName(walked))),
            _ => new ZabbixTemplateExporter(name),
        };

        WriteObject(exporter.Export(walked, mib));
    }
}
