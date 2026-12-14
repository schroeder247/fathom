// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;
using YamlDotNet.Serialization;

namespace Fathom.Templates.Tests;

/// <summary>
/// <b>Exporting what a device actually implements.</b> A monitoring template is usually written by hand from
/// a vendor PDF and then drifts; here it is derived from a walk of the device itself, so it says what that
/// device really answers rather than what its documentation claims.
/// </summary>
public class TemplateTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    /// <summary>A device with two scalars and a two-row table — the two shapes a template has to express.</summary>
    private static SnmpVariableSet Walked() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242)),
        // ifIndex is part of any real walk of ifTable, and it is what a Prometheus lookup keys on.
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.2"), SnmpValue.Integer(2)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.2"), SnmpValue.OctetString("eth1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.2"), SnmpValue.Counter32(900)),
    ], Mib);

    private static Dictionary<string, object> Parse(string yaml)
        => new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml)!;

    // ── Zabbix ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_zabbix_template_names_itself_and_its_group()
    {
        var exporter = new ZabbixTemplateExporter("Acme Switch", "Templates/Network");

        Dictionary<string, object> template = Parse(exporter.Export(Walked(), Mib));

        Assert.Equal("zabbix", exporter.Format);
        Assert.Equal(".yaml", exporter.FileExtension);
        Assert.Equal("Acme Switch", ((Dictionary<object, object>)((List<object>)
            ((Dictionary<object, object>)template["zabbix_export"])["templates"])[0])["template"]);
    }

    /// <summary>A scalar becomes an item; the OID it polls is the instance, not the object.</summary>
    [Fact]
    public void A_scalar_becomes_an_item_polling_its_instance()
    {
        string yaml = new ZabbixTemplateExporter("Acme").Export(Walked(), Mib);

        Assert.Contains("sysDescr", yaml, StringComparison.Ordinal);
        Assert.Contains("1.3.6.1.2.1.1.1.0", yaml, StringComparison.Ordinal);
        Assert.Contains("SNMP_AGENT", yaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// A table becomes a discovery rule, not one item per row. A template with a row baked in stops being
    /// true the moment an interface is added, which is the thing hand-written templates get wrong.
    /// </summary>
    [Fact]
    public void A_table_becomes_a_discovery_rule_rather_than_a_row_per_interface()
    {
        string yaml = new ZabbixTemplateExporter("Acme").Export(Walked(), Mib);

        Assert.Contains("discovery_rules", yaml, StringComparison.Ordinal);
        Assert.Contains("ifTable", yaml, StringComparison.Ordinal);
        Assert.Contains("{#SNMPINDEX}", yaml, StringComparison.Ordinal);

        // …and not one item per row.
        Assert.DoesNotContain("1.3.6.1.2.1.2.2.1.10.1", yaml, StringComparison.Ordinal);
    }

    /// <summary>Zabbix checks a uuid's shape: the version nibble is 4 and the variant bits are 10, on every uuid the configuration carries.</summary>
    [Fact]
    public void Every_uuid_is_shaped_as_version_4()
    {
        string yaml = new ZabbixTemplateExporter("Acme").Export(Walked(), Mib);

        System.Text.RegularExpressions.MatchCollection uuids = System.Text.RegularExpressions.Regex.Matches(yaml, @"uuid: ([0-9a-f]{32})");
        Assert.NotEmpty(uuids);
        Assert.All(uuids, match => Assert.Equal('4', match.Groups[1].Value[12]));
        Assert.All(uuids, match => Assert.Contains(match.Groups[1].Value[16], "89ab"));
        Assert.Contains("version: \"6.4\"", yaml, StringComparison.Ordinal);                     // a string, as the importer demands
    }

    /// <summary>A plan carries intervals, so the template carries a delay — the reason a plan is exportable at all.</summary>
    [Fact]
    public void A_poll_plan_exports_its_interval_as_a_delay()
    {
        var plan = new FathomPollPlan([Mib.Reference("sysDescr"), Mib.Reference("ifTable")], TimeSpan.FromMinutes(2));

        string yaml = new ZabbixTemplateExporter("Acme").Export(plan, Mib);

        Assert.Contains("2m", yaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// Quoting is grammar. A template named with an apostrophe has to survive, which is exactly what a
    /// StringBuilder emitting YAML by hand gets wrong — silently, and only for some names.
    /// </summary>
    [Fact]
    public void A_name_with_a_quote_survives_the_round_trip()
    {
        string yaml = new ZabbixTemplateExporter("Bob's \"Edge\" Switch").Export(Walked(), Mib);

        Dictionary<string, object> parsed = Parse(yaml);
        Assert.Equal(
            "Bob's \"Edge\" Switch",
            ((Dictionary<object, object>)((List<object>)
                ((Dictionary<object, object>)parsed["zabbix_export"])["templates"])[0])["template"]);
    }

    // ── Prometheus ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_prometheus_module_walks_what_the_device_implements()
    {
        var exporter = new PrometheusTemplateExporter("acme");

        string yaml = exporter.Export(Walked(), Mib);
        Dictionary<string, object> parsed = Parse(yaml);

        Assert.Equal("prometheus", exporter.Format);
        Assert.Contains("modules", parsed.Keys);
        Assert.Contains("1.3.6.1.2.1.1.1", yaml, StringComparison.Ordinal);     // sysDescr, as an object
        Assert.Contains("1.3.6.1.2.1.2.2", yaml, StringComparison.Ordinal);     // ifTable, walked whole
    }

    /// <summary>
    /// snmp_exporter walks a table once and labels the series by its index, so the module names a lookup
    /// rather than enumerating rows.
    /// </summary>
    [Fact]
    public void A_prometheus_module_labels_a_table_by_its_index()
    {
        string yaml = new PrometheusTemplateExporter("acme").Export(Walked(), Mib);

        Assert.Contains("lookups", yaml, StringComparison.Ordinal);
        Assert.Contains("ifDescr", yaml, StringComparison.Ordinal);
    }

    // ── the seam ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// An exporter self-describes, so tooling addresses it by name and knows what to call the file it
    /// writes. A third-party format plugs in by implementing this one interface.
    /// </summary>
    [Fact]
    public void An_exporter_describes_itself_so_tooling_can_address_it()
    {
        ISnmpTemplateExporter[] formats =
        [
            new ZabbixTemplateExporter("Acme"),
            new PrometheusTemplateExporter("acme"),
        ];

        Assert.Equal(["prometheus", "zabbix"], formats.Select(f => f.Format).Order());
        Assert.All(formats, f => Assert.StartsWith(".", f.FileExtension, StringComparison.Ordinal));
    }

    /// <summary>An empty walk exports an empty template rather than throwing — nothing found is a finding.</summary>
    [Fact]
    public void A_device_that_answered_nothing_still_exports()
    {
        string yaml = new ZabbixTemplateExporter("Acme").Export(SnmpVariableSet.Empty(Mib), Mib);

        Assert.NotEmpty(Parse(yaml));
    }
}

/// <summary>
/// A serializer that meets one object twice emits a YAML anchor and an alias for it — valid YAML that
/// Zabbix's importer will not read, and which appears only once two items happen to share a value.
/// </summary>
public class YamlSharingTests
{
    [Fact]
    public void The_configuration_carries_no_anchors_or_aliases()
    {
        SnmpVariableSet walked = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
        ], SnmpMib.Default);

        string yaml = new ZabbixTemplateExporter("Acme").Export(walked, SnmpMib.Default);

        Assert.DoesNotContain(" &o", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain(" *o", yaml, StringComparison.Ordinal);
    }
}

/// <summary>
/// A lookup whose source is its own target relabels a series with what it already is. It happens when the
/// walk never reached the table's index column, and emitting it would put a no-op in the module rather than
/// admit the index is missing.
/// </summary>
public class PrometheusLookupTests
{
    [Fact]
    public void A_lookup_is_written_only_when_the_index_column_was_walked()
    {
        SnmpVariableSet withoutIndex = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
        ], SnmpMib.Default);

        SnmpVariableSet withIndex = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
        ], SnmpMib.Default);

        Assert.DoesNotContain("lookups", new PrometheusTemplateExporter("acme").Export(withoutIndex, SnmpMib.Default), StringComparison.Ordinal);

        string full = new PrometheusTemplateExporter("acme").Export(withIndex, SnmpMib.Default);
        Assert.Contains("lookups", full, StringComparison.Ordinal);
        Assert.Contains("ifIndex", full, StringComparison.Ordinal);
    }
}
