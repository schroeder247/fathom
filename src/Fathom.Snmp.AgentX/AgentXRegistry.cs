// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// One registration (RFC 2741 §6.2.3): a subtree — or, with a range, a family of sibling subtrees — that a session
/// answers for in one context, at a priority.
/// </summary>
internal sealed record AgentXRegion
{
    /// <summary>Who registered it; <see langword="null"/> for the master's own objects.</summary>
    public required AgentXMasterSession? Session { get; init; }

    /// <summary>Who answers for it.</summary>
    public required IAgentXResponder Responder { get; init; }

    public required string Context { get; init; }
    public required Oid Subtree { get; init; }
    public required byte Priority { get; init; }
    public byte RangeSubid { get; init; }
    public uint UpperBound { get; init; }
    public byte Timeout { get; init; }
    public bool Instance { get; init; }

    /// <summary>The registration's <c>agentxRegIndex</c> (RFC 2742), never reused.</summary>
    public uint Index { get; init; }

    /// <summary>When it was made, among all registrations: the last word between two equally authoritative ones.</summary>
    public long Order { get; init; }

    /// <summary>The subtrees it stands for: its own, or one per value of its range (§6.2.3).</summary>
    public required IReadOnlyList<Oid> Subtrees { get; init; }

    /// <summary>
    /// How many sub-identifiers its subtree has — the first thing that decides between two registrations that both
    /// contain an OID (§7.1.4.1): the more specific is authoritative, whatever the priorities.
    /// </summary>
    public int Specificity => Subtree.Length;

    /// <summary>
    /// The subtrees a registration stands for, or the error its Register is refused with: a range whose sub-identifier
    /// is not in the subtree, or whose bound is below its start, is malformed; one wider than this master expands is
    /// refused.
    /// </summary>
    public static AgentXError Expand(Oid subtree, byte rangeSubid, uint upperBound, out Oid[] subtrees)
    {
        subtrees = [];
        if (subtree.Length == 0) return AgentXError.RequestDenied;                  // the whole tree is not a region
        if (rangeSubid == 0)
        {
            subtrees = [subtree];
            return AgentXError.NoAgentXError;
        }
        if (rangeSubid > subtree.Length) return AgentXError.ParseError;
        uint lower = subtree[rangeSubid - 1];
        if (upperBound < lower) return AgentXError.ParseError;
        if (upperBound - lower >= MaxRange) return AgentXError.RequestDenied;

        uint[] arcs = subtree.Arcs.ToArray();
        subtrees = new Oid[upperBound - lower + 1];
        for (uint value = lower, i = 0; i < subtrees.Length; value++, i++)
        {
            arcs[rangeSubid - 1] = value;
            subtrees[i] = new Oid([.. arcs]);
        }
        return AgentXError.NoAgentXError;
    }

    /// <summary>The widest range a Register may name: a table's columns or a row's instances, not a numbering plan.</summary>
    public const uint MaxRange = 4096;
}

/// <summary>A stretch of the OID space with one authority: from <see cref="Start"/> up to <see cref="End"/> (none when empty).</summary>
/// <param name="Start">Its first OID.</param>
/// <param name="End">The first OID past it; empty when it runs to the end of the tree.</param>
/// <param name="Region">Who is authoritative in it; <see langword="null"/> where no registration is — the agent the master decorates.</param>
/// <param name="Position">Its place in the partition.</param>
internal readonly record struct AgentXSpan(Oid Start, Oid End, AgentXRegion? Region, int Position)
{
    public bool Bounded => End.Length > 0;
}

/// <summary>
/// <b>The OID space of one context, cut where authority changes</b> (RFC 2741 §7.1.4.1): every OID falls in exactly one
/// span, and the span names the registration authoritative for it — the most specific one containing it, the lower
/// priority value between equally specific ones — or none, where the agent the master decorates answers. Built when
/// registrations change and read by every request, so a lookup is a binary search over an array that does not move.
/// </summary>
internal sealed class AgentXPartition
{
    private readonly AgentXSpan[] _spans;

    private AgentXPartition(AgentXSpan[] spans) => _spans = spans;

    /// <summary>A context nothing is registered in: the decorated agent answers everything.</summary>
    public static AgentXPartition Empty { get; } = new([new AgentXSpan(default, default, null, 0)]);

    public IReadOnlyList<AgentXSpan> Spans => _spans;

