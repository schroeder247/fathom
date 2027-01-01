// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using Fathom.Snmp;

namespace Fathom;

public sealed partial class SnmpAgent
{
    // The textual conventions RFC 2579 gives behaviour to, as the SYNTAX clause names them (MibNode.SyntaxName).
    private const string RowStatusConvention = "RowStatus";
    private const string StorageTypeConvention = "StorageType";
    private const string TestAndIncrConvention = "TestAndIncr";

    // RowStatus's named numbers (RFC 2579 §2).
    private const long Active = 1, NotInService = 2, NotReady = 3, CreateAndGo = 4, CreateAndWait = 5, Destroy = 6;

    // StorageType's named numbers that bind a row (RFC 2579 §2): permanent rows may be changed but not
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
    /// The next value of a <c>TestAndIncr</c> once a SET of its current value succeeds (RFC 2579 §2): one more,
    /// wrapping from 2147483647 to 0.
    /// </summary>
    private static SnmpValue Incremented(SnmpValue current)
        => SnmpValue.Integer(current.As<long>() is >= int.MaxValue ? 0 : current.As<long>() + 1);

    // RFC 3413 §4, SNMP-TARGET-MIB. Readiness and active-row restrictions are properties of each
    // table, independent of the shared RFC 2579 state machine. A column with a DEFVAL is not required.
    private sealed record RowRules(uint[] Required, uint[] Locked, Oid? Changed = null);

    private static readonly Oid TlsCertificates = Oid.Parse("1.3.6.1.2.1.198.2.2.1.3.1");

    private static readonly Oid TlsAddress = Oid.Parse("1.3.6.1.2.1.198.2.2.1.9.1");
    private static readonly Oid TlsParameters = Oid.Parse("1.3.6.1.2.1.198.2.2.1.6.1");
    private static readonly FrozenDictionary<Oid, RowRules> TargetRows = new Dictionary<Oid, RowRules>
    {
        [TlsCertificates] = new([2, 3, 4], [2, 3, 4], SnmpServedTables.CertificatesChanged),
        [TlsAddress] = new([], [1], SnmpServedTables.AddressesChanged),
        [TlsParameters] = new([1], [1], SnmpServedTables.ParametersChanged),
        [Oid.Parse("1.3.6.1.6.3.12.1.2.1")] = new([2, 3, 7], [2, 3]),
        [Oid.Parse("1.3.6.1.6.3.12.1.3.1")] = new([2, 3, 4, 5], [2, 3, 4, 5]),
    }.ToFrozenDictionary();

    /// <summary>
    /// <b>One conceptual row, as a SET touches it</b> — the RowStatus state machine of RFC 2579 §2, judged in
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
        private readonly Dictionary<uint, int> _columns = [];
        private bool _ready = true;

        public bool BecameReady { get; private set; }
        private int _duplicate = -1;
        private int _statusAt = -1;
        private long _status;
        private int _storageAt = -1;
        private long _storage;

        /// <summary>Whether the SET destroys the row: nothing of it is written, and whatever of it the twin holds goes.</summary>
        public bool Destroys => _statusAt >= 0 && _status == Destroy;

        /// <summary>The status a written status column is committed as: <c>createAndGo</c> lands <c>active</c>, <c>createAndWait</c> waits for required columns.</summary>
        public SnmpValue Committed => SnmpValue.Integer(_status switch { CreateAndGo => Active, CreateAndWait => _ready ? NotInService : NotReady, _ => _status });

        /// <summary>Whether the binding at <paramref name="at"/> is the row's status column.</summary>
        public bool IsStatus(int at) => at == _statusAt;

        /// <summary>One binding of the PDU, to a column of this row.</summary>
        public void Add(int at, Varbind write, MibNode column)
        {
            _writes.Add(at);
            if (!_columns.TryAdd(column.Oid[^1], at) && (column.Oid == Status.Oid || column.Oid == Storage?.Oid))
            {
                if (_duplicate < 0) _duplicate = at;
                return;
            }
            if (column.Oid == Status.Oid) (_statusAt, _status) = (at, write.Value.As<long>());
            else if (column.Oid == Storage?.Oid) (_storageAt, _storage) = (at, write.Value.As<long>());
        }

