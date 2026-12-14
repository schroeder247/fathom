// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

public sealed partial class SnmpAgent
{
    // The textual conventions RFC 2579 gives behaviour to, as the SYNTAX clause names them (MibNode.SyntaxName).
    private const string RowStatusConvention = "RowStatus";
    private const string StorageTypeConvention = "StorageType";
    private const string TestAndIncrConvention = "TestAndIncr";

    // RowStatus's named numbers (RFC 2579 §2.6).
    private const long Active = 1, NotInService = 2, NotReady = 3, CreateAndGo = 4, CreateAndWait = 5, Destroy = 6;

    // StorageType's named numbers that bind a row (RFC 2579 §2.6): permanent rows may be changed but not
    // deleted; readOnly rows may be neither.
    private const long Permanent = 4, ReadOnly = 5;

    /// <summary>
    /// The row of a table that has a <c>RowStatus</c> column that this instance of <paramref name="column"/>
    /// belongs to, gathered per PDU so a row is judged once over every binding that touches it; <see langword="null"/>
    /// when the table has no status column, whose rows are then the agent's to keep, not the manager's to make.
    /// </summary>
    private SnmpRowWrite? RowOf(Dictionary<Oid, SnmpRowWrite> rows, MibNode column, Oid instance)
    {
        Oid entry = column.Oid[..^1];
        Oid index = instance.Suffix(column.Oid);
        Oid key = entry.Concat(index);
        if (rows.TryGetValue(key, out SnmpRowWrite? row)) return row;

        MibNode? status = null, storage = null;
        foreach (MibNode sibling in _twin.Mib.Under(entry))
        {
            if (sibling.Kind is not MibNodeKind.Column) continue;
            if (sibling.SyntaxName == RowStatusConvention) status ??= sibling;
            else if (sibling.SyntaxName == StorageTypeConvention) storage ??= sibling;
        }

        if (status is null) return null;
        rows[key] = row = new SnmpRowWrite(entry, index, status, storage);
        return row;
    }

    /// <summary>
    /// The next value of a <c>TestAndIncr</c> once a SET of its current value succeeds (RFC 2579 §2.6): one more,
    /// wrapping from 2147483647 to 0.
    /// </summary>
    private static SnmpValue Incremented(SnmpValue current)
        => SnmpValue.Integer(current.As<long>() is >= int.MaxValue ? 0 : current.As<long>() + 1);

    /// <summary>
    /// <b>One conceptual row, as a SET touches it</b> — the RowStatus state machine of RFC 2579 §2.6, judged in
    /// phase 1 over everything the PDU writes to the row, so the row is created, changed or destroyed whole or
    /// not at all, like the rest of the SET.
    /// </summary>
    /// <param name="Entry">The row's entry (the table's conceptual-row object).</param>
    /// <param name="Index">The row's instance suffix.</param>
    /// <param name="Status">The table's <c>RowStatus</c> column.</param>
    /// <param name="Storage">The table's <c>StorageType</c> column, when it has one.</param>
    private sealed record SnmpRowWrite(Oid Entry, Oid Index, MibNode Status, MibNode? Storage)
    {
        private readonly List<int> _writes = [];
        private int _statusAt = -1;
        private long _status;
        private int _storageAt = -1;
        private long _storage;

        /// <summary>Whether the SET destroys the row: nothing of it is written, and whatever of it the twin holds goes.</summary>
        public bool Destroys => _statusAt >= 0 && _status == Destroy;

        /// <summary>The status a written status column is committed as: <c>createAndGo</c> lands <c>active</c>, <c>createAndWait</c> <c>notInService</c>.</summary>
        public SnmpValue Committed => SnmpValue.Integer(_status switch { CreateAndGo => Active, CreateAndWait => NotInService, _ => _status });

        /// <summary>Whether the binding at <paramref name="at"/> is the row's status column.</summary>
        public bool IsStatus(int at) => at == _statusAt;

        /// <summary>One binding of the PDU, to a column of this row.</summary>
        public void Add(int at, Varbind write, MibNode column)
        {
            _writes.Add(at);
            if (column.Oid == Status.Oid) (_statusAt, _status) = (at, write.Value.As<long>());
            else if (column.Oid == Storage?.Oid) (_storageAt, _storage) = (at, write.Value.As<long>());
        }

        /// <summary>
        /// The refusal the row's writes earn, as a status and the zero-based index of the binding it names, or
        /// <see langword="null"/> when they may be committed.
        /// </summary>
        public (SnmpErrorStatus Status, int At)? Judge(SnmpTwin twin)
        {
            bool exists = twin.TryGet(Status.Oid.Concat(Index), out _);
            long? storage = Storage is not null && twin.TryGet(Storage.Oid.Concat(Index), out SnmpVariableSample? kept)
                ? kept.Value.As<long>()
                : null;

            if (_statusAt >= 0)
            {
                switch (_status)
                {
                    // notReady is the agent's word for a row it cannot activate; a manager never writes it.
                    case NotReady:
                        return (SnmpErrorStatus.WrongValue, _statusAt);
                    case CreateAndGo or CreateAndWait when exists:
                    case Active or NotInService when !exists:
                        return (SnmpErrorStatus.InconsistentValue, _statusAt);
                    case Destroy when storage is Permanent or ReadOnly:
                        return (SnmpErrorStatus.InconsistentValue, _statusAt);
                }
            }
            else if (!exists)
            {
                // A column of a row that does not exist, and nothing in the PDU to create it: the name could
                // be made, just not by this SET (RFC 3416 §4.2.5(5)).
                return (SnmpErrorStatus.InconsistentName, _writes[0]);
            }

            if (storage is ReadOnly) return (SnmpErrorStatus.NotWritable, _writes[0]);
            if (storage is Permanent && _storageAt >= 0 && _storage != Permanent) return (SnmpErrorStatus.InconsistentValue, _storageAt);
            return null;
        }

        /// <summary>Every instance the twin holds of this row, for <c>destroy</c>.</summary>
        public IEnumerable<Oid> Instances(SnmpMib mib)
            => mib.Under(Entry).Where(node => node.Kind is MibNodeKind.Column).Select(column => column.Oid.Concat(Index));
    }
}
