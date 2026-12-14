// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using YamlDotNet.Serialization;

namespace Fathom;

/// <summary>
/// Exports what a device implements as a <c>snmp_exporter</c> generator module.
/// </summary>
/// <remarks>
/// <para>
/// The generator's own shape: a <c>walk</c> list of what to fetch, and <c>lookups</c> that turn a table's
/// index into a label. So <c>ifInOctets{ifDescr="eth0"}</c> comes out of the module rather than out of a
/// relabelling rule somebody writes afterwards.
/// </para>
/// <para>
/// There is no schedule here — Prometheus decides when to scrape — so a poll plan exports as the objects it
/// denotes and the interval is simply not part of the document. That is the default the interface provides,
/// and not overriding it is the point.
/// </para>
/// </remarks>
public sealed class PrometheusTemplateExporter : ISnmpTemplateExporter
{
    private readonly string _module;

    /// <summary>Create the exporter.</summary>
    /// <param name="moduleName">What the generator module is called.</param>
    public PrometheusTemplateExporter(string moduleName)
        => _module = moduleName ?? throw new ArgumentNullException(nameof(moduleName));

    /// <summary>
    /// What a module exported from a device is called when nobody named it: the device's own <c>sysName.0</c>
    /// where the walk read it, <c>fathom</c> otherwise — never the address, which is where the device is
    /// today rather than what it is, and which a module name in <c>snmp.yml</c> cannot usefully be.
    /// </summary>
    /// <param name="walked">What the device answered.</param>
    public static string ModuleName(SnmpVariableSet walked)
    {
        ArgumentNullException.ThrowIfNull(walked);
        return walked.TryGetValue(SysName, out SnmpValue name) && !name.IsException && name.ToString() is { Length: > 0 } text
            ? text
            : "fathom";
    }

    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");

    /// <inheritdoc/>
    public string Format => "prometheus";

    /// <inheritdoc/>
    public string FileExtension => ".yaml";

    /// <inheritdoc/>
    public string Export(SnmpVariableSet data, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(mib);

        (IReadOnlyList<TemplateShape.Scalar> scalars, IReadOnlyList<TemplateShape.Table> tables) =
            TemplateShape.Classify(data, mib);

        // The OBJECT is walked, not the instance: snmp_exporter fetches a subtree and derives the series,
        // so naming sysDescr.0 here would fetch one leaf and lose the shape.
        var walk = new List<string>();
        walk.AddRange(scalars.Select(scalar => scalar.Node.Oid.ToString()));
        walk.AddRange(tables.Select(table => table.Node.Oid.ToString()));

        var module = new Dictionary<string, object> { ["walk"] = walk };

        // A lookup labels a table's series by a column of the same row -- the interface's name rather than
        // its number, which is the difference between a readable dashboard and a wall of indices.
        List<Dictionary<string, object>> lookups =
        [
            .. tables
                .Select(table => (Index: IndexOf(table), Label: Labelling(table)))
                .Where(candidate => candidate.Label is not null && candidate.Index is not null)

                // A lookup whose source is its own target relabels a series with what it already is. That
                // happens when the walk never reached the table's index column, and emitting it would put a
                // no-op in the module rather than admit the index is missing.
                .Where(candidate => !string.Equals(candidate.Index, candidate.Label!.Name, StringComparison.Ordinal))
                .Select(candidate => new Dictionary<string, object>
                {
                    ["source_indexes"] = new List<string> { candidate.Index! },
                    ["lookup"] = candidate.Label!.Name,
                }),
        ];

        if (lookups.Count > 0) module["lookups"] = lookups;

        return new SerializerBuilder().Build().Serialize(new Dictionary<string, object>
        {
            ["modules"] = new Dictionary<string, object> { [_module] = module },
        });
    }

    /// <summary>
    /// The column whose value reads as a name — what a human wants on the axis. The convention across the
    /// standard MIBs is a <c>*Descr</c> or <c>*Name</c> column, and falling back to the index is honest
    /// when a table has neither.
    /// </summary>
    private static MibNode? Labelling(TemplateShape.Table table)
        => table.Columns.FirstOrDefault(c => c.Name.EndsWith("Descr", StringComparison.Ordinal))
        ?? table.Columns.FirstOrDefault(c => c.Name.EndsWith("Name", StringComparison.Ordinal));

    /// <summary>
    /// The column snmp_exporter keys the row on — by convention the table's <c>*Index</c>, and
    /// <see langword="null"/> when the walk never reached one.
    /// </summary>
    private static string? IndexOf(TemplateShape.Table table)
        => table.Columns.FirstOrDefault(c => c.Name.EndsWith("Index", StringComparison.Ordinal))?.Name;
}
