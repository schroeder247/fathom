// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A MIB never invents a type.</b> RFC 2578 §7.1 closes the set of value types in the
/// <c>ObjectSyntax</c> CHOICE and then says what everything else is: <i>"The data structure must be one of
/// the following: a base type, the BITS construct, or a textual convention… A textual convention is a
/// newly-defined type defined as a sub-type of a base type."</i>
/// </summary>
/// <remarks>
/// <para>
/// So a module only ever <b>names</b> those types, <b>constrains</b> them, and <b>arranges</b> them into a
/// tree and into tables. That is what makes the two halves of this SDK the shapes they are: the wire half is
/// a closed set of C# types because the RFC closed it, and the MIB half must <i>resolve</i> rather than
/// enumerate because the RFC deliberately left naming open. The reduction always terminates.
/// </para>
/// <para>
/// It was not being done. A SYNTAX clause naming a convention resolved to nothing, so 456 objects in the
/// standard corpus lost the base type they are — and with it the encoding of a SET, the value type of an
/// exported template, and the display hint. Silently: the import reported no problem at all.
/// </para>
/// </remarks>
public sealed class MibTypeResolutionTests
{
    /// <summary>
    /// One module exercising every shape the resolver has to handle: a convention over a base type, a
    /// convention over a convention, a UNITS clause, and a convention nothing defines.
    /// </summary>
    private const string AcmeMib = """
        ACME-TC-MIB DEFINITIONS ::= BEGIN

        AcmeString ::= TEXTUAL-CONVENTION
            DISPLAY-HINT "255a"
            STATUS       current
            DESCRIPTION  "Text, with a hint. The word SYNTAX appears here on purpose."
            SYNTAX       OCTET STRING (SIZE (0..255))

        AcmeIndex ::= TEXTUAL-CONVENTION
            DISPLAY-HINT "d"
            STATUS       current
            DESCRIPTION  "A one-based index."
            SYNTAX       Integer32 (1..2147483647)

        AcmeIndexOrZero ::= TEXTUAL-CONVENTION
            STATUS       current
            DESCRIPTION  "The same, or zero -- and it carries no hint of its own."
            SYNTAX       AcmeIndex

        acmeName OBJECT-TYPE
            SYNTAX      AcmeString
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "A name."
            ::= { enterprises 32473 1 }

        acmeSpeed OBJECT-TYPE
            SYNTAX      Gauge32
            UNITS       "bits per second"
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "A rate."
            ::= { enterprises 32473 2 }

        acmePort OBJECT-TYPE
            SYNTAX      AcmeIndexOrZero
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "An index, two conventions deep."
            ::= { enterprises 32473 3 }

        acmeMystery OBJECT-TYPE
            SYNTAX      NeverDefinedAnywhere
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "A convention nothing in this import defines."
            ::= { enterprises 32473 4 }

        END
        """;

    private static MibImportResult Import() => SmiImporter.Import([("ACME-TC-MIB", AcmeMib)], SnmpMib.Default);

    private static MibNode Node(string name) => Assert.Single(Import().Nodes, n => n.Name == name);

    // ── a convention reduces to the base type it is ────────────────────────────────────────────────

    [Theory]
    [InlineData(-3, false)]
    [InlineData(-2, true)]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void A_signed_range_and_a_single_value_leave_the_gap_closed(int candidate, bool admitted)
    {
        var node = new MibNode { Name = "delta", Oid = Oid.Parse("1.3.6.1.4.1.32473.1"), Syntax = SmiType.Integer, Constraint = "-2..-1 | 1" };

        Assert.Equal(admitted, node.Admits(SnmpValue.Integer(candidate)));
    }

    [Fact]
    public void An_unsigned_range_accepts_the_largest_Gauge32()
    {
        var node = new MibNode { Name = "speed", Oid = Oid.Parse("1.3.6.1.4.1.32473.2"), Syntax = SmiType.Gauge32, Constraint = "2147483648..4294967295" };

        Assert.False(node.Admits(SnmpValue.Gauge32(int.MaxValue)));
        Assert.True(node.Admits(SnmpValue.Gauge32(uint.MaxValue)));
    }

    [Fact]
    public void A_size_constraint_counts_octets_in_a_multibyte_name()
    {
        MibNode name = Node("acmeName");
        string prefix = new('é', 127);

        Assert.True(name.Admits(SnmpValue.OctetString(prefix + "x")));
        Assert.False(name.Admits(SnmpValue.OctetString(prefix + "é")));
    }

