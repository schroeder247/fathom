// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Text.Json;
using Fathom.Mibs;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>A plan is a template, against a real Zabbix, for every device in the lab.</b> The lab's six agents as
/// one environment with two watches and a rule; the environment projected as a Zabbix export — six hosts in a
/// group, one template, items, a discovery rule with prototypes, a trigger prototype — imported through the
/// API as an administrator would; then Zabbix polls all six, and what it reads is what Fathom reads through
/// the tree, host by host. The export read back is the plan again.
/// </summary>
[Collection(ZabbixLab.Collection)]
public sealed class ZabbixProjectionLabTests(ITestOutputHelper output)
{
    private const string TemplateName = "Fathom lab projection";
    private const string TemplateGroup = "Templates/" + TemplateName;
    private const string HostGroup = "fathom-lab";

    [LabFact]
    public async Task The_environment_projected_into_zabbix_is_polled_on_every_device_and_reads_back_as_the_plan()
    {
        FathomConfig configuration = Lab.Configuration()
            .Environment("lab", e => e.Variable("sysUpTime.0", v => v.WithObjects("sysName.0").WithInterval(TimeSpan.FromSeconds(30))))
            .Environment("lab", e => e.Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(30))))
            .Watch("ports", w => w.Rule("Object.Name == \"ifOperStatus\" && Value.ToInt64() == 2", LogLevel.Warning, "port is down"));
        // The environment is called after this test's host group, so a host lands where the test cleans up.
        FathomEnvironmentOptions lab = configuration.Environments["lab"];
        configuration.Environments.Remove("lab");
        configuration.Environments[HostGroup] = lab;

        await using FathomHost fathom = FathomHost.From(configuration);
        string yaml = new ZabbixTemplateExporter(TemplateName, TemplateGroup).Export(fathom.Environments, fathom.Options, fathom.Mib);
        output.WriteLine(yaml);

        using var api = new ZabbixApi(Lab.ZabbixUrl);
        await api.LoginAsync(Lab.ZabbixUser, Lab.ZabbixPassword);
        try
        {
            await CleanUpAsync(api);
            await api.CallAsync("configuration.import", new
            {
                format = "yaml",
                source = yaml,
                rules = new
                {
                    host_groups = new { createMissing = true },
                    template_groups = new { createMissing = true },
                    hosts = new { createMissing = true, updateExisting = true },
                    templates = new { createMissing = true, updateExisting = true },
                    templateLinkage = new { createMissing = true },
                    items = new { createMissing = true, updateExisting = true },
                    discoveryRules = new { createMissing = true, updateExisting = true },
                    triggers = new { createMissing = true, updateExisting = true },
                    valueMaps = new { createMissing = true, updateExisting = true },
                },
            });

            // Every device is a host, in the group, linked to the one template.
            List<JsonElement> hosts = [.. (await api.CallAsync("host.get", new { groupids = await GroupIdsAsync(api), output = new[] { "hostid", "host" }, selectParentTemplates = new[] { "host" }, selectInterfaces = new[] { "ip", "type" } })).EnumerateArray()];
            Assert.Equal(Lab.Agents.Count, hosts.Count);
            Assert.All(hosts, host => Assert.Contains(host.GetProperty("parentTemplates").EnumerateArray(), t => t.GetProperty("host").GetString()!.StartsWith(TemplateName, StringComparison.Ordinal)));
            output.WriteLine($"imported {hosts.Count} hosts: {string.Join(", ", hosts.Select(h => h.GetProperty("host").GetString()))}");

            // The rule is a trigger prototype on the template, as written from the plane's expression tree.
            JsonElement prototypes = await api.CallAsync("triggerprototype.get", new { templated = true, search = new { description = "port is down" }, expandExpression = true, output = new[] { "description", "expression" } });
            Assert.Contains(prototypes.EnumerateArray(), p => p.GetProperty("expression").GetString()!.Contains("ifOperStatus[{#SNMPINDEX}])=2", StringComparison.Ordinal));

            // Zabbix polls all six; every host's sysName arrives, and it is what Fathom reads through the tree.
            var mismatches = new List<string>();
            foreach (JsonElement host in hosts)
            {
                string hostId = host.GetProperty("hostid").GetString()!;
                string name = host.GetProperty("host").GetString()!;
                await ExecuteNowAsync(api, await ItemIdsAsync(api, hostId));
                List<JsonElement> items = await WaitAsync(() => ItemsAsync(api, hostId), found => found.Any(i => i.GetProperty("key_").GetString() == "sysName" && i.GetProperty("lastclock").GetString() != "0"), TimeSpan.FromMinutes(3), $"{name}: a value for sysName");
                string theirs = items.Single(i => i.GetProperty("key_").GetString() == "sysName").GetProperty("lastvalue").GetString()!;
                string ours = await fathom.Environments[HostGroup].Targets[name].GetAsync(SnmpV2Mib.SysName);
                output.WriteLine($"{(theirs == ours ? "ok" : "MISMATCH"),-9} {name,-10} zabbix={theirs,-24} fathom={ours}");
                if (theirs != ours) mismatches.Add($"{name}: zabbix={theirs} fathom={ours}");
            }

            Assert.True(mismatches.Count == 0, "Zabbix and Fathom disagree:\n  " + string.Join("\n  ", mismatches));

            // The export read back is the plan: the same devices, the same objects, the same rule.
            FathomConfig imported = ZabbixTemplateImporter.Import(yaml, fathom.Mib);
            Assert.Equal(Lab.Agents.Count, imported.Environments[HostGroup].Targets.Count);
            IList<SnmpVariableOptions> pulled = imported.Environments[HostGroup].Targets.Values.First().Variables;
            Assert.Equal(["ifTable", "system"], pulled.Select(v => v.Name!).Order(StringComparer.Ordinal));
            Assert.Equal("port is down", Assert.Single(imported.Watches.Values.SelectMany(w => w.Rules)).Message);
            Assert.Equal(["sysName.0", "sysUpTime.0"], pulled.Single(v => v.Name == "system").Objects.Order(StringComparer.Ordinal));
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("FATHOM_LAB_KEEP") != "1") await CleanUpAsync(api);
        }
    }

    private static async Task<List<JsonElement>> ItemsAsync(ZabbixApi api, string hostId)
        => [.. (await api.CallAsync("item.get", new { hostids = new[] { hostId }, output = new[] { "itemid", "key_", "lastvalue", "lastclock", "state", "error" } })).EnumerateArray()];

    private static async Task<string[]> ItemIdsAsync(ZabbixApi api, string hostId)
        => [.. (await ItemsAsync(api, hostId)).Select(i => i.GetProperty("itemid").GetString()!)];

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

        output.WriteLine($"{what}: after {Stopwatch.GetElapsedTime(started).TotalSeconds:0}s");
        Assert.True(ready(found), $"waited {within} for {what}");
        return found;
    }

    /// <summary>
    /// This test's host group, as ids, or empty when it does not exist — which is the only safe answer,
    /// because the caller deletes what this returns.
    /// </summary>
    private static async Task<string[]> GroupIdsAsync(ZabbixApi api)
        => [.. (await api.CallAsync("hostgroup.get", new { filter = new { name = new[] { HostGroup } }, output = new[] { "groupid" } }))
            .EnumerateArray().Select(g => g.GetProperty("groupid").GetString()!)];

    // Hosts, then the template, then the groups; each step best-effort so one failure does not strand the rest.
    private static async Task CleanUpAsync(ZabbixApi api)
    {
        try
        {
            // ONLY this test's own hosts, and none at all when its group does not exist. `group` is not a
            // host.get parameter -- Zabbix ignores it, returns every host in the installation, and this line
            // then deleted the lot. It destroyed the lab's own SNMP inventory on every run, silently, and the
            // damage read as "the fixture keeps disappearing". A filter that is ignored is worse than one that
            // errors, and `host.delete` is the last place to find that out.
            string[] groupIds = await GroupIdsAsync(api);
            if (groupIds.Length > 0)
            {
                JsonElement hosts = await api.CallAsync("host.get", new { groupids = groupIds, output = new[] { "hostid" } });
                string[] hostIds = [.. hosts.EnumerateArray().Select(h => h.GetProperty("hostid").GetString()!)];
                if (hostIds.Length > 0) await api.CallAsync("host.delete", hostIds);
            }

            JsonElement templates = await api.CallAsync("template.get", new { search = new { host = TemplateName }, output = new[] { "templateid", "host" } });
            string[] templateIds = [.. templates.EnumerateArray()
                .Where(t => t.GetProperty("host").GetString()!.StartsWith(TemplateName + " - ", StringComparison.Ordinal))
                .Select(t => t.GetProperty("templateid").GetString()!)];
            if (templateIds.Length > 0) await api.CallAsync("template.delete", templateIds);

            foreach (string id in (await api.CallAsync("hostgroup.get", new { filter = new { name = new[] { HostGroup } }, output = new[] { "groupid" } })).EnumerateArray().Select(g => g.GetProperty("groupid").GetString()!))
            {
                try { await api.CallAsync("hostgroup.delete", new[] { id }); }
                catch (InvalidOperationException) { /* in use, or gone */ }
            }

            foreach (string id in (await api.CallAsync("templategroup.get", new { filter = new { name = new[] { TemplateGroup } }, output = new[] { "groupid" } })).EnumerateArray().Select(g => g.GetProperty("groupid").GetString()!))
            {
                try { await api.CallAsync("templategroup.delete", new[] { id }); }
                catch (InvalidOperationException) { /* in use, or gone */ }
            }
        }
        catch (InvalidOperationException) { /* the API refused a lookup; nothing to clean */ }
        catch (HttpRequestException) { /* the API went away; nothing to clean */ }
    }
}
