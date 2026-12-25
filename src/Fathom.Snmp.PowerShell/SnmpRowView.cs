// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A generic table row as the shell wants it: the SDK's <see cref="SnmpRow"/>, with a property per column.</b>
/// The fallback for a table no compiled type exists for (<see cref="MibTypes"/>); a compiled table's rows are
/// its records (<see cref="SnmpCompiled"/>).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SnmpRow"/> is a dictionary, which is right for C# and wrong for a prompt: PowerShell gives a
/// dictionary no column properties, so <c>Where-Object ifOperStatus -eq up</c> matched nothing and
/// <c>Format-Table</c> printed key/value pairs. The base object stays the SDK's row (<c>$row -is [Fathom.SnmpRow]</c>,
/// <c>$row.PSObject.BaseObject['ifDescr']</c>); each column is an instance member over it (applied §5.9t).
/// </para>
/// <para>
/// Each cell is the value an operator compares against: an enumerated INTEGER by its label (<c>up</c>, not
/// <c>1</c>), numbers as numbers so <c>Sort-Object</c> sorts them, TimeTicks as a <see cref="TimeSpan"/>,
/// and everything else as its MIB DISPLAY-HINT renders it (a MAC as <c>00:1a:2b:…</c>). A cell the agent
/// says is absent is <see langword="null"/>.
/// </para>
/// </remarks>
internal static class SnmpRowView
{
    /// <summary>The type name the format file and <c>Get-Member</c> know the view by.</summary>
    public const string TypeName = "Fathom.SnmpTableRow";

    /// <summary>
    /// The cells shown by default beside the target and index. Two, so the default view is four properties
    /// and PowerShell prints a table rather than a list; the rest are a <c>Select-Object *</c> or a
    /// <c>Format-Table</c> naming them away.
    /// </summary>
    private const int DefaultColumns = 2;

    /// <summary>
    /// <b>Every row of a walked table as the shell shows it</b>: the table's compiled record when a module compiled one
    /// (<see cref="MibTypes"/>), otherwise <see cref="From"/>'s view. What <c>Get-SnmpTable</c> writes and the drive
    /// lists, so a table reads the same either way.
    /// </summary>
    /// <param name="table">The table's definition.</param>
    /// <param name="walk">What walking it answered.</param>
    /// <param name="mib">How its columns are described.</param>
    /// <param name="types">The compiled modules.</param>
    /// <param name="target">The device it came from.</param>
    /// <param name="columns">The columns read, when the table was read for some of them: what the row then shows.</param>
    public static IEnumerable<PSObject> Rows(MibNode table, IReadOnlyList<SnmpVariableSample> walk, SnmpMib mib, MibTypes types, string target, IReadOnlyList<MibNode>? columns = null)
    {
        if (IsWithin(table, columns) && types.TryGetTable(table.Oid, out MibObject? compiled))
        {
            foreach (object row in SnmpCompiled.Rows(SnmpCompiled.Shape(compiled, walk))) yield return Chosen(SnmpCompiled.Stamped(row, target, compiled), columns);
            yield break;
        }

        SnmpTable rows = SnmpTable.Shape(mib, table.Name, walk, columns);
        IReadOnlySet<string> indexing = Indexing(rows.Name, mib);      // the table's own name: it may have been asked for by OID
        foreach (SnmpRow row in rows) yield return Chosen(From(row, target, mib, indexing), columns);
    }

    /// <summary>Whether every column chosen is the table's own, and none of a table that extends it (<c>ifName</c>, for <c>ifTable</c>).</summary>
    /// <param name="table">The table's definition.</param>
    /// <param name="columns">The columns read.</param>
    public static bool IsWithin(MibNode table, IReadOnlyList<MibNode>? columns) => columns is null || columns.All(column => column.Oid.StartsWith(table.Oid));

