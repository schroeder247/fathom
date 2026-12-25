// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.IO.Hashing;
using System.Text;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;

namespace Fathom;

/// <summary>
/// Exports what a device implements as a Zabbix template.
/// </summary>
/// <remarks>
/// <para>
/// <b>A table becomes a discovery rule, not a row per interface.</b> A template with rows baked into it
/// stops being true the moment somebody adds a port, which is the thing hand-written templates get wrong
/// and the reason deriving one from a walk is worth doing at all.
/// </para>
/// <para>
/// The document is built as an object graph and handed to a YAML serializer. Quoting and escaping are
/// grammar: a <c>StringBuilder</c> emitting YAML is fine until a template is named with an apostrophe, and
/// then it is silently invalid.
/// </para>
/// </remarks>
public sealed class ZabbixTemplateExporter : ISnmpTemplateExporter
{
    private readonly string _template;
    private readonly string _group;

    /// <summary>Create the exporter.</summary>
    /// <param name="templateName">What the template is called in Zabbix.</param>
    /// <param name="group">Which template group it belongs to.</param>
    public ZabbixTemplateExporter(string templateName, string group = "Templates/Fathom")
    {
        _template = templateName ?? throw new ArgumentNullException(nameof(templateName));
        _group = group ?? throw new ArgumentNullException(nameof(group));
    }

    /// <inheritdoc/>
    public string Format => "zabbix";

    /// <inheritdoc/>
    public string FileExtension => ".yaml";

    /// <inheritdoc/>
    public string Export(SnmpVariableSet data, SnmpMib mib) => Write(data, mib, plan: null);

    /// <inheritdoc/>
    public string Export(FathomPollPlan plan, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(mib);
        return Write(TemplateShape.Denoted(plan, mib), mib, plan);
    }

    private string Write(SnmpVariableSet data, SnmpMib mib, FathomPollPlan? plan)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(mib);

        (IReadOnlyList<TemplateShape.Scalar> scalars, IReadOnlyList<TemplateShape.Table> tables) =
            TemplateShape.Classify(data, mib);

        var template = new Dictionary<string, object>
        {
            ["uuid"] = Uuid("template", _template),
            ["template"] = _template,
            ["name"] = _template,
            ["groups"] = new[] { new Dictionary<string, object> { ["name"] = _group } },
        };

