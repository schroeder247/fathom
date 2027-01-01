// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>The cells of a corpus index row, read one way.</b> The run time reads the shipped index into nodes
/// (<see cref="MibIndex"/>), and the build emits a compiled module's nodes from the same rows
/// (<c>MibModuleEmitter</c>, which links this file as it links <see cref="SmiParser"/>). One reader for both
/// halves, so a compiled module and the corpus it was compiled from cannot disagree about a node.
/// </summary>
/// <remarks>
/// The base syntax column is not here: it reduces to <c>SmiType</c>, which <c>Fathom.Snmp.Wire</c> declares and the
/// generator cannot reference. Every value the shipped corpus holds in that column starts with a base type's own
/// name, where the generator's reduction and <see cref="MibIndex"/>'s agree, and a test holds them to it.
/// </remarks>
internal static class MibIndexCells
{
    // Both the compact index (OCTET STRING (0..255)) and the SMI spelling (SIZE (0..255)).
    internal static string? Constraint(string? syntax)
    {
        if (syntax is null || syntax.Contains('{', StringComparison.Ordinal)) return null;
        int start = syntax.IndexOf('(', StringComparison.Ordinal), end = syntax.AsSpan().LastIndexOf(')');
        if (start < 0 || end <= start) return null;
        string range = syntax.Substring(start + 1, end - start - 1).Trim();
        if (range.StartsWith("SIZE", StringComparison.Ordinal)) range = range[4..].Trim().Trim('(', ')').Trim();
        return range.Length == 0 ? null : range;
    }

    // Do not inherit the refinement of an arbitrary object using the same convention.
    internal static string? ConventionConstraint(string name) => name switch
    {
        "DisplayString" or "SnmpAdminString" => "0..255",
        "TestAndIncr" or "TimeInterval" => "0..2147483647",
        "TAddress" => "1..255",
        "DateAndTime" => "8 | 11",
        "MacAddress" or "TransportAddressIPv4" => "6",
        "InetAddressIPv4" => "4",
        "InetAddressIPv4z" => "8",
        "InetAddressIPv6" => "16",
        "InetAddressIPv6z" => "20",
        "TransportAddressIPv6" => "18",
        "TransportAddressIPv4z" => "10",
        "TransportAddressIPv6z" => "22",
        _ => null,
    };

    /// <summary>The <c>kind</c> column — the SMI macro that registered the node.</summary>
    /// <param name="kind">The cell.</param>
    public static MibNodeKind Kind(string? kind) => kind switch
    {
        "scalar" => MibNodeKind.Scalar,
        "table" => MibNodeKind.Table,
        "row" => MibNodeKind.Row,
        "column" => MibNodeKind.Column,
        "notification" or "notification-type" => MibNodeKind.Notification,
        "identity" or "module-identity" => MibNodeKind.ModuleIdentity,
        "object-identity" => MibNodeKind.ObjectIdentity,
        "group" or "object-group" => MibNodeKind.ObjectGroup,
        "notification-group" => MibNodeKind.NotificationGroup,
        "compliance" or "module-compliance" => MibNodeKind.ModuleCompliance,
        "agent-capabilities" => MibNodeKind.AgentCapabilities,
        _ => MibNodeKind.Node,          // a bare OBJECT IDENTIFIER, or a macro this reader does not know
    };

    /// <summary>The <c>objects</c> column, or a parsed clause in its form: names, comma-joined; empty when the cell is.</summary>
    /// <param name="cell">The cell.</param>
    public static List<string> Names(string? cell)
        => string.IsNullOrEmpty(cell) ? [] : [.. cell!.Split(',').Select(name => name.Trim()).Where(name => name.Length > 0)];

    /// <summary>The <c>access</c> column — MAX-ACCESS.</summary>
    /// <param name="access">The cell.</param>
    public static SmiAccess Access(string? access) => access switch
    {
        "read-only" => SmiAccess.ReadOnly,
        "read-write" => SmiAccess.ReadWrite,
        "read-create" => SmiAccess.ReadCreate,
        "accessible-for-notify" => SmiAccess.AccessibleForNotify,
        _ => SmiAccess.NotAccessible,
    };

    /// <summary>The <c>enums</c> column — <c>1=up,2=down</c> — as named numbers; empty when the cell is.</summary>
    /// <param name="cell">The cell.</param>
    public static List<SmiNamedNumber> Enumeration(string? cell)
    {
        if (cell is not { Length: > 0 }) return [];
        var numbers = new List<SmiNamedNumber>();
        foreach (string pair in cell.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && long.TryParse(pair.AsSpan(0, eq), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long value))
                numbers.Add(new SmiNamedNumber(pair[(eq + 1)..], value));
        }

        return numbers;
    }

    /// <summary>
    /// The octet count of a fixed-size <c>OCTET STRING</c> — <c>OCTET STRING (6)</c>, <c>OCTET STRING (SIZE (6))</c>, a
    /// <c>MacAddress</c> — which RFC 2578 §7.7 encodes in an INDEX with no length prefix; zero for a variable one.
    /// </summary>
    /// <param name="syntax">The clause, whose type is an octet string or a convention that reduces to one.</param>
    public static int FixedLength(string syntax)
    {
        string? range = Constraint(syntax) ?? ConventionConstraint(syntax);
        if (range is null) return 0;
        int dots = range.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            string bound = range[..dots].Trim();
            if (bound != range[(dots + 2)..].Trim()) return 0;
            range = bound;
        }
        return int.TryParse(range, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int octets) ? octets : 0;
    }

    /// <summary>
    /// The <c>index</c> column — <c>ifIndex</c>, <c>lldpLocPortNum,lldpXdot1LocVlanId</c>,
    /// <c>IMPLIED adslLineConfProfileName</c> — in the module's order, kept, because the position of an index
    /// object is what its encoding depends on.
    /// </summary>
    /// <param name="cell">The cell.</param>
    public static List<SmiIndex> Index(string? cell)
    {
        if (cell is not { Length: > 0 }) return [];
        var index = new List<SmiIndex>();
        foreach (string entry in cell.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            index.Add(entry.StartsWith("IMPLIED ", StringComparison.Ordinal)
                ? new SmiIndex(entry["IMPLIED ".Length..].Trim(), Implied: true)
                : new SmiIndex(entry));
        return index;
    }
}