        /// <summary>
        /// The refusal the row's writes earn, as a status and the zero-based index of the binding it names, or
        /// <see langword="null"/> when they may be committed.
        /// </summary>
        public (SnmpErrorStatus Status, int At)? Judge(SnmpTwin.Revision twin, IReadOnlyList<Varbind> bindings)
        {
            bool exists = twin.TryGet(Status.Oid.Concat(Index), out SnmpVariableSample? previous);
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
                    case Destroy when storage is ReadOnly:
                        return (SnmpErrorStatus.NotWritable, _statusAt);
                    case Destroy when storage is Permanent:
                        return (SnmpErrorStatus.InconsistentValue, _statusAt);
                }
            }
            else if (!exists)
            {
                // A column of a row that does not exist, and nothing in the PDU to create it: the name could
                // be made, just not by this SET (RFC 3416 §4.2.5(5)).
                return (SnmpErrorStatus.InconsistentName, _writes[0]);
            }

            if (_storageAt >= 0 && (storage is Permanent or ReadOnly || _storage is Permanent or ReadOnly))
                return (SnmpErrorStatus.WrongValue, _storageAt);
            if (storage is ReadOnly) return (SnmpErrorStatus.NotWritable, _writes[0]);
            if (_duplicate >= 0) return (SnmpErrorStatus.InconsistentValue, _duplicate);
            if (!Destroys && TargetRows.TryGetValue(Entry, out RowRules? rules))
            {
                // CertToTSN uses a positive integer. The named target tables use an IMPLIED SnmpAdminString.
                if (Entry == TlsCertificates ? Index.Length != 1 || Index[0] == 0
                    : Index.Length is < 1 or > 32 || Index.Any(arc => arc > byte.MaxValue))
                    return (SnmpErrorStatus.NoCreation, _writes[0]);
                long? before = previous?.Value.AsInt64();
                if (before == Active && (_statusAt < 0 || _status == Active))
                {
                    int first = int.MaxValue;
                    foreach (uint locked in rules.Locked)
                        if (_columns.TryGetValue(locked, out int at)) first = Math.Min(first, at);
                    if (first != int.MaxValue) return (SnmpErrorStatus.InconsistentValue, first);
                }

                if (Entry == TlsCertificates && _columns.TryGetValue(2, out int fingerprintAt)
                    && SnmpTlsFingerprint.HashOf(bindings[fingerprintAt].Value.AsBytes()) is null)
                    return (SnmpErrorStatus.WrongValue, fingerprintAt);

                if (Entry == TlsAddress || Entry == TlsParameters)
                {
                    // Check the proposed row as a whole, independent of varbind order.
                    SnmpValue Cell(uint column) => _columns.TryGetValue(column, out int position) ? bindings[position].Value
                        : twin.TryGet(Entry.Append(column).Concat(Index), out SnmpVariableSample? held) ? held.Value : SnmpValue.OctetString([]);
                    ReadOnlySpan<byte> fingerprint = Cell(1).AsBytes();
                    if (!fingerprint.IsEmpty && SnmpTlsFingerprint.HashOf(fingerprint) is null)
                        return (SnmpErrorStatus.WrongValue, _columns.GetValueOrDefault(1u, _writes[0]));
                    if (Entry == TlsAddress && (_status is Active or CreateAndGo || (_statusAt < 0 && before == Active))
                        && fingerprint.IsEmpty && Cell(2).AsBytes().SequenceEqual("*"u8))
                        return (SnmpErrorStatus.InconsistentValue, _statusAt >= 0 ? _statusAt : _columns.GetValueOrDefault(2u, _writes[0]));
                }

                _ready = rules.Required.All(column => _columns.ContainsKey(column) || twin.TryGet(Entry.Append(column).Concat(Index), out _));
                if (!_ready && _status is CreateAndGo or Active or NotInService)
                    return (SnmpErrorStatus.InconsistentValue, _statusAt);
                BecameReady = _ready && before == NotReady && _statusAt < 0;
            }

            return null;
        }

        /// <summary>Every instance the twin holds of this row, for <c>destroy</c>.</summary>
        public IEnumerable<Oid> Instances(SnmpMib mib)
            => mib.Under(Entry).Where(node => node.Kind is MibNodeKind.Column).Select(column => column.Oid.Concat(Index));
    }
}