    /// <summary>A convention over a base type resolves to that base type, and brings its hint with it.</summary>
    [Fact]
    public void A_textual_convention_resolves_to_the_base_type_it_is()
    {
        MibNode name = Node("acmeName");

        Assert.Equal(SmiType.OctetString, name.Syntax);
        Assert.Equal("0..255", name.Constraint);
        Assert.True(name.Admits(SnmpValue.OctetString(new byte[255])));
        Assert.False(name.Admits(SnmpValue.OctetString(new byte[256])));
        Assert.Equal("AcmeString", name.SyntaxName);   // the claim about meaning is kept; the base type erases it
        Assert.Equal("255a", name.DisplayHint);
    }

    /// <summary>
    /// A convention defined over another convention resolves through it, and inherits the hint of the
    /// nearest one that carries a hint — <c>AcmeIndexOrZero</c> declares none, so <c>AcmeIndex</c>'s stands.
    /// </summary>
    [Fact]
    public void A_convention_over_a_convention_resolves_through_it()
    {
        MibNode port = Node("acmePort");

        Assert.Equal(SmiType.Integer, port.Syntax);
        Assert.Equal("AcmeIndexOrZero", port.SyntaxName);
        Assert.Equal("d", port.DisplayHint);
    }

    /// <summary>A UNITS clause (RFC 2578 §7.5) reaches the object; it is what makes an exported graph labelled.</summary>
    [Fact]
    public void A_units_clause_reaches_the_object()
    {
        MibNode speed = Node("acmeSpeed");

        Assert.Equal(SmiType.Gauge32, speed.Syntax);
        Assert.Equal("bits per second", speed.Units);
    }

