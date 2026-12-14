// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A named export format.</b> The extension contract for "write this device out as tool X" — the
/// implementation self-describes, so tooling addresses it by name and knows what to call the file.
/// </summary>
/// <remarks>
/// <para>
/// The input is a <see cref="SnmpVariableSet"/>, which carries both sources without the exporter having to
/// know which it was handed: a walked device — a template of what that device <i>actually implements</i> —
/// or a schema-only set built from the MIB, a template of everything a module defines before any device is
/// reachable. A hand-written template drifts from the environment; a derived one cannot.
/// </para>
/// <para>
/// A third-party format plugs in by implementing this one interface.
/// </para>
/// </remarks>
public interface ISnmpTemplateExporter
{
    /// <summary>The format's addressable name — lower-case, e.g. <c>zabbix</c>.</summary>
    string Format { get; }

    /// <summary>The extension a file of this format carries, with the dot.</summary>
    string FileExtension { get; }

    /// <summary>Export what a device implements.</summary>
    /// <param name="data">The walked device, or a schema-only set.</param>
    /// <param name="mib">How its OIDs are named and classified.</param>
    string Export(SnmpVariableSet data, SnmpMib mib);

    /// <summary>
    /// Export a poll plan — what is watched, and how often.
    /// </summary>
    /// <remarks>
    /// The default folds the plan into the objects it denotes and exports those, so a format with no notion
    /// of a schedule gets the plan for free. A format that carries one overrides this to read the interval.
    /// </remarks>
    /// <param name="plan">What is polled.</param>
    /// <param name="mib">How its OIDs are named.</param>
    string Export(FathomPollPlan plan, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(mib);
        return Export(TemplateShape.Denoted(plan, mib), mib);
    }

    /// <summary>
    /// <b>Export a scope of the tree as the model itself:</b> its devices, the watches in force at each, the
    /// rules those watches carry. The default folds every watch in force anywhere in the scope into one plan
    /// and exports that, so a format with no notion of hosts or rules still gets what is collected; a format
    /// that has them overrides this to write hosts, groups, templates and triggers.
    /// </summary>
    /// <param name="scope">The scope — the environment, a site, one device.</param>
    /// <param name="configuration">The configuration the tree was composed from: the watches by name, the policies.</param>
    /// <param name="mib">How the objects are named and classified.</param>
    string Export(IFathomScope scope, FathomConfiguration configuration, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(mib);
        var objects = new List<SnmpObjectReference>();
        TimeSpan interval = TimeSpan.MaxValue;
        foreach (string name in TemplateShape.Nodes(scope).SelectMany(node => node.Watches).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!configuration.Watches.TryGetValue(name, out FathomWatchOptions? watch)) continue;
            objects.AddRange(mib.Resolve([.. watch.Objects.Select(SnmpObjectReference.FromString)]));
            if ((watch.Interval ?? TimeSpan.FromMinutes(1)) < interval) interval = watch.Interval ?? TimeSpan.FromMinutes(1);
        }

        return Export(new FathomPollPlan([.. objects.Distinct()], interval == TimeSpan.MaxValue ? TimeSpan.FromMinutes(1) : interval), mib);
    }
}

/// <summary>
/// What an exporter needs to know about a variable set: which entries are scalars, and which tables the
/// columnar ones belong to.
/// </summary>
/// <remarks>
/// Shared, because every format needs the same classification and only differs in what it writes. The MIB
/// does the classifying — an OID alone cannot say whether it is a scalar's instance or a column's cell.
/// </remarks>
internal static class TemplateShape
{
    internal sealed record Scalar(MibNode Node, Oid Instance);

    internal sealed record Table(MibNode Node, IReadOnlyList<MibNode> Columns);

    internal static (IReadOnlyList<Scalar> Scalars, IReadOnlyList<Table> Tables) Classify(
        SnmpVariableSet data, SnmpMib mib)
    {
        var scalars = new List<Scalar>();
        var tables = new Dictionary<Oid, (MibNode Node, List<MibNode> Columns)>();

        foreach (SnmpVariableEntry entry in data.Entries)
        {
            if (ObjectOf(mib, entry.Oid) is not { } node) continue;

            switch (node.Kind)
            {
                case MibNodeKind.Scalar:
                    // The instance, not the object: an item polls sysDescr.0, never sysDescr.
                    if (!scalars.Any(s => s.Instance.Equals(entry.Oid)))
                        scalars.Add(new Scalar(node, entry.Oid));
                    break;

                case MibNodeKind.Column when Ancestor(mib, node, MibNodeKind.Table) is { } table:
                    if (!tables.TryGetValue(table.Oid, out (MibNode Node, List<MibNode> Columns) found))
                        tables[table.Oid] = found = (table, []);

                    if (!found.Columns.Contains(node)) found.Columns.Add(node);
                    break;

                default:
                    break;
            }
        }

        return (
            [.. scalars.OrderBy(s => s.Instance)],
            [.. tables.Values
                .OrderBy(t => t.Node.Oid)
                .Select(t => new Table(t.Node, [.. t.Columns.OrderBy(c => c.Oid)]))]);
    }

