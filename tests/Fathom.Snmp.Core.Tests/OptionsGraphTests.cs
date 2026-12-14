// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Configuration is derived from the components, never maintained beside them.</b> The section keys are
/// the property names of the options types, so the file's schema and the graph cannot drift — they are the
/// same thing.
/// </summary>
/// <remarks>
/// The draft this replaces indexed <c>IConfiguration</c> with twenty-seven string literals, which is exactly
/// the list CONVENTIONS §2a exists to delete: "every one of those lists is a thing a contributor has to
/// remember, and a thing a contributor has to remember eventually rots."
/// </remarks>
public class OptionsGraphTests
{
    private static IConfiguration Config(string json)
        => new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
            .Build();

    [Fact]
    public void The_configuration_binds_to_the_graph_by_property_name()
    {
        FathomConfiguration graph = FathomConfiguration.Bind(Config("""
        { "Fathom": { "Environments": { "lab": {
            "Interval": "00:01:00",
            "Scopes": { "dc-a": { "Stagger": "00:00:08",
                "Targets": [ { "Address": "10.0.0.1", "Name": "core-1",
                    "Channel": { "Port": 1161, "Timeout": "00:00:03" },
                    "Variables": [ { "OidPrefix": "system", "Interval": "00:00:05" } ] } ] } } } } } }
        """).GetSection("Fathom"));

        FathomEnvironmentOptions lab = graph.Environments["lab"];
        Assert.Equal(TimeSpan.FromMinutes(1), lab.Interval);
        FathomScopeOptions dcA = lab.Scopes["dc-a"];
        Assert.Equal(TimeSpan.FromSeconds(8), dcA.Stagger);

        SnmpTargetOptions core1 = Assert.Single(dcA.Targets);
        Assert.Equal("10.0.0.1", core1.Address);
        Assert.Equal(1161, core1.Channel!.Port);
        Assert.Equal("system", Assert.Single(core1.Variables).OidPrefix);
    }

    /// <summary>Every section the generator knows about is composed; the enum is the checklist.</summary>
    [Fact]
    public void Every_declared_section_has_a_key_and_a_type()
    {
        Assert.Equal(
            // The declared Order, which is the one thing a schema cannot derive: security before the
            // policies and targets that name its users, MIBs before the names looked up in them.
            [FathomConfigurationSection.Security, FathomConfigurationSection.Mibs, FathomConfigurationSection.Identify, FathomConfigurationSection.Policies,
             FathomConfigurationSection.Environments, FathomConfigurationSection.Channels, FathomConfigurationSection.Receivers,
             FathomConfigurationSection.Agents, FathomConfigurationSection.Watches, FathomConfigurationSection.Sinks, FathomConfigurationSection.Api],
            FathomConfigurationSections.InOrder);

        Assert.Equal("mibs", FathomConfigurationSections.Key(FathomConfigurationSection.Mibs));
        Assert.Equal(typeof(FathomEnvironmentOptions), FathomConfigurationSections.OptionsType(FathomConfigurationSection.Environments));
    }

    // ── validation ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A typo stops the deployment, and says where it is. The alternative is one device that is silently
    /// mute at three in the morning.
    /// </summary>
    [Fact]
    public void A_bad_row_fails_at_startup_naming_where_it_is()
    {
        InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() =>
            FathomConfiguration.Bind(Config("""
            { "Fathom": { "Environments": { "lab": { "Scopes": { "dc-a": { "Scopes": { "rack-3": {
                "Targets": [ { "Name": "core-9", "Community": "public" } ] } } } } } } } }
            """).GetSection("Fathom")));

        Assert.Contains("dc-a", failed.Message, StringComparison.Ordinal);
        Assert.Contains("rack-3", failed.Message, StringComparison.Ordinal);      // the nested path, not just the top
        Assert.Contains("Address", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unparseable_address_is_caught_before_anything_is_polled()
    {
        InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() =>
            FathomConfiguration.Bind(Config("""
            { "Fathom": { "Environments": { "lab": { "Targets": [ { "Address": "10.0.0.1:not-a-port" } ] } } } }
            """).GetSection("Fathom")));

        Assert.Contains("10.0.0.1:not-a-port", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_variable_with_no_object_is_caught()
    {
        InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() =>
            FathomConfiguration.Bind(Config("""
            { "Fathom": { "Environments": { "lab": { "Targets": [ { "Address": "10.0.0.1", "Variables": [ { "Interval": "00:00:05" } ] } ] } } } }
            """).GetSection("Fathom")));

        Assert.Contains("OidPrefix", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_valid_configuration_validates()
    {
        FathomConfiguration graph = FathomConfiguration.Bind(Config("""
        { "Fathom": { "Environments": { "lab": { "Targets": [ { "Address": "10.0.0.1" } ] } } } }
        """).GetSection("Fathom"));

        Assert.Equal(ValidateOptionsResult.Success, FathomEnvironmentGraphValidatorProbe.Validate(graph));
    }

    private sealed class FathomEnvironmentGraphValidatorProbe
    {
        public static ValidateOptionsResult Validate(FathomConfiguration options)
            => new ServiceCollection()
                .AddFathom()
                .BuildValidated()
                .GetServices<IValidateOptions<FathomConfiguration>>()
                .Select(validator => validator.Validate(null, options))
                .FirstOrDefault(result => result.Failed) ?? ValidateOptionsResult.Success;
    }

    // ── the two faces ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A fluent verb and a file write the same graph, so a deployment can declare half its environment in each
    /// and get one tree.
    /// </summary>
    [Fact]
    public async Task A_verb_and_a_file_write_the_same_graph()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(Config("""
            { "Fathom": { "Environments": { "lab": { "Scopes": { "dc-a": { "Targets": [ { "Address": "10.0.0.1", "Name": "from-file" } ] } } } } } }
            """).GetSection("Fathom"))
            .AddFathom(snmp => snmp.Environment("lab", lab => lab.Target("from-code", "10.0.0.2")))
            .BuildValidated();

        await using (services)
        {
            FathomEnvironments environment = services.GetRequiredService<FathomEnvironments>();

            Assert.Equal(["from-file", "from-code"], environment.Targets.Select(t => t.Name));
        }
    }

    /// <summary>A named scope declared twice continues configuring that row — the AddHttpClient rule.</summary>
    [Fact]
    public async Task A_scope_declared_twice_is_one_scope()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(snmp => snmp.Environment("lab", lab => lab.Scope("dc-a", scope => scope.Interval = TimeSpan.FromSeconds(30))))
            .AddFathom(snmp => snmp.Environment("lab", lab => lab.Scope("dc-a", scope => scope.Targets.Add(new SnmpTargetOptions { Address = "10.0.0.1" }))))
            .BuildValidated();

        await using (services)
        {
            FathomEnvironments environment = services.GetRequiredService<FathomEnvironments>();

            IFathomScope dcA = Assert.Single(environment["lab"].Scopes);
            Assert.Equal(TimeSpan.FromSeconds(30), dcA.PollOverrides?.Interval);
            Assert.Single(dcA.Targets);
        }
    }
}
