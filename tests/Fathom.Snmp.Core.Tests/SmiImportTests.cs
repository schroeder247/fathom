// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A vendor MIB is a file, and the SDK reads files.</b> Dropping <c>ACME-MIB.txt</c> next to the
/// deployment has to be enough — an operator with a switch nobody wrote a module for cannot be told to
/// pre-compile an index.
/// </summary>
/// <remarks>
/// Anchors resolve against the standard corpus, which is the whole reason importing works at all: a vendor
/// module says <c>{ enterprises 9999 }</c> and never restates where <c>enterprises</c> is.
/// </remarks>
public class SmiImportTests
{
    private const string AcmeMib = """
    ACME-MIB DEFINITIONS ::= BEGIN

    IMPORTS
        MODULE-IDENTITY, OBJECT-TYPE, Counter32, Gauge32
            FROM SNMPv2-SMI
        DisplayString
            FROM SNMPv2-TC;

    acmeMIB MODULE-IDENTITY
        LAST-UPDATED "202601010000Z"
        ORGANIZATION "Acme Networks"
        CONTACT-INFO "noc@example.invalid"
        DESCRIPTION  "Acme private objects."
        ::= { enterprises 9999 }

    acmeSystem   OBJECT IDENTIFIER ::= { acmeMIB 1 }
    acmeFans     OBJECT IDENTIFIER ::= { acmeMIB 2 }

    acmeSerial OBJECT-TYPE
        SYNTAX      DisplayString (SIZE (0..64))
        MAX-ACCESS  read-only
        STATUS      current
        DESCRIPTION "The chassis serial number."
        ::= { acmeSystem 1 }

    acmeUptime OBJECT-TYPE
        SYNTAX      Counter32
        MAX-ACCESS  read-only
        STATUS      current
        DESCRIPTION "Seconds since the chassis powered on."
        ::= { acmeSystem 2 }

    acmeFanRpm OBJECT-TYPE
        SYNTAX      Gauge32
        MAX-ACCESS  read-write
        STATUS      current
        DESCRIPTION "Fan speed."
        ::= { acmeFans 1 }

    END
    """;

    [Fact]
    public void A_vendor_module_parses_and_its_anchors_resolve_against_the_corpus()
    {
        MibImportResult imported = SmiImporter.Import([("ACME-MIB.txt", AcmeMib)], SnmpMib.Default);

        Assert.False(imported.HasErrors, imported.Report());
        Assert.Contains(imported, node => node.Name == "acmeFanRpm");

        MibNode fan = imported.Single(node => node.Name == "acmeFanRpm");
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.2.1"), fan.Oid);      // enterprises.9999.acmeFans.1
        Assert.Equal("ACME-MIB", fan.Module);
    }

    [Fact]
    public void The_syntax_and_access_of_each_object_survive_the_import()
    {
        MibImportResult imported = SmiImporter.Import([("ACME-MIB.txt", AcmeMib)], SnmpMib.Default);

        Assert.Equal(SmiType.Counter32, imported.Single(n => n.Name == "acmeUptime").Syntax);
        Assert.Equal(SmiType.OctetString, imported.Single(n => n.Name == "acmeSerial").Syntax);
        Assert.Equal(SmiAccess.ReadOnly, imported.Single(n => n.Name == "acmeSerial").Access);
        Assert.Equal(SmiAccess.ReadWrite, imported.Single(n => n.Name == "acmeFanRpm").Access);
        Assert.Equal(MibNodeKind.ModuleIdentity, imported.Single(n => n.Name == "acmeMIB").Kind);
    }

