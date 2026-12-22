// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The third layer: enforcement.</b> The tree gives the reach defaults, nearest wins; a watch gives the
/// ask; a policy enforces over both. A policy is a <i>definition</i> — a condition and an effect, declared
/// once by name — and an <i>assignment</i>: in force wherever a node names it, and nowhere else; one no node
/// names is refused as unused. The shape Azure Policy and ASP.NET authorization share: define at the top, require in the path.
/// </summary>
public sealed class PolicyTests
{
    private static FathomConfiguration Estate() => new FathomConfiguration()
        .Environment("lab", lab => lab
            .Scope("dc-a", dc => dc
                .Target("core-1", "10.0.0.1", t => t.WithTags("role=core"))
                .Target("core-2", "10.0.0.2", t => t.WithTags("role=core", "poe")))
            .Scope("east", east => east
                .Target("edge-1", "10.1.0.9", t => t.WithTags("role=edge")))
            .Scope("west", west => west.Target("core-9", "192.168.4.4", t => t.WithTags("role=core"))));

    private static SnmpTarget Named(FathomConfiguration configuration, string name)
        => FathomConfiguration.Declared(configuration.Everywhere()).Single(target => target.Name == name);

    // ── the condition ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The documented forms of a condition all parse and select: a version by its name, an address by its network, a label by its value.</summary>
    [Fact]
    public void The_documented_condition_forms_select()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Target("old", "10.0.0.1", t => t.WithVersion(SnmpVersion.V1))
                .Target("new", "10.0.0.2"))
            .Policy("no-v1", p => p.Where("Version == \"V1\"").Modify(s => s.Retries = 9))
            .Policy("here", p => p.Where("In(\"10.0.0.0/8\") && Name.StartsWith(\"n\")").Modify(s => s.Timeout = TimeSpan.FromSeconds(7)));

        Assert.Equal(9, Named(configuration, "old").Retries);
        Assert.NotEqual(9, Named(configuration, "new").Retries);
        Assert.Equal(TimeSpan.FromSeconds(7), Named(configuration, "new").Timeout);
    }

    /// <summary>A label condition reaches every device it selects, in whatever scope, and leaves the rest alone.</summary>
    [Fact]
    public void A_condition_over_a_label_selects_across_the_whole_tree()
    {
        FathomConfiguration configuration = Estate().Policy("core-ro", p => p.Where("Tag(\"role\") == \"core\"").Modify(s => s.Community = "s3cret-core"));

        Assert.Equal("s3cret-core", Named(configuration, "core-1").Community.Reveal());          // two scopes deep
        Assert.Equal("s3cret-core", Named(configuration, "core-2").Community.Reveal());
        Assert.Equal("s3cret-core", Named(configuration, "core-9").Community.Reveal());          // and the other branch entirely
        Assert.Equal("public", Named(configuration, "edge-1").Community.Reveal());               // not selected, not touched
    }

    /// <summary>A network selects by where a device is — <c>In("10.0.0.0/16")</c> — the fact no nesting can be relied on to carry.</summary>
    [Fact]
    public void A_network_selects_by_address()
    {
        FathomConfiguration configuration = Estate().Policy("ten", p => p.Where("In(\"10.0.0.0/16\")").Modify(s => s.Retries = 7));

        Assert.Equal(7, Named(configuration, "core-1").Retries);
        Assert.Equal(7, Named(configuration, "core-2").Retries);
        Assert.Equal(2, Named(configuration, "core-9").Retries);                                 // 192.168.4.4 is elsewhere
        Assert.Equal(2, Named(configuration, "edge-1").Retries);                                 // 10.1.0.9 is outside a /16 of 10.0
    }

    /// <summary>A device addressed by a name nothing has resolved has no address to judge, and is not selected.</summary>
    [Fact]
    public void A_network_does_not_select_a_device_that_is_still_a_name()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("by-name", "switch.example.invalid"))
            .Policy("ten", p => p.Where("In(\"10.0.0.0/8\")").Modify(s => s.Community = "reached"));

        Assert.Equal("public", Named(configuration, "by-name").Community.Reveal());
    }

    /// <summary>Two conditions on one policy read as one <c>and</c>; the same in text and in code.</summary>
    [Fact]
    public void Conditions_are_all_of_them_at_once()
    {
        FathomConfiguration configuration = Estate()
            .Policy("both", p => p.Where("Name.StartsWith(\"core-\")").Where("In(\"10.0.0.0/16\")").Modify(s => s.Community = "both"));

        Assert.Equal("both", Named(configuration, "core-1").Community.Reveal());                 // named core- AND in 10.0
        Assert.Equal("public", Named(configuration, "core-9").Community.Reveal());               // named core- but elsewhere
        Assert.Equal("public", Named(configuration, "edge-1").Community.Reveal());               // in neither sense
    }

    /// <summary>A policy that states no condition is a statement about every device it is in force at.</summary>
    [Fact]
    public void A_policy_with_no_condition_selects_everything()
    {
        FathomConfiguration configuration = Estate().Policy("nine", p => p.Modify(s => s.Timeout = TimeSpan.FromSeconds(9)));

        Assert.All(FathomConfiguration.Declared(configuration.Everywhere()), target => Assert.Equal(TimeSpan.FromSeconds(9), target.Timeout));
    }

    // ── the effect ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Modify overrides the row, and that is the point: one line corrects an estate without editing the rows or knowing where they sit.</summary>
    [Fact]
    public void Modify_overrides_what_the_row_said_and_leaves_the_unsaid_alone()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.WithTimeout(TimeSpan.FromSeconds(3))
                .Target("core-1", "10.0.0.1", t => t.WithCommunity("wrong")))
            .Policy("fix", p => p.Where("Name.StartsWith(\"core-\")").Modify(s => { s.Community = "right"; s.Retries = 4; }));

        SnmpTarget target = Named(configuration, "core-1");
        Assert.Equal("right", target.Community.Reveal());                                   // enforced over the row
        Assert.Equal(4, target.Retries);
        Assert.Equal(TimeSpan.FromSeconds(3), target.Timeout);                              // the environment's, untouched
    }

    /// <summary>Append adds — labels and what is pulled — and takes nothing away.</summary>
    [Fact]
    public async Task Append_adds_labels_and_pulls()
    {
        FathomConfiguration configuration = Estate()
            .Environment("lab", e => e.Variable("sysUpTime").Assign("core-detail"))
            .Policy("core-detail", p => p.Where("Tag(\"role\") == \"core\"").Append(a => a.WithTags("detail=full").Variable("ifTable")));
        await using FathomContext context = FathomContext.From(configuration.Everywhere());

        IFathomTargetNode core = context.Environments.Targets["core-1"];
        Assert.Equal("full", core.Target.Tag("detail"));
        Assert.Contains(core.Pulls, pull => pull.Name == "ifTable");
        Assert.Contains(core.Pulls, pull => pull.Name == "sysUpTime");                     // what lab said is still pulled
        Assert.Contains(core.Variables, branch => branch.Branch.Name == "ifTable");
        IFathomTargetNode edge = context.Environments.Targets["edge-1"];
        Assert.Null(edge.Target.Tag("detail"));
        Assert.DoesNotContain(edge.Pulls, pull => pull.Name == "ifTable");
    }

    /// <summary>Deny: the device is not composed while the policy is in force — no node, no channel, no poll.</summary>
    [Fact]
    public async Task Deny_leaves_the_device_out_of_the_tree()
    {
        FathomConfiguration configuration = Estate().Policy("no-edge", p => p.Where("Tag(\"role\") == \"edge\"").Deny());
        await using FathomContext context = FathomContext.From(configuration.Everywhere());

        Assert.DoesNotContain(context.Environments.Targets, target => target.Name == "edge-1");
        Assert.Equal(3, context.Environments.Count);
        Assert.DoesNotContain(FathomConfiguration.Declared(configuration.Everywhere()), target => target.Name == "edge-1");   // and the listing agrees
    }

    /// <summary>Audit says that a device matched, at the level asked, and changes nothing.</summary>
    [Fact]
    public async Task Audit_logs_a_match_and_changes_nothing()
    {
        FathomConfiguration configuration = Estate().Policy("see-core", p => p.Where("Tag(\"role\") == \"core\"").Audit("a core device", LogLevel.Warning));
        await using FathomContext context = FathomContext.From(configuration.Everywhere(), services => services.AddLogging(logging => logging.AddFakeLogging()));
        FakeLogCollector log = context.Services.GetRequiredService<FakeLogCollector>();

        _ = context.Environments.Targets;
        Assert.Equal("public", context.Environments.Targets["core-1"].Target.Community.Reveal());
        FakeLogRecord[] matched = [.. log.GetSnapshot().Where(record => record.Id.Id == 1015)];
        Assert.Equal(3, matched.Length);
        Assert.All(matched, record => Assert.Equal(LogLevel.Warning, record.Level));
        Assert.Contains(matched, record => record.Message.Contains("core-9", StringComparison.Ordinal) && record.Message.Contains("a core device", StringComparison.Ordinal));
    }

    /// <summary>An effect without its payload is a policy that does nothing, refused where it is.</summary>
    [Theory]
    [InlineData("Modify", "nothing is Set")]
    [InlineData("Append", "nothing is under Add")]
    [InlineData("Audit", "Log has no Message")]
    public void An_effect_without_its_payload_is_refused(string effect, string said)
    {
        FathomConfiguration configuration = Estate();
        configuration.Policies["empty"] = new FathomPolicyOptions { Effect = Enum.Parse<FathomPolicyEffect>(effect) };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Declared(configuration.Everywhere()).ToList());

        Assert.Contains("Fathom:Policies:empty", refused.Message, StringComparison.Ordinal);
        Assert.Contains(said, refused.Message, StringComparison.Ordinal);
    }

    // ── the assignment ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Assigned at a node, a policy is in force beneath that node and nowhere else.</b> Assigned at the
    /// environment, it is in force at every device in it — which is what a policy called <c>no-v1</c> usually means.
    /// </summary>
    [Fact]
    public void A_policy_assigned_at_a_scope_is_in_force_beneath_it_only()
    {
        FathomConfiguration everywhere = Estate().Policy("nine", p => p.Modify(s => s.Retries = 9));
        everywhere.Environments["lab"].Policies.Add("nine");
        Assert.All(FathomConfiguration.Declared(everywhere), target => Assert.Equal(9, target.Retries));

        FathomConfiguration assigned = Estate().Policy("nine", p => p.Modify(s => s.Retries = 9));
        assigned.Environments["lab"].Scopes["dc-a"].Policies.Add("nine");

        Assert.Equal(9, Named(assigned, "core-1").Retries);                                 // beneath dc-a
        Assert.Equal(9, Named(assigned, "core-2").Retries);
        Assert.Equal(2, Named(assigned, "edge-1").Retries);                                 // in east, but not in dc-a
        Assert.Equal(2, Named(assigned, "core-9").Retries);                                 // the other branch
    }

    /// <summary>The same, said in the chain, where the assignment sits in the path it is about.</summary>
    [Fact]
    public void An_assignment_is_a_word_in_the_path()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Policy("v3-for-core", p => p.Where("Tag(\"role\") == \"core\"").Modify(s => s.WithUser("ops")))
            .Policy("slow", p => p.Modify(s => s.Timeout = TimeSpan.FromSeconds(9)))
            .AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase")
            .Environment("acme", acme => acme
                .Scope("hq", hq => hq
                    .Assign("v3-for-core")
                    .Target("core-1", "10.40.1.1", t => t.WithTags("role=core"))
                    .Target("sw-1", "10.40.1.2", t => t.WithTags("role=access")))
                .Scope("branch", branch => branch
                    .Target("core-2", "10.41.1.1", t => t.WithTags("role=core").Assign("slow"))
                    .Target("sw-2", "10.41.1.2")));

        Assert.Equal(SnmpVersion.V3, Named(configuration, "core-1").Version);                     // core, beneath the assignment
        Assert.Equal(SnmpVersion.V2c, Named(configuration, "sw-1").Version);                     // beneath it, but not core
        Assert.Equal(SnmpVersion.V2c, Named(configuration, "core-2").Version);                   // core, but not beneath it
        Assert.Equal(TimeSpan.FromSeconds(9), Named(configuration, "core-2").Timeout);           // assigned on its own row
        Assert.Equal(TimeSpan.FromSeconds(5), Named(configuration, "sw-2").Timeout);
    }

    /// <summary><b>The nearest assignment speaks last.</b> Root first, so a scope's policy overrides the environment's, and a target's overrides the scope's.</summary>
    [Fact]
    public void The_nearest_assignment_has_the_last_word()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Policy("outer", p => p.Modify(s => s.Community = "outer"))
            .Policy("inner", p => p.Modify(s => s.Community = "inner"))
            .Policy("own", p => p.Modify(s => s.Community = "own"))
            .Environment("lab", lab => lab
                .Assign("outer")
                .Scope("dc-a", dc => dc
                    .Assign("inner")
                    .Target("core-1", "10.0.0.1")
                    .Target("core-2", "10.0.0.2", t => t.Assign("own")))
                .Target("edge-1", "10.1.0.9"));

        Assert.Equal("inner", Named(configuration, "core-1").Community.Reveal());
        Assert.Equal("own", Named(configuration, "core-2").Community.Reveal());
        Assert.Equal("outer", Named(configuration, "edge-1").Community.Reveal());
    }

    /// <summary>
    /// <b>A policy assigned nowhere is in force nowhere</b>, and the composition says so as a warning: nothing in a
    /// configuration is in force everywhere by saying nothing, and a library entry kept for later is not an error.
    /// </summary>
    [Fact]
    public async Task A_policy_assigned_nowhere_is_in_force_nowhere_and_said()
    {
        FathomConfiguration configuration = Estate().Policy("orphan", p => p.Modify(s => s.Retries = 9));
        await using FathomContext context = FathomContext.From(configuration, services => services.AddLogging(logging => logging.AddFakeLogging()));

        Assert.All(context.Environments.Targets, node => Assert.Equal(2, node.Target.Retries));          // in force at none
        FakeLogRecord said = Assert.Single(context.Services.GetRequiredService<FakeLogCollector>().GetSnapshot(), r => r.Id.Id == 1038);
        Assert.Equal(LogLevel.Warning, said.Level);
        Assert.Contains("Fathom:Policies:orphan: is assigned nowhere", said.Message, StringComparison.Ordinal);
    }

    /// <summary>Policies assigned at one level apply in the order they are named there — so the file and the chain agree.</summary>
    [Fact]
    public void Policies_at_one_level_apply_in_the_order_they_are_named()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Policy("b-second", p => p.Modify(s => s.Community = "second"))
            .Policy("a-first", p => p.Modify(s => { s.Community = "first"; s.Retries = 1; }))
            .Environment("lab", lab => lab.Assign("a-first", "b-second").Target("core-1", "10.0.0.1"));

        SnmpTarget target = FathomConfiguration.Declared(configuration).Single();
        Assert.Equal("second", target.Community.Reveal());                                  // b-second spoke last
        Assert.Equal(1, target.Retries);                                                    // only a-first stated this
    }

    /// <summary>An exemption on a node removes a policy for that node and everything beneath it, whatever assigned it above.</summary>
    [Fact]
    public void An_exemption_lifts_a_policy_for_a_subtree()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Policy("nine", p => p.Modify(s => s.Retries = 9))
            .Environment("lab", lab => lab
                .Scope("dc-a", dc => dc.Exempt("nine").Target("core-1", "10.0.0.1"))
                .Target("edge-1", "10.1.0.9", t => t.Exempt("nine"))
                .Target("edge-2", "10.1.0.10"));

        Assert.Equal(2, Named(configuration, "core-1").Retries);
        Assert.Equal(2, Named(configuration, "edge-1").Retries);
        Assert.Equal(9, Named(configuration, "edge-2").Retries);
    }

    /// <summary>An assignment or an exemption of a policy the configuration does not declare is a typo, refused naming the node.</summary>
    [Fact]
    public void Naming_an_undeclared_policy_is_refused_where_it_is()
    {
        FathomConfiguration configuration = Estate();
        configuration.Environments["lab"].Scopes["west"].Policies.Add("ghost");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("Fathom:Environments:lab:Scopes:west:Policies", refused.Message, StringComparison.Ordinal);
        Assert.Contains("ghost", refused.Message, StringComparison.Ordinal);
    }

    // ── enforcement over the cadence ───────────────────────────────────────────────────────────────

    /// <summary>A policy's cadence beats the watch's own and the tree's: it lands on the node as the word applied last.</summary>
    [Fact]
    public async Task A_policy_cadence_is_enforced_over_the_watch_and_the_tree()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", e => e.Variable("sysUpTime.0", v => v.WithInterval(TimeSpan.FromSeconds(1))))
            .Policy("slow-edge", p => p.Where("Tag(\"role\") == \"edge\"").Modify(s => s.WithInterval(TimeSpan.FromMinutes(5))))
            .Environment("lab", lab => lab.WithInterval(TimeSpan.FromSeconds(30))
                .Target("core-1", "10.0.0.1", t => t.WithTags("role=core"))
                .Target("edge-1", "10.1.0.9", t => t.WithTags("role=edge")));
        await using FathomContext context = FathomContext.From(configuration.Everywhere());

        Assert.Null(context.Environments.Targets["core-1"].Enforced);
        Assert.Equal(TimeSpan.FromMinutes(5), context.Environments.Targets["edge-1"].Enforced?.Interval);

        FathomPollPlan watch = new FathomPollPlan([context.Mib.Reference("sysUpTime.0")], TimeSpan.FromSeconds(1)) { IntervalFixed = true };
        Assert.Equal(TimeSpan.FromSeconds(1), watch.With(context.Environments["lab"].PollOverrides).Interval);       // the tree yields to the watch
        Assert.Equal(TimeSpan.FromMinutes(5), watch.Enforce(context.Environments.Targets["edge-1"].Enforced).Interval);       // the watch yields to enforcement
    }

    // ── the credential ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Naming a user means v3, and the user is the one the security section declares, resolved once.</summary>
    [Fact]
    public void A_policy_that_names_a_user_promotes_the_devices_it_selects_to_v3()
    {
        FathomConfiguration configuration = Estate()
            .AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
            .Policy("core-v3", p => p.Where("Tag(\"role\") == \"core\"").Modify(s => s.User = "ops"));

        SnmpTarget promoted = Named(configuration, "core-1");
        Assert.Equal(SnmpVersion.V3, promoted.Version);
        Assert.Equal("ops", promoted.User!.UserName);
        Assert.Equal(SnmpVersion.V2c, Named(configuration, "edge-1").Version);                   // not selected
        Assert.Null(Named(configuration, "edge-1").User);
    }

    /// <summary>A user nothing declares is a configuration fault, named where it is, before anything is asked of a device.</summary>
    [Fact]
    public void A_policy_naming_a_user_no_security_section_declares_is_refused()
    {
        FathomConfiguration configuration = Estate().Policy("ghost-user", p => p.Modify(s => s.User = "ghost"));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Declared(configuration.Everywhere()).ToList());

        Assert.Contains("Fathom:Policies:ghost-user:Set:User", refused.Message, StringComparison.Ordinal);
        Assert.Contains("ghost", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Naming a user and a version that is not v3 is a configuration that cannot mean anything; guessing which half was meant would be worse.</summary>
    [Fact]
    public void A_policy_that_says_both_v3_and_not_v3_is_refused()
    {
        FathomConfiguration configuration = Estate()
            .AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase")
            .Policy("contradiction", p => p.Modify(s => { s.User = "ops"; s.Version = SnmpVersion.V1; }));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Declared(configuration.Everywhere()).ToList());

        Assert.Contains("Fathom:Policies:contradiction:Set", refused.Message, StringComparison.Ordinal);
        Assert.Contains("V1", refused.Message, StringComparison.Ordinal);
    }

    // ── the configuration says it, and says it wrong ────────────────────────────────────────────────────

    /// <summary>A condition that does not parse is a startup failure quoting it, never a rule that quietly matches nothing.</summary>
    [Fact]
    public void A_condition_that_does_not_parse_is_refused_where_it_is()
    {
        FathomConfiguration configuration = Estate().Policy("broken", p => p.Where("Name.StartsWith(").Modify(s => s.Community = "never"));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("Fathom:Policies:broken:When", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Name.StartsWith(", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A network that is not one is refused when the condition is judged, naming it.</summary>
    [Fact]
    public void A_network_that_is_not_a_network_is_refused()
    {
        FathomConfiguration configuration = Estate().Policy("bad-net", p => p.Where("In(\"10.0.0.0/99\")").Modify(s => s.Community = "never"));

        FormatException refused = Assert.Throws<FormatException>(() => FathomConfiguration.Declared(configuration.Everywhere()).ToList());

        Assert.Contains("10.0.0.0/99", refused.Message, StringComparison.Ordinal);
    }

    // ── one configuration, every face ───────────────────────────────────────────────────────────────────

    /// <summary>The fluent chain and the file are one graph here as everywhere: written, read back, and the same.</summary>
    [Fact]
    public void A_policy_survives_the_round_trip_through_the_configuration()
    {
        FathomConfiguration configuration = Estate()
            .Policy("ro", p => p.Where("Name.StartsWith(\"core-\")").Where("ResolvedEndPoint.Port == 161").Modify(s => { s.Community = "ro"; s.Retries = 7; }));
        configuration.Environments["lab"].Scopes["east"].Policies.Add("ro");

        FathomConfiguration bound = FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration));

        FathomPolicyOptions policy = bound.Policies["ro"];
        Assert.Equal("(Name.StartsWith(\"core-\")) && (ResolvedEndPoint.Port == 161)", policy.When);
        Assert.Equal(FathomPolicyEffect.Modify, policy.Effect);
        Assert.Equal("ro", policy.Set!.Community);
        Assert.Equal(7, policy.Set.Retries);
        Assert.Equal(["ro"], bound.Environments["lab"].Scopes["east"].Policies);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(FathomConfiguration.ToJson(configuration)),
            System.Text.Json.Nodes.JsonNode.Parse(FathomConfiguration.ToJson(bound))));
    }

    /// <summary>The composed tree and a listing of the configuration's targets say the same thing, because one walk settles both.</summary>
    [Fact]
    public async Task The_composed_tree_and_the_listed_targets_agree()
    {
        FathomConfiguration configuration = Estate().Policy("core-ro", p => p.Where("Name.StartsWith(\"core-\")").Modify(s => { s.Community = "s3cret"; s.Retries = 6; }));
        await using FathomContext context = FathomContext.From(configuration.Everywhere());

        foreach (SnmpTarget listed in FathomConfiguration.Declared(configuration.Everywhere()))
        {
            SnmpTarget composed = context.Environments.Targets[listed.Name].Target;
            Assert.Equal(listed.Community.Reveal(), composed.Community.Reveal());
            Assert.Equal(listed.Retries, composed.Retries);
        }

        Assert.Equal("s3cret", context.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal(6, context.Environments.Targets["core-2"].Target.Retries);
        Assert.Equal("public", context.Environments.Targets["edge-1"].Target.Community.Reveal());
    }

    /// <summary>A policy written into a running configuration reshapes the estate, like every other word.</summary>
    [Fact]
    public async Task A_policy_added_to_a_running_configuration_reshapes_the_estate()
    {
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", "10.0.0.1")));
        Assert.Equal("public", context.Environments.Targets["core-1"].Target.Community.Reveal());
        context.Set(new Dictionary<string, object?>                                           // defined, and assigned where it is for, in one change
        {
            ["Policies:core"] = new Dictionary<string, object?>
            {
                ["When"] = "Name.StartsWith(\"core-\")",
                ["Set"] = new Dictionary<string, object?> { ["Community"] = "s3cret" },
            },
            ["Environments:lab:Policies:0"] = "core",
        });

        Assert.Equal("s3cret", context.Environments.Targets["core-1"].Target.Community.Reveal());
    }

    /// <summary>A condition handed over as code is what a file cannot spell; the container holds the graph itself and keeps it.</summary>
    [Fact]
    public async Task A_code_condition_composes_through_the_container()
    {
        await using ServiceProvider services = new ServiceCollection()
            .AddFathom(snmp => snmp
                .Environment("lab", lab => lab.Assign("dash-one", "core").Target("core-1", "10.0.0.1").Target("edge-1", "10.1.0.9"))
                .Policy("dash-one", p => p.Where(t => t.Name.EndsWith("-1", StringComparison.Ordinal)).Modify(s => s.Retries = 5))
                .Policy("core", p => p.Where(t => t.Name.StartsWith("core", StringComparison.Ordinal)).Modify(s => s.Community = "from-code")))
            .BuildServiceProvider();

        FathomEnvironments root = services.GetRequiredService<FathomEnvironments>();
        Assert.Equal(5, root.Targets["core-1"].Target.Retries);
        Assert.Equal(5, root.Targets["edge-1"].Target.Retries);
        Assert.Equal("from-code", root.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal("public", root.Targets["edge-1"].Target.Community.Reveal());
    }

    /// <summary>A lambda condition is refused where a configuration is what will be read, naming the policy — it does not silently vanish.</summary>
    [Fact]
    public void A_lambda_condition_is_refused_where_only_a_configuration_can_be_carried()
    {
        FathomConfiguration configuration = Estate().Policy("code", p => p.Where(t => t.Name.StartsWith("core", StringComparison.Ordinal)).Modify(s => s.Community = "x"));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(configuration.Everywhere()));

        Assert.Contains("Fathom:Policies:code:When", refused.Message, StringComparison.Ordinal);
        Assert.Contains("AddFathom", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The credential path end to end: a v2c row, a policy that names a USM user, and a real v3 agent that
    /// answers nothing else. Naming a user means v3, so the promotion, the localized keys and the read all
    /// follow from one line of configuration.
    /// </summary>
    [Fact]
    public async Task A_policy_that_names_a_user_reads_a_real_v3_agent()
    {
        UsmUser user = UsmUsers.Define("ops", u => u
            .WithAuth(AuthProtocol.HmacSha256, "ops-auth-passphrase")
            .WithPriv(PrivProtocol.Aes128, "ops-priv-passphrase"));
        await using var agent = new UdpSnmpListener(
            new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default)),
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0),
            new BerSnmpCodec(),
            usm: new UsmEngine([0x80, 0x00, 0x1f, 0x88, 0x04, 0x6f, 0x70, 0x73], [user]));

        // The row says nothing about v3 at all: it is a plain v2c target until the policy speaks.
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
            .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
            .Policy("core-v3", p => p.Where("Name.StartsWith(\"core-\")").Modify(s => s.User = "ops"))
            .Everywhere());

        SnmpTarget promoted = context.Environments.Targets["core-1"].Target;
        Assert.Equal(SnmpVersion.V3, promoted.Version);
        SnmpVariableSet read = await context.Channels.Create(promoted).GetVariablesAsync(["sysName.0"]);

        Assert.Equal("core-1", read.Get<string>("sysName.0"));
    }

    /// <summary>A policy is a configuration fact, so it reaches the wire: a device answering only the policy's community is read.</summary>
    [Fact]
    public async Task A_policy_supplies_the_credential_the_read_actually_uses()
    {
        await using ISnmpListener device = new SnmpAgent(
            SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default),
            community: "s3cret-core").Serve();

        // The row carries the wrong community on purpose; the policy is what corrects the estate.
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", device.EndPoint.ToString(), t => t.WithCommunity("wrong")))
            .Policy("loopback", p => p.Where("In(\"127.0.0.0/8\")").Modify(s => s.Community = "s3cret-core"))
            .Everywhere());

        SnmpVariableSet read = await context.Channels.Create(context.Environments.Targets["core-1"].Target).GetVariablesAsync(["sysName.0"]);

        Assert.Equal("core-1", read.Get<string>("sysName.0"));
    }
}
