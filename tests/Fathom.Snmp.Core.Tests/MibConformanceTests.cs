// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What a module says an implementation is (RFC 2580).</b> An OBJECT-GROUP names the objects it collects, a
/// NOTIFICATION-GROUP the notifications, and a MODULE-COMPLIANCE the groups an implementation must have and the
/// ones it must have only where a condition holds. The compile already reads these macros; it keeps what they say,
/// in the same pass, so what a device implements is generated from the MIBs and never parsed a second time.
/// </summary>
public sealed class MibConformanceTests
{
    private const string Module = """
        ACME-IF-MIB DEFINITIONS ::= BEGIN
        IMPORTS OBJECT-GROUP, NOTIFICATION-GROUP, MODULE-COMPLIANCE FROM SNMPv2-CONF;
        acme OBJECT IDENTIFIER ::= { enterprises 99999 }
        acmeGroups OBJECT IDENTIFIER ::= { acme 2 }

        acmeGeneralGroup OBJECT-GROUP
            OBJECTS { acmeIndex, acmeDescr,
                      acmeType }
            STATUS  current
            DESCRIPTION "The GROUP of objects every OBJECT-GROUP carries."
            ::= { acmeGroups 1 }

        acmeTrapGroup NOTIFICATION-GROUP
            NOTIFICATIONS { acmeUp, acmeDown }
            STATUS  current
            DESCRIPTION "Notifications."
            ::= { acmeGroups 2 }

        acmeCompliance MODULE-COMPLIANCE
            STATUS  current
            DESCRIPTION "The compliance statement."
            MODULE  -- this module
                MANDATORY-GROUPS { acmeGeneralGroup,
                                   acmeTrapGroup }
                GROUP   acmeFastGroup
                DESCRIPTION "Mandatory where the GROUP is fast."
                GROUP   acmeSlowGroup
                DESCRIPTION "Mandatory where it is slow."
                OBJECT  acmeType
                MIN-ACCESS read-only
                DESCRIPTION "Write access is not required."
            MODULE  ACME-OTHER-MIB
                MANDATORY-GROUPS { acmeOtherGroup }
            ::= { acmeGroups 3 }
        END
        """;

    private static SmiRawDefinition Definition(string name)
        => Assert.Single(Assert.Single(SmiParser.ParseModules(Module, "ACME-IF-MIB")).Definitions, definition => definition.Name == name);

    [Fact]
    public void An_object_group_keeps_the_objects_it_collects()
    {
        SmiRawDefinition group = Definition("acmeGeneralGroup");

        Assert.Equal(MibNodeKind.ObjectGroup, group.Kind);
        Assert.Equal("acmeIndex,acmeDescr,acmeType", group.Members);
    }

    [Fact]
    public void A_notification_group_keeps_its_notifications()
        => Assert.Equal("acmeUp,acmeDown", Definition("acmeTrapGroup").Members);