    /// <summary>The span <paramref name="oid"/> falls in.</summary>
    public AgentXSpan Locate(Oid oid)
    {
        int low = 0, high = _spans.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_spans[middle].Start <= oid) low = middle;
            else high = middle - 1;
        }
        return _spans[low];
    }

    /// <summary>The span after <paramref name="span"/>, where a GETNEXT goes when its own span is exhausted (§7.2.5.3).</summary>
    public bool TryNext(AgentXSpan span, out AgentXSpan next)
    {
        bool more = span.Position + 1 < _spans.Length;
        next = more ? _spans[span.Position + 1] : default;
        return more;
    }

    /// <summary>
    /// The partition the regions make: a sweep over the points where a subtree starts or ends, holding the subtrees that
    /// contain the current point ordered by authority, so the span from each point to the next is owned by the first.
    /// </summary>
    public static AgentXPartition Build(IEnumerable<AgentXRegion> regions)
    {
        var areas = new List<(Oid Start, Oid End, AgentXRegion Region)>();
        foreach (AgentXRegion region in regions)
            foreach (Oid subtree in region.Subtrees)
                areas.Add((subtree, region.Instance && subtree.Length < AgentXCodec.MaxSubidentifiers ? subtree.Append(0) : After(subtree), region));
        if (areas.Count == 0) return Empty;

        ILookup<Oid, (Oid Start, Oid End, AgentXRegion Region)> starting = areas.ToLookup(area => area.Start);
        ILookup<Oid, (Oid Start, Oid End, AgentXRegion Region)> ending = areas.Where(area => area.End.Length > 0).ToLookup(area => area.End);
        Oid[] points = [.. new SortedSet<Oid>(areas.Select(area => area.Start).Concat(areas.Select(area => area.End)).Append(default))];

        var active = new SortedSet<(AgentXRegion Region, Oid Start)>(Authority.Instance);
        var spans = new List<AgentXSpan>(points.Length);
        for (int i = 0; i < points.Length; i++)
        {
            Oid point = points[i];
            foreach ((Oid start, _, AgentXRegion region) in ending[point]) active.Remove((region, start));
            foreach ((Oid start, _, AgentXRegion region) in starting[point]) active.Add((region, start));

            AgentXRegion? owner = active.Count > 0 ? active.Min.Region : null;
            Oid end = i + 1 < points.Length ? points[i + 1] : default;
            if (spans.Count > 0 && ReferenceEquals(spans[^1].Region, owner)) spans[^1] = spans[^1] with { End = end };
            else spans.Add(new AgentXSpan(point, end, owner, spans.Count));
        }
        return new AgentXPartition([.. spans]);
    }

    /// <summary>The first OID after every OID that starts with <paramref name="subtree"/>; empty when there is none.</summary>
    public static Oid After(Oid subtree)
    {
        uint[] arcs = subtree.Arcs.ToArray();
        for (int i = arcs.Length - 1; i >= 0; i--)
        {
            if (arcs[i] == uint.MaxValue) continue;
            arcs[i]++;
            return new Oid(arcs[..(i + 1)]);
        }
        return default;
    }

    // §7.1.4.1: more sub-identifiers first, then the smaller priority value; between two equal in both, the earlier
    // registration (RFC 2741 leaves that tie, which only overlapping ranges can make, to the implementation).
    private sealed class Authority : IComparer<(AgentXRegion Region, Oid Start)>
    {
        public static Authority Instance { get; } = new();

        public int Compare((AgentXRegion Region, Oid Start) x, (AgentXRegion Region, Oid Start) y)
        {
            int order = y.Region.Specificity.CompareTo(x.Region.Specificity);
            if (order == 0) order = x.Region.Priority.CompareTo(y.Region.Priority);
            if (order == 0) order = x.Region.Order.CompareTo(y.Region.Order);
            return order != 0 ? order : x.Start.CompareTo(y.Start);
        }
    }
}

/// <summary>A sysORTable row a session added (RFC 2741 §6.2.14, RFC 3418).</summary>
internal sealed record AgentXCapability(AgentXMasterSession Session, string Context, Oid Id, string Description, uint Index, uint UpTime);

