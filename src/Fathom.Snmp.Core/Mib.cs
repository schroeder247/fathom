// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Numerics;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// One labeled node of the OID tree that a MIB module registers. Immutable, and ordered by OID — so a
/// sequence of these sorts into tree order with nothing but <see cref="Enumerable.Order{T}(IEnumerable{T})"/>.
/// </summary>
public sealed record MibNode : IComparable<MibNode>, IComparisonOperators<MibNode, MibNode, bool>
{
    /// <summary>The object descriptor, e.g. <c>ifInOctets</c>.</summary>
    public required string Name { get; init; }

    /// <summary>Its object identifier.</summary>
    public required Oid Oid { get; init; }

    /// <summary>The defining module or modules, comma-separated as the corpus records them (<c>IF-MIB,RFC1213-MIB</c>).</summary>
    public string Module { get; init; } = string.Empty;

    /// <summary>
    /// Other descriptors modules give this OID: two modules may each name one arc (a vendor's
    /// <c>acmeSystem ::= { mib-2 1 }</c> beside SNMPv2-MIB's <c>system</c>), and each name resolves to it. Empty when
    /// one name is all it has. <see cref="Name"/> is the first a MIB learned, and is what it is shown as.
    /// </summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>The role in the tree — the SMI macro that registered it.</summary>
    public MibNodeKind Kind { get; init; } = MibNodeKind.Node;

    /// <summary>
    /// Whether this is an <b>object type</b> (RFC 2578 §7) — the only kinds a managed object is an instance
    /// of, and therefore the only ones worth asking an agent for.
    /// </summary>
    public bool IsObjectType => Kind is MibNodeKind.Scalar or MibNodeKind.Table or MibNodeKind.Row or MibNodeKind.Column;

    /// <summary>The base SMI syntax for scalars and columns; <see langword="null"/> for structural nodes.</summary>
    public SmiType? Syntax { get; init; }

    /// <summary>
    /// The SYNTAX clause's declared type name — a textual convention (<c>RowStatus</c>, <c>TruthValue</c>,
    /// <c>DisplayString</c>) or a base type name. The TC is a semantic claim that <see cref="Syntax"/>'s base
    /// type erases, so the name is kept and behaviour consults it.
    /// </summary>
    public string? SyntaxName { get; init; }

    /// <summary>
    /// The octet count of a fixed-size <c>OCTET STRING</c> (<c>MacAddress</c> is six), which RFC 2578 §7.7 encodes in a row's
    /// index with no length before it. The SMIv1 NetworkAddress index is five arcs including its family. Otherwise zero.
    /// </summary>
    public int FixedLength { get; init; }

    /// <summary>The SMI numeric range or OCTET STRING size, including alternatives such as <c>8 | 11</c>.</summary>
    public string? Constraint { get; init; }

    /// <summary>MAX-ACCESS.</summary>
    public SmiAccess Access { get; init; } = SmiAccess.NotAccessible;

    /// <summary>The DISPLAY-HINT (RFC 2579 §3.1), when the corpus carries one.</summary>
    public string? DisplayHint { get; init; }

    /// <summary>The UNITS clause, when there is one.</summary>
    public string? Units { get; init; }

    /// <summary>The DESCRIPTION clause, when it was kept.</summary>
    public string? Description { get; init; }

    /// <summary>The object's DEFVAL expression, when declared. This is metadata and does not supply a missing instance.</summary>
    public string? DefaultValue { get; init; }

    /// <summary>The named numbers of an enumerated INTEGER (<c>up(1), down(2)</c>), in the module's order; empty otherwise.</summary>
    public IReadOnlyList<SmiNamedNumber> Enumeration { get; init; } = [];

    /// <summary>
    /// <b>The INDEX clause — what names a row</b> (RFC 2578 §7.7): the objects whose values, encoded into the
    /// row's trailing arcs, identify it. Empty for anything that is not a conceptual row.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row's index is its identity, and it is the one part of a row that never arrives as a varbind: the
    /// agent puts it in the OID and sends no column for it, because the index columns are
    /// <c>not-accessible</c>. A model that cannot hold the clause therefore cannot decode it, which is why
    /// this member is the architectural half of <b>B1</b> — 449 of 449 shipped tables declare an INDEX, and
    /// until the node could say so, no work in the generator or the reader had anywhere to put it.
    /// </para>
    /// <para>
    /// Order is the module's, because position is what the encoding depends on. An entry may be prefixed
    /// <c>IMPLIED</c>, which changes how the <em>last</em> variable-length index is encoded — see
    /// <see cref="SmiIndex.Implied"/>.
    /// </para>
    /// </remarks>
    public IReadOnlyList<SmiIndex> Index { get; init; } = [];

    /// <summary>
    /// The row this one AUGMENTS (RFC 2578 §7.8), or <see langword="null"/>. An augmenting row has no INDEX
    /// of its own: it is indexed exactly as the row it extends, so its identity resolves through this name.
    /// </summary>
    public string? Augments { get; init; }

