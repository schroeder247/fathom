// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Xunit;
using YamlDotNet.Serialization;

namespace Fathom.Templates.Tests;

/// <summary>
/// <b>The export is a projection of the model.</b> A scope of the tree becomes what Zabbix imports: its
/// devices as hosts in a group named for their environment, the watches in force at each as the template it
/// links, each watch's objects as items and discovery rules, each rule as a trigger written from the same
/// expression tree the plane runs, an enumerated INTEGER as a value map, a UNITS clause as units.
/// </summary>
public sealed class ProjectionTests
{
    private const string Lab = """
    { "Fathom": {
        "Policies": { "drowning": { "Observed": "Object.Name == \"hrStorageUsed\" && Value > 90", "Holds": "00:05:00", "Effect": "Deny" } },
        "Watches": {
            "system": { "Rules": [ { "When": "Object.Name == \"sysName.0\" && Value.ToString(null).Contains(\"lab\")", "Level": "Information", "Message": "a lab box" } ] },
            "ports":  { "Rules": [ { "When": "Object.Name == \"ifOperStatus\" && Value == 2", "Level": "Warning", "Message": "port is down" } ] } },
        "Environments": { "lab": {
            "Policies": [ "drowning" ],
            "Variables": [ { "Name": "system", "Objects": [ "sysName.0", "sysUpTime.0" ], "Interval": "00:05:00" },
                           { "Name": "ports", "Objects": [ "ifTable" ], "Interval": "00:00:30" } ],
            "Targets": { "core-1": { "Address": "10.0.0.1", "Tags": { "role": "core", "site": "dc-a" } },
                         "core-2": { "Address": "10.0.0.2", "Tags": { "role": "core" } },
                         "srv-1": { "Address": "10.0.0.9:1161", "Version": "V1", "Tags": { "role": "server" },
                           "Variables": [ { "Name": "storage", "Objects": [ "hrStorageTable" ] } ] } } } } } }
    """;