    /// <summary>
    /// <b>L3.</b> The DESCRIPTION clause is what an operator browsing a MIB reads first, and every imported node
    /// had none. It survives the import — a multi-line one as one paragraph, its layout's indentation dropped —
    /// beside its UNITS, and through the fold into a MIB.
    /// </summary>
    [Fact]
    public void The_description_of_each_object_survives_the_import()
    {
        const string Module = """
        ACME-FAN-MIB DEFINITIONS ::= BEGIN
        IMPORTS OBJECT-TYPE, Gauge32, enterprises FROM SNMPv2-SMI;
        acmeFan OBJECT IDENTIFIER ::= { enterprises 99999 7 }
        acmeFanSpeed OBJECT-TYPE
            SYNTAX      Gauge32
            UNITS       "rpm"
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION
                "The speed of the chassis fan,
                 sampled once a second."
            ::= { acmeFan 1 }
        END
        """;

        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("ACME-FAN-MIB.txt", Module)], SnmpMib.Default));

        Assert.Equal("The speed of the chassis fan, sampled once a second.", mib["acmeFanSpeed"].Description);
        Assert.Equal("rpm", mib["acmeFanSpeed"].Units);
        Assert.Equal("Seconds since the chassis powered on.", SmiImporter.Import([("ACME-MIB.txt", AcmeMib)], SnmpMib.Default).Single(n => n.Name == "acmeUptime").Description);
        Assert.Equal("Acme private objects.", SmiImporter.Import([("ACME-MIB.txt", AcmeMib)], SnmpMib.Default).Single(n => n.Name == "acmeMIB").Description);
    }

    /// <summary>An imported module composes with the corpus, and then names resolve like any other.</summary>
    [Fact]
    public void An_imported_module_composes_into_a_mib_and_its_names_resolve()
    {
        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("ACME-MIB.txt", AcmeMib)], SnmpMib.Default));

        Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.2.1"), mib.Reference("acmeFanRpm").Oid);
        Assert.Equal("acmeFanRpm.3", mib.Describe(Oid.Parse("1.3.6.1.4.1.9999.2.1.3")));
        Assert.True(mib.TryResolve("sysDescr", out _));                // the corpus survives
        Assert.Equal(
            new[] { "acmeFanRpm", "acmeFans", "acmeMIB", "acmeSerial", "acmeSystem", "acmeUptime" },
            mib.Modules["ACME-MIB"].Select(n => n.Name).Order());
    }

    /// <summary>The subtree verb works on imported schema exactly as on the standard corpus.</summary>
    [Fact]
    public void An_imported_branch_is_navigable_like_any_other()
    {
        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("ACME-MIB.txt", AcmeMib)], SnmpMib.Default));

        MibSubtree acme = mib.Subtree("acmeMIB");

        Assert.Equal(
            new[] { "acmeFans", "acmeSystem" },
            acme.Children.Select(c => c.Node!.Name).Order());
        Assert.Equal("acmeSerial", acme.Subtree("acmeSystem")["acmeSerial"].Name);
    }

    /// <summary>A module whose anchor nothing defines is reported, not silently dropped.</summary>
    [Fact]
    public void An_unresolvable_anchor_is_reported()
    {
        MibImportResult imported = SmiImporter.Import(
        [
            ("BROKEN-MIB.txt", """
            BROKEN-MIB DEFINITIONS ::= BEGIN
            floating OBJECT IDENTIFIER ::= { noSuchAnchor 1 }
            END
            """),
        ], SnmpMib.Default);

        Assert.DoesNotContain(imported, node => node.Name == "floating");
        Assert.NotEmpty(imported.Diagnostics);
        Assert.Contains("noSuchAnchor", imported.Report(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A DESCRIPTION never closed (beta MIB-007) took the next object in with it: <c>bad1Scalar</c> resolved to
    /// <c>bad1Other</c>'s OID and <c>bad1Other</c> was gone, with no diagnostic. The string is closed before the OID
    /// assignment it runs into, both names keep their own OIDs, and a warning names the line the string opened on.
    /// </summary>
    [Fact]
    public void An_unterminated_description_is_said_and_does_not_take_the_next_objects_oid()
    {
        MibImportResult imported = SmiImporter.Import(
        [
            ("BAD1-MIB", """
            BAD1-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises, OBJECT-TYPE, Integer32 FROM SNMPv2-SMI;
            bad1 OBJECT IDENTIFIER ::= { enterprises 99997 }
            bad1Scalar OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "missing close quote
                ::= { bad1 1 }
            bad1Other OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "fine"
                ::= { bad1 2 }
            END
            """),
        ], SnmpMib.Default);

        Assert.Equal("1.3.6.1.4.1.99997.1", imported.Single(node => node.Name == "bad1Scalar").Oid.ToString());
        Assert.Equal("1.3.6.1.4.1.99997.2", imported.Single(node => node.Name == "bad1Other").Oid.ToString());
        Assert.Equal("fine", imported.Single(node => node.Name == "bad1Other").Description);
        SmiDiagnostic said = Assert.Single(imported.Diagnostics, d => d.Message.Contains("not closed", StringComparison.Ordinal));
        Assert.Equal(SmiSeverity.Warning, said.Severity);
        Assert.Equal(8, said.Line);                                                    // where the string opened
        Assert.Contains("line 9", said.Message, StringComparison.Ordinal);            // and where it was closed
    }

    /// <summary>
    /// A vendor module that reuses a well-known descriptor for its own node (beta MIB-011: APC's PowerNet-MIB says
    /// <c>experimental OBJECT IDENTIFIER ::= { products 4 }</c>): the module-qualified name says the vendor's node,
    /// as net-snmp's does, while the bare name keeps meaning the standard one.
    /// </summary>
    [Fact]
    public void A_module_qualified_name_says_the_modules_own_node_when_it_reuses_a_standard_descriptor()
    {
        MibImportResult imported = SmiImporter.Import(
        [
            ("PowerNet-MIB", """
            PowerNet-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises FROM RFC1155-SMI;
            apc          OBJECT IDENTIFIER ::= { enterprises 318 }
            products     OBJECT IDENTIFIER ::= { apc 1 }
            experimental OBJECT IDENTIFIER ::= { products 4 }
            apcExpThing  OBJECT IDENTIFIER ::= { experimental 1 }
            END
            """),
        ], SnmpMib.Default);
        SnmpMib mib = SnmpMib.Default.With(imported);

        Assert.Equal("1.3.6.1.4.1.318.1.4", At(mib, "PowerNet-MIB::experimental"));
        Assert.Equal("1.3.6.1.4.1.318.1.4.1", At(mib, "apcExpThing"));
        Assert.Equal("1.3.6.1.3", At(mib, "experimental"));
        Assert.Equal("1.3.6.1.3", At(mib, "SNMPv2-SMI::experimental"));

        static string? At(SnmpMib mib, string name) => mib.TryResolve(name, out Oid oid) ? oid.ToString() : null;
    }

    /// <summary>Several modules in one file, each named from its own header.</summary>
    [Fact]
    public void Several_modules_in_one_text_are_each_their_own_module()
    {
        MibImportResult imported = SmiImporter.Import(
        [
            ("both.txt", AcmeMib + "\n\n" + """
            ACME-EXT-MIB DEFINITIONS ::= BEGIN
            acmeExt OBJECT IDENTIFIER ::= { enterprises 9998 }
            END
            """),
        ], SnmpMib.Default);

        Assert.Equal("ACME-MIB", imported.Single(n => n.Name == "acmeFanRpm").Module);
        Assert.Equal("ACME-EXT-MIB", imported.Single(n => n.Name == "acmeExt").Module);
    }

    /// <summary>A directory of modules is one call, because that is how MIBs are shipped.</summary>
    [Fact]
    public void A_directory_of_modules_loads_as_one()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"fathom-mibs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "ACME-MIB.txt"), AcmeMib);

            IReadOnlyList<MibNode> nodes = MibDirectoryLoader.Load(directory, SnmpMib.Default);

            Assert.Contains(nodes, node => node.Name == "acmeFanRpm");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
    // ── importing what the corpus already embeds (M9) ──────────────────────────────────────────────

    // Two of Net-SNMP's own files, cut down to what collides with the corpus: RFC1155-SMI restates where
    // internet is, and RFC1213-MIB restates ip and ipNetToMediaTable -- which the corpus knows as IP-MIB's too.
    private const string Rfc1155Smi = """
        RFC1155-SMI DEFINITIONS ::= BEGIN
        internet      OBJECT IDENTIFIER ::= { iso org(3) dod(6) 1 }
        enterprises   OBJECT IDENTIFIER ::= { internet 4 1 }
        END
        """;

    private const string IpMibRestated = """
        IP-MIB DEFINITIONS ::= BEGIN
        IMPORTS OBJECT-TYPE, mib-2 FROM SNMPv2-SMI;
        ip            OBJECT IDENTIFIER ::= { mib-2 4 }
        ipForwarding OBJECT-TYPE
            SYNTAX      INTEGER { forwarding(1), notForwarding(2) }
            MAX-ACCESS  read-write
            STATUS      current
            DESCRIPTION "Whether this entity forwards."
            ::= { ip 1 }
        ipNetToMediaIfIndex OBJECT-TYPE
            SYNTAX      Integer32
            MAX-ACCESS  read-create
            STATUS      deprecated
            DESCRIPTION "The interface."
            ::= { ipNetToMediaEntry 1 }
        ipNetToMediaEntry OBJECT IDENTIFIER ::= { ip 22 1 }
        END
        """;

    /// <summary>
    /// <b>Importing a module the corpus embeds does not degrade it.</b> Net-SNMP's own MIB directory restates
    /// the standard modules, and importing it used to rename each shared node after whichever module was read
    /// last: <c>SNMPv2-SMI::enterprises</c> and <c>RFC1213-MIB::ipForwarding</c> stopped resolving, and
    /// RFC1213's read-write columns became IP-MIB's read-create. A module the node already names is the module
    /// the corpus was built from: its facts stand, and every module that defines the node names it.
    /// </summary>
    [Fact]
    public void Importing_a_module_the_corpus_embeds_keeps_every_qualified_name_and_its_facts()
    {
        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("RFC1155-SMI.txt", Rfc1155Smi), ("IP-MIB.txt", IpMibRestated)], SnmpMib.Default));

        foreach (string name in (string[])["SNMPv2-SMI::internet", "RFC1155-SMI::internet", "SNMPv2-SMI::enterprises", "RFC1213-MIB::ip", "IP-MIB::ip", "RFC1213-MIB::ipForwarding", "IP-MIB::ipForwarding"])
            Assert.True(mib.TryResolve(name, out _), $"{name} no longer resolves");
        Assert.Equal(SmiAccess.ReadWrite, mib.Find("ipNetToMediaIfIndex")!.Access);
        Assert.Equal(SnmpMib.Default.Find("ipForwarding")!.Enumeration, mib.Find("ipForwarding")!.Enumeration);
    }

    /// <summary>
    /// <b><c>0.0</c> is <c>zeroDotZero</c>.</b> SNMPv2-SMI defines its macros before its objects, and the END
    /// that closes one macro, followed by the next macro's own name, read as a definition named <c>END</c> that
    /// swallowed <c>zeroDotZero</c>. A macro definition is not an object.
    /// </summary>
    [Fact]
    public void A_macro_definition_is_not_an_object_so_zeroDotZero_survives_SNMPv2_SMI()
    {
        const string Smi = """
            SNMPv2-SMI DEFINITIONS ::= BEGIN
            NOTIFICATION-TYPE MACRO ::=
            BEGIN
                TYPE NOTATION ::= ObjectsPart "STATUS" Status
                VALUE NOTATION ::= value(VALUE NotificationName)
            END
            OBJECT-IDENTITY MACRO ::=
            BEGIN
                TYPE NOTATION ::= "STATUS" Status
                VALUE NOTATION ::= value(VALUE OBJECT IDENTIFIER)
            END
            zeroDotZero    OBJECT-IDENTITY
                STATUS     current
                DESCRIPTION "A value used for null identifiers."
                ::= { 0 0 }
            END
            """;

        IReadOnlyList<SmiRawDefinition> parsed = SmiParser.ParseModule("SNMPv2-SMI.txt", Smi);
        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("SNMPv2-SMI.txt", Smi)], SnmpMib.Default));

        Assert.Equal("zeroDotZero", Assert.Single(parsed).Name);
        Assert.Equal("zeroDotZero", mib.Describe(Oid.Parse("0.0")));
    }

    /// <summary>
    /// <b>A convention is its name, not a prefix of one.</b> <c>IpAddressOriginTC</c> is an INTEGER with labels
    /// and <c>CounterBasedGauge64</c> a Counter64; read as "starts with IpAddress" and "starts with Counter" they
    /// became an IpAddress without its enumeration and a Counter32.
    /// </summary>
    [Fact]
    public void A_convention_named_like_a_base_type_reduces_to_its_own_syntax_and_labels()
    {
        const string Module = """
            ACME-TC-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, Counter64, enterprises FROM SNMPv2-SMI TEXTUAL-CONVENTION FROM SNMPv2-TC;
            IpAddressOriginTC ::= TEXTUAL-CONVENTION
                STATUS      current
                DESCRIPTION "The origin."
                SYNTAX      INTEGER { other(1), manual(2), dhcp(4) }
            CounterBasedGauge64 ::= TEXTUAL-CONVENTION
                STATUS      current
                DESCRIPTION "A gauge in 64 bits."
                SYNTAX      Counter64
            acmeTc OBJECT IDENTIFIER ::= { enterprises 32474 }
            acmeOrigin OBJECT-TYPE
                SYNTAX      IpAddressOriginTC
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "Where it came from."
                ::= { acmeTc 1 }
            acmeSwap OBJECT-TYPE
                SYNTAX      CounterBasedGauge64
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "Swap."
                ::= { acmeTc 2 }
            END
            """;

        IReadOnlyList<MibNode> nodes = SmiImporter.Import([("ACME-TC-MIB.txt", Module)], SnmpMib.Default).Nodes;

        MibNode origin = Assert.Single(nodes, n => n.Name == "acmeOrigin");
        Assert.Equal(SmiType.Integer, origin.Syntax);
        Assert.Equal(["other", "manual", "dhcp"], origin.Enumeration.Select(e => e.Name));
        Assert.Equal(SmiType.Counter64, Assert.Single(nodes, n => n.Name == "acmeSwap").Syntax);
    }

    /// <summary>A file that holds no module is not a MIB: an error naming the file and the line, never an import of nothing.</summary>
    [Fact]
    public void A_file_that_is_not_a_mib_module_is_an_error_naming_the_file_and_line()
    {
        MibImportResult imported = SmiImporter.Import([("GARBAGE-MIB.mib", "\nthis is not a mib ::= {")]);

        SmiDiagnostic error = Assert.Single(imported.Diagnostics, d => d.Severity == SmiSeverity.Error);
        Assert.Contains("GARBAGE-MIB.mib", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("line 2", error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A module file the config names that is not a MIB stops the host, naming it -- the import does not quietly add nothing.</summary>
    [Fact]
    public void A_module_file_the_configuration_names_that_is_not_a_mib_stops_the_host()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("fathom-garbage-").FullName, "GARBAGE-MIB.mib");
        File.WriteAllText(path, "this is not a mib ::= {");
        try
        {
            Exception refused = Assert.ThrowsAny<Exception>(() =>
            {
                using FathomHost fathom = FathomHost.From(new FathomConfig().WithMibs(mibs => mibs.Modules.Add(path)));
                _ = fathom.Mib;
            });

            Assert.Contains("GARBAGE-MIB.mib", Messages(refused), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }

        static string Messages(Exception e) => e.InnerException is null ? e.Message : e.Message + " " + Messages(e.InnerException);
    }

    /// <summary>
    /// A definition whose assignment is not <c>::= { parent n }</c> (beta SEC-012: <c>::= goodMib 1 }</c>) is said at its
    /// line, naming it and quoting what stands there -- never dropped unseen -- and the definition after it still parses.
    /// </summary>
    [Fact]
    public void A_definition_whose_assignment_cannot_be_read_is_said_at_its_line_and_the_next_still_parses()
    {
        var said = new List<SmiDiagnostic>();
        IReadOnlyList<SmiParsedModule> parsed = SmiParser.ParseModules("""
            BAD-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises, OBJECT-TYPE, Integer32 FROM SNMPv2-SMI;
            goodMib OBJECT IDENTIFIER ::= { enterprises 99996 }
            badObj OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "the brace before goodMib is missing"
                ::= goodMib 1 }
            nextObj OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "fine"
                ::= { goodMib 2 }
            END
            """, "BAD-MIB", said);

        SmiRawDefinition next = Assert.Single(parsed.Single().Definitions, d => d.Name == "nextObj");
        Assert.Equal([2u], next.SubIds);                                                // not badObj's, and not lost with it
        Assert.DoesNotContain(parsed.Single().Definitions, d => d.Name == "badObj");
        SmiDiagnostic skipped = Assert.Single(said);
        Assert.Equal("badObj", skipped.Symbol);
        Assert.Equal(9, skipped.Line);
        Assert.Contains("'::= goodMib 1 }'", skipped.Message, StringComparison.Ordinal);
        Assert.Contains("BAD-MIB line 9: badObj:", skipped.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A brace never closed (beta MIB-009: <c>::= { bad2 1</c>) quotes one line of the clause, not the objects after it,
    /// and the object after it -- which the open brace used to swallow -- still parses.
    /// </summary>
    [Fact]
    public void A_brace_never_closed_quotes_one_line_and_does_not_swallow_the_next_object()
    {
        var said = new List<SmiDiagnostic>();
        IReadOnlyList<SmiParsedModule> parsed = SmiParser.ParseModules("""
            BAD2-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises, OBJECT-TYPE, Integer32 FROM SNMPv2-SMI;
            bad2 OBJECT IDENTIFIER ::= { enterprises 99995 }
            bad2Scalar OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "no closing brace"
                ::= { bad2 1
            bad2Under OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "fine"
                ::= { bad2 2 }
            END
            """, "BAD2-MIB", said);

        Assert.Contains(parsed.Single().Definitions, d => d.Name == "bad2Under");
        SmiDiagnostic skipped = Assert.Single(said);
        Assert.Equal("bad2Scalar", skipped.Symbol);
        Assert.Equal(9, skipped.Line);
        Assert.DoesNotContain("\n", skipped.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad2Under", skipped.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A module whose root is missing loses every node beneath it; that is said once, at the anchor nothing defines,
    /// with how many hang beneath it (beta MIB-009: HP-SN-AGENT-MIB said 201 warnings, one per descendant).
    /// </summary>
    [Fact]
    public void A_missing_anchor_is_said_once_with_the_definitions_beneath_it()
    {
        MibImportResult imported = SmiImporter.Import([("ORPHANS-MIB", """
            ORPHANS-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, Integer32 FROM SNMPv2-SMI
                    vendorRoot FROM VENDOR-ROOT-MIB;
            chassis OBJECT IDENTIFIER ::= { vendorRoot 1 }
            chassisGen OBJECT IDENTIFIER ::= { chassis 1 }
            chassisTemp OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "beneath a root nothing here defines"
                ::= { chassisGen 1 }
            chassisFans OBJECT-TYPE
                SYNTAX      Integer32
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "beneath it too"
                ::= { chassisGen 2 }
            END
            """)], SnmpMib.Default);

        SmiDiagnostic said = Assert.Single(imported.Diagnostics);
        Assert.Equal("vendorRoot", said.Symbol);
        Assert.Contains("the 4 definitions beneath it", said.Message, StringComparison.Ordinal);
        Assert.Contains("chassisTemp", said.Message, StringComparison.Ordinal);
    }

    /// <summary>A module of macros only (SNMPv2-CONF, RFC-1212) says the macros it defines: it is grammar, not a broken module.</summary>
    [Fact]
    public void A_module_of_macros_only_says_its_macros()
    {
        var said = new List<SmiDiagnostic>();
        SmiParsedModule parsed = SmiParser.ParseModules("""
            ACME-CONF DEFINITIONS ::= BEGIN
            IMPORTS ObjectName FROM SNMPv2-SMI;
            ACME-GROUP MACRO ::=
            BEGIN
                TYPE NOTATION ::= "OBJECTS" "{" Objects "}" "STATUS" Status
                VALUE NOTATION ::= value(VALUE OBJECT IDENTIFIER)
                Status ::= "current" | "deprecated"
            END
            END
            """, "ACME-CONF", said).Single();

        Assert.Empty(parsed.Definitions);
        Assert.Equal(["ACME-GROUP"], parsed.Macros);
        Assert.Empty(said);
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public void A_comment_can_end_before_the_assignment_on_the_same_line()
    {
        const string Source = "TEST-MIB DEFINITIONS ::= BEGIN\nroot OBJECT IDENTIFIER -- note -- ::= { enterprises 32473 }\nEND";
        SmiRawDefinition item = Assert.Single(SmiParser.ParseModule("TEST-MIB", Source));
        Assert.Equal("enterprises", item.Anchor);
        Assert.Equal(32473u, Assert.Single(item.SubIds));
    }
}
