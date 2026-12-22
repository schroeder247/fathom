// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A word said in the wrong shape is refused by its key.</b> The framework's binder skips a section where it wants a
/// value and a value where it wants a section, so the word was not said at all and the configuration was reported valid:
/// no rate limit, no community, nothing polled (beta PSX-005, BRK-005). An enum takes any number, and
/// <c>SnmpVersion</c>'s numbers are the wire's, so <c>Version: 1</c> spoke v2c (beta BRK-004).
/// </summary>
public sealed class ConfigurationShapeTests
{
    private static IConfigurationRoot Json(string json) => new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

    private static string Refused(string json)
        => Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind(Json(json).GetSection("Fathom"))).Message;

    private static string Lab(string words) => $$$"""{ "Fathom": { "Environments": { "lab": { {{{words}}}, "Targets": { "sw": { "Address": "127.0.0.1" } } } } } }""";

    [Theory]
    [InlineData("""  "Rate": { "PerSecond": 50 }  """, "Fathom:Environments:lab:Rate is one value, and here it has 'PerSecond' beneath it")]
    [InlineData("""  "Timeout": { "Seconds": 5 }  """, "Fathom:Environments:lab:Timeout is one value")]
    [InlineData("""  "Retries": [ 1 ]  """, "Fathom:Environments:lab:Retries is one value")]
    [InlineData("""  "Community": { "a": { "b": "c" } }  """, "Fathom:Environments:lab:Community is one value")]
    [InlineData("""  "Variables": [ { "Objects": [ { "Name": "sysName" } ] } ]  """, "Fathom:Environments:lab:Variables:0:Objects:0 is one value")]
    public void Keys_beneath_a_value_are_refused(string words, string said)
        => Assert.Contains(said, Refused(Lab(words)), StringComparison.Ordinal);

    [Theory]
    [InlineData("""  "Variables": [ "sysName", "sysUpTime" ]  """, "Fathom:Environments:lab:Variables:0 is a variable, and here it is the value 'sysName'; its words go beneath it, as { Objects: [ … ] }")]
    [InlineData("""  "Variables": "sysName"  """, "Fathom:Environments:lab:Variables is a list, and here it is the value 'sysName'")]
    [InlineData("""  "Discover": "10.0.0.0/30"  """, "Fathom:Environments:lab:Discover is ")]
    [InlineData("""  "Variables": [ { "Objects": "sysName" } ]  """, "Fathom:Environments:lab:Variables:0:Objects is a list, and here it is the value 'sysName'; say it as a list, [ sysName ]")]
    [InlineData("""  "Scopes": { "dc-a": "core" }  """, "Fathom:Environments:lab:Scopes:dc-a is a scope, and here it is the value 'core'")]
    public void A_value_where_a_section_or_a_list_belongs_is_refused(string words, string said)
        => Assert.Contains(said, Refused(Lab(words)), StringComparison.Ordinal);

    [Theory]
    [InlineData("""{ "Fathom": { "Targets": "core-1" } }""", "Fathom:Targets is a section of named items, and here it is the value 'core-1'")]
    [InlineData("""{ "Fathom": { "Targets": { "core-1": "10.0.0.1" } } }""", "Fathom:Targets:core-1 is a target, and here it is the value '10.0.0.1'; its words go beneath it, as { Address: … }")]
    [InlineData("""{ "Fathom": { "Watches": { "down": { "Rules": [ "Value == 2" ] } } } }""", "Fathom:Watches:down:Rules:0 is a log rule, and here it is the value 'Value == 2'")]
    [InlineData("""{ "Fathom": "hello" }""", "Fathom is a section, and here it is the value 'hello'")]
    public void A_value_where_the_configurations_own_sections_belong_is_refused(string json, string said)
        => Assert.Contains(said, Refused(json), StringComparison.Ordinal);

    /// <summary>A file read into a context says the same: every face reads one configuration.</summary>
    [Fact]
    public void A_context_refuses_them_too()
        => Assert.Contains("Fathom is a section", Assert.Throws<InvalidOperationException>(() => FathomContext.From(Json("""{ "Fathom": "hello" }"""))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("7")]
    [InlineData("V1,V2c")]
    public void A_version_by_any_other_number_is_refused_naming_the_ones_there_are(string version)
        => Assert.Contains($"Fathom:Environments:lab:Version: '{version}' is not one of V1, V2c, V3", Refused(Lab($"\"Version\": \"{version}\"")), StringComparison.Ordinal);

    [Theory]
    [InlineData("V1", SnmpVersion.V1)]
    [InlineData("v2C", SnmpVersion.V2c)]
    [InlineData("1", SnmpVersion.V1)]
    [InlineData("2c", SnmpVersion.V2c)]
    [InlineData("3", SnmpVersion.V3)]
    public void A_version_is_taken_by_its_name_or_as_snmpget_takes_it(string version, SnmpVersion expected)
        => Assert.Equal(expected, FathomConfiguration.Bind(Json(Lab($"\"Version\": \"{version}\"")).GetSection("Fathom")).Environments["lab"].Version);

    /// <summary>What says nothing is not a wrong shape: an empty section, an empty list, a null.</summary>
    [Fact]
    public void An_empty_section_and_an_empty_list_say_nothing()
        => Assert.Single(FathomConfiguration.Bind(Json(Lab("""  "Variables": [], "Scopes": {}, "Rate": null, "Discover": {}  """)).GetSection("Fathom")).Environments);
}