    /// <summary>
    /// <b>A standard convention a vendor module imports is the one the corpus knows.</b> A module that writes
    /// <c>SYNTAX TruthValue</c> imports it from SNMPv2-TC, which the shipped corpus holds as the objects it types,
    /// not as text to parse. The object used to have no type at all, so writing <c>true</c> to it went out as four
    /// ASCII octets and the agent answered wrongType; now it is the INTEGER the convention is, with its labels and
    /// its hint.
    /// </summary>
    [Fact]
    public void A_standard_convention_a_vendor_module_imports_types_its_objects()
    {
        const string Vendor = """
            ACME-SWITCH-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, enterprises FROM SNMPv2-SMI
                    TruthValue, MacAddress FROM SNMPv2-TC;
            acmeEnable OBJECT-TYPE
                SYNTAX      TruthValue
                MAX-ACCESS  read-write
                STATUS      current
                DESCRIPTION "Whether the port forwards."
                ::= { enterprises 32474 1 }
            acmeBaseMac OBJECT-TYPE
                SYNTAX      MacAddress
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "The chassis address."
                ::= { enterprises 32474 2 }
            END
            """;
        MibImportResult imported = SmiImporter.Import([("ACME-SWITCH-MIB", Vendor)], SnmpMib.Default);
        SnmpMib mib = SnmpMib.Default.With(imported.Nodes);
        MibNode enable = Assert.Single(imported.Nodes, n => n.Name == "acmeEnable");
        MibNode mac = Assert.Single(imported.Nodes, n => n.Name == "acmeBaseMac");

        Assert.Equal(SmiType.Integer, enable.Syntax);
        Assert.Equal(SnmpValue.Integer(1), mib.Parse("true", enable));
        Assert.Equal("false", mib.Format(SnmpValue.Integer(2), enable));
        Assert.Equal(SmiType.OctetString, mac.Syntax);
        Assert.Equal([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E], mib.Parse(mib.Format(SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E]), mac), mac).AsBytes().ToArray());
        Assert.DoesNotContain(imported.Diagnostics, d => d.Symbol is "acmeEnable" or "acmeBaseMac");
    }

    /// <summary>
    /// A convention's SYNTAX is one type expression however the module lays it out: alone on its line, with a
    /// blank line among its labels, its closing brace in the first column, its SIZE on the next line. It was read
    /// as the rest of the line and the lines indented under it, so each of these lost labels or took the next
    /// definition's words.
    /// </summary>
    [Fact]
    public void A_conventions_syntax_is_read_by_structure_not_by_line()
    {
        const string Laid = """
            ACME-LAYOUT-MIB DEFINITIONS ::= BEGIN
            AcmeState ::= TEXTUAL-CONVENTION
                STATUS      current
                DESCRIPTION "A state."
                SYNTAX
                    INTEGER {
                        on(1),

                        off(2)
            }
            AcmeLabel ::= TEXTUAL-CONVENTION
                STATUS      current
                DESCRIPTION "A label."
                SYNTAX      OCTET STRING
                    (SIZE (0..32))
            acmeState OBJECT-TYPE
                SYNTAX      AcmeState
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "x"
                ::= { enterprises 32475 1 }
            END
            """;
        SmiParsedModule module = Assert.Single(SmiParser.ParseModules(Laid, "ACME-LAYOUT-MIB"));
        SmiTextualConvention state = Assert.Single(module.TextualConventions, c => c.Name == "AcmeState");
        SmiTextualConvention label = Assert.Single(module.TextualConventions, c => c.Name == "AcmeLabel");

        Assert.Equal([new SmiNamedNumber("on", 1), new SmiNamedNumber("off", 2)], SmiParser.NamedNumbers(state.Syntax));
        Assert.Equal("OCTET STRING (SIZE (0..32))", label.Syntax);
        MibNode node = Assert.Single(SmiImporter.Import([("ACME-LAYOUT-MIB", Laid)], SnmpMib.Default).Nodes, n => n.Name == "acmeState");
        Assert.Equal(SmiType.Integer, node.Syntax);
        Assert.Equal(2, node.Enumeration.Count);
    }

    /// <summary>
    /// <b>An SMIv1 module reads as RFC 3584 translates it.</b> A plain type assignment (<c>OldState ::= INTEGER
    /// {…}</c>) is a convention, so its objects have a type and labels. <c>ACCESS write-only</c> is read-write. A
    /// TRAP-TYPE is the notification <c>enterprise.0.n</c>, and a generic one (ENTERPRISE snmp) is snmpTraps.(n+1).
    /// Each of these was lost: the object had no type, the write-only object read as not-accessible, and the trap a
    /// v1 agent sends was never named.
    /// </summary>
    [Fact]
    public void An_smiv1_module_reads_as_rfc_3584_translates_it()
    {
        const string Old = """
            OLD-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises FROM RFC1155-SMI
                    OBJECT-TYPE FROM RFC-1212
                    TRAP-TYPE FROM RFC-1215;
            old OBJECT IDENTIFIER ::= { enterprises 32476 }
            OldState ::= INTEGER { on(1), off(2) }
            oldState OBJECT-TYPE
                SYNTAX  OldState
                ACCESS  read-only
                STATUS  mandatory
                ::= { old 1 }
            oldSecret OBJECT-TYPE
                SYNTAX  INTEGER
                ACCESS  write-only
                STATUS  mandatory
                ::= { old 2 }
            oldFailed TRAP-TYPE
                ENTERPRISE  old
                VARIABLES   { oldState }
                DESCRIPTION "It failed."
                ::= 7
            oldCold TRAP-TYPE
                ENTERPRISE  snmp
                DESCRIPTION "It started."
                ::= 0
            END
            """;
        IReadOnlyList<MibNode> nodes = SmiImporter.Import([("OLD-MIB", Old)], SnmpMib.Default).Nodes;
        MibNode state = Assert.Single(nodes, n => n.Name == "oldState");
        MibNode failed = Assert.Single(nodes, n => n.Name == "oldFailed");

        Assert.Equal(SmiType.Integer, state.Syntax);
        Assert.Equal([new SmiNamedNumber("on", 1), new SmiNamedNumber("off", 2)], state.Enumeration);
        Assert.Equal(SmiAccess.ReadWrite, Assert.Single(nodes, n => n.Name == "oldSecret").Access);
        Assert.Equal((Oid.Parse("1.3.6.1.4.1.32476.0.7"), MibNodeKind.Notification, "It failed."), (failed.Oid, failed.Kind, failed.Description));
        Assert.Equal(Oid.Parse("1.3.6.1.6.3.1.1.5.1"), Assert.Single(nodes, n => n.Name == "oldCold").Oid);
    }

    /// <summary>
    /// <b>A descriptor is its own module's.</b> RFC 2578 §3.1 makes a descriptor unique within a module, not across
    /// them: two vendors may each define <c>products</c>, and <c>{ products 1 }</c> in each means that vendor's own.
    /// One global first-wins namespace anchored the second vendor's objects under the first vendor's arc. A module
    /// that does not define the descriptor still finds it in another.
    /// </summary>
    [Fact]
    public void A_descriptor_is_its_own_modules()
    {
        const string Two = """
            A-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;
            products OBJECT IDENTIFIER ::= { enterprises 32477 1 }
            aWidget OBJECT-TYPE SYNTAX Integer32 MAX-ACCESS read-only STATUS current DESCRIPTION "a" ::= { products 1 }
            END
            B-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;
            products OBJECT IDENTIFIER ::= { enterprises 32478 1 }
            bWidget OBJECT-TYPE SYNTAX Integer32 MAX-ACCESS read-only STATUS current DESCRIPTION "b" ::= { products 1 }
            END
            C-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, Integer32 FROM SNMPv2-SMI products FROM A-MIB;
            cWidget OBJECT-TYPE SYNTAX Integer32 MAX-ACCESS read-only STATUS current DESCRIPTION "c" ::= { products 2 }
            END
            """;
        IReadOnlyList<MibNode> nodes = SmiImporter.Import([("VENDORS", Two)], SnmpMib.Default).Nodes;

        Assert.Equal(Oid.Parse("1.3.6.1.4.1.32477.1.1"), Assert.Single(nodes, n => n.Name == "aWidget").Oid);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.32478.1.1"), Assert.Single(nodes, n => n.Name == "bWidget").Oid);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.32477.1.2"), Assert.Single(nodes, n => n.Name == "cWidget").Oid);
        Assert.Equal(2, nodes.Count(n => n.Name == "products"));                             // both vendors' arcs are nodes
    }

    /// <summary>
    /// <b>A module's layout is not its meaning.</b> <c>SEQUENCE  OF</c> with two spaces was read as a scalar, a row
    /// type not named <c>*Entry</c> left its row a scalar and its columns scalars, and a DESCRIPTION that said
    /// EXPORTS blanked the text after it, the next object's UNITS with it.
    /// </summary>
    [Fact]
    public void A_modules_layout_is_not_its_meaning()
    {
        const string Odd = """
            ODD-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;
            oddTable OBJECT-TYPE
                SYNTAX      SEQUENCE  OF OddRow
                MAX-ACCESS  not-accessible
                STATUS      current
                DESCRIPTION "Lists what each peer EXPORTS to its neighbours"
                ::= { enterprises 32479 1 }
            oddRow OBJECT-TYPE
                SYNTAX      OddRow
                MAX-ACCESS  not-accessible
                STATUS      current
                DESCRIPTION "A peer."
                INDEX       { oddIndex }
                ::= { oddTable 1 }
            OddRow ::= SEQUENCE { oddIndex Integer32, oddName OCTET  STRING }
            oddIndex OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  not-accessible
                STATUS      current
                DESCRIPTION "Which."
                ::= { oddRow 1 }
            oddName OBJECT-TYPE
                SYNTAX      OCTET  STRING
                UNITS       "names"
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "What."
                ::= { oddRow 2 }
            END
            """;
        IReadOnlyList<MibNode> nodes = SmiImporter.Import([("ODD-MIB", Odd)], SnmpMib.Default).Nodes;
        MibNode name = Assert.Single(nodes, n => n.Name == "oddName");

        Assert.Equal(MibNodeKind.Table, Assert.Single(nodes, n => n.Name == "oddTable").Kind);
        Assert.Equal(MibNodeKind.Row, Assert.Single(nodes, n => n.Name == "oddRow").Kind);
        Assert.Equal((MibNodeKind.Column, SmiType.OctetString, "names"), (name.Kind, name.Syntax, name.Units));
    }

    /// <summary>
    /// <b>Two names for one OID both resolve.</b> A module that names an arc another already named (a vendor's
    /// <c>acmeSystem ::= { mib-2 1 }</c>) folded into the MIB under the newcomer's name, and <c>system</c> stopped
    /// resolving. The first name stays the node's, and the second is an alias.
    /// </summary>
    [Fact]
    public void A_second_name_for_an_oid_is_an_alias_and_the_first_still_resolves()
    {
        const string Renamer = """
            ACME-ALIAS-MIB DEFINITIONS ::= BEGIN
            IMPORTS mib-2 FROM SNMPv2-SMI;
            acmeSystem OBJECT IDENTIFIER ::= { mib-2 1 }
            END
            """;
        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("ACME-ALIAS-MIB", Renamer)], SnmpMib.Default).Nodes);

        Assert.True(mib.TryResolve("system", out Oid system));
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1"), system);
        Assert.True(mib.TryResolve("acmeSystem", out Oid alias));
        Assert.Equal(system, alias);
        Assert.Equal("system", mib.Find(system)!.Name);
        Assert.Contains("acmeSystem", mib.Find(system)!.Aliases);
    }

    // ── and when it cannot, it says why ────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>An object whose type will not reduce is reported, by name.</b> The RFC guarantees the reduction is
    /// possible, so failing it means the module names something this import has never seen — and every
    /// consumer downstream silently loses the type. Saying so is the difference between a corpus you can
    /// trust and one that merely does not complain.
    /// </summary>
    [Fact]
    public void An_object_whose_type_will_not_reduce_is_reported()
    {
        MibImportResult imported = Import();

        SmiDiagnostic problem = Assert.Single(imported.Diagnostics, d => d.Symbol == "acmeMystery");
        Assert.Equal(SmiSeverity.Warning, problem.Severity);
        Assert.Contains("NeverDefinedAnywhere", problem.Message, StringComparison.Ordinal);
        Assert.Contains("RFC 2578", problem.Message, StringComparison.Ordinal);

        Assert.Null(Node("acmeMystery").Syntax);
    }

    /// <summary>The objects that do resolve are not held back by the one that does not.</summary>
    [Fact]
    public void One_unresolvable_object_does_not_cost_the_others_their_types()
        => Assert.Equal(3, Import().Nodes.Count(n => n.Name.StartsWith("acme", StringComparison.Ordinal) && n.Syntax is not null));

    // ── the law the merge has to keep ──────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Folding a module in may correct a fact and may not erase one.</b> This is the invariant, not an
    /// example: <see cref="SnmpMib.With(IEnumerable{MibNode})"/> used to shadow a node whole, so an importer that knew less
    /// replaced one that knew more — importing the standard modules over the shipped corpus dropped 247
    /// display hints, and did it by itself, because following the MIB directories is on by default.
    /// </summary>
    [Fact]
    public void Folding_a_module_in_never_takes_a_fact_away()
    {
        MibNode known = new()
        {
            Name = "acmeName",
            Oid = SnmpMib.Default.Resolve("enterprises").Oid.Append(32473).Append(1),
            Module = "ACME-TC-MIB",
            Kind = MibNodeKind.Scalar,
            Syntax = SmiType.OctetString,
            DisplayHint = "255a",
            Units = "widgets",
            Access = SmiAccess.ReadOnly,
        };

        // the same object, described by a source that never learned its units
        MibNode saysLess = known with { Units = null, DisplayHint = null, Module = "ACME-REVISED-MIB" };

        MibNode folded = Assert.Single(SnmpMib.Default.With([known]).With([saysLess]), n => n.Name == "acmeName");

        Assert.Equal("ACME-REVISED-MIB,ACME-TC-MIB", folded.Module);   // it spoke, so it is named first -- and the module it adds to keeps its name (M9)
        Assert.Equal("widgets", folded.Units);             // it said nothing, so it takes nothing away
        Assert.Equal("255a", folded.DisplayHint);
        Assert.Equal(SmiType.OctetString, folded.Syntax);
    }

    /// <summary>
    /// The same law over the whole shipped corpus, which is where it was broken: importing modules that
    /// describe objects the corpus already knows must never leave fewer of them typed, hinted or united.
    /// </summary>
    [Fact]
    public void Importing_over_the_corpus_never_leaves_it_knowing_less()
    {
        SnmpMib before = SnmpMib.Default;
        SnmpMib after = before.With(Import());

        foreach ((string field, Func<MibNode, string> read) in new (string, Func<MibNode, string>)[]
                 {
                     ("Syntax", n => n.Syntax?.ToString() ?? ""),
                     ("DisplayHint", n => n.DisplayHint ?? ""),
                     ("Units", n => n.Units ?? ""),
                 })
        {
            int lost = before.Count(n => read(n).Length > 0 && (after.Find(n.Oid) is not { } folded || read(folded).Length == 0));
            Assert.True(lost == 0, $"importing dropped {field} from {lost} object(s) that already had it");
        }
    }
}