/// <summary>
/// <b>What the sessions have registered, allocated and advertised</b> — the master's whole AgentX state but the
/// sessions themselves. Changed under one lock by the PDUs that change it; read by requests through the partitions it
/// publishes, which are immutable, so a request never waits on a Register.
/// </summary>
internal sealed class AgentXRegistry(Func<uint> sysUpTime)
{
    private readonly Lock _gate = new();
    private readonly List<AgentXRegion> _regions = [];
    private readonly List<AgentXCapability> _capabilities = [];
    private readonly Dictionary<(string Context, Oid Name), AllocatedIndex> _indexes = [];
    private Func<string, bool, IEnumerable<AgentXRegion>> _own = static (_, _) => [];
    private Dictionary<string, AgentXPartition> _partitions = new(StringComparer.Ordinal);
    private long _order;
    private uint _regionIndex;
    // Reserve from the high end so ordinary local sysORTable indexes remain available.
    private uint _capabilityIndex = int.MaxValue;
    private readonly Dictionary<string, uint> _capabilityChanges = new(StringComparer.Ordinal);

    /// <summary>When a registration was last made or removed (<c>agentxRegistrationTableLastChange</c>).</summary>
    public uint RegistrationsChanged { get; private set; }

    /// <summary>
    /// The regions the master answers for itself, in each context — its own MIB, and sysORTable where a session advertised
    /// capabilities (the flag it is handed).
    /// </summary>
    public void Own(Func<string, bool, IEnumerable<AgentXRegion>> own)
    {
        lock (_gate)
        {
            _own = own;
            Publish();
        }
    }

    /// <summary>The partition of a context; a context no one registered in is the decorated agent's alone.</summary>
    public AgentXPartition Partition(string context)
        => Volatile.Read(ref _partitions).TryGetValue(context, out AgentXPartition? partition) ? partition : AgentXPartition.Empty;