        // Every enumerated column names a value map on its item, and Zabbix refuses the whole import when the
        // template does not also DEFINE it ("Cannot find value map \"ifType\" used for item prototype ..."):
        // collected here, beside the items that name them, and written below. The scope export has always done
        // this; this path emitted the reference and not the definition, so any template carrying an enumerated
        // column -- ifTable has three -- could never be imported. Found by the lab round-trip, which is the
        // only test that hands a template to a real Zabbix.
        var valueMaps = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);

        if (scalars.Count > 0)
            template["items"] = scalars
                .Select(scalar =>
                {
                    ValueMap(valueMaps, scalar.Node, _template);
                    return Item(scalar.Node, scalar.Instance.ToString(), Delay(plan, mib, scalar.Node));
                })
                .ToArray();

        if (tables.Count > 0)
            template["discovery_rules"] = tables.Select(table => new Dictionary<string, object>
            {
                ["uuid"] = Uuid("rule", _template + table.Node.Name),
                ["name"] = table.Node.Name,
                ["key"] = table.Node.Name + ".discovery",
                ["type"] = "SNMP_AGENT",
                // {#SNMPINDEX} is Zabbix's own, filled by the poller and refused in a rule's OID ("macro {#SNMPINDEX}
                // is not allowed", a real Zabbix 7.4); the rule names the first column's value, the prototypes index by it.
                ["snmp_oid"] = "discovery[{#SNMPVALUE}," + table.Columns[0].Oid + "]",
                ["delay"] = Delay(plan, mib, table.Node),

                // The prototype's OID ends in {#SNMPINDEX}: one declaration that expands to however many
                // rows the device turns out to have, today and after the next line card.
                ["item_prototypes"] = table.Columns
                    .Select(column =>
                    {
                        ValueMap(valueMaps, column, _template);
                        return Item(
                            column,
                            column.Oid + ".{#SNMPINDEX}",
                            Delay(plan, mib, column),
                            nameSuffix: ": {#SNMPINDEX}");
                    })
                    .ToArray(),
            }).ToArray();

        if (valueMaps.Count > 0) template["valuemaps"] = valueMaps.Values.ToArray();

        // Quoted where YAML would otherwise read a string as something else: Zabbix's own importer refuses
        // `version: 6.4` as a number ("a character string is expected"), found against a real Zabbix 7.4.
        return new SerializerBuilder().WithQuotingNecessaryStrings().Build().Serialize(new Dictionary<string, object>
        {
            ["zabbix_export"] = new Dictionary<string, object>
            {
                ["version"] = "6.4",
                ["template_groups"] = new[]
                {
                    new Dictionary<string, object> { ["uuid"] = Uuid("group", _group), ["name"] = _group },
                },
                ["templates"] = new[] { template },
            },
        });
    }

    /// <summary>
    /// <b>The scope as Zabbix sees it.</b> Each device is a host with an SNMP interface, in a host group named
    /// for its environment, carrying its labels as tags; the watches in force at it are the template it links —
    /// one template per distinct set of watches, so two devices watched alike share one; each watch's objects
    /// are items and discovery rules, its rules are triggers written from the same expression tree the plane
    /// runs; an enumerated INTEGER is a value map; a UNITS clause is the item's units. What was declared once
    /// in the document is what Zabbix imports.
    /// </summary>
    /// <param name="scope">The scope to export — the environment, a site, one device.</param>
    /// <param name="configuration">The config: the watches by name, the policies.</param>
    /// <param name="mib">How the objects are named and classified.</param>
    /// <exception cref="InvalidOperationException">A rule says something a trigger cannot; the message names the rule.</exception>
    public string Export(IFathomScope scope, FathomConfig configuration, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(mib);

        var groups = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        var templates = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        var hosts = new List<Dictionary<string, object>>();

        string availability = $"{_template} - availability";
        Dictionary<string, object>? silence = Silence(availability, configuration);

        foreach (IFathomTargetNode node in TemplateShape.Nodes(scope))
        {
            FathomPull[] pulls = [.. node.Pulls.OrderBy(pull => pull.Name, StringComparer.OrdinalIgnoreCase)];
            string environment = node is FathomTargetNode composed && composed.Path.IndexOf('.', StringComparison.Ordinal) is var dot and > 0 ? composed.Path[..dot] : scope.Name;
            groups.TryAdd(environment, new Dictionary<string, object> { ["uuid"] = Uuid("hostgroup", environment), ["name"] = environment });

            // A template per variable, `<TemplateName> - <variable>`, as Zabbix's own templates are cut: by what they
            // collect (one for interfaces, one for the system group), so an operator links, unlinks and edits one
            // concern without touching the others, and two devices sharing a variable share its template whatever
            // else each polls. A watch's rule, and an observed policy armed here, lands in the template whose items
            // it is about -- a trigger cannot span templates -- and an armed policy is then part of that template's
            // name, since it is part of what the template holds. One about objects none of its variables poll cannot
            // fire here, and lands nowhere.
            // A technical name: letters, digits, spaces, dots, dashes and underscores are what Zabbix allows
            // ("invalid host name" for a parenthesis, found against a real Zabbix 7.4).
            List<string> armed = node is FathomTargetNode armedAt ? [.. armedAt.Armed.Order(StringComparer.OrdinalIgnoreCase)] : [];
            var linked = new List<string>(pulls.Length);
            foreach (FathomPull pull in pulls)
            {
                string named = $"{_template} - {Technical(pull.Name)}";
                _ = Template(named, pull, configuration, mib, armed, out List<string> landed);
                string template = $"{named}{(landed.Count > 0 ? " - " + string.Join(" ", landed) : "")}";
                if (!templates.ContainsKey(template)) templates[template] = Template(template, pull, configuration, mib, landed, out _);
                armed.RemoveAll(landed.Contains);
                linked.Add(template);
            }

            // Whether it answers at all is asked of a device something is polled from, as the plane asks it.
            if (silence is not null && linked.Count > 0)
            {
                templates.TryAdd(availability, silence);
                linked.Add(availability);
            }

            hosts.Add(Host(node, environment, linked));
        }

        return new SerializerBuilder().WithQuotingNecessaryStrings().Build().Serialize(new Dictionary<string, object>
        {
            ["zabbix_export"] = new Dictionary<string, object>
            {
                ["version"] = "6.4",
                ["host_groups"] = groups.Values.ToArray(),
                ["template_groups"] = new[] { new Dictionary<string, object> { ["uuid"] = Uuid("group", _group), ["name"] = _group } },
                ["templates"] = templates.Values.ToArray(),
                ["hosts"] = hosts.ToArray(),
            },
        });
    }

    // What Zabbix allows in a technical name: letters, digits, spaces, dots, dashes and underscores.
    private static string Technical(string name) => new([.. name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' ? c : '-')]);

    // One template: the variable's objects as items and discovery rules, the watches' rules about them as triggers, and
    // each of the observed policies given that is about the template's own items as a trigger too -- those are `landed`.
    private Dictionary<string, object> Template(string name, FathomPull pull, FathomConfig configuration, SnmpMib mib, IReadOnlyList<string> policies, out List<string> landed)
    {
        landed = [];
        var items = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);            // by key
        var rules = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);            // by table
        var prototypes = new Dictionary<string, Dictionary<string, Dictionary<string, object>>>(StringComparer.Ordinal);   // table -> key -> item
        var triggers = new List<Dictionary<string, object>>();
        var triggerPrototypes = new Dictionary<string, List<Dictionary<string, object>>>(StringComparer.Ordinal);
        var valueMaps = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        var known = new Dictionary<string, ZabbixTriggerItem>(StringComparer.Ordinal);                   // object name -> item

        {
            var plan = new FathomPollPlan(mib.Resolve(pull.Objects), pull.Interval ?? TimeSpan.FromMinutes(1));
            (IReadOnlyList<TemplateShape.Scalar> scalars, IReadOnlyList<TemplateShape.Table> tables) = TemplateShape.Classify(TemplateShape.Denoted(plan, mib), mib);

            foreach (TemplateShape.Scalar scalar in scalars)
            {
                Dictionary<string, object> item = Item(scalar.Node, scalar.Instance.ToString(), Delay(plan, mib, scalar.Node), templateName: name);
                items.TryAdd((string)item["key"], item);
                known.TryAdd(scalar.Node.Name, new ZabbixTriggerItem((string)item["key"], false, null) { Definition = scalar.Node });
                ValueMap(valueMaps, scalar.Node, name);
            }

            foreach (TemplateShape.Table table in tables)
            {
                if (!rules.ContainsKey(table.Node.Name))
                {
                    rules[table.Node.Name] = new Dictionary<string, object>
                    {
                        ["uuid"] = Uuid("rule", name + table.Node.Name),
                        ["name"] = table.Node.Name,
                        ["key"] = table.Node.Name + ".discovery",
                        ["type"] = "SNMP_AGENT",
                        ["snmp_oid"] = "discovery[{#SNMPVALUE}," + table.Columns[0].Oid + "]",
                        ["delay"] = Delay(plan, mib, table.Node),
                    };
                    prototypes[table.Node.Name] = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                }

                foreach (MibNode column in table.Columns)
                {
                    Dictionary<string, object> item = Item(column, column.Oid + ".{#SNMPINDEX}", Delay(plan, mib, column), nameSuffix: ": {#SNMPINDEX}", templateName: name);
                    prototypes[table.Node.Name].TryAdd((string)item["key"], item);
                    known.TryAdd(column.Name, new ZabbixTriggerItem((string)item["key"], true, table.Node.Name) { Definition = column });
                    ValueMap(valueMaps, column, name);
                }
            }

            foreach ((ZabbixTrigger trigger, Dictionary<string, object> written) in Triggers(configuration, name, known))
            {
                if (trigger.Prototype && trigger.Table is { } table)
                {
                    written["name"] = (string)written["name"] + " ({#SNMPINDEX})";
                    if (!triggerPrototypes.TryGetValue(table, out List<Dictionary<string, object>>? list)) triggerPrototypes[table] = list = [];
                    list.Add(written);
                }
                else
                {
                    triggers.Add(written);
                }
            }
        }

        // The observed policies armed at this device: each is a trigger too, on the same terms.
        {
            foreach (string policyName in policies)
            {
                if (!configuration.Policies.TryGetValue(policyName, out FathomPolicyOptions? policy) || policy.Observed is not { Length: > 0 } observed) continue;
                // A policy about an object this device's watches never collect cannot fire here, so it is no trigger here either.
                ZabbixTrigger? trigger;
                try { trigger = ZabbixTriggers.TryTranslate(FathomPredicates.Parse(observed), name, objectName => known.GetValueOrDefault(Instance(objectName)), requireItems: false, known.Keys); }
                catch (InvalidOperationException failed) { throw new InvalidOperationException($"Fathom:Policies:{policyName}:Observed: {failed.Message}", failed); }
                if (trigger is null) continue;
                landed.Add(policyName);

                var written = new Dictionary<string, object>
                {
                    ["uuid"] = Uuid("trigger", name + "policy" + policyName),
                    ["expression"] = trigger.Expression,
                    ["name"] = policy.Effect is FathomPolicyEffect.Audit && policy.Log?.Message is { Length: > 0 } message ? message : $"policy {policyName}",
                    ["priority"] = policy.Effect switch { FathomPolicyEffect.Audit => Priority(policy.Log?.Level ?? LogLevel.Warning), FathomPolicyEffect.Deny => "HIGH", _ => "WARNING" },
                };
                if (trigger.Prototype && trigger.Table is { } table)
                {
                    written["name"] = (string)written["name"] + " ({#SNMPINDEX})";
                    if (!triggerPrototypes.TryGetValue(table, out List<Dictionary<string, object>>? list)) triggerPrototypes[table] = list = [];
                    list.Add(written);
                }
                else
                {
                    triggers.Add(written);
                }
            }
        }

        var template = new Dictionary<string, object>
        {
            ["uuid"] = Uuid("template", name),
            ["template"] = name,
            ["name"] = name,
            ["groups"] = new[] { new Dictionary<string, object> { ["name"] = _group } },
        };
        if (items.Count > 0) template["items"] = items.Values.ToArray();
        if (rules.Count > 0)
        {
            foreach ((string table, Dictionary<string, object> rule) in rules)
            {
                rule["item_prototypes"] = prototypes[table].Values.ToArray();
                if (triggerPrototypes.TryGetValue(table, out List<Dictionary<string, object>>? list)) rule["trigger_prototypes"] = list.ToArray();
            }
            template["discovery_rules"] = rules.Values.ToArray();
        }
        if (triggers.Count > 0) template["triggers"] = triggers.ToArray();
        if (valueMaps.Count > 0) template["valuemaps"] = valueMaps.Values.ToArray();
        return template;
    }

    // The watches' rules a template's items can answer, each as its trigger. A rule about objects this variable does not poll is
    // another template's trigger, or none.
    private static IEnumerable<(ZabbixTrigger Trigger, Dictionary<string, object> Written)> Triggers(FathomConfig configuration, string name, Dictionary<string, ZabbixTriggerItem> known)
    {
        foreach ((string watchName, FathomWatchOptions watch) in configuration.Watches.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            for (int i = 0; i < watch.Rules.Count; i++)
            {
                FathomLogRuleOptions rule = watch.Rules[i];
                ZabbixTrigger? trigger;
                try
                {
                    trigger = ZabbixTriggers.TryTranslate(FathomPredicates.Parse(rule.When), name, objectName => known.GetValueOrDefault(Instance(objectName)), requireItems: false, known.Keys);
                }
                catch (InvalidOperationException failed)
                {
                    throw new InvalidOperationException($"Fathom:Watches:{watchName}:Rules:{i}:When: {failed.Message}", failed);
                }

                if (trigger is not null)
                    yield return (trigger, new Dictionary<string, object>
                    {
                        ["uuid"] = Uuid("trigger", name + watchName + i.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        ["expression"] = trigger.Expression,
                        ["name"] = rule.Message.Length > 0 ? rule.Message : $"{watchName} rule {i + 1}",
                        ["priority"] = Priority(rule.Level),
                    });
            }
    }

    // The template of the rules that ask whether a device answers, or null when none does. Its one item is Zabbix's own check, and
    // a host may have an item once, so it is not in the variables' templates: a host links several of those.
    private Dictionary<string, object>? Silence(string name, FathomConfig configuration)
    {
        var item = new ZabbixTriggerItem(ZabbixTriggers.Availability, false, null);
        Dictionary<string, object>[] triggers = [.. Triggers(configuration, name, new(StringComparer.Ordinal) { [item.Key] = item }).Select(trigger => trigger.Written)];
        return triggers.Length == 0 ? null : new Dictionary<string, object>
        {
            ["uuid"] = Uuid("template", name),
            ["template"] = name,
            ["name"] = name,
            ["groups"] = new[] { new Dictionary<string, object> { ["name"] = _group } },
            ["items"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["uuid"] = Uuid("item", name + item.Key),
                    ["name"] = "SNMP availability",
                    ["type"] = "INTERNAL",
                    ["key"] = item.Key,
                    ["delay"] = "1m",
                    ["description"] = "Whether the host answers SNMP: 0 it does not, 1 it does, 2 not known yet",
                },
            },
            ["triggers"] = triggers,
        };
    }

    // `ifOperStatus.1` names an instance of `ifOperStatus`; the item is the object's.
    private static string Instance(string objectName)
    {
        int dot = objectName.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && objectName[(dot + 1)..].All(char.IsDigit) ? objectName[..dot] : objectName;
    }

    private static void ValueMap(Dictionary<string, Dictionary<string, object>> maps, MibNode node, string template)
    {
        if (node.Enumeration.Count == 0 || maps.ContainsKey(node.Name)) return;
        maps[node.Name] = new Dictionary<string, object>
        {
            ["uuid"] = Uuid("valuemap", template + node.Name),
            ["name"] = node.Name,
            ["mappings"] = node.Enumeration.Select(number => new Dictionary<string, object>
            {
                ["value"] = number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["newvalue"] = number.Name,
            }).ToArray(),
        };
    }

    // A device as a host: its address as an SNMP interface, its labels as tags, its template linked. The
    // community is a macro, never a value: an export is a document people pass around.
    private static Dictionary<string, object> Host(IFathomTargetNode node, string group, List<string> templates)
    {
        SnmpTarget target = node.Target;
        (string address, string port) = target.TryGetResolvedEndPoint(out System.Net.IPEndPoint? endpoint)
            ? (endpoint.Address.ToString(), endpoint.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : target.EndPoint is System.Net.DnsEndPoint dns
                ? (dns.Host, dns.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : (SnmpAddress.Describe(target.EndPoint), "161");
        // Spelled as Zabbix's own export spells them: constant names (SNMPV2, NO), which its importer reads
        // back; a number here is "incorrect value", found against a real Zabbix 7.4.
        var details = new Dictionary<string, object>
        {
            ["version"] = target.Version switch { SnmpVersion.V1 => "SNMPV1", SnmpVersion.V3 => "SNMPV3", _ => "SNMPV2" },
        };
        // The secrets are macros, never values, and the host DEFINES each one it references -- an import that
        // names an undefined macro polls with the literal text "{$SNMP_COMMUNITY}" as the community. The
        // defaults are placeholders an operator overrides per host or globally, never the config's secret.
        Dictionary<string, object>[] macros;
        if (target.Version is SnmpVersion.V3 && target.User is { } user)
        {
            details["securityname"] = user.UserName;
            details["securitylevel"] = user.Priv is not PrivProtocol.None ? "AUTHPRIV" : user.Auth is not AuthProtocol.None ? "AUTHNOPRIV" : "NOAUTHNOPRIV";
            if (user.Auth is not AuthProtocol.None)
            {
                details["authprotocol"] = user.Auth switch { AuthProtocol.HmacMd5 => "MD5", AuthProtocol.HmacSha1 => "SHA1", AuthProtocol.HmacSha224 => "SHA224", AuthProtocol.HmacSha256 => "SHA256", AuthProtocol.HmacSha384 => "SHA384", _ => "SHA512" };
                details["authpassphrase"] = "{$SNMPV3_AUTHPASS}";
            }

            if (user.Priv is not PrivProtocol.None)
            {
                details["privprotocol"] = user.Priv switch { PrivProtocol.Des => "DES", PrivProtocol.Aes128 => "AES128", PrivProtocol.Aes192 => "AES192", PrivProtocol.Aes256 => "AES256", PrivProtocol.Aes192Reeder => "AES192C", _ => "AES256C" };
                details["privpassphrase"] = "{$SNMPV3_PRIVPASS}";
            }

            if (user.ContextName is { Length: > 0 } context) details["contextname"] = context;
            macros =
            [
                .. user.Auth is AuthProtocol.None ? [] : new[] { Macro("{$SNMPV3_AUTHPASS}", "", "SECRET_TEXT", $"the authentication passphrase of USM user '{user.UserName}'") },
                .. user.Priv is PrivProtocol.None ? [] : new[] { Macro("{$SNMPV3_PRIVPASS}", "", "SECRET_TEXT", $"the privacy passphrase of USM user '{user.UserName}'") },
            ];
        }
        else if (target.Version is SnmpVersion.V3)
        {
            details["securityname"] = string.Empty;
            macros = [];
        }
        else
        {
            details["community"] = "{$SNMP_COMMUNITY}";
            macros = [Macro("{$SNMP_COMMUNITY}", "public", "SECRET_TEXT", "the community this host is read with; the export never carries the config's")];
        }
        bool literal = System.Net.IPAddress.TryParse(address, out _);

        // No uuid: a host is not a template object, and Zabbix's importer refuses one ("unexpected tag uuid",
        // found against a real Zabbix 7.4).
        var host = new Dictionary<string, object>
        {
            ["host"] = target.Name,
            ["name"] = target.Name,
            ["groups"] = new[] { new Dictionary<string, object> { ["name"] = group } },
            ["interfaces"] = new[]
            {
                literal
                    ? new Dictionary<string, object> { ["type"] = "SNMP", ["ip"] = address, ["port"] = port, ["details"] = details, ["interface_ref"] = "if1" }
                    : new Dictionary<string, object> { ["type"] = "SNMP", ["useip"] = "NO", ["ip"] = "", ["dns"] = address, ["port"] = port, ["details"] = details, ["interface_ref"] = "if1" },
            },
        };
        if (templates.Count > 0) host["templates"] = templates.Select(name => new Dictionary<string, object> { ["name"] = name }).ToArray();
        if (macros.Length > 0) host["macros"] = macros;
        if (target.Tags.Count > 0)
            host["tags"] = target.Tags.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new Dictionary<string, object> { ["tag"] = pair.Key, ["value"] = pair.Value })
                .ToArray();
        return host;
    }

    // A user macro as Zabbix's own export spells one; a secret one is SECRET_TEXT, so the frontend masks it.
    private static Dictionary<string, object> Macro(string name, string value, string type, string description) => new()
    {
        ["macro"] = name,
        ["value"] = value,
        ["type"] = type,
        ["description"] = description,
    };

    private static string Priority(LogLevel level) => level switch
    {
        LogLevel.Trace or LogLevel.Debug => "NOT_CLASSIFIED",
        LogLevel.Information => "INFORMATION",
        LogLevel.Warning => "WARNING",
        LogLevel.Error => "HIGH",
        LogLevel.Critical => "DISASTER",
        _ => "NOT_CLASSIFIED",
    };

    private Dictionary<string, object> Item(MibNode node, string oid, string delay, string nameSuffix = "", string? templateName = null)
    {
        var item = new Dictionary<string, object>
        {
            ["uuid"] = Uuid("item", (templateName ?? _template) + oid),
            ["name"] = node.Name + nameSuffix,
            ["type"] = "SNMP_AGENT",
            ["snmp_oid"] = oid,
            ["key"] = node.Name + (nameSuffix.Length > 0 ? "[{#SNMPINDEX}]" : string.Empty),
            ["delay"] = delay,
            ["value_type"] = ValueType(node.Syntax),
        };
        // The definition's own words, where the module gave them: UNITS is the item's units, an enumerated
        // INTEGER is a value map, and the DESCRIPTION is the description.
        if (node.Units is { Length: > 0 } units) item["units"] = units;
        if (node.Description is { Length: > 0 } description) item["description"] = description;
        if (node.Enumeration.Count > 0) item["valuemap"] = new Dictionary<string, object> { ["name"] = node.Name };

        // Written only when there is any, and never as a shared empty instance. A serializer that sees one
        // object twice emits a YAML ANCHOR and an ALIAS for it -- valid YAML that Zabbix's importer will not
        // read, and which only appears once two items happen to have nothing to preprocess.
        if (node.Syntax is SmiType.Counter32 or SmiType.Counter64)
            item["preprocessing"] = new List<Dictionary<string, object>>
            {
                // A counter Zabbix does not know is a counter graphs as a line climbing for ever rather than
                // as a rate, so this is part of the export rather than something an operator adds afterwards.
                new() { ["type"] = "CHANGE_PER_SECOND", ["parameters"] = new List<string> { string.Empty } },
            };

        return item;
    }

    private static string Delay(FathomPollPlan? plan, SnmpMib mib, MibNode node)
        => TemplateShape.Delay(plan is null ? TimeSpan.FromMinutes(1) : TemplateShape.IntervalOf(plan, mib, node));

    /// <summary>Zabbix's value types, from the SMI's.</summary>
    private static string ValueType(SmiType? syntax) => syntax switch
    {
        SmiType.Counter32 or SmiType.Counter64 or SmiType.Gauge32 or SmiType.TimeTicks or SmiType.Integer => "FLOAT",
        _ => "TEXT",
    };

    /// <summary>
    /// A stable id from the name, so re-exporting the same target updates the template rather than creating
    /// a second one. Zabbix wants 32 hex characters: XxHash128 is 16 bytes, and a persistable non-cryptographic
    /// hash is what System.IO.Hashing exists for (MD5 here was a broken cipher doing a checksum's job, CA5351).
    /// </summary>
    // Deterministic from the name, so an export is the same document every time -- and shaped as a version 4
    // UUID (RFC 9562 §5.4: the version nibble and the variant bits), because Zabbix's importer checks the
    // shape, not just the length ("UUIDv4 is expected", found against a real Zabbix 7.4).
    private static string Uuid(string kind, string name)
    {
        byte[] bytes = XxHash128.Hash(Encoding.UTF8.GetBytes(kind + ":" + name));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return System.Convert.ToHexStringLower(bytes);
    }
}
