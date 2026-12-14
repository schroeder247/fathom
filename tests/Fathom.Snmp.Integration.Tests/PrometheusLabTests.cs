// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>The module Fathom exports, through Prometheus's own tools.</b> compose.yaml runs the official snmp_exporter
/// generator on the golden module the gate pins (tests/Fathom.Snmp.Templates.Tests/Golden/prometheus-generator.yml) and
/// starts the official snmp_exporter with the result. This scrapes that exporter and compares every interface series with
/// what Fathom reads from the same agent: what Prometheus would store is what Fathom read, or the module is wrong.
/// </summary>
public sealed partial class PrometheusLabTests(ITestOutputHelper output)
{
    [LabFact]
    public async Task The_exported_module_generates_and_scrapes_the_values_fathom_reads()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        string agent = Lab.Agents[0];
        string scrape = await http.GetStringAsync(new Uri(Lab.SnmpExporter, $"/snmp?target={agent}&module=lab&auth=public_v2"));
        List<Series> series = [.. scrape.Split('\n').Select(Parse).OfType<Series>()];
        output.WriteLine($"scraped {series.Count} series from {agent} through snmp_exporter");

        // Fathom's reading of the same table, after the scrape, so a counter has only moved forward.
        using FathomContext context = FathomContext.From(Lab.Configuration());
        await using ISnmpChannel channel = context.Channels.Create(context.Environments.Targets["agent-01"].Target);
        var walk = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in channel.WalkAsync(context.Mib.Reference("ifTable"))) walk.Add(sample);
        SnmpTable table = SnmpTable.Shape(context.Mib, "ifTable", walk);
        Assert.True(table.Count >= 1, "a container has at least a loopback interface");

        var mismatches = new List<string>();
        foreach (SnmpRow row in table)
        {
            string index = row.Index.ToString();
            string descr = row.Get<string>("ifDescr");

            // The lookup the module carries labels every series with the interface's name, not just its number.
            Series? mtu = series.Find(s => s.Name == "ifMtu" && s.Labels.GetValueOrDefault("ifIndex") == index);
            if (mtu is null) { mismatches.Add($"ifMtu for ifIndex {index}: not scraped"); continue; }
            if (mtu.Labels.GetValueOrDefault("ifDescr") != descr) mismatches.Add($"ifIndex {index}: labelled '{mtu.Labels.GetValueOrDefault("ifDescr")}', Fathom reads '{descr}'");
            if (mtu.Value != row.Get<long>("ifMtu")) mismatches.Add($"ifMtu[{index}]: prometheus={mtu.Value} fathom={row.Get<long>("ifMtu")}");

            Series? octets = series.Find(s => s.Name == "ifInOctets" && s.Labels.GetValueOrDefault("ifIndex") == index);
            ulong ours = row.Get<ulong>("ifInOctets");
            if (octets is null) mismatches.Add($"ifInOctets for ifIndex {index}: not scraped");
            else if (octets.Value < 0 || octets.Value > ours) mismatches.Add($"ifInOctets[{index}]: prometheus={octets.Value} is ahead of fathom={ours}");

            output.WriteLine($"{descr,-8} ifIndex={index} ifMtu={mtu.Value} ifInOctets prometheus={octets?.Value} fathom={ours}");
        }

        Assert.True(mismatches.Count == 0, "snmp_exporter and Fathom disagree:\n  " + string.Join("\n  ", mismatches));
    }

    private sealed record Series(string Name, Dictionary<string, string> Labels, double Value);

    // One line of Prometheus's text exposition: name{label="value",...} number. Comments and blanks are not series.
    private static Series? Parse(string line)
    {
        Match match = SeriesLine().Match(line);
        if (!match.Success) return null;
        Dictionary<string, string> labels = LabelPair().Matches(match.Groups["labels"].Value)
            .ToDictionary(m => m.Groups["k"].Value, m => m.Groups["v"].Value, StringComparer.Ordinal);
        return double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? new Series(match.Groups["name"].Value, labels, value)
            : null;
    }

    [GeneratedRegex(@"^(?<name>[A-Za-z_:][A-Za-z0-9_:]*)(\{(?<labels>[^}]*)\})?\s+(?<value>\S+)")]
    private static partial Regex SeriesLine();

    [GeneratedRegex("(?<k>[A-Za-z_][A-Za-z0-9_]*)=\"(?<v>(?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex LabelPair();
}
