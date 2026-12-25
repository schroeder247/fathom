// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Management.Automation;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// <b>What differs between two reads.</b> Takes walks the way <c>Compare-Object</c> takes objects, with its parameter
/// names, folds each side into one instant (<see cref="SnmpVariableSet.From(IEnumerable{SnmpVariableSample}, SnmpMib?, SnmpTarget?)"/>)
/// through the config's MIB, and writes one row per object that differs: <c>&lt;=</c> only the reference has it,
/// <c>=&gt;</c> only the difference has it, <c>&lt;&gt;</c> both have it with different values.
/// </summary>
/// <remarks>
/// The comparison is <see cref="SnmpVariableSet.Diff"/>, keyed by OID, so it compares one device across time or two
/// devices built alike, row by row at the same index. A side that holds several devices is compared device by device,
/// each target with the same target on the other side, and every row says which (beta PS-002: folded into one instant,
/// one device's value stood for another's and the drift reported was false). A side may be a walk's samples or a recorded
/// <see cref="SnmpVariableSet"/> (<c>Import-SnmpRecording</c>). The values are the operator's, as <c>Value</c> shows
/// them on a sample: labels for enumerations, numbers for counters.
/// </remarks>
/// <example>
///   <code>Compare-SnmpValue (Invoke-SnmpWalk core-1 ifTable -AsList) (Invoke-SnmpWalk core-2 ifTable -AsList) -ExcludeCounter</code>
/// </example>
[Cmdlet(VerbsData.Compare, "SnmpValue")]
[OutputType(typeof(PSObject))]
public sealed class CompareSnmpValueCommand : FathomCmdlet
{
    /// <summary>The earlier read, or the device compared against: samples or a variable set.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    [AllowEmptyCollection]
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "A PowerShell parameter binds arrays.")]
    public PSObject[] ReferenceObject { get; set; } = [];

    /// <summary>The later read, or the other device: samples or a variable set, from the pipeline too.</summary>
    [Parameter(Mandatory = true, Position = 1, ValueFromPipeline = true)]
    [AllowEmptyCollection]
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "A PowerShell parameter binds arrays.")]
    public PSObject[] DifferenceObject { get; set; } = [];

    /// <summary>Leave out <c>Counter32</c> and <c>Counter64</c> objects, so the rows are config drift, not traffic.</summary>
    [Parameter]
    public SwitchParameter ExcludeCounter { get; set; }

    /// <summary>Also write the objects both sides hold with the same value, marked <c>==</c>.</summary>
    [Parameter]
    public SwitchParameter IncludeEqual { get; set; }

    private readonly List<PSObject> _difference = [];

    /// <inheritdoc/>
    protected override void ProcessRecord() => _difference.AddRange(DifferenceObject);

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        SnmpMib mib = Mib;
        Dictionary<string, List<PSObject>> references = ByTarget(ReferenceObject), differences = ByTarget(_difference);

        // One device a side, whichever: one comparison, as Compare-Object makes one. Several on either side: each device
        // with itself, so a row never sets one device's value against another's.
        if (references.Count <= 1 && differences.Count <= 1)
        {
            Compare(Fold(ReferenceObject, mib), Fold(_difference, mib), mib, target: null);
            return;
        }

        foreach (string target in references.Keys.Union(differences.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            Compare(
                Fold(references.GetValueOrDefault(target) ?? [], mib),
                Fold(differences.GetValueOrDefault(target) ?? [], mib),
                mib,
                target);
    }

    // A recording, or a sample no target stamped, is the side's unnamed device: it pairs with the other side's unnamed one.
    private static Dictionary<string, List<PSObject>> ByTarget(IEnumerable<PSObject> side)
    {
        var grouped = new Dictionary<string, List<PSObject>>(StringComparer.OrdinalIgnoreCase);
        foreach (PSObject item in side)
        {
            string target = (item?.BaseObject as SnmpVariableSample)?.Target ?? string.Empty;
            if (!grouped.TryGetValue(target, out List<PSObject>? items)) grouped[target] = items = [];
            items.Add(item!);
        }

        return grouped;
    }

    private void Compare(SnmpVariableSet reference, SnmpVariableSet difference, SnmpMib mib, string? target)
    {
        SnmpVariableDiff diff = reference.Diff(difference);

        IEnumerable<(Oid Oid, string Name, SnmpValue? From, SnmpValue? To, string Side)> rows =
        [
            .. diff.Removed.Select(entry => (entry.Oid, entry.Name, (SnmpValue?)entry.Value, (SnmpValue?)null, "<=")),
            .. diff.Added.Select(entry => (entry.Oid, entry.Name, (SnmpValue?)null, (SnmpValue?)entry.Value, "=>")),
            .. diff.Changed.Select(delta => (delta.Oid, delta.Name, (SnmpValue?)delta.From, (SnmpValue?)delta.To, "<>")),
            .. IncludeEqual
                ? reference.Entries
                    .Where(entry => difference.TryGetValue(entry.Oid, out SnmpValue other) && other.Equals(entry.Value))
                    .Select(entry => (entry.Oid, entry.Name, (SnmpValue?)entry.Value, (SnmpValue?)entry.Value, "=="))
                : [],
        ];

        foreach (var row in rows.OrderBy(row => row.Oid))
        {
            if (ExcludeCounter && (Counter(row.From) || Counter(row.To))) continue;

            MibNode? definition = mib.Find(row.Oid);
            var written = new PSObject();
            written.TypeNames.Insert(0, "Fathom.SnmpValueDifference");
            if (target is not null)
            {
                written.TypeNames.Insert(0, "Fathom.SnmpValueDifference#ByTarget");
                written.Properties.Add(new PSNoteProperty("Target", target.Length == 0 ? null : target));
            }

            written.Properties.Add(new PSNoteProperty("Name", row.Name));
            written.Properties.Add(new PSNoteProperty("Reference", row.From is { } from ? SnmpRowView.Plain(from, definition, mib) : null));
            written.Properties.Add(new PSNoteProperty("Difference", row.To is { } to ? SnmpRowView.Plain(to, definition, mib) : null));
            written.Properties.Add(new PSNoteProperty("SideIndicator", row.Side));
            written.Properties.Add(new PSNoteProperty("Oid", row.Oid));
            WriteObject(SnmpShownText.Safe(written));
        }
    }

    private static bool Counter(SnmpValue? value) => value?.Type is SmiType.Counter32 or SmiType.Counter64;

    // A side is samples (a walk, a get) or sets already folded (a recording). Sets are taken in order, then the
    // samples over them, so a later read of one OID stands, as SnmpVariableSet.From keeps it.
    private SnmpVariableSet Fold(IEnumerable<PSObject> side, SnmpMib mib)
    {
        var samples = new List<SnmpVariableSample>();
        var varbinds = new List<Varbind>();
        foreach (PSObject item in side)
        {
            switch (item?.BaseObject)
            {
                case SnmpVariableSample sample:
                    samples.Add(sample);
                    break;
                case SnmpVariableSet set:
                    varbinds.AddRange(set.Select(pair => new Varbind(pair.Key, pair.Value)));
                    break;
                case null:
                    break;
                default:
                    WriteError(new ErrorRecord(
                        new PSArgumentException($"'{item}' is a {item.BaseObject.GetType().Name}; Compare-SnmpValue compares samples (Get-SnmpValue, Invoke-SnmpWalk; a table with -AsList) or a recording (Import-SnmpRecording)"),
                        "NotSnmpValues", ErrorCategory.InvalidArgument, item));
                    break;
            }
        }

        SnmpVariableSet folded = SnmpVariableSet.From(samples, mib);
        return varbinds.Count == 0
            ? folded
            : SnmpVariableSet.From([.. varbinds, .. folded.Select(pair => new Varbind(pair.Key, pair.Value))], mib);
    }
}