    /// <summary>How many registrations are in force.</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _regions.Count;
        }
    }

    /// <summary>The registrations, as they stand.</summary>
    public AgentXRegion[] Regions()
    {
        lock (_gate) return [.. _regions];
    }

    /// <summary>Read the rows and their last change together, including removal of the last row.</summary>
    public (AgentXCapability[] Rows, uint? Changed) Capabilities(string context)
    {
        lock (_gate)
            return ([.. _capabilities.Where(row => row.Context == context)],
                _capabilityChanges.TryGetValue(context, out uint changed) ? changed : null);
    }

    /// <summary>
    /// A Register (§7.1.4): refused <c>duplicateRegistration</c> when any expanded subtree duplicates one of
    /// another registration in its context at its priority; overlapping, or the same at another priority, is allowed,
    /// and authority sorts it out (§7.1.4.1).
    /// </summary>
    public AgentXError Register(AgentXMasterSession session, AgentXRegister register, out AgentXRegion? region, int most = int.MaxValue)
    {
        region = null;
        if (register.Priority == 0) return AgentXError.RequestDenied;
        AgentXError expanded = AgentXRegion.Expand(register.Subtree, register.RangeSubid, register.UpperBound, out Oid[] subtrees);
        if (expanded != AgentXError.NoAgentXError) return expanded;

        lock (_gate)
        {
            string context = register.ContextName;
            if (_regions.Exists(existing => existing.Context == context && existing.Priority == register.Priority && existing.Subtrees.Intersect(subtrees).Any()))
                return AgentXError.DuplicateRegistration;

            // A session holds so many and no more: each is kept, served in the master's MIB and searched on every read.
            int held = 0;
            foreach (AgentXRegion existing in _regions)
                if (ReferenceEquals(existing.Session, session)) held++;
            if (held >= most) return AgentXError.RequestDenied;

            region = new AgentXRegion
            {
                Session = session,
                Responder = session.Responder,
                Context = context,
                Subtree = register.Subtree,
                Priority = register.Priority,
                RangeSubid = register.RangeSubid,
                UpperBound = register.RangeSubid == 0 ? 0 : register.UpperBound,
                Timeout = register.Timeout,
                Instance = (register.Header.Flags & AgentXFlags.InstanceRegistration) != 0,
                Index = ++_regionIndex,
                Order = ++_order,
                Subtrees = subtrees,
            };
            _regions.Add(region);
            RegistrationsChanged = sysUpTime();
            Publish();
            return AgentXError.NoAgentXError;
        }
    }

    /// <summary>An Unregister (§7.1.5): the session's registration of that subtree, range and priority in that context, or <c>unknownRegistration</c>.</summary>
    public AgentXError Unregister(AgentXMasterSession session, AgentXRegister unregister, out AgentXRegion? removed)
    {
        lock (_gate)
        {
            string context = unregister.ContextName;
            int found = _regions.FindIndex(region => ReferenceEquals(region.Session, session) && region.Context == context
                && region.Subtree == unregister.Subtree && region.Priority == unregister.Priority
                && region.RangeSubid == unregister.RangeSubid && (unregister.RangeSubid == 0 || region.UpperBound == unregister.UpperBound));
            if (found < 0)
            {
                removed = null;
                return AgentXError.UnknownRegistration;
            }
            removed = _regions[found];
            _regions.RemoveAt(found);
            RegistrationsChanged = sysUpTime();
            Publish();
            return AgentXError.NoAgentXError;
        }
    }

    /// <summary>
    /// An AddAgentCaps (§7.1.6): a sysORTable row in the context. The same capabilities from the same session again
    /// replace the row rather than doubling it — RFC 2741 does not say, and one advertisement is one row.
    /// </summary>
    public void AddCapabilities(AgentXMasterSession session, string context, Oid id, string description)
    {
        lock (_gate)
        {
            int existing = _capabilities.FindIndex(row => ReferenceEquals(row.Session, session) && row.Context == context && row.Id == id);
            uint changed = _capabilityChanges[context] = sysUpTime();
            if (existing >= 0)
                _capabilities[existing] = _capabilities[existing] with { Description = description, UpTime = changed };
            else
            {
                if (_capabilityIndex == 0) _capabilityIndex = int.MaxValue;
                while (_capabilities.Exists(row => row.Index == _capabilityIndex)) _capabilityIndex--;
                _capabilities.Add(new AgentXCapability(session, context, id, description, _capabilityIndex--, changed));
            }
            Publish();
        }
    }

    /// <summary>A RemoveAgentCaps (§7.1.7): the row this session added, or <c>unknownAgentCaps</c>.</summary>
    public AgentXError RemoveCapabilities(AgentXMasterSession session, string context, Oid id)
    {
        lock (_gate)
        {
            if (_capabilities.RemoveAll(row => ReferenceEquals(row.Session, session) && row.Context == context && row.Id == id) == 0)
                return AgentXError.UnknownAgentCaps;
            _capabilityChanges[context] = sysUpTime();
            Publish();
            return AgentXError.NoAgentXError;
        }
    }

    /// <summary>
    /// A closed session's whole footprint (§7.1.8): its registrations, its index allocations and its sysORTable rows.
    /// The master keeps nothing for a session that is gone; a subagent that comes back registers again.
    /// </summary>
    public void Remove(AgentXMasterSession session)
    {
        lock (_gate)
        {
            if (_regions.RemoveAll(region => ReferenceEquals(region.Session, session)) > 0) RegistrationsChanged = sysUpTime();
            foreach (AgentXCapability row in _capabilities)
                if (ReferenceEquals(row.Session, session)) _capabilityChanges[row.Context] = sysUpTime();
            _capabilities.RemoveAll(row => ReferenceEquals(row.Session, session));
            foreach (AllocatedIndex index in _indexes.Values)
                foreach (SnmpValue value in index.Owners.Where(owner => ReferenceEquals(owner.Value, session)).Select(owner => owner.Key).ToArray())
                    index.Owners.Remove(value);
            Publish();
        }
    }

    // Under the gate: the partition of every context anything is registered in, published whole.
    private void Publish()
    {
        var partitions = new Dictionary<string, AgentXPartition>(StringComparer.Ordinal);
        foreach (string context in _regions.Select(region => region.Context).Concat(_capabilityChanges.Keys).Append(string.Empty).Distinct())
            partitions[context] = AgentXPartition.Build(_regions.Where(region => region.Context == context)
                .Concat(_own(context, _capabilityChanges.ContainsKey(context))));
        Volatile.Write(ref _partitions, partitions);
    }

    // ---- index allocation (§7.1.2, §7.1.3) ----

    private sealed class AllocatedIndex(SmiType type)
    {
        public SmiType Type { get; } = type;
        public Dictionary<SnmpValue, AgentXMasterSession> Owners { get; } = [];
        public HashSet<SnmpValue> Ever { get; } = [];
    }

    /// <summary>
    /// An IndexAllocate (§7.1.2), all or nothing: each binding names an index object and asks for its value, a new
    /// value (never allocated since the master started), or any value not now allocated. The first that cannot be
    /// allocated fails the whole PDU at its position, and nothing is allocated.
    /// </summary>
    public AgentXError Allocate(AgentXMasterSession session, string context, IReadOnlyList<Varbind> requested, AgentXFlags flags, out Varbind[] allocated, out int failedAt)
    {
        allocated = [];
        failedAt = 0;
        lock (_gate)
        {
            var planned = new List<(Oid Name, SnmpValue Value, AllocatedIndex Index)>(requested.Count);
            for (int i = 0; i < requested.Count; i++)
            {
                Varbind asked = requested[i];
                (string, Oid) key = (context, asked.Oid);
                AllocatedIndex index = _indexes.TryGetValue(key, out AllocatedIndex? existing)
                    ? existing
                    : planned.FirstOrDefault(plan => plan.Name == asked.Oid).Index ?? new AllocatedIndex(asked.Value.Type);
                if (!Indexable(asked.Value.Type) || index.Type != asked.Value.Type)
                {
                    failedAt = i + 1;
                    return AgentXError.IndexWrongType;
                }

                bool Taken(SnmpValue value) => index.Owners.ContainsKey(value) || planned.Exists(plan => ReferenceEquals(plan.Index, index) && plan.Value == value);
                SnmpValue? value = (flags & AgentXFlags.NewIndex) != 0
                    ? Generate(index.Type, candidate => Taken(candidate) || index.Ever.Contains(candidate))
                    : (flags & AgentXFlags.AnyIndex) != 0
                        ? Generate(index.Type, Taken)
                        : Taken(asked.Value) ? null : asked.Value;
                if (value is null)
                {
                    failedAt = i + 1;
                    return (flags & (AgentXFlags.NewIndex | AgentXFlags.AnyIndex)) != 0 ? AgentXError.IndexNoneAvailable : AgentXError.IndexAlreadyAllocated;
                }
                planned.Add((asked.Oid, value.Value, index));
            }

            foreach ((Oid name, SnmpValue value, AllocatedIndex index) in planned)
            {
                _indexes.TryAdd((context, name), index);
                index.Owners[value] = session;
                index.Ever.Add(value);
            }
            allocated = [.. planned.Select(plan => new Varbind(plan.Name, plan.Value))];
            return AgentXError.NoAgentXError;
        }
    }

    /// <summary>An IndexDeallocate (§7.1.3), all or nothing: each value must be allocated to this session.</summary>
    public AgentXError Deallocate(AgentXMasterSession session, string context, IReadOnlyList<Varbind> released, out int failedAt)
    {
        failedAt = 0;
        lock (_gate)
        {
            for (int i = 0; i < released.Count; i++)
            {
                if (!_indexes.TryGetValue((context, released[i].Oid), out AllocatedIndex? index)
                    || !index.Owners.TryGetValue(released[i].Value, out AgentXMasterSession? owner)
                    || !ReferenceEquals(owner, session))
                {
                    failedAt = i + 1;
                    return AgentXError.IndexNotAllocated;
                }
            }
            foreach (Varbind release in released) _indexes[(context, release.Oid)].Owners.Remove(release.Value);
            return AgentXError.NoAgentXError;
        }
    }

    // The syntaxes an INDEX clause may name (RFC 2578 §7.7): integer-valued, string-valued, OBJECT IDENTIFIER, IpAddress.
    private static bool Indexable(SmiType type) => type is SmiType.Integer or SmiType.Gauge32 or SmiType.TimeTicks or SmiType.OctetString or SmiType.ObjectIdentifier or SmiType.IpAddress;

    /// <summary>
    /// The lowest value of a syntax that <paramref name="taken"/> refuses: 1, 2, 3… for an integer; the same numbers
    /// spelled as a string, or below the joint ISO/ITU-T root. An IpAddress has no value a master can invent that means anything to
    /// the subagent, so it is allocated only by value.
    /// </summary>
    private static SnmpValue? Generate(SmiType type, Func<SnmpValue, bool> taken)
    {
        long limit = type == SmiType.Integer ? int.MaxValue : uint.MaxValue;
        for (long candidate = 1; candidate <= limit && candidate <= 1_000_000; candidate++)
        {
            SnmpValue? value = type switch
            {
                SmiType.Integer => SnmpValue.Integer(candidate),
                SmiType.Gauge32 => SnmpValue.Gauge32((uint)candidate),
                SmiType.OctetString => SnmpValue.OctetString(Encoding.ASCII.GetBytes(candidate.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                SmiType.TimeTicks => SnmpValue.TimeTicks((uint)candidate),
                SmiType.ObjectIdentifier => SnmpValue.ObjectIdentifier(new Oid([2u, (uint)candidate])),
                _ => null,
            };
            if (value is null) return null;
            if (!taken(value.Value)) return value;
        }
        return null;
    }
}