    // The default view of a row read for some of its columns is those columns, after the device and the row's index as text:
    // the INDEX column may not be among them, and then its property is as empty as any other left unread.
    private static PSObject Chosen(PSObject row, IReadOnlyList<MibNode>? columns)
    {
        if (columns is not { Count: > 0 }) return row;
        if (row.Properties["Index"] is not PSNoteProperty and { Value: Oid index }) row.Properties.Add(new PSNoteProperty("Index", index.ToString()));
        row.Members.Remove("PSStandardMembers");
        row.Members.Add(new PSMemberSet("PSStandardMembers",
            [new PSPropertySet("DefaultDisplayPropertySet", new Collection<string>(["Target", "Index", .. columns.Select(column => column.Name)]))]));
        return row;
    }

    /// <summary>Reshape <paramref name="row"/> into a shell object.</summary>
    /// <param name="row">The row.</param>
    /// <param name="target">The device it came from.</param>
    /// <param name="mib">How its columns are described.</param>
    /// <param name="indexing">The table's INDEX column names (<see cref="Indexing"/>), worked out once per table.</param>
    public static PSObject From(SnmpRow row, string target, SnmpMib mib, IReadOnlySet<string> indexing)
    {
        var view = new PSObject(row);
        view.Properties.Add(new PSNoteProperty("Target", target));
        view.Properties.Add(new PSNoteProperty("Index", row.Index.ToString()));            // the arcs as text: an Oid is a list, and would print as one

        // An INDEX column the agent answers (ifIndex) restates Index, so the default view spends its two cells on something
        // else. One read out of the row's OID says what the arcs only spell (a VLAN and a MAC address), so up to two of
        // those stand in Index's place, and the first of the device's own columns still fits beside them.
        string[] decoded = [.. row.Keys.Where(column => indexing.Contains(column) && mib.Find(column) is { Access: SmiAccess.NotAccessible })];
        List<string> shown = decoded.Length is 1 or 2 ? ["Target", .. decoded] : ["Target", "Index"];
        foreach ((string column, SnmpValue value) in row)
        {
            if (view.Properties[column] is not null) continue;                 // a column named like ours keeps ours
            view.Properties.Add(new PSNoteProperty(column, Plain(value, mib.Find(column), mib)));
            if (shown.Count < DefaultColumns + 2 && !indexing.Contains(column)) shown.Add(column);
        }

        view.Members.Add(new PSMemberSet("PSStandardMembers",
            [new PSPropertySet("DefaultDisplayPropertySet", new Collection<string>(shown))]));
        view.TypeNames.Insert(0, $"{TypeName}#{row.Table}");
        view.TypeNames.Insert(1, TypeName);
        return SnmpShownText.Safe(view);
    }

    /// <summary>The names in the table's INDEX clause, from its row's definition.</summary>
    /// <param name="table">The table.</param>
    /// <param name="mib">Where it is defined.</param>
    public static IReadOnlySet<string> Indexing(string table, SnmpMib mib)
        => new HashSet<string>(
            mib.Find(table) is { } definition
            && mib.Subtree(definition.Oid).FirstOrDefault(node => node.Kind is MibNodeKind.Row) is { } entry
                ? entry.Index.Select(index => index.Name)
                : [],
            StringComparer.Ordinal);

    /// <summary>One cell, as the value an operator compares and sorts by.</summary>
    /// <param name="value">What the agent answered.</param>
    /// <param name="column">The column's definition, when the MIB has one.</param>
    /// <param name="mib">The MIB, whose one rendering rule (<see cref="SnmpMib.Format(SnmpValue, MibNode?)"/>) gives every text cell.</param>
    internal static object? Plain(SnmpValue value, MibNode? column, SnmpMib mib) => value.Type switch
    {
        _ when value.IsException => null,
        SmiType.Integer when column?.Enumeration.Any(named => named.Value == value.AsInt64()) is true => mib.Format(value, column),
        SmiType.Integer when string.IsNullOrEmpty(column?.DisplayHint) => value.AsInt64(),
        SmiType.Counter32 or SmiType.Gauge32 or SmiType.Counter64 => value.AsUInt64(),
        SmiType.TimeTicks => TimeSpan.FromMilliseconds(value.AsUInt64() * 10),
        _ => mib.Format(value, column),
    };
}
