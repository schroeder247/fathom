// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// How long a conceptual row lives and who may change it (RFC 2579 §2 <c>StorageType</c>, whose values these are).
/// An agent applies it to a manager's SET: a <see cref="Permanent"/> row may be changed but not destroyed, a
/// <see cref="ReadOnly"/> row neither.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1008:Enums should have zero value", Justification = "the values are the textual convention's, which has no zero")]
public enum SnmpStorageType
{
    /// <summary>Neither of the others (<c>other(1)</c>).</summary>
    Other = 1,

    /// <summary>Lost when the agent restarts (<c>volatile(2)</c>).</summary>
    Volatile = 2,

    /// <summary>Kept across restarts, and a manager's to change or destroy (<c>nonVolatile(3)</c>): the textual convention's default.</summary>
    NonVolatile = 3,

    /// <summary>A manager may change the row but not destroy it (<c>permanent(4)</c>).</summary>
    Permanent = 4,

    /// <summary>A manager may neither change nor destroy the row (<c>readOnly(5)</c>).</summary>
    ReadOnly = 5,
}

/// <summary>
/// <b>The rows of a table an agent's twin holds</b>, gathered by index: what a configuration served writable reads back,
/// so a manager's SET is the configuration from then on. Only <c>active(1)</c> rows are read: a row a manager left
/// <c>notInService</c>, or is still building with <c>createAndWait</c>, is not yet configuration.
/// </summary>
internal static class SnmpServedTables
{
    // RFC 6353 §7. A table has its own time stamp, including when its last row is removed.
    internal static readonly Oid CertificatesChanged = Oid.Parse("1.3.6.1.2.1.198.2.2.1.2.0");
    internal static readonly Oid ParametersChanged = Oid.Parse("1.3.6.1.2.1.198.2.2.1.5.0");
    internal static readonly Oid AddressesChanged = Oid.Parse("1.3.6.1.2.1.198.2.2.1.8.0");

    internal static SnmpValue LastChange(SnmpTwin? twin, Oid oid)
        => twin is not null && twin.TryGet(oid, out SnmpVariableSample? sample) ? sample.Value : SnmpValue.TimeTicks(0);

    private const long Active = 1;

    /// <summary>The active rows under <paramref name="entry"/>, in index order, each as its columns by number.</summary>
    /// <param name="twin">What the agent holds.</param>
    /// <param name="entry">The table's conceptual-row object.</param>
    /// <param name="status">The number of its <c>RowStatus</c> column.</param>
    public static IEnumerable<(Oid Index, IReadOnlyDictionary<uint, SnmpValue> Columns)> ActiveRows(SnmpTwin twin, Oid entry, uint status)
    {
        var rows = new SortedDictionary<Oid, Dictionary<uint, SnmpValue>>();
        foreach (SnmpVariableSample sample in twin.Under(entry))
        {
            Oid oid = sample.Object.Oid;
            if (oid.Length <= entry.Length + 1) continue;
            Oid index = oid[(entry.Length + 1)..];
            if (!rows.TryGetValue(index, out Dictionary<uint, SnmpValue>? columns)) rows[index] = columns = [];
            columns[oid[entry.Length]] = sample.Value;
        }

        return rows
            .Where(row => row.Value.TryGetValue(status, out SnmpValue state) && state.Type is SmiType.Integer && state.As<long>() == Active)
            .Select(row => (row.Key, (IReadOnlyDictionary<uint, SnmpValue>)row.Value));
    }

    /// <summary>How many rows under <paramref name="entry"/> the twin holds, whatever their status: what a table's count object says.</summary>
    public static int RowCount(SnmpTwin twin, Oid entry, uint status)
        => twin.Under(entry.Append(status)).Count();

    /// <summary>Write <paramref name="bindings"/> into <paramref name="twin"/>, as the agent's own state.</summary>
    public static void Write(SnmpTwin twin, IEnumerable<Varbind> bindings)
    {
        DateTimeOffset at = TimeProvider.System.GetUtcNow();
        foreach (Varbind binding in bindings)
            twin.Write(new SnmpVariableSample(binding.Oid, binding.Value, at) { Target = twin.Target.Name });
    }

    /// <summary>A column's octets as text, or <paramref name="fallback"/> (the column's DEFVAL) when the row does not hold it.</summary>
    public static string Text(IReadOnlyDictionary<uint, SnmpValue> columns, uint column, string fallback = "")
        => columns.TryGetValue(column, out SnmpValue value) && value.Type is SmiType.OctetString
            ? System.Text.Encoding.UTF8.GetString(value.AsBytes())
            : fallback;

    /// <summary>A column's integer, or <paramref name="fallback"/> (the column's DEFVAL) when the row does not hold it.</summary>
    public static long Number(IReadOnlyDictionary<uint, SnmpValue> columns, uint column, long fallback)
        => columns.TryGetValue(column, out SnmpValue value) && value.Type is SmiType.Integer or SmiType.Gauge32
            ? value.As<long>()
            : fallback;

    /// <summary>An <c>IMPLIED</c> text index -- a name -- back to its text; <see langword="null"/> when it is not one.</summary>
    public static string? Name(Oid index)
        => MibValues.SplitIndex(index, [SmiType.OctetString], implied: true) is [{ } name] ? System.Text.Encoding.UTF8.GetString(name.AsBytes()) : null;
}