    /// <summary>
    /// The object an OID is an instance of, or is: the nearest scalar or column at or above it. Nearest by
    /// walking up, not by the corpus's own nearest node, because SNMPv2-MIB registers <c>sysUpTimeInstance</c>
    /// as a plain node at <c>sysUpTime.0</c> — the instance has a name of its own, and the object is still
    /// the scalar above it.
    /// </summary>
    internal static MibNode? ObjectOf(SnmpMib mib, Oid oid)
    {
        for (Oid at = oid; at.Length > 1; at = new Oid([.. at.Arcs[..^1]]))
            if (mib.Find(at) is { } found && found.Oid.Equals(at) && found.Kind is MibNodeKind.Scalar or MibNodeKind.Column)
                return found;
        return null;
    }

    /// <summary>The devices a scope holds — the scope itself when it is one device.</summary>
    /// <param name="scope">The scope, or a target node.</param>
    internal static IEnumerable<IFathomTargetNode> Nodes(IFathomScope scope)
        => scope is IFathomTargetNode one ? [one] : scope;                                   // a scope IS its target nodes; a name may repeat across environments

    /// <summary>The nearest node above <paramref name="node"/> of a given kind — a column's table.</summary>
    private static MibNode? Ancestor(SnmpMib mib, MibNode node, MibNodeKind kind)
    {
        for (Oid at = node.Oid; at.Length > 1; at = Trim(at))
            if (mib.Find(at) is { } found && found.Oid.Equals(at) && found.Kind == kind)
                return found;

        return null;

        static Oid Trim(Oid oid) => new([.. oid.Arcs[..^1]]);
    }

    /// <summary>
    /// The objects a plan denotes: a scalar as its <c>.0</c> instance, a table as its columns.
    /// </summary>
    /// <remarks>
    /// A plan names branches, not values, so exporting one means asking the MIB what those branches contain.
    /// The values are Null — the protocol's own "this object, no value yet" — because a plan describes what
    /// <i>will</i> be read rather than what was.
    /// </remarks>
    internal static SnmpVariableSet Denoted(FathomPollPlan plan, SnmpMib mib)
    {
        var varbinds = new List<Varbind>();

        foreach (SnmpObjectReference reference in plan.Objects)
        {
            SnmpObjectReference resolved = mib.Resolve(reference);

            // An instance -- sysName.0, ifOperStatus.3 -- denotes itself: the object above it says what it is.
            if (ObjectOf(mib, resolved.Oid) is { } above && !above.Oid.Equals(resolved.Oid))
            {
                varbinds.Add(new Varbind(resolved.Oid, SnmpValue.Null));
                continue;
            }

            foreach (MibNode node in mib.Subtree(resolved.Oid))
            {
                if (node.Kind is MibNodeKind.Scalar) varbinds.Add(new Varbind(node.Oid.Append(0), SnmpValue.Null));
                else if (node.Kind is MibNodeKind.Column) varbinds.Add(new Varbind(node.Oid.Append(1), SnmpValue.Null));
            }
        }

        return SnmpVariableSet.From(varbinds, mib);
    }

    /// <summary>Which interval a plan gave each object, for a format that carries a schedule.</summary>
    internal static TimeSpan IntervalOf(FathomPollPlan plan, SnmpMib mib, MibNode node)
    {
        foreach (SnmpObjectReference reference in plan.Objects)
            if (mib.Resolve(reference).Covers(new SnmpObjectReference(node.Oid)))
                return plan.Interval;

        return plan.Interval;
    }

    /// <summary>A duration as monitoring tools write one: <c>30s</c>, <c>2m</c>, <c>1h</c>.</summary>
    internal static string Delay(TimeSpan interval) => interval switch
    {
        { TotalSeconds: < 60 } => $"{(int)interval.TotalSeconds}s",
        { TotalMinutes: < 60 } when interval.Seconds == 0 => $"{(int)interval.TotalMinutes}m",
        _ when interval.Minutes == 0 && interval.Seconds == 0 => $"{(int)interval.TotalHours}h",
        _ => $"{(int)interval.TotalSeconds}s",
    };
}
