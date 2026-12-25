// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// One poll of one device, by column and row: what <see cref="SnmpVariableSample.Column"/> asks. Put in order only when a
/// sample first asks, so a poll nobody asks costs the list it already had.
/// </summary>
/// <param name="read">What the poll read; not changed once a sample carries this.</param>
internal sealed class SnmpPollRows(IReadOnlyList<SnmpVariableSample> read)
{
    private readonly Lazy<Dictionary<(string Column, Oid Row), SnmpVariableSample>> _cells = new(() =>
    {
        var cells = new Dictionary<(string, Oid), SnmpVariableSample>(read.Count);
        foreach (SnmpVariableSample sample in read)
            if (sample.Definition is { Kind: MibNodeKind.Column } column) cells[(column.Name, sample.Object.Oid.Suffix(column.Oid))] = sample;
        return cells;
    });

    /// <summary>The sample of a column at a row, if the poll read it.</summary>
    /// <param name="column">The column's name.</param>
    /// <param name="row">The row's index.</param>
    public SnmpVariableSample? Find(string column, Oid row) => _cells.Value.GetValueOrDefault((column, row));
}