    /// <summary>
    /// <b>What this node names, by RFC 2580's conformance clauses</b> (and RFC 2578 §8's): an OBJECT-GROUP's objects,
    /// a NOTIFICATION-GROUP's notifications, a NOTIFICATION-TYPE's varbinds, a MODULE-COMPLIANCE's mandatory groups and
    /// an AGENT-CAPABILITIES statement's included groups. Empty for every other kind. This is what a device that implements a group answers for, and what a
    /// compliance's interface inherits.
    /// </summary>
    public IReadOnlyList<string> Members { get; init; } = [];

    /// <summary>Conditional GROUP clauses of a MODULE-COMPLIANCE, kept apart from mandatory groups (RFC 2580 §5.4.3).</summary>
    public IReadOnlyList<string> ConditionalGroups { get; init; } = [];

    /// <summary>
    /// <b>How this statement refines the objects it covers</b> (RFC 2580): a MODULE-COMPLIANCE's OBJECT clauses (§5.4.4,
    /// the least access and the syntax a compliant implementation may narrow an object to) and an AGENT-CAPABILITIES
    /// statement's VARIATION clauses (§6.5.2, how the agent departs from the definition, down to not implementing it).
    /// Empty for every other kind, and for the built-in corpus, whose index carries the groups but not these clauses: a
    /// module compiled from its text has them.
    /// </summary>
    public IReadOnlyList<SmiRefinement> Refinements { get; init; } = [];

    /// <summary>
    /// <b>Whether this object would accept <paramref name="value"/></b> — RFC 3416 §4.2.5(6)'s question,
    /// asked of the thing that knows the answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A write is refused with <c>wrongValue(10)</c> when the value "could under no circumstances be assigned
    /// to the variable". The SMI states those circumstances on the object — an enumeration, a range, a SIZE —
    /// so the object is where the question belongs; a responder that asked three separate questions would be
    /// restating the MIB in code, and would drift from it.
    /// </para>
    /// </remarks>
    /// <param name="value">The value a SET proposes to assign.</param>
    public bool Admits(SnmpValue value) => Validate(value) == SnmpErrorStatus.NoError;

    internal SnmpErrorStatus Validate(SnmpValue value)
    {
        if (value.Type is SmiType.Null or SmiType.NoSuchObject or SmiType.NoSuchInstance or SmiType.EndOfMibView)
            return SnmpErrorStatus.WrongType;
        if (value.Type == SmiType.Integer && value.AsInt64() is < int.MinValue or > int.MaxValue)
            return SnmpErrorStatus.WrongValue;
        if (value.Type == SmiType.Integer && Enumeration.Count != 0 && !Enumeration.Any(named => named.Value == value.AsInt64()))
            return SnmpErrorStatus.WrongValue;
        bool size = value.Type == SmiType.OctetString;
        if (size && value.AsBytes().Length > ushort.MaxValue) return SnmpErrorStatus.WrongLength;
        if (size && Enumeration.Count > 0)
        {
            ReadOnlySpan<byte> bits = value.AsBytes();
            long highest = Enumeration.Max(bit => bit.Value);
            if (highest < 0 || highest / 8 + 1 != bits.Length) return SnmpErrorStatus.WrongLength;
            for (int position = 0; position < bits.Length * 8; position++)
                if ((bits[position / 8] & (128 >> (position % 8))) != 0 && !Enumeration.Any(bit => bit.Value == position))
                    return SnmpErrorStatus.WrongValue;
        }
        if (size && FixedLength > 0 && value.AsBytes().Length != FixedLength) return SnmpErrorStatus.WrongLength;
        if (Constraint is null) return SnmpErrorStatus.NoError;
        decimal number;
        switch (value.Type)
        {
            case SmiType.OctetString: number = value.AsBytes().Length; break;
            case SmiType.Integer: number = value.AsInt64(); break;
            case SmiType.Gauge32 or SmiType.Counter32 or SmiType.Counter64 or SmiType.TimeTicks: number = value.AsUInt64(); break;
            default: return SnmpErrorStatus.NoError;
        }

        ReadOnlySpan<char> range = Constraint;
        foreach (Range part in range.SplitAny("|,"))
        {
            ReadOnlySpan<char> item = range[part];
            int dots = item.IndexOf("..", StringComparison.Ordinal);
            if (!Bound(dots < 0 ? item : item[..dots], out decimal low) ||
                !Bound(dots < 0 ? item : item[(dots + 2)..], out decimal high))
                return SnmpErrorStatus.NoError; // Unresolved symbolic bounds cannot establish a violation.
            if (number >= low && number <= high) return SnmpErrorStatus.NoError;
        }

        return size ? SnmpErrorStatus.WrongLength : SnmpErrorStatus.WrongValue;

        static bool Bound(ReadOnlySpan<char> text, out decimal bound)
        {
            text = text.Trim();
            if (text.StartsWith("SIZE", StringComparison.Ordinal)) text = text[4..].Trim();
            text = text.Trim("() ");
            if (text.Length < 4 || text[0] != '\'' || text[^2] != '\'' || text[^1] is not ('H' or 'B'))
                return decimal.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out bound);
            int radix = text[^1] == 'H' ? 16 : 2;
            bound = 0;
            foreach (char digit in text[1..^2])
            {
                int value = digit switch { >= '0' and <= '9' => digit - '0', >= 'A' and <= 'F' => digit - 'A' + 10, _ => -1 };
                if (value < 0 || value >= radix || bound > ulong.MaxValue) return false;
                bound = bound * radix + value;
            }
            return true;
        }
    }

    /// <summary>Order by OID, so a sorted sequence of nodes is the tree.</summary>
    /// <param name="other">The node to compare against.</param>
    public int CompareTo(MibNode? other) => other is null ? 1 : Oid.CompareTo(other.Oid);

    /// <summary>Tree order, by OID (null sorts first, as <see cref="Comparer{T}.Default"/> has it).</summary>
    public static bool operator <(MibNode left, MibNode right) => Comparer<MibNode>.Default.Compare(left, right) < 0;
    /// <summary>Tree order, by OID.</summary>
    public static bool operator >(MibNode left, MibNode right) => Comparer<MibNode>.Default.Compare(left, right) > 0;
    /// <summary>Tree order, by OID.</summary>
    public static bool operator <=(MibNode left, MibNode right) => Comparer<MibNode>.Default.Compare(left, right) <= 0;
    /// <summary>Tree order, by OID.</summary>
    public static bool operator >=(MibNode left, MibNode right) => Comparer<MibNode>.Default.Compare(left, right) >= 0;

    /// <summary>A node is a reference to itself, so a MIB lookup drops straight into a plan.</summary>
    /// <param name="node">The node.</param>
    public static implicit operator SnmpObjectReference(MibNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new SnmpObjectReference(node.Name, node.Oid);
    }

    /// <summary>This node as an object reference.</summary>
    public SnmpObjectReference ToSnmpObjectReference() => this;
}

