// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A file written before variables pulled is said again in the current shape, meaning what it meant.</b> Each old
/// rule that put something in force without a level naming it -- a watch or a policy assigned nowhere, a watch's
/// <c>Where</c> over the target, every sink fed every sample -- is written out where it held.
/// </summary>
public sealed class MigrationTests
{
    private static FathomConfigurationMigrated Migrate(string yaml)
        => FathomConfigurationMigration.Migrate(new ConfigurationBuilder()
            .AddYamlStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(yaml))).Build().GetSection(FathomConfiguration.Section));

    private const string Old = """
        Fathom:
          Environments:
            lab:
              Policies: [ v3 ]
              Scopes:
                dc-a:
                  Watches: [ system ]
                  Targets:
                    - Name: core-1
                      Address: 127.0.0.1:16161
                      Variables:
                        - { OidPrefix: ifTable, Interval: 00:00:05 }
                    - { Name: edge-1, Address: 127.0.0.1:16162 }
          Watches:
            system: { Objects: [ sysName.0, sysUpTime.0 ], Interval: 00:00:30 }
            ports:
              Objects: [ ifOperStatus ]
              Rules: [ { When: 'Value.ToInt64() == 2', Level: Warning, Message: port is down } ]
            core-cpu: { Objects: [ hrProcessorLoad ], Where: 'Name.StartsWith("core-")' }
          Policies:
            v3: { When: 'Tag("role") == "core"', Set: { Retries: 3 } }
            slow: { When: 'Name == "edge-1"', Set: { Timeout: 00:00:05 } }
          Sinks:
            audit: { Kind: log }
        """;

    [Fact]
    public void An_assigned_watch_is_a_variable_where_it_was_assigned_and_an_unassigned_one_is_one_on_every_environment()
    {
        FathomConfiguration migrated = Migrate(Old).Configuration;

        SnmpVariableOptions system = Assert.Single(migrated.Environments["lab"].Scopes["dc-a"].Variables);
        Assert.Equal("system", system.Name);
        Assert.Equal(["sysName.0", "sysUpTime.0"], system.Objects);
        Assert.Equal(TimeSpan.FromSeconds(30), system.Interval);
        Assert.Equal("ports", Assert.Single(migrated.Environments["lab"].Variables).Name);
        Assert.Equal("port is down", Assert.Single(migrated.Watches["ports"].Rules).Message);   // its rules stay on a view
        Assert.DoesNotContain("system", migrated.Watches.Keys);                                  // nothing left to say
    }

    [Fact]
    public void A_watchs_where_over_the_target_is_a_policy_appending_its_variable_and_it_pulls_only_there()
    {
        FathomConfiguration migrated = Migrate(Old).Configuration;

        FathomPolicyOptions policy = migrated.Policies["watch-core-cpu"];
        Assert.Equal((FathomPolicyEffect.Append, "Name.StartsWith(\"core-\")"), (policy.Effect, policy.When));
        Assert.Contains("watch-core-cpu", migrated.Environments["lab"].Policies);

        using FathomContext context = FathomContext.From(migrated);
        Assert.Contains(context.Environments.Targets["core-1"].Pulls, pull => pull.Name == "core-cpu");
        Assert.DoesNotContain(context.Environments.Targets["edge-1"].Pulls, pull => pull.Name == "core-cpu");
    }

    [Fact]
    public void A_policy_assigned_nowhere_is_assigned_first_at_every_environment_and_one_assigned_stays_where_it_was()
    {
        FathomConfiguration migrated = Migrate(Old).Configuration;

        Assert.Equal(["slow", "watch-core-cpu", "v3"], migrated.Environments["lab"].Policies);
        Assert.Equal(TimeSpan.FromSeconds(5), FathomConfiguration.Targets(migrated).Single(t => t.Name == "edge-1").Timeout);
    }

    [Fact]
    public void Sinks_no_watch_named_are_fed_every_sample_by_a_watch_that_admits_all()
    {
        FathomConfiguration migrated = Migrate(Old).Configuration;

        FathomWatchOptions every = migrated.Watches["every"];
        Assert.Null(every.Where);
        Assert.Equal(["audit"], every.Sinks);
    }

    [Fact]
    public void A_variables_prefix_is_its_objects_and_each_change_is_said_at_its_key()
    {
        FathomConfigurationMigrated migrated = Migrate(Old);

        SnmpVariableOptions ifTable = Assert.Single(migrated.Configuration.Environments["lab"].Scopes["dc-a"].Targets[0].Variables);
        Assert.Equal(["ifTable"], ifTable.Objects);
        Assert.Contains(migrated.Changes, change => change.StartsWith("Environments:lab:Scopes:dc-a:Targets:0:Variables:0: OidPrefix", StringComparison.Ordinal));
        Assert.Contains(migrated.Changes, change => change.StartsWith("Policies:slow: assigned nowhere", StringComparison.Ordinal));
    }

    [Fact]
    public void A_policy_that_appended_a_watch_appends_its_variable()
    {
        FathomConfiguration migrated = Migrate("""
            Fathom:
              Environments:
                lab:
                  Policies: [ lldp ]
                  Targets: [ { Name: core-1, Address: 127.0.0.1:16161 } ]
              Watches:
                neighbours: { Objects: [ lldpRemTable ] }
              Policies:
                lldp: { When: 'Name == "core-1"', Effect: Append, Add: { Watches: [ neighbours ], Tags: { lldp: yes } } }
            """).Configuration;

        FathomPolicyAddOptions add = migrated.Policies["lldp"].Add!;
        Assert.Equal(("neighbours", "lldpRemTable"), (Assert.Single(add.Variables).Name, add.Variables[0].Objects[0]));
        Assert.Empty(migrated.Environments["lab"].Variables);   // appended where it held, not everywhere
    }

    [Fact]
    public void A_file_already_in_the_current_shape_comes_back_as_it_was_with_nothing_changed()
    {
        const string current = """
            Fathom:
              Environments:
                lab:
                  Policies: [ v3 ]
                  Variables: [ { Name: system, Objects: [ sysName.0 ] } ]
                  Targets: [ { Name: core-1, Address: 127.0.0.1:16161 } ]
              Watches:
                names: { Where: 'Object.Name == "sysName.0"', Sinks: [ audit ] }
              Policies:
                v3: { When: 'Tag("role") == "core"', Set: { Retries: 3 } }
              Sinks:
                audit: { Kind: log }
            """;

        FathomConfigurationMigrated migrated = Migrate(current);

        Assert.Empty(migrated.Changes);
        FathomConfiguration bound = FathomConfiguration.Bind(new ConfigurationBuilder()
            .AddYamlStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(current))).Build().GetSection(FathomConfiguration.Section));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(FathomConfiguration.ToJson(bound)), JsonNode.Parse(FathomConfiguration.ToJson(migrated.Configuration))));
    }
}