    private static (FathomEnvironments Root, FathomConfig Configuration) Built()
    {
        IConfigurationSection section = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Lab))).Build().GetSection("Fathom");
        return (FathomEnvironments.Build(section), FathomConfig.Bind(section));
    }

    private static Dictionary<object, object> Yaml(string yaml)
        => (Dictionary<object, object>)new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml)!["zabbix_export"];

    private static List<object> Many(Dictionary<object, object> at, string key) => (List<object>)at[key];

    private static Dictionary<object, object> One(List<object> many, string key, string value)
        => (Dictionary<object, object>)many.Single(one => ((Dictionary<object, object>)one)[key] is string s && s == value);

    [Fact]
    public async Task A_scope_exports_as_hosts_in_a_group_linking_the_template_their_watches_make()
    {
        (FathomEnvironments root, FathomConfig configuration) = Built();
        await using (root)
        {
            Dictionary<object, object> export = Yaml(new ZabbixTemplateExporter("Fathom").Export(root["lab"], configuration, root.Mib));

            Assert.Equal("lab", ((Dictionary<object, object>)Many(export, "host_groups").Single())["name"]);
            List<object> hosts = Many(export, "hosts");
            Assert.Equal(3, hosts.Count);

            Dictionary<object, object> core = One(hosts, "host", "core-1");
            Dictionary<object, object> iface = (Dictionary<object, object>)Many(core, "interfaces").Single();
            Assert.Equal("10.0.0.1", iface["ip"]);
            Assert.Equal("161", iface["port"]);
            Assert.Equal("SNMPV2", ((Dictionary<object, object>)iface["details"])["version"]);
            Assert.Equal("{$SNMP_COMMUNITY}", ((Dictionary<object, object>)iface["details"])["community"]);   // never the secret
            Assert.Equal(["Fathom - ports", "Fathom - system"], Names(Many(core, "templates")));   // a template per watch; the policy armed here is about storage, which core-1 does not collect
            Assert.Contains(Many(core, "tags"), tag => ((Dictionary<object, object>)tag)["tag"] is "site" && ((Dictionary<object, object>)tag)["value"] is "dc-a");

            Dictionary<object, object> server = One(hosts, "host", "srv-1");
            Assert.Equal("1161", ((Dictionary<object, object>)Many(server, "interfaces").Single())["port"]);
            Assert.Equal("SNMPV1", ((Dictionary<object, object>)((Dictionary<object, object>)Many(server, "interfaces").Single())["details"])["version"]);
            Assert.Equal(["Fathom - ports", "Fathom - storage - drowning", "Fathom - system"], Names(Many(server, "templates")));   // the policy lands in the template whose items it is about

            Assert.Equal(["Fathom - ports", "Fathom - storage - drowning", "Fathom - system"], Names(Many(export, "templates")).Order(StringComparer.Ordinal));   // three watches, three templates, shared by three hosts
        }

        static List<string> Names(List<object> templates) => [.. templates.Select(t => (string)((Dictionary<object, object>)t)["name"])];
    }

    /// <summary>
    /// Every macro a host's interface references, the host defines -- an import naming an undefined macro polls
    /// with the macro's literal text -- and none carries the configuration's secret.
    /// </summary>
    [Fact]
    public async Task Every_macro_a_host_references_is_one_it_defines_and_none_carries_a_secret()
    {
        IConfigurationSection section = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""
            { "Fathom": {
                "Security": { "Users": [ { "Name": "ops", "Auth": "HmacSha256", "AuthPassword": "auth-secret-1", "Priv": "Aes128", "PrivPassword": "priv-secret-1" } ] },
                "Environments": { "lab": { "Community": "lab-secret", "Targets": {
                    "core-1": { "Address": "10.0.0.1" },
                    "vault-1": { "Address": "10.0.0.2", "User": "ops" } } } } } }
            """))).Build().GetSection("Fathom");
        await using FathomEnvironments root = FathomEnvironments.Build(section);

        string yaml = new ZabbixTemplateExporter("Fathom").Export(root, FathomConfig.Bind(section), root.Mib);
        List<object> hosts = Many(Yaml(yaml), "hosts");

        foreach (Dictionary<object, object> host in hosts.Cast<Dictionary<object, object>>())
        {
            var details = (Dictionary<object, object>)((Dictionary<object, object>)Many(host, "interfaces").Single())["details"];
            HashSet<string> referenced = [.. details.Values.OfType<string>().Where(v => v.StartsWith("{$", StringComparison.Ordinal))];
            HashSet<string> defined = [.. Many(host, "macros").Select(m => (string)((Dictionary<object, object>)m)["macro"])];
            Assert.NotEmpty(referenced);
            Assert.Subset(defined, referenced);
        }

        var vault = (Dictionary<object, object>)((Dictionary<object, object>)Many(One(hosts, "host", "vault-1"), "interfaces").Single())["details"];
        Assert.Equal("AUTHPRIV", vault["securitylevel"]);
        Assert.Equal("SHA256", vault["authprotocol"]);
        Assert.Equal("AES128", vault["privprotocol"]);
        Assert.DoesNotContain("lab-secret", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("auth-secret-1", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("priv-secret-1", yaml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_watch_is_items_and_discovery_rules_with_units_and_value_maps_from_the_module()
    {
        (FathomEnvironments root, FathomConfig configuration) = Built();
        await using (root)
        {
            Dictionary<object, object> export = Yaml(new ZabbixTemplateExporter("Fathom").Export(root["lab"].Targets["srv-1"], configuration, root.Mib));
            List<object> templates = Many(export, "templates");
            Dictionary<object, object> ports = One(templates, "name", "Fathom - ports");

            Dictionary<object, object> sysName = One(Many(One(templates, "name", "Fathom - system"), "items"), "key", "sysName");
            Assert.Equal("1.3.6.1.2.1.1.5.0", sysName["snmp_oid"]);
            Assert.Equal("5m", sysName["delay"]);

            Dictionary<object, object> ifTable = One(Many(ports, "discovery_rules"), "name", "ifTable");
            Assert.Equal("30s", ifTable["delay"]);
            Dictionary<object, object> operStatus = One(Many(ifTable, "item_prototypes"), "key", "ifOperStatus[{#SNMPINDEX}]");
            Assert.Equal("ifOperStatus", ((Dictionary<object, object>)operStatus["valuemap"])["name"]);
            Dictionary<object, object> storage = One(Many(One(templates, "name", "Fathom - storage - drowning"), "discovery_rules"), "name", "hrStorageTable");
            Assert.Equal("Bytes", One(Many(storage, "item_prototypes"), "key", "hrStorageAllocationUnits[{#SNMPINDEX}]")["units"]);

            Dictionary<object, object> map = One(Many(ports, "valuemaps"), "name", "ifOperStatus");
            Assert.Equal(7, Many(map, "mappings").Count);
            Assert.Contains(Many(map, "mappings"), m => ((Dictionary<object, object>)m)["value"] is "2" && ((Dictionary<object, object>)m)["newvalue"] is "down");
        }
    }

    /// <summary>
    /// <b>A template that names a value map defines it.</b> Zabbix refuses the whole import otherwise —
    /// "Cannot find value map \"ifType\" used for item prototype" — so a reference without a definition is
    /// not a blemish, it is a template nobody can load.
    /// </summary>
    /// <remarks>
    /// Stated over <b>both</b> export paths from one rule, because that is exactly how this was missed: the
    /// scope export collected value maps and the plan export did not, and the only test looked at the scope
    /// one. `ifTable` alone carries three enumerated columns, so the SDK's primary exporter had never
    /// produced an importable template for the commonest table in SNMP. A real Zabbix said so; nothing here
    /// did.
    /// </remarks>
    [Fact]
    public async Task Every_value_map_an_export_names_is_one_it_also_defines()
    {
        (FathomEnvironments root, FathomConfig configuration) = Built();
        await using (root)
        {
            SnmpMib mib = root.Mib;
            var plan = new FathomPollPlan([mib.Reference("sysUpTime.0"), mib.Reference("sysName.0"), mib.Reference("ifTable")], TimeSpan.FromSeconds(30));

            Defined(Yaml(new ZabbixTemplateExporter("From a plan").Export(plan, mib)), "the plan export");
            Defined(Yaml(new ZabbixTemplateExporter("Fathom").Export(root["lab"].Targets["srv-1"], configuration, mib)), "the scope export");
        }

        static void Defined(Dictionary<object, object> export, string which)
        {
            List<string> everyNamed = [];
            foreach (object one in Many(export, "templates"))
            {
                var template = (Dictionary<object, object>)one;
                string[] named = [.. Referenced(template).Distinct(StringComparer.Ordinal)];
                everyNamed.AddRange(named);

                string[] defined = template.TryGetValue("valuemaps", out object? maps)
                    ? [.. ((List<object>)maps).Select(m => (string)((Dictionary<object, object>)m)["name"])]
                    : [];

                Assert.Equal([], named.Except(defined, StringComparer.Ordinal).Order(StringComparer.Ordinal));
                Assert.Equal([], defined.Except(named, StringComparer.Ordinal).Order(StringComparer.Ordinal));   // and none that nothing uses
            }

            Assert.Contains("ifOperStatus", everyNamed);                    // the rule is looking where it thinks it is: {which}
        }

        // Every `valuemap: { name: X }` anywhere in a template — on an item or on an item prototype.
        static IEnumerable<string> Referenced(Dictionary<object, object> template)
        {
            foreach (object item in template.TryGetValue("items", out object? items) ? (List<object>)items : [])
                if (((Dictionary<object, object>)item).TryGetValue("valuemap", out object? map))
                    yield return (string)((Dictionary<object, object>)map)["name"];

            foreach (object rule in template.TryGetValue("discovery_rules", out object? rules) ? (List<object>)rules : [])
                foreach (object item in Many((Dictionary<object, object>)rule, "item_prototypes"))
                    if (((Dictionary<object, object>)item).TryGetValue("valuemap", out object? map))
                        yield return (string)((Dictionary<object, object>)map)["name"];
        }
    }

    /// <summary>A rule is a trigger, read from the same expression tree the plane compiles; over a column it is a trigger prototype.</summary>
    [Fact]
    public async Task A_rule_is_a_trigger_written_from_the_same_expression_the_plane_runs()
    {
        (FathomEnvironments root, FathomConfig configuration) = Built();
        await using (root)
        {
            Dictionary<object, object> export = Yaml(new ZabbixTemplateExporter("Fathom").Export(root["lab"].Targets["srv-1"], configuration, root.Mib));
            List<object> templates = Many(export, "templates");

            Dictionary<object, object> labBox = One(Many(One(templates, "name", "Fathom - system"), "triggers"), "name", "a lab box");
            Assert.Equal("find(/Fathom - system/sysName,,\"like\",\"lab\")=1", labBox["expression"]);
            Assert.Equal("INFORMATION", labBox["priority"]);

            Dictionary<object, object> ifTable = One(Many(One(templates, "name", "Fathom - ports"), "discovery_rules"), "name", "ifTable");
            Dictionary<object, object> down = (Dictionary<object, object>)Many(ifTable, "trigger_prototypes").Single();
            Assert.Equal("last(/Fathom - ports/ifOperStatus[{#SNMPINDEX}])=2", down["expression"]);
            Assert.Equal("port is down ({#SNMPINDEX})", down["name"]);
            Assert.Equal("WARNING", down["priority"]);

            // The observed policy armed at this device is a trigger on the same terms: a denial is HIGH.
            Dictionary<object, object> storage = One(Many(One(templates, "name", "Fathom - storage - drowning"), "discovery_rules"), "name", "hrStorageTable");
            Dictionary<object, object> drowning = (Dictionary<object, object>)Many(storage, "trigger_prototypes").Single();
            Assert.Equal("last(/Fathom - storage - drowning/hrStorageUsed[{#SNMPINDEX}])>90", drowning["expression"]);
            Assert.Equal("HIGH", drowning["priority"]);
        }
    }

    /// <summary>What a trigger cannot say is refused by the rule's key, not exported as something that looks right.</summary>
    [Fact]
    public async Task A_rule_a_trigger_cannot_say_is_refused_by_name()
    {
        IConfigurationSection section = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""
            { "Fathom": {
                "Watches": { "system": { "Rules": [ { "When": "Value.ToString(null).Length > 3", "Message": "long" } ] } },
                "Environments": { "lab": { "Variables": [ { "Objects": [ "sysName.0" ] } ], "Targets": { "core-1": { "Address": "10.0.0.1" } } } } } }
            """))).Build().GetSection("Fathom");
        await using FathomEnvironments root = FathomEnvironments.Build(section);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => new ZabbixTemplateExporter("Fathom").Export(root, FathomConfig.Bind(section), root.Mib));

        Assert.StartsWith("Fathom:Watches:system:Rules:0:When", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A format without hosts still gets what is collected: every watch in force, folded into one plan.</summary>
    [Fact]
    public async Task A_format_without_hosts_folds_the_scope_into_one_plan()
    {
        (FathomEnvironments root, FathomConfig configuration) = Built();
        await using (root)
        {
            string module = ((ISnmpTemplateExporter)new PrometheusTemplateExporter("lab")).Export(root["lab"], configuration, root.Mib);
            Assert.Contains("1.3.6.1.2.1.1.5", module, StringComparison.Ordinal);                    // sysName, walked
            Assert.Contains("1.3.6.1.2.1.2.2", module, StringComparison.Ordinal);                    // ifTable
        }
    }

    /// <summary>
    /// <b>A plan is a template, so a template is a plan.</b> Exported, imported, exported again: the same items,
    /// discovery rules, prototypes and triggers. The watches come back named by what they collect, which is
    /// the one thing a template does not carry.
    /// </summary>
    [Fact]
    public async Task An_export_imports_as_the_plan_it_was_and_exports_the_same_again()
    {
        (FathomEnvironments root, FathomConfig configuration) = Built();
        string first;
        await using (root) first = new ZabbixTemplateExporter("Fathom").Export(root["lab"].Targets["core-1"], configuration, root.Mib);

        FathomConfig imported = ZabbixTemplateImporter.Import(first);

        (string name, SnmpTargetOptions core) = Assert.Single(imported.Environments["lab"].Targets);
        Assert.Equal("core-1", name);
        Assert.Equal("10.0.0.1", core.Address);
        Assert.Equal("dc-a", core.Tags["site"]);
        Assert.Equal(["ifTable", "system"], core.Variables.Select(v => v.Name!).Order(StringComparer.Ordinal));   // a template is what the host pulls
        SnmpVariableOptions ifTable = core.Variables.Single(v => v.Name == "ifTable"), system = core.Variables.Single(v => v.Name == "system");
        Assert.Equal(TimeSpan.FromSeconds(30), ifTable.Interval);
        Assert.Equal(["ifTable"], ifTable.Objects);
        Assert.Equal(["sysName.0", "sysUpTime.0"], system.Objects.Order(StringComparer.Ordinal));

        Assert.Equal(["Fathom - ports", "Fathom - system"], imported.Watches.Keys.Order(StringComparer.Ordinal));   // its triggers, named for their template
        FathomLogRuleOptions down = Assert.Single(imported.Watches["Fathom - ports"].Rules);
        Assert.Equal("Object.Name.StartsWith(\"ifOperStatus.\") && Value == 2", down.When);
        Assert.Equal("port is down", down.Message);
        Assert.Equal("Object.Name == \"sysName.0\" && Value.ToString(null).Contains(\"lab\")", Assert.Single(imported.Watches["Fathom - system"].Rules).When);

        // Round trip: the imported plan, composed and exported, says the same things.
        await using FathomEnvironments again = FathomEnvironments.Build(FathomConfig.ToConfiguration((System.Collections.IDictionary)FathomConfig.ToDictionary(imported)));
        Dictionary<object, object> a = Yaml(first), b = Yaml(new ZabbixTemplateExporter("Fathom").Export(again, imported, again.Mib));
        Dictionary<object, object> sa = One(Many(a, "templates"), "name", "Fathom - system"), sb = One(Many(b, "templates"), "name", "Fathom - system");
        Dictionary<object, object> ta = One(Many(a, "templates"), "name", "Fathom - ports"), tb = One(Many(b, "templates"), "name", "Fathom - ifTable");
        Assert.Equal(Keys(Many(sa, "items")), Keys(Many(sb, "items")));
        Assert.Equal(Keys(Many((Dictionary<object, object>)Many(ta, "discovery_rules").Single(), "item_prototypes")), Keys(Many((Dictionary<object, object>)Many(tb, "discovery_rules").Single(), "item_prototypes")));
        Assert.Equal(
            Many((Dictionary<object, object>)Many(ta, "discovery_rules").Single(), "trigger_prototypes").Select(t => ((Dictionary<object, object>)t)["expression"].ToString()!.Replace("Fathom - ports", "", StringComparison.Ordinal)),
            Many((Dictionary<object, object>)Many(tb, "discovery_rules").Single(), "trigger_prototypes").Select(t => ((Dictionary<object, object>)t)["expression"].ToString()!.Replace("Fathom - ifTable", "", StringComparison.Ordinal)));

        static IEnumerable<string> Keys(List<object> items) => items.Select(i => ((Dictionary<object, object>)i)["key"].ToString()!).Order(StringComparer.Ordinal);
    }

    // The rules of docfx/articles/how-to/alert-on-a-condition.md, over the variable it polls.
    private const string Taught = """
        { "Fathom": {
            "Watches": { "network": { "Rules": [
              { "When": "Object.Name.StartsWith(\"ifOperStatus\") && Value == \"down\" && Column(\"ifAdminStatus\") != \"down\"", "Level": "Warning", "Message": "port is down" },
              { "When": "IsUnreachable", "Level": "Error", "Message": "device is not answering" },
              { "When": "Object.Name.StartsWith(\"ifHCInOctets\") && Rate * 8 > 800000000", "Level": "Warning", "Message": "over 800 Mbps in" } ] } },
            "Environments": { "campus": {
              "Variables": [ { "Name": "ports", "Objects": [ "ifOperStatus", "ifAdminStatus", "ifName", "ifAlias", "ifHCInOctets" ], "Interval": "1m" }, { "Name": "system", "Objects": [ "sysName.0" ] } ],
              "Targets": { "sw-1": { "Address": "10.0.0.1" }, "sw-2": { "Address": "10.0.0.2" } } } } } }
        """;

    /// <summary>The rules the alert page teaches are triggers: a label is its number, a counter's rate its item, and a device's silence Zabbix's own check, once a host.</summary>
    [Fact]
    public async Task The_rules_the_alert_page_teaches_are_triggers_and_read_back_as_rules()
    {
        IConfigurationSection section = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Taught))).Build().GetSection("Fathom");
        await using FathomEnvironments root = FathomEnvironments.Build(section);
        string yaml = new ZabbixTemplateExporter("Fathom").Export(root, FathomConfig.Bind(section), root.Mib);

        Dictionary<object, object> export = Yaml(yaml);
        List<object> templates = Many(export, "templates"), discovered = Many(One(templates, "name", "Fathom - ports"), "discovery_rules");
        Assert.Equal("(last(/Fathom - ports/ifOperStatus[{#SNMPINDEX}])=2) and (not (last(/Fathom - ports/ifAdminStatus[{#SNMPINDEX}])=2))",
            One(Many(One(discovered, "name", "ifTable"), "trigger_prototypes"), "name", "port is down ({#SNMPINDEX})")["expression"]);
        Assert.Equal("last(/Fathom - ports/ifHCInOctets[{#SNMPINDEX}])*8>800000000",
            One(Many(One(discovered, "name", "ifXTable"), "trigger_prototypes"), "name", "over 800 Mbps in ({#SNMPINDEX})")["expression"]);

        Dictionary<object, object> availability = One(templates, "name", "Fathom - availability");
        Dictionary<object, object> item = (Dictionary<object, object>)Assert.Single(Many(availability, "items"));
        Assert.Equal(("INTERNAL", "zabbix[host,snmp,available]"), (item["type"], item["key"]));
        Dictionary<object, object> silent = (Dictionary<object, object>)Assert.Single(Many(availability, "triggers"));
        Assert.Equal(("last(/Fathom - availability/zabbix[host,snmp,available])=0", "HIGH"), (silent["expression"], silent["priority"]));
        Assert.All(Many(export, "hosts"), host => Assert.Single(Many((Dictionary<object, object>)host, "templates"), linked => (string)((Dictionary<object, object>)linked)["name"] == "Fathom - availability"));

        FathomConfig back = ZabbixTemplateImporter.Import(yaml);
        Assert.Equal(["Object.Name.StartsWith(\"ifHCInOctets.\") && Rate*8 > 800000000", "Object.Name.StartsWith(\"ifOperStatus.\") && (Value == 2) && (!(Column(\"ifAdminStatus\") == \"down\"))"],
            back.Watches["Fathom - ports"].Rules.Select(rule => rule.When).Order(StringComparer.Ordinal));
        Assert.Equal("IsUnreachable", Assert.Single(back.Watches["Fathom - availability"].Rules).When);
        foreach (FathomLogRuleOptions rule in back.Watches.Values.SelectMany(watch => watch.Rules)) _ = FathomPredicates.Compile(rule.When);
    }
}
