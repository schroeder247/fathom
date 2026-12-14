// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Templates.Tests;

/// <summary>
/// <b>What each exporter writes, pinned byte for byte.</b> The gate compares a fixed export with the committed
/// file in <c>Golden/</c>; the lab hands that same file to the real tool (compose.yaml mounts the Prometheus
/// module into snmp_exporter's own generator, and the Zabbix facts import the same shape). So a change to an
/// exporter shows up here as a diff to read, and the nightly lab proves the reviewed output is still accepted.
/// </summary>
/// <remarks>
/// A deliberate change is recorded with <c>FATHOM_GOLDEN_WRITE=1</c>, which rewrites the files instead of
/// comparing, the same way <c>FATHOM_DOCS_WRITE=1</c> refreshes the documentation's output blocks.
/// </remarks>
public class GoldenTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    /// <summary>
    /// A walk of a device's interfaces subtree as a net-snmp agent answers it: ifNumber, and ifTable with a
    /// loopback and an Ethernet row. Fixed, so the export is too.
    /// </summary>
    private static SnmpVariableSet Interfaces()
    {
        var walk = new List<Varbind> { new(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(2)) };
        (int Index, string Descr, int Type, int Mtu, uint Speed, int Oper, uint InOctets, uint OutOctets)[] rows =
        [
            (1, "lo", 24, 65536, 10_000_000, 1, 120_000, 120_000),
            (2, "eth0", 6, 1500, 4_294_967_295, 1, 987_654, 456_789),
        ];
        foreach (var row in rows)
        {
            string i = row.Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.1.{i}"), SnmpValue.Integer(row.Index)));
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(row.Descr))));
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.3.{i}"), SnmpValue.Integer(row.Type)));
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.4.{i}"), SnmpValue.Integer(row.Mtu)));
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.5.{i}"), SnmpValue.Gauge32(row.Speed)));
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.8.{i}"), SnmpValue.Integer(row.Oper)));
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.10.{i}"), SnmpValue.Counter32(row.InOctets)));
            walk.Add(new(Oid.Parse($"1.3.6.1.2.1.2.2.1.16.{i}"), SnmpValue.Counter32(row.OutOctets)));
        }

        return SnmpVariableSet.From(walk, Mib);
    }

    [Fact]
    public void The_prometheus_module_for_an_interfaces_walk_is_the_golden_file()
        => AssertGolden("prometheus-generator.yml", new PrometheusTemplateExporter("lab").Export(Interfaces(), Mib));

    [Fact]
    public void The_zabbix_template_for_a_plan_is_the_golden_file()
    {
        var plan = new FathomPollPlan([Mib.Reference("sysUpTime.0"), Mib.Reference("sysName.0"), Mib.Reference("ifTable")], TimeSpan.FromSeconds(30));
        AssertGolden("zabbix-template.yaml", new ZabbixTemplateExporter("Fathom lab round-trip", "Templates/Fathom lab").Export(plan, Mib));
    }

    private static void AssertGolden(string name, string actual)
    {
        string path = Path.Combine(Root(), "tests", "Fathom.Snmp.Templates.Tests", "Golden", name);
        actual = actual.ReplaceLineEndings("\n");
        if (Environment.GetEnvironmentVariable("FATHOM_GOLDEN_WRITE") == "1")
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"no golden file {path}; run with FATHOM_GOLDEN_WRITE=1 to record it");
        string expected = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.True(expected == actual, $"{name} differs from what the exporter writes now. If the change is intended, "
            + $"run with FATHOM_GOLDEN_WRITE=1 and review the diff.\n--- now ---\n{actual}");
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Fathom.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Fathom.slnx not found above the test binaries");
    }
}