/// <summary>Turning a MIB selection into the object-reference currency every builder takes.</summary>
public static class MibNodes
{
    /// <summary>
    /// A selection of nodes as references: <c>env.Mibs.Where(n => n.Name.StartsWith("if")).ToRefs()</c>. The
    /// sequence form of the node's implicit conversion, which C# cannot apply element-wise (an array is not
    /// covariant through a user-defined conversion), so a <c>params SnmpObjectReference[]</c> verb takes a
    /// LINQ query over the corpus in one call.
    /// </summary>
    /// <param name="nodes">The nodes.</param>
    public static SnmpObjectReference[] ToRefs(this IEnumerable<MibNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return [.. nodes.Select(node => node.ToSnmpObjectReference())];
    }
}

/// <summary>
/// A name no loaded MIB knows. Thrown where the caller wrote it, rather than letting an empty OID go out and
/// an empty result come back — which reads as "the agent has nothing" instead of "you made a typo".
/// </summary>
public sealed class SnmpUnknownObjectException : Fathom.Snmp.SnmpException
{
    /// <summary>The name that could not be resolved.</summary>
    public string ObjectName { get; }

    /// <summary>What it most likely meant, nearest first (<see cref="SnmpMib.Suggest"/>); none when nothing is near.</summary>
    public IReadOnlyList<string> Suggestions { get; } = [];

    /// <summary>Create the exception.</summary>
    /// <param name="objectName">The name that could not be resolved.</param>
    public SnmpUnknownObjectException(string objectName)
        : base($"no loaded MIB defines '{objectName}'; load the module that does, or write the OID")
        => ObjectName = objectName;

    /// <summary>Create the exception, saying what the name most likely meant.</summary>
    /// <param name="objectName">The name that could not be resolved.</param>
    /// <param name="suggestions">What it most likely meant, nearest first.</param>
    public SnmpUnknownObjectException(string objectName, IReadOnlyList<string> suggestions)
        : base(suggestions is { Count: > 0 }
            ? $"no loaded MIB defines '{objectName}' (did you mean {string.Join(", ", suggestions)}?); load the module that does, or write the OID"
            : $"no loaded MIB defines '{objectName}'; load the module that does, or write the OID")
    {
        ObjectName = objectName;
        Suggestions = suggestions ?? [];
    }

    /// <summary>Create the exception.</summary>
    /// <param name="objectName">The name that could not be resolved.</param>
    /// <param name="message">The message.</param>
    public SnmpUnknownObjectException(string objectName, string message) : base(message) => ObjectName = objectName;

    /// <summary>Create the exception.</summary>
    public SnmpUnknownObjectException() : base("the object name could not be resolved") => ObjectName = string.Empty;

    /// <summary>Create the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public SnmpUnknownObjectException(string message, Exception innerException)
        : base(message, innerException) => ObjectName = string.Empty;
}
