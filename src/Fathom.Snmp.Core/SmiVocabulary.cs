// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

// The vocabulary of the SMI language itself: what a declaration says about an object (its role and its
// access) and what went wrong reading one. It is deliberately free of the runtime model -- no Oid, no
// MibNode, no generic math -- because SmiParser is compiled into Fathom.Snmp.Mib.Generator as well as into
// Fathom.Snmp.Core, so a MIB file can be read at compile time by the same parser that reads it at run time.
// One parser, one vocabulary, one truth (CONVENTIONS 2a: a second model beside the model always rots).

/// <summary>MAX-ACCESS of a MIB object (RFC 2578 §7.3).</summary>
public enum SmiAccess
{
    /// <summary>not-accessible — structural OIDs and index columns, which have no instance on the wire.</summary>
    NotAccessible,

    /// <summary>accessible-for-notify — readable only as a varbind of a notification.</summary>
    AccessibleForNotify,

    /// <summary>read-only.</summary>
    ReadOnly,

    /// <summary>read-write.</summary>
    ReadWrite,

    /// <summary>read-create — writable, and writable into existence (RFC 2579 §2.6).</summary>
    ReadCreate,
}

/// <summary>
/// What a node of the OID tree is — the SMI macro that registered it (RFC 2578, RFC 2580). The four
/// OBJECT-TYPE shapes (<see cref="Scalar"/>, <see cref="Table"/>, <see cref="Row"/>, <see cref="Column"/>)
/// are the object types: the only kinds that carry a syntax and have a value on the wire. Everything else is
/// structure, identity or conformance.
/// </summary>
public enum MibNodeKind
{
    /// <summary>A bare OBJECT IDENTIFIER assignment (RFC 2578 §3.5) — a labeled branch with no syntax.</summary>
    Node,

    /// <summary>A scalar object (RFC 2578 §7.1.12): an OBJECT-TYPE whose single instance is <c>.0</c>.</summary>
    Scalar,

    /// <summary>A conceptual table: an OBJECT-TYPE whose SYNTAX is <c>SEQUENCE OF</c> rows.</summary>
    Table,

    /// <summary>A conceptual row — the <c>SEQUENCE</c> whose members are the columns.</summary>
    Row,

    /// <summary>A columnar object under a row; its instances are named by the row's INDEX.</summary>
    Column,

    /// <summary>A NOTIFICATION-TYPE (RFC 2578 §8) — what a trap or inform carries.</summary>
    Notification,

    /// <summary>A MODULE-IDENTITY (RFC 2578 §5) — the node a module registers to identify itself.</summary>
    ModuleIdentity,

    /// <summary>An OBJECT-IDENTITY (RFC 2578 §6) — a registered OID with a description but no value.</summary>
    ObjectIdentity,

    /// <summary>An OBJECT-GROUP (RFC 2580 §3) — a conformance group of object types.</summary>
    ObjectGroup,

    /// <summary>A NOTIFICATION-GROUP (RFC 2580 §4).</summary>
    NotificationGroup,

    /// <summary>A MODULE-COMPLIANCE (RFC 2580 §5) — a compliance statement over groups.</summary>
    ModuleCompliance,

    /// <summary>An AGENT-CAPABILITIES (RFC 2580 §6) — what one agent implementation supports.</summary>
    AgentCapabilities,
}

/// <summary>How serious a MIB import problem is.</summary>
public enum SmiSeverity
{
    /// <summary>A definition was skipped or a reference went unresolved — the rest of the corpus is still usable.</summary>
    Warning,
    /// <summary>A whole module could not be read or parsed — nothing from it was imported.</summary>
    Error,
}