    /// <summary>
    /// Every MODULE clause's mandatory groups, and the GROUP refinements apart from them: those are required only
    /// where their DESCRIPTION's condition holds, which a device's answers decide, not the module.
    /// </summary>
    [Fact]
    public void A_compliance_keeps_its_mandatory_and_its_conditional_groups()
    {
        SmiRawDefinition compliance = Definition("acmeCompliance");

        Assert.Equal(MibNodeKind.ModuleCompliance, compliance.Kind);
        Assert.Equal("acmeGeneralGroup,acmeTrapGroup,acmeOtherGroup", compliance.MandatoryGroups);
        Assert.Equal("acmeFastGroup,acmeSlowGroup", compliance.ConditionalGroups);
        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("ACME-IF-MIB.mib", Module)], SnmpMib.Default));
        Assert.Equal(["acmeFastGroup", "acmeSlowGroup"], mib["acmeCompliance"].ConditionalGroups);
        Assert.Null(compliance.Members);
    }

    private const string Capabilities = """
        ACME-AGENT-CAP DEFINITIONS ::= BEGIN
        IMPORTS AGENT-CAPABILITIES FROM SNMPv2-CONF;
        acmeAgentCaps OBJECT IDENTIFIER ::= { enterprises 99999 7 }
        acmeRouterAgent AGENT-CAPABILITIES
            PRODUCT-RELEASE "ACME router agent 4.2"
            STATUS          current
            DESCRIPTION     "What the router's agent implements."
            SUPPORTS        IF-MIB
                INCLUDES    { ifGeneralInformationGroup,
                              ifStackGroup2 }
                VARIATION   ifAdminStatus
                    ACCESS      read-only
                    DESCRIPTION "Not writable."
                VARIATION   ifPromiscuousMode
                    ACCESS      not-implemented
                    DESCRIPTION "No OBJECT is promiscuous here."
                VARIATION   ifAlias
                    SYNTAX      DisplayString (SIZE(0..32))
                    WRITE-SYNTAX DisplayString (SIZE(1..32))
                    DESCRIPTION "Shorter than the MIB allows."
            SUPPORTS        SNMPv2-MIB
                INCLUDES    { snmpGroup }
            ::= { acmeAgentCaps 1 }
        END
        """;

    /// <summary>
    /// A vendor's AGENT-CAPABILITIES statement (RFC 2580 §6) names the groups its agent implements, across every SUPPORTS;
    /// listed in a device's <c>sysORTable</c>, it claims them, so a policy selects on what the vendor stated.
    /// </summary>
    [Fact]
    public void An_agent_capabilities_statement_claims_the_groups_it_includes()
    {
        SmiRawDefinition statement = Assert.Single(Assert.Single(SmiParser.ParseModules(Capabilities, "ACME-AGENT-CAP")).Definitions, definition => definition.Name == "acmeRouterAgent");
        Assert.Equal(MibNodeKind.AgentCapabilities, statement.Kind);
        Assert.Equal("ifGeneralInformationGroup,ifStackGroup2,snmpGroup", statement.Members);

        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("ACME-AGENT-CAP.mib", Capabilities)], SnmpMib.Default));
        SnmpDeviceIdentity identity = SnmpIdentification.Identity(
            new SnmpV2Mib.SystemGroup { SysObjectID = Oid.Parse("1.3.6.1.4.1.99999.1"), SysDescr = "router" },
            [new SnmpV2Mib.SysOREntry { Index = Oid.Parse("1"), SysORID = mib["acmeRouterAgent"].Oid, SysORDescr = "agent" }], mib);

        Assert.True(identity.Implements("ifStackGroup2"));
        Assert.True(identity.Implements("acmeRouterAgent"));
        Assert.False(identity.Implements("ifCounterDiscontinuityGroup"));
    }

    /// <summary>
    /// A compliance's OBJECT clauses (RFC 2580 §5.4.4) are kept as refinements: the least access a compliant
    /// implementation may give, and nothing else of the clause is mistaken for another (its DESCRIPTION's words included).
    /// </summary>
    [Fact]
    public void A_compliance_keeps_its_object_refinements()
    {
        SmiRefinement refinement = Assert.Single(Definition("acmeCompliance").Refinements!);

        Assert.Equal(new SmiRefinement("acmeType", null, null, SmiAccess.ReadOnly, false), refinement);
    }

    /// <summary>
    /// A capabilities statement's VARIATIONs (RFC 2580 §6.5.2) are kept, syntax, write syntax and access, and an object it
    /// does not implement is said on the identity of a device that lists the statement, so nothing need ask for it.
    /// </summary>
    [Fact]
    public void An_agent_capabilities_variation_says_what_the_agent_leaves_out()
    {
        SmiRawDefinition statement = Assert.Single(Assert.Single(SmiParser.ParseModules(Capabilities, "ACME-AGENT-CAP")).Definitions, definition => definition.Name == "acmeRouterAgent");

        Assert.Equal(
            [
                new SmiRefinement("ifAdminStatus", null, null, SmiAccess.ReadOnly, false),
                new SmiRefinement("ifPromiscuousMode", null, null, null, true),
                new SmiRefinement("ifAlias", "DisplayString (SIZE(0..32))", "DisplayString (SIZE(1..32))", null, false),
            ],
            statement.Refinements!);

        SnmpMib mib = SnmpMib.Default.With(SmiImporter.Import([("ACME-AGENT-CAP.mib", Capabilities)], SnmpMib.Default));
        Assert.Equal(3, mib["acmeRouterAgent"].Refinements.Count);
        SnmpDeviceIdentity identity = SnmpIdentification.Identity(
            new SnmpV2Mib.SystemGroup { SysObjectID = Oid.Parse("1.3.6.1.4.1.99999.1"), SysDescr = "router" },
            [new SnmpV2Mib.SysOREntry { Index = Oid.Parse("1"), SysORID = mib["acmeRouterAgent"].Oid, SysORDescr = "agent" }], mib);

        Assert.Equal(["ifPromiscuousMode"], identity.NotImplemented);
        Assert.True(identity.Implements("ifGeneralInformationGroup"));                // the group is still claimed, less that object
    }

    [Fact]
    public void An_object_type_states_no_conformance()
    {
        SmiRawDefinition node = Definition("acmeGroups");

        Assert.Equal((null, null, null), (node.Members, node.MandatoryGroups, node.ConditionalGroups));
        Assert.Null(node.Refinements);
    }

    // ── the shipped corpus ─────────────────────────────────────────────────────────────────────────

    private static string Corpus => Path.Combine(Repository.Root, "src", "Fathom.Snmp.Core", "Resources", "mib-index.tsv");

    /// <summary>
    /// The corpus shipped without what its groups and compliances name. Those are facts of the module texts, so
    /// they are filled from them, by the parser the compile uses: run with <c>FATHOM_MIB_SOURCE</c> naming a folder
    /// of module texts (net-snmp's <c>mibs/</c>, LibreNMS's), each named for its module. Only names are taken.
    /// </summary>
    [Fact]
    public void The_corpus_groups_name_their_members_from_the_module_texts()
    {
        if (Environment.GetEnvironmentVariable("FATHOM_MIB_SOURCE") is { Length: > 0 } source) Fill(source);

        SnmpMib mib = SnmpMib.Default;
        MibNode general = mib["ifGeneralInformationGroup"];
        MibNode compliance = mib["ifCompliance3"];

        Assert.Contains("ifDescr", general.Members);
        Assert.Equal(["ifGeneralInformationGroup", "linkUpDownNotificationsGroup"], compliance.Members);
        Assert.Equal(MibNodeKind.NotificationGroup, mib["linkUpDownNotificationsGroup"].Kind);
    }

    /// <summary>
    /// The corpus ships a compliance's refinements, filled from the module texts with its objects: IF-MIB's
    /// <c>ifCompliance3</c> lets an implementation give <c>ifAdminStatus</c> read-only, at up or down only.
    /// </summary>
    [Fact]
    public void The_corpus_compliances_carry_their_refinements()
    {
        IReadOnlyList<SmiRefinement> refinements = SnmpMib.Default["ifCompliance3"].Refinements;

        SmiRefinement admin = Assert.Single(refinements, refinement => refinement.Object == "ifAdminStatus");
        Assert.Equal(new SmiRefinement("ifAdminStatus", "INTEGER { up(1), down(2) }", null, SmiAccess.ReadOnly, false), admin);
        Assert.Equal(refinements, MibIndex.ParseRefinements(MibIndex.FormatRefinements(refinements)));
        Assert.Empty(MibIndex.ParseRefinements(""));
        Assert.Equal("", MibIndex.FormatRefinements([]));
    }

    /// <summary>
    /// Every member a corpus group names is a node the corpus has, but in the two modules whose shipped revision is
    /// older than their text: there a group names objects a later revision added, and the generated interface leaves
    /// them out. A new module with a member that resolves nowhere is a typo or a missing module.
    /// </summary>
    [Fact]
    public void Every_member_of_a_corpus_group_is_in_the_corpus()
    {
        SnmpMib mib = SnmpMib.Default;
        string[] modules = [.. mib
            .Where(node => node.Kind is MibNodeKind.ObjectGroup or MibNodeKind.NotificationGroup or MibNodeKind.ModuleCompliance)
            .Where(node => node.Members.Any(member => mib.Find(member) is null))
            .Select(node => node.Module)
            .Distinct()
            .Order(StringComparer.Ordinal)];

        Assert.Equal(["CAPWAP-BASE-MIB", "DISMAN-EVENT-MIB"], modules);
    }

    private static void Fill(string source)
    {
        var stated = new Dictionary<(string Module, string Name), SmiRawDefinition>();
        foreach (string file in Directory.GetFiles(source))
        {
            foreach (SmiParsedModule module in SmiParser.ParseModules(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file)))
            {
                foreach (SmiRawDefinition definition in module.Definitions)
                    if (definition.Kind is MibNodeKind.ObjectGroup or MibNodeKind.NotificationGroup or MibNodeKind.ModuleCompliance or MibNodeKind.AgentCapabilities)
                        stated.TryAdd((module.Name, definition.Name), definition);
            }
        }

        var output = new System.Text.StringBuilder();
        foreach (string line in File.ReadAllText(Corpus).ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.Length == 0) continue;
            if (line[0] == '#') { output.Append(line).Append('\n'); continue; }
            string[] fields = line.Split('\t');
            if (fields.Length < 13) Array.Resize(ref fields, 13);
            for (int i = 0; i < fields.Length; i++) fields[i] ??= string.Empty;
            string module = fields[2].Split(',')[0];
            if (stated.TryGetValue((module, fields[0]), out SmiRawDefinition? definition))
            {
                fields[3] = definition.Kind switch
                {
                    MibNodeKind.ObjectGroup => "group",
                    MibNodeKind.NotificationGroup => "notification-group",
                    MibNodeKind.AgentCapabilities => "agent-capabilities",
                    _ => "compliance",
                };
                fields[12] = definition.Members ?? definition.MandatoryGroups ?? string.Empty;
                if (MibIndex.FormatRefinements(definition.Refinements) is { Length: > 0 } refinements)
                {
                    if (fields.Length < 16) Array.Resize(ref fields, 16);
                    for (int i = 0; i < fields.Length; i++) fields[i] ??= string.Empty;
                    fields[15] = refinements;
                }
            }

            output.Append(string.Join('\t', fields)).Append('\n');
        }

        File.WriteAllText(Corpus, output.ToString());
    }

    // ── as interfaces ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A group is an interface whose members are the client's own reads of what it collects; a compliance inherits the
    /// groups it mandates; and the module's client implements every one, so a client IS what its module defines.
    /// </summary>
    [Fact]
    public void Groups_and_compliances_are_interfaces_the_client_implements()
    {
        Assert.True(typeof(IfMib.IIfCompliance3).IsAssignableTo(typeof(IfMib.IIfGeneralInformationGroup)));
        Assert.True(typeof(IfMib.IIfCompliance3).IsAssignableTo(typeof(IfMib.ILinkUpDownNotificationsGroup)));
        Assert.True(typeof(IfMib.Client).IsAssignableTo(typeof(IfMib.IIfCompliance3)));
        Assert.Contains(typeof(IfMib.IIfGeneralInformationGroup).GetMethods(), method => method.Name == nameof(IfMib.Client.GetIfTableAsync));

        MibConformanceAttribute general = MibConformances.Of<IfMib.IIfGeneralInformationGroup>();
        Assert.Equal(("ifGeneralInformationGroup", "IF-MIB", Oid.Parse("1.3.6.1.2.1.31.2.1.10")), (general.Name, general.Module, general.Oid));
        Assert.Contains("ifDescr", general.Members);
    }

    /// <summary>
    /// What a device implements is what it said when it was identified: the module itself, the group, or a compliance
    /// that mandates the group. Nothing is asked again to answer.
    /// </summary>
    [Theory]
    [InlineData("1.3.6.1.2.1.31", true)]                 // ifMIB, the module's identity
    [InlineData("1.3.6.1.2.1.31.2.1.10", true)]          // ifGeneralInformationGroup itself
    [InlineData("1.3.6.1.2.1.31.2.2.3", true)]           // ifCompliance3, which mandates it
    [InlineData("1.3.6.1.2.1.31.2.1.11", false)]         // ifStackGroup2: another group of the module
    public void A_device_implements_what_its_identity_claims(string claimed, bool implements)
    {
        SnmpTarget target = new() { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161), Identity = Identify(Oid.Parse(claimed)) };

        Assert.Equal(implements, target.Implements<IfMib.IIfGeneralInformationGroup>());
    }

    [Fact]
    public void A_device_not_yet_identified_implements_nothing()
        => Assert.False(new SnmpTarget { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) }.Implements<IfMib.IIfGeneralInformationGroup>());

    /// <summary>
    /// The tree identifies the device, and the target node hands back the module's client as the interface it
    /// implements, over its own channel; a group it does not implement mints nothing.
    /// </summary>
    [Fact]
    public async Task A_target_is_its_client_as_the_interface_it_implements()
    {
        await using ISnmpListener agent = IdentityTests.Twin("core-1", Oid.Parse("1.3.6.1.2.1.31.2.2.3"))
            .With(SnmpVariableSet.From([new Varbind(IfMib.IfNumber.Instance.ToOid(), SnmpValue.Integer(4))], SnmpMib.Default)).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        await fathom.Environments.IdentifyAsync();
        IFathomTargetNode core = fathom.Environments["lab"].Targets["core-1"];

        Assert.True(core.TryAs(out IfMib.IIfGeneralInformationGroup? interfaces));
        await using (interfaces as IAsyncDisposable)
            Assert.Equal(4, await interfaces.GetIfNumberAsync());
        Assert.False(core.TryAs(out IfMib.IIfStackGroup2? _));
    }

    /// <summary>
    /// A policy names a group or a compliance as it names a module: <c>Implements("ifCompliance3")</c> selects the devices
    /// that claimed it when the tree identified them, and the groups the compliance mandates with it.
    /// </summary>
    [Fact]
    public async Task A_policy_selects_by_the_group_or_compliance_a_device_claims()
    {
        await using ISnmpListener compliant = IdentityTests.Twin("core-1", Oid.Parse("1.3.6.1.2.1.31.2.2.3")).Serve();
        await using ISnmpListener plain = IdentityTests.Twin("edge-1", Oid.Parse("1.3.6.1.2.1.31.2.1.11")).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig()
            .Environment("lab", lab => lab.Assign("if-compliant", "if-general").Target("core-1", compliant.EndPoint.ToString()).Target("edge-1", plain.EndPoint.ToString()))
            .Policy("if-compliant", p => p.Where("Implements(\"ifCompliance3\")").Append(add => add.WithTags("if=compliant")))
            .Policy("if-general", p => p.Where("Implements(\"ifGeneralInformationGroup\")").Append(add => add.WithTags("general=yes"))));

        await fathom.Environments.IdentifyAsync();

        SnmpTarget core = fathom.Environments["lab"].Targets["core-1"].Target;
        SnmpTarget edge = fathom.Environments["lab"].Targets["edge-1"].Target;
        Assert.Equal(("compliant", "yes"), (core.Tag("if"), core.Tag("general")));          // the compliance, and a group it mandates
        Assert.Equal((null, null), (edge.Tag("if"), edge.Tag("general")));                  // ifStackGroup2 is neither
        Assert.True(edge.Implements("ifStackGroup2"));
    }

    /// <summary>
    /// A device whose <c>sysORTable</c> says nothing is learned from the reads the tree already makes: once an object a
    /// group collects has answered, the device implements the group, and a compliance once every object group it
    /// mandates has. Nothing extra is asked.
    /// </summary>
    [Fact]
    public async Task A_device_that_lists_nothing_implements_what_it_has_answered()
    {
        await using ISnmpListener agent = IdentityTests.Twin("core-1")
            .With(SnmpVariableSet.From([new Varbind(IfMib.IfNumber.Instance.ToOid(), SnmpValue.Integer(4))], SnmpMib.Default)).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        IFathomTargetNode core = fathom.Environments["lab"].Targets["core-1"];
        Assert.False(core.Implements<IfMib.IIfGeneralInformationGroup>());

        await core.GetAsync(["ifNumber.0"]).ToListAsync();

        Assert.True(core.Implements<IfMib.IIfGeneralInformationGroup>());                // ifNumber is one of its objects
        Assert.True(core.Implements<IfMib.IIfCompliance3>());                             // its one object group; the notification group is sent, not read
        Assert.False(core.Implements<IfMib.IIfStackGroup2>());                            // nothing of it has answered
        Assert.False(core.Implements<IfMib.IIfCompliance2>());                            // ifStackGroup2 and ifCounterDiscontinuityGroup have not
    }

    /// <summary>
    /// A vendor's compliance in the device's <c>sysORTable</c> claims its groups by the generated interface alone (beta
    /// MIB-004): the host's MIB was never given the vendor's module, and the claim used to be lost with it.
    /// </summary>
    [Theory]
    [InlineData("1.3.6.1.4.1.99999.11.2.2.1", true)]     // acmeConfCompliance, which mandates the group
    [InlineData("1.3.6.1.4.1.99999.11.2.1.1", true)]     // acmeConfChassisGroup itself
    [InlineData("1.3.6.1.4.1.99999.11", true)]           // the module's identity
    [InlineData("1.3.6.1.4.1.99999.11.2.1.2", false)]    // acmeConfIdentityGroup: another group of the module
    public void A_device_implements_a_vendor_group_its_identity_claims(string claimed, bool implements)
    {
        SnmpTarget target = new() { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161), Identity = Identify(Oid.Parse(claimed)) };

        Assert.Equal(implements, target.Implements<Compiled.AcmeConfMib.IAcmeConfChassisGroup>());
    }

    /// <summary>
    /// A device that lists nothing implements a vendor's groups once their objects have answered, and the vendor's
    /// compliance once every group it mandates has (beta MIB-004, MIB-005), with no MIB given the module.
    /// </summary>
    [Fact]
    public async Task A_device_that_lists_nothing_implements_a_vendor_compliance_once_its_groups_have_answered()
    {
        await using ISnmpListener agent = IdentityTests.Twin("core-1")
            .With(SnmpVariableSet.From([
                new Varbind(Oid.Parse("1.3.6.1.4.1.99999.11.1.1.0"), SnmpValue.Integer(41)),
                new Varbind(Oid.Parse("1.3.6.1.4.1.99999.11.1.2.0"), SnmpValue.Integer(7)),
            ], SnmpMib.Default)).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        IFathomTargetNode core = fathom.Environments["lab"].Targets["core-1"];

        await core.GetAsync(["1.3.6.1.4.1.99999.11.1.1.0"]).ToListAsync();

        Assert.True(core.Implements<Compiled.AcmeConfMib.IAcmeConfChassisGroup>());
        Assert.False(core.Implements<Compiled.AcmeConfMib.IAcmeConfCompliance>());              // acmeConfIdentityGroup has not answered

        await core.GetAsync(["1.3.6.1.4.1.99999.11.1.2.0"]).ToListAsync();

        Assert.True(core.Implements<Compiled.AcmeConfMib.IAcmeConfCompliance>());
    }

    private static SnmpDeviceIdentity Identify(Oid claimed)
        => SnmpIdentification.Identity(
            new SnmpV2Mib.SystemGroup { SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), SysDescr = "core-1" },
            [new SnmpV2Mib.SysOREntry { Index = Oid.Parse("1"), SysORID = claimed, SysORDescr = "claimed" }]);

    [Fact]
    public void Community_compliance_and_snmp_counters_have_distinct_groups()
    {
        SnmpMib mib = SnmpMib.Default;
        Assert.Contains("snmpCommunitySecurityName", mib["snmpCommunityTableGroup"].Members);
        Assert.Contains("snmpInBadCommunityNames", mib["snmpCommunityGroup"].Members);
        Assert.Equal("snmpCommunityTableGroup", Assert.Single(mib["snmpCommunityMIBFullCompliance"].Members));
        Assert.Empty(mib["snmpCommunityMIBFullCompliance"].Refinements);
    }

    [Fact]
    public void Imported_names_bind_to_the_named_module_and_keep_quoted_defaults()
    {
        const string first = "FIRST-MIB DEFINITIONS ::= BEGIN shared OBJECT IDENTIFIER ::= { enterprises 8001 } END";
        const string second = "SECOND-MIB DEFINITIONS ::= BEGIN shared OBJECT IDENTIFIER ::= { enterprises 8002 } END";
        const string use = """
            USER-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE FROM SNMPv2-SMI shared FROM SECOND-MIB;
            example OBJECT-TYPE
                SYNTAX OCTET STRING
                MAX-ACCESS read-write
                STATUS current
                DESCRIPTION "Ignore DEFVAL { 42 } in the description"
                DEFVAL { "a}b" }
                ::= { shared 9 }
            END
            """;
        var result = SmiImporter.Import([("first", first), ("second", second), ("user", use)], SnmpMib.Default);
        MibNode node = Assert.Single(result.Nodes, item => item.Name == "example");
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.8002.9"), node.Oid);
        Assert.Equal("\"a}b\"", node.DefaultValue);
    }
}
