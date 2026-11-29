// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// Reads a MIB corpus from a tab-separated descriptor index — the format
/// <c>name·oid·modules·kind·syntax·tc·enums·access·units·displayhint·…</c>. This is how the standard RFC
/// corpus ships (embedded) and how any externally-parsed module, vendor MIBs included, is imported.
/// </summary>
/// <remarks>
/// This is the <i>fast</i> path, not the only one: the standard corpus ships pre-parsed so that starting a
/// process costs a table read rather than an ASN.1 parse of the whole RFC set. A module that has not been
/// through it is read at runtime by <see cref="SmiImporter"/>, which is what an operator with a vendor
/// switch actually has.
/// </remarks>
public static class MibIndex
{
    /// <summary>Load the embedded standard RFC corpus.</summary>
    public static IReadOnlyList<MibNode> LoadEmbedded()
    {
        Assembly assembly = typeof(MibIndex).Assembly;
        string resource = assembly.GetManifestResourceNames()
            .Single(name => name.EndsWith("mib-index.tsv", StringComparison.Ordinal));

        using Stream stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return Parse(reader);
    }

    /// <summary>Read an index from a file.</summary>
    /// <param name="path">The <c>.tsv</c> to read.</param>
    public static IReadOnlyList<MibNode> Load(string path)
    {
        using var reader = new StreamReader(path);
        return Parse(reader);
    }

    /// <summary>Read an index from a reader. Blank lines and <c>#</c> comments are skipped.</summary>
    /// <param name="reader">The source.</param>
    public static IReadOnlyList<MibNode> Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var nodes = new List<MibNode>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;

            string[] fields = line.Split('\t');

            // Only through `syntax` is required; every column after it is optional. Two readers of one
            // format disagreeing on that once meant an index written to the generator's rules loaded here as
            // ZERO nodes — the file read, every row dropped, and no error anywhere.
            if (fields.Length < 5 || fields[0].Length == 0) continue;
            if (!Oid.TryParse(fields[1], out Oid oid)) continue;      // a bad row is skipped, not thrown over

            nodes.Add(new MibNode
            {
                Name = fields[0],
                Oid = oid,
                Module = fields[2],
                Kind = ParseKind(fields[3]),
                Syntax = ParseSyntax(fields[4]),
                SyntaxName = Field(fields, 5),
                Enumeration = ParseEnumeration(Field(fields, 6)),
                Access = ParseAccess(Field(fields, 7)),
                Units = Field(fields, 8),
                DisplayHint = Field(fields, 9),
                Index = ParseIndex(Field(fields, 10)),
                Augments = Field(fields, 11),
                Description = Field(fields, 14),
            });
        }

        return nodes;
    }

    /// <summary>The <c>1=up,2=down</c> column as named numbers; empty when the cell is.</summary>
    // "ifIndex" / "lldpLocPortNum,lldpXdot1LocVlanId" / "IMPLIED adslLineConfProfileName" -- the module's
    // order, kept, because the position of an index object is what its encoding depends on.
    internal static List<SmiIndex> ParseIndex(string? cell)
    {
        if (string.IsNullOrEmpty(cell)) return [];
        var index = new List<SmiIndex>();
        foreach (string entry in cell.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            index.Add(entry.StartsWith("IMPLIED ", StringComparison.Ordinal)
                ? new SmiIndex(entry["IMPLIED ".Length..].Trim(), Implied: true)
                : new SmiIndex(entry));
        return index;
    }

    private static List<SmiNamedNumber> ParseEnumeration(string? cell)
    {
        if (string.IsNullOrEmpty(cell)) return [];
        var numbers = new List<SmiNamedNumber>();
        foreach (string pair in cell.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0 && long.TryParse(pair.AsSpan(0, eq), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long value))
                numbers.Add(new SmiNamedNumber(pair[(eq + 1)..], value));
        }

        return numbers;
    }

    /// <summary>An optional column, or null when the row is shorter than that or the cell is blank.</summary>
    private static string? Field(string[] fields, int index)
        => index < fields.Length && fields[index].Length > 0 ? fields[index] : null;

    private static MibNodeKind ParseKind(string kind) => kind switch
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

    private static SmiAccess ParseAccess(string? access) => access switch
    {
        "read-only" => SmiAccess.ReadOnly,
        "read-write" => SmiAccess.ReadWrite,
        "read-create" => SmiAccess.ReadCreate,
        "accessible-for-notify" => SmiAccess.AccessibleForNotify,
        _ => SmiAccess.NotAccessible,
    };

    private static readonly System.Buffers.SearchValues<char> SyntaxHeadEnd = System.Buffers.SearchValues.Create(" \t\r\n({");

    /// <summary>
    /// Reduce a SYNTAX clause to its base type. The clause carries ranges and textual conventions
    /// (<c>OCTET STRING (0..255)</c>, <c>DisplayString</c>); what goes on the wire is the base type, and the
    /// convention is kept separately in <see cref="MibNode.SyntaxName"/> because it is a claim the base type
    /// erases.
    /// </summary>
    // The clause's type is its head -- the whole first word, or the two-word OBJECT IDENTIFIER / OCTET STRING --
    // never a prefix of it: `IpAddressOriginTC` is a convention, not an IpAddress, and `CounterBasedGauge64`
    // a convention, not a Counter32 (M9). What follows the head (a range, a size, labels) narrows the type.
    internal static SmiType? ParseSyntax(string syntax)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        ReadOnlySpan<char> text = syntax.AsSpan().Trim();
        if (text.StartsWith("OBJECT IDENTIFIER", StringComparison.Ordinal)) return SmiType.ObjectIdentifier;
        if (text.StartsWith("OCTET STRING", StringComparison.Ordinal)) return SmiType.OctetString;
        int end = text.IndexOfAny(SyntaxHeadEnd);
        return (end < 0 ? text : text[..end]) switch
        {
            "Counter64" => SmiType.Counter64,
            "Counter32" or "Counter" => SmiType.Counter32,
            "TimeTicks" => SmiType.TimeTicks,
            "Gauge32" or "Gauge" or "Unsigned32" => SmiType.Gauge32,
            "IpAddress" => SmiType.IpAddress,
            "Opaque" => SmiType.Opaque,
            "BITS" or "DisplayString" => SmiType.OctetString,
            "INTEGER" or "Integer32" => SmiType.Integer,
            _ => null,                   // an unrecognised textual convention; the tc column still has it
        };
    }
}