/// <summary>
/// One problem found while parsing or resolving MIB text — the "compiler diagnostic" of the importer. A
/// clean import produces none; a real-world corpus produces a handful (a vendor MIB that references a symbol
/// it never imports, an assignment whose OID clause the pragmatic parser can't read). Collect them by passing
/// a list to <see cref="SmiParser.ParseModule(string, string, System.Collections.Generic.ICollection{SmiDiagnostic})"/>,
/// <see cref="SmiImporter.Import"/>/<see cref="SmiImporter.Resolve"/>, or use
/// <see cref="MibDirectoryLoader.LoadWithDiagnostics"/> which bundles them with the resolved nodes.
/// </summary>
/// <param name="Severity">Whether the whole module was lost (<see cref="SmiSeverity.Error"/>) or just one definition/reference (<see cref="SmiSeverity.Warning"/>).</param>
/// <param name="Module">The MIB module the problem was found in.</param>
/// <param name="Message">A human-readable description of what went wrong.</param>
/// <param name="Symbol">The offending object/definition name, when known.</param>
public sealed record SmiDiagnostic(SmiSeverity Severity, string Module, string Message, string? Symbol = null)
{
    /// <summary>
    /// The line of the source text the problem is at, counted from 1, when the parser found it in the text (a clause it
    /// could not read, a string never closed); null for what resolution found (an anchor or a type no module defines).
    /// </summary>
    public int? Line { get; init; }

    /// <inheritdoc/>
    public override string ToString()
    {
        string at = Line is int line ? $"{Module} line {line}" : Module;
        return Symbol is null
            ? $"{Severity}: {at}: {Message}"
            : $"{Severity}: {at}: {Symbol}: {Message}";
    }
}

/// <summary>
/// One named number of an SMI enumeration — the <c>up(1)</c> of
/// <c>SYNTAX INTEGER { up(1), down(2), testing(3) }</c> (RFC 2578 §7.1.1). A MIB writes an enumeration
/// exactly where C# would write an <see langword="enum"/>, which is why the generator can emit one.
/// </summary>
/// <param name="Name">The label as the module spells it, e.g. <c>up</c>.</param>
/// <param name="Value">The number it stands for.</param>
public sealed record SmiNamedNumber(string Name, long Value);

/// <summary>
/// One entry of an INDEX clause (RFC 2578 §7.7) — the object that contributes it, and whether the module
/// marked it <c>IMPLIED</c>.
/// </summary>
/// <remarks>
/// <c>IMPLIED</c> may only appear on the last index object and only where that object is variable-length. It
/// says the length prefix is omitted because the rest of the OID is the value — so decoding the final index
/// depends on this flag, and a decoder that ignored it would mis-split every row of the 24 tables that use it.
/// </remarks>
/// <param name="Name">The indexing object's descriptor.</param>
/// <param name="Implied">Whether the clause marked it <c>IMPLIED</c>.</param>
public sealed record SmiIndex(string Name, bool Implied = false)
{
    /// <summary>The clause as the module wrote it — <c>IMPLIED ifName</c> or <c>ifIndex</c>.</summary>
    public override string ToString() => Implied ? "IMPLIED " + Name : Name;
}

/// <summary>
/// One <c>TEXTUAL-CONVENTION</c> (RFC 2579 §3) — a name a module gives to a base type, with the display
/// hint that says how its values are meant to be read.
/// </summary>
/// <remarks>
/// <para>
/// RFC 2578 §7.1 is what makes these always resolvable: <i>"The data structure must be one of the
/// following: a base type, the BITS construct, or a textual convention… A textual convention is a
/// newly-defined type defined as a <b>sub-type of a base type</b>."</i> So the set of type <i>names</i> a
/// MIB may use is open — any module may coin one, and vendors do constantly — while the set of things they
/// can ultimately BE is closed by the <c>ObjectSyntax</c> CHOICE. Every convention reduces, and the
/// reduction always terminates in that closed set.
/// </para>
/// <para>
/// That single sentence is why this SDK is shaped as it is: the wire half can be a <b>closed</b> set of C#
/// types, because the RFC closed it; the MIB half must <b>resolve</b> rather than enumerate, because the
/// RFC deliberately left naming open. A convention is a claim about meaning laid over a base type, and only
/// the base type reaches the wire.
/// </para>
/// </remarks>
/// <param name="Name">The convention's name as the module spells it (<c>DisplayString</c>, <c>RowStatus</c>).</param>
/// <param name="Syntax">Its SYNTAX clause verbatim — a base type, or another convention to resolve through.</param>
/// <param name="DisplayHint">The DISPLAY-HINT (RFC 2579 §3.1), when it carries one.</param>
public sealed record SmiTextualConvention(string Name, string Syntax, string? DisplayHint);
