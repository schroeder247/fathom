// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>Two engines, one agent, one plan.</b> A plan exported as a Zabbix template, imported through the API
/// exactly as an administrator would, linked to a lab host, polled by Zabbix; then the same plan read by
/// Fathom on the same agent, and the two readings compared value by value. What Zabbix shows is what
/// Fathom read, or the template is wrong.
/// </summary>
[Collection(ZabbixLab.Collection)]
public sealed class ZabbixLabTests(ITestOutputHelper output)
{
    private const string TemplateName = "Fathom lab round-trip";
    private const string TemplateGroup = "Templates/" + TemplateName;

    [LabFact]
    public async Task A_plan_exported_to_zabbix_polls_the_same_values_fathom_reads()
    {
        using FathomHost fathom = FathomHost.From(Lab.Configuration());
        SnmpMib mib = fathom.Mib;
        var plan = new FathomPollPlan([mib.Reference("sysUpTime.0"), mib.Reference("sysName.0"), mib.Reference("ifTable")], TimeSpan.FromSeconds(30));
        string yaml = new ZabbixTemplateExporter(TemplateName, TemplateGroup).Export(plan, mib);

        using var api = new ZabbixApi(Lab.ZabbixUrl);
        await api.LoginAsync(Lab.ZabbixUser, Lab.ZabbixPassword);

        // The Zabbix host and its SNMP interface: the agent both engines read. A missing fixture is said as
        // what it is -- `Single()` on an empty result reports "Sequence contains no elements", which names
        // neither the host it wanted nor the fact that the lab is the thing that is wrong. This is the same
        // courtesy LabFactAttribute pays for the agents, at the one piece of lab state it cannot check.
        JsonElement[] hosts = [.. (await api.CallAsync("host.get", new
        {
            filter = new { host = new[] { Lab.ZabbixHost } },
            output = new[] { "hostid", "host" },
            selectInterfaces = new[] { "type", "ip" },
        })).EnumerateArray()];

        Assert.SkipWhen(hosts.Length == 0,
            $"the lab's Zabbix has no host '{Lab.ZabbixHost}' (FATHOM_LAB_ZABBIX_HOST) — this fact needs one with an "
            + $"SNMP interface on one of {string.Join(", ", Lab.Agents)}; see tests/Fathom.Snmp.Integration.Tests/lab/README.md");

        JsonElement host = Assert.Single(hosts);
        string hostId = host.GetProperty("hostid").GetString()!;

        JsonElement[] snmp = [.. host.GetProperty("interfaces").EnumerateArray().Where(i => i.GetProperty("type").GetString() == "2")];
        Assert.SkipWhen(snmp.Length == 0, $"the lab's Zabbix host '{Lab.ZabbixHost}' has no SNMP interface, so Zabbix cannot poll the agent this compares against");

        string address = Assert.Single(snmp).GetProperty("ip").GetString()!;
        Assert.Contains(address, Lab.Agents);

        try
        {
            await CleanUpAsync(api, hostId);                                                  // a run that died mid-way leaves its objects behind
            await api.CallAsync("configuration.import", new
            {
                format = "yaml",
                source = yaml,
                // Zabbix creates only what its rules name. `valueMaps` has to be here or the maps in the
                // YAML are read and discarded, and then the item prototypes that reference one are refused:
                // "Cannot find value map "ifType" used for item prototype ...". The template is well-formed
                // either way, which is what makes the omission so easy to read as an export defect.
                rules = new
                {
                    template_groups = new { createMissing = true },
                    templates = new { createMissing = true, updateExisting = true },
                    items = new { createMissing = true, updateExisting = true },
                    discoveryRules = new { createMissing = true, updateExisting = true },
                    valueMaps = new { createMissing = true, updateExisting = true },
                },
            });
            string templateId = (await api.CallAsync("template.get", new { filter = new { host = new[] { TemplateName } }, output = new[] { "templateid" } }))
                .EnumerateArray().Single().GetProperty("templateid").GetString()!;
            await api.CallAsync("host.massadd", new { hosts = new[] { new { hostid = hostId } }, templates = new[] { new { templateid = templateId } } });
            output.WriteLine($"imported {templateId}, linked to {Lab.ZabbixHost} ({address})");

            // Zabbix polls at the plan's delay regardless; "execute now" shortens the wait. The rule must run
            // before its prototypes have rows, and every row needs a value.
            await ExecuteNowAsync(api, await ItemIdsAsync(api, hostId, key: null));
            await ExecuteNowAsync(api, await DiscoveryRuleIdsAsync(api, hostId));
            List<JsonElement> items = await WaitAsync(async () =>
                {
                    // Say what the rule itself thinks while we wait: its state and error are the first thing to read when rows never come.
                    foreach (JsonElement rule in (await api.CallAsync("discoveryrule.get", new { hostids = new[] { hostId }, search = new { key_ = "ifTable" }, output = new[] { "key_", "state", "error", "snmp_oid", "delay", "lastclock" } })).EnumerateArray())
                        output.WriteLine($"rule {rule.GetProperty("key_").GetString()} state={rule.GetProperty("state").GetString()} error='{rule.GetProperty("error").GetString()}' oid={rule.GetProperty("snmp_oid").GetString()} delay={rule.GetProperty("delay").GetString()}");
                    return await ItemsAsync(api, hostId);
                },
                found => found.Any(i => i.GetProperty("key_").GetString()!.StartsWith("ifDescr[", StringComparison.Ordinal)), TimeSpan.FromMinutes(3), "discovered ifTable rows");
            await ExecuteNowAsync(api, [.. items.Select(i => i.GetProperty("itemid").GetString()!)]);
            items = await WaitAsync(() => ItemsAsync(api, hostId), found => found.All(i => i.GetProperty("lastclock").GetString() != "0"), TimeSpan.FromMinutes(4), "a value on every item");

            // Fathom's own reading of the same plan on the same agent: scalars by name, the table by walk.
            SnmpTarget target = fathom.Environments.Targets.Select(node => node.Target).Single(t => t.Name == $"agent-{Lab.Agents.ToList().IndexOf(address) + 1:00}");
            await using ISnmpChannel channel = fathom.Channels.Create(target);
            SnmpVariableSet scalars = await channel.GetVariablesAsync(["sysUpTime.0", "sysName.0"]);
            var rows = new List<SnmpVariableSample>();
            await foreach (SnmpVariableSample sample in channel.WalkAsync(mib.Reference("ifTable"))) rows.Add(sample);
            SnmpTable table = SnmpTable.Shape(mib, "ifTable", rows);

            var mismatches = new List<string>();
            // A count alone could pass with three interface cells and neither scalar.
            string[] keys = [.. items.Select(i => i.GetProperty("key_").GetString()!)];
            Assert.Contains("sysName", keys);
            Assert.Contains("sysUpTime", keys);
            Assert.Contains(keys, key => key.StartsWith("ifDescr[", StringComparison.Ordinal));
            foreach (JsonElement item in items)
            {
                string key = item.GetProperty("key_").GetString()!;
                string theirs = item.GetProperty("lastvalue").GetString()!;
                Assert.True(item.GetProperty("state").GetString() == "0", $"{key} is unsupported in Zabbix: {item.GetProperty("error").GetString()}");
                SnmpValue? found = Ours(key, scalars, table);
                if (found is not { } ours) { mismatches.Add($"{key}: Zabbix has it, Fathom's reading does not"); continue; }
                bool ok = Agrees(ours, theirs);
                output.WriteLine($"{(ok ? "ok" : "MISMATCH"),-9} {key,-28} zabbix={theirs,-32} fathom={ours}");
                if (!ok) mismatches.Add($"{key}: zabbix={theirs} fathom={ours}");
            }

            Assert.True(mismatches.Count == 0, "Zabbix and Fathom disagree:\n  " + string.Join("\n  ", mismatches));
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("FATHOM_LAB_KEEP") != "1") await CleanUpAsync(api, hostId);   // keep the objects to look at, when asked
        }
    }

    // Zabbix's key for a scalar is the node's name (sysName); for a discovered row it is the column with the
    // index in brackets (ifDescr[2]). The scalar is read by name; the row by table and index.
    private static SnmpValue? Ours(string key, SnmpVariableSet scalars, SnmpTable table)
    {
        int bracket = key.IndexOf('[', StringComparison.Ordinal);
        if (bracket < 0) return scalars.TryGetValue($"{key}.0", out SnmpValue scalar) ? scalar : null;
        string column = key[..bracket];
        string index = key[(bracket + 1)..^1];
        try { return table[Oid.Parse(index)].TryGetValue(column, out SnmpValue cell) ? cell : null; }
        catch (KeyNotFoundException) { return null; }
    }

    // Zabbix renders through net-snmp (text, or hex for a MAC), and a counter read seconds apart has moved
    // on: exact for text and gauges, monotonic for counters and ticks (Zabbix read first).
    private static bool Agrees(SnmpValue ours, string theirs)
    {
        switch (ours.Type)
        {
            case SmiType.OctetString:
                {
                    byte[] bytes = ours.As<byte[]>();
                    return string.Equals(Encoding.UTF8.GetString(bytes), theirs.Trim(), StringComparison.Ordinal) || SameOctets(bytes, theirs);
                }
            case SmiType.Integer:
            case SmiType.Gauge32:
                return double.TryParse(theirs, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number == ours.As<long>();
            case SmiType.Counter32:
            case SmiType.Counter64:
            case SmiType.TimeTicks:
                // A counter is exported with "change per second", so Zabbix's last value is a rate, never above the
                // counter it was taken from; a tick count is monotonic, and Zabbix read first.
                return double.TryParse(theirs, NumberStyles.Float, CultureInfo.InvariantCulture, out double count) && count >= 0 && count <= ours.As<ulong>();
            case SmiType.ObjectIdentifier:
                return ours.As<Oid>().ToString() == theirs.TrimStart('.') || theirs.EndsWith(ours.As<Oid>().ToString(), StringComparison.Ordinal) || (theirs.Contains("zeroDotZero", StringComparison.Ordinal) && ours.As<Oid>().ToString() == "0.0");
            default:
                return string.Equals(ours.ToString(), theirs, StringComparison.Ordinal);
        }
    }

    // net-snmp prints a DISPLAY-HINT "1x:" string (a MAC) one octet at a time with %x, so 0f reads as f
    // (2e:50:a3:c7:a0:f): the octets agree when each group, colon- or space-separated, parses to the same byte.
    private static bool SameOctets(byte[] bytes, string theirs)
    {
        string[] groups = theirs.Split([':', ' '], StringSplitOptions.RemoveEmptyEntries);
        return groups.Length == bytes.Length && bytes.Length > 0
            && groups.Zip(bytes).All(pair => pair.First.Length <= 2 && byte.TryParse(pair.First, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte octet) && octet == pair.Second);
    }

    private static async Task<List<JsonElement>> ItemsAsync(ZabbixApi api, string hostId)
        => [.. (await api.CallAsync("item.get", new { hostids = new[] { hostId }, templated = false, output = new[] { "itemid", "key_", "lastvalue", "lastclock", "value_type", "state", "error" } }))
            .EnumerateArray().Where(i => Keys.Contains(i.GetProperty("key_").GetString()!.Split('[')[0]))];

    private static readonly HashSet<string> Keys = new(["sysUpTime", "sysName", "ifIndex", "ifDescr", "ifType", "ifMtu", "ifSpeed", "ifPhysAddress", "ifAdminStatus", "ifOperStatus", "ifLastChange", "ifInOctets", "ifInUcastPkts", "ifInNUcastPkts", "ifInDiscards", "ifInErrors", "ifInUnknownProtos", "ifOutOctets", "ifOutUcastPkts", "ifOutNUcastPkts", "ifOutDiscards", "ifOutErrors", "ifOutQLen", "ifSpecific"], StringComparer.Ordinal);

    private static async Task<string[]> ItemIdsAsync(ZabbixApi api, string hostId, string? key)
        => [.. (await ItemsAsync(api, hostId)).Where(i => key is null || i.GetProperty("key_").GetString() == key).Select(i => i.GetProperty("itemid").GetString()!)];

    private static async Task<string[]> DiscoveryRuleIdsAsync(ZabbixApi api, string hostId)
        => [.. (await api.CallAsync("discoveryrule.get", new { hostids = new[] { hostId }, search = new { key_ = "ifTable" }, output = new[] { "itemid" } }))
            .EnumerateArray().Select(i => i.GetProperty("itemid").GetString()!)];

    private static async Task ExecuteNowAsync(ZabbixApi api, string[] itemIds)
    {
        if (itemIds.Length == 0) return;
        try { await api.CallAsync("task.create", itemIds.Select(id => new { type = 6, request = new { itemid = id } }).ToArray()); }
        catch (InvalidOperationException) { /* an item not yet pollable; the delay polls it anyway */ }
    }

    private async Task<List<JsonElement>> WaitAsync(Func<Task<List<JsonElement>>> read, Func<List<JsonElement>, bool> ready, TimeSpan within, string what)
    {
        long started = Stopwatch.GetTimestamp();
        List<JsonElement> found = await read();
        while (!ready(found) && Stopwatch.GetElapsedTime(started) < within)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            found = await read();
        }

        output.WriteLine($"{what}: {found.Count} item(s) after {Stopwatch.GetElapsedTime(started).TotalSeconds:0}s");
        Assert.True(ready(found), $"waited {within} for {what}");
        return found;
    }

    // Unlink and clear from the host, then the template and its group; each step best-effort so one failure does not strand the rest.
    private static async Task CleanUpAsync(ZabbixApi api, string hostId)
    {
        try
        {
            JsonElement templates = await api.CallAsync("template.get", new { filter = new { host = new[] { TemplateName } }, output = new[] { "templateid" } });
            foreach (string id in templates.EnumerateArray().Select(t => t.GetProperty("templateid").GetString()!))
            {
                try { await api.CallAsync("host.massremove", new { hostids = new[] { hostId }, templateids_clear = new[] { id } }); }
                catch (InvalidOperationException) { /* not linked */ }
                try { await api.CallAsync("template.delete", new[] { id }); }
                catch (InvalidOperationException) { /* already gone */ }
            }

            JsonElement groups = await api.CallAsync("templategroup.get", new { filter = new { name = new[] { TemplateGroup } }, output = new[] { "groupid" } });
            foreach (string id in groups.EnumerateArray().Select(g => g.GetProperty("groupid").GetString()!))
            {
                try { await api.CallAsync("templategroup.delete", new[] { id }); }
                catch (InvalidOperationException) { /* in use, or gone */ }
            }
        }
        catch (InvalidOperationException) { /* the API refused a lookup; nothing to clean */ }
        catch (HttpRequestException) { /* the API went away; nothing to clean */ }
    }
}
