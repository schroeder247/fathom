// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;

namespace Fathom;

/// <summary>
/// <b>A Zabbix export read back as a configuration.</b> The inverse of <see cref="ZabbixTemplateExporter.Export(IFathomScope, FathomConfiguration, SnmpMib)"/>:
/// a template's items and discovery rules are a watch's objects, its delays the watch's interval, its
/// triggers the watch's rules; a host is a target, its group the environment, its tags the labels, the
/// templates it links the watches assigned to it. A plan is a template, so a template is a plan.
/// </summary>
/// <remarks>
/// A watch's name is not in a template — Zabbix has items and rules, not the grouping the configuration had — so
/// imported watches are named by what they collect: a discovery rule by its table, a template's scalars by
/// the MIB group they sit in (<c>system</c>, <c>snmp</c>). Exporting the imported configuration gives the same
/// items, rules and triggers again; that is the round trip, and the test of the model being complete.
/// </remarks>
public static partial class ZabbixTemplateImporter
{
    /// <summary>Read an export as the configuration it describes.</summary>
    /// <param name="yaml">The export, as Zabbix writes it.</param>
    /// <param name="mib">How the OIDs are named; the standard corpus by default.</param>
    /// <exception cref="FormatException">The export is not one this reads: a trigger expression outside the subset, an item without an OID.</exception>
    public static FathomConfiguration Import(string yaml, SnmpMib? mib = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(yaml);
        mib ??= SnmpMib.Default;
        var configuration = new FathomConfiguration();
        Dictionary<object, object> export = (Dictionary<object, object>)(new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml)?["zabbix_export"]
            ?? throw new FormatException("the export has no zabbix_export"));

        // template name -> the watches it became
        var linked = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (Dictionary<object, object> template in Many(export, "templates"))
        {
            string name = Text(template, "template") ?? Text(template, "name") ?? throw new FormatException("a template has no name");
            linked[name] = [.. Watches(configuration, template, name, mib)];
        }

        foreach (Dictionary<object, object> host in Many(export, "hosts"))
        {
            string environment = Many(host, "groups").Select(group => Text(group, "name")).FirstOrDefault(g => g is not null) ?? "imported";
            if (!configuration.Environments.TryGetValue(environment, out FathomEnvironmentOptions? scope)) configuration.Environments[environment] = scope = new FathomEnvironmentOptions();
            Dictionary<object, object>? snmp = Many(host, "interfaces").FirstOrDefault(i => Text(i, "type") is "SNMP" or null);
            // Zabbix spells the flag as NO/YES in its own export and 0/1 through the API; a blank ip means the dns.
            string address = snmp is null ? Text(host, "host") ?? "" : Text(snmp, "useip") is "0" or "NO" || string.IsNullOrEmpty(Text(snmp, "ip")) ? Text(snmp, "dns") ?? "" : Text(snmp, "ip") ?? "";
            string? port = snmp is null ? null : Text(snmp, "port");
            Dictionary<object, object>? details = snmp is not null && snmp.TryGetValue("details", out object? d) ? d as Dictionary<object, object> : null;
            var target = new SnmpTargetOptions
            {
                Name = Text(host, "host") ?? address,
                Address = port is null or "161" ? address : $"{address}:{port}",
                Version = Text(details, "version") switch { "SNMPV1" or "1" => SnmpVersion.V1, "SNMPV3" or "3" => SnmpVersion.V3, _ => null },
            };
            foreach (Dictionary<object, object> tag in Many(host, "tags"))
                if (Text(tag, "tag") is { } key) target.Tags[key] = Text(tag, "value") ?? string.Empty;
            foreach (Dictionary<object, object> link in Many(host, "templates"))
                if (Text(link, "name") is { } templateName && linked.TryGetValue(templateName, out List<string>? watches))
                    foreach (string watch in watches) target.Watches.Add(watch);
            scope.Targets.Add(target);
        }

        return configuration;
    }

    // One template's items and rules as watches, returned by name.
    private static List<string> Watches(FathomConfiguration configuration, Dictionary<object, object> template, string templateName, SnmpMib mib)
    {
        var made = new List<string>();
        var keyToObject = new Dictionary<string, (string Object, string Watch)>(StringComparer.Ordinal);

        // Scalars, grouped by the MIB group they sit in and the delay they poll at: sysName and sysUpTime at 5m
        // are one watch called system.
        foreach (IGrouping<(string Group, string Delay), Dictionary<object, object>> group in Many(template, "items")
            .GroupBy(item => (GroupOf(item, mib), Text(item, "delay") ?? "1m")))
        {
            string name = Unique(group.Key.Group, configuration);
            var watch = new FathomWatchOptions { Interval = Delay(group.Key.Delay) };
            foreach (Dictionary<object, object> item in group)
            {
                string oid = Text(item, "snmp_oid") ?? throw new FormatException($"item '{Text(item, "key")}' of '{templateName}' has no snmp_oid");
                string objectName = Describe(mib, Oid.Parse(oid));
                watch.Objects.Add(objectName);
                if (Text(item, "key") is { } key) keyToObject[key] = (objectName, name);
            }
            configuration.Watches[name] = watch;
            made.Add(name);
        }

        // A discovery rule is a table: its prototypes are the columns, and the rule's delay the interval.
        foreach (Dictionary<object, object> rule in Many(template, "discovery_rules"))
        {
            string? table = Text(rule, "name");
            if (table is null) continue;
            string name = Unique(table, configuration);
            var watch = new FathomWatchOptions { Interval = Delay(Text(rule, "delay") ?? "1m") };
            watch.Objects.Add(table);
            foreach (Dictionary<object, object> prototype in Many(rule, "item_prototypes"))
                if (Text(prototype, "key") is { } key && Text(prototype, "snmp_oid") is { } oid)
                    keyToObject[key] = (Describe(mib, Oid.Parse(oid.Replace(".{#SNMPINDEX}", "", StringComparison.Ordinal))), name);
            configuration.Watches[name] = watch;
            made.Add(name);
            foreach (Dictionary<object, object> trigger in Many(rule, "trigger_prototypes"))
                Rule(configuration, trigger, templateName, keyToObject, prototype: true);
        }

        foreach (Dictionary<object, object> trigger in Many(template, "triggers"))
            Rule(configuration, trigger, templateName, keyToObject, prototype: false);

        return made;
    }

    // A trigger back into the rule it was: the expression's item names the object, its condition the predicate.
    private static void Rule(FathomConfiguration configuration, Dictionary<object, object> trigger, string template, Dictionary<string, (string Object, string Watch)> keys, bool prototype)
    {
        string expression = Text(trigger, "expression") ?? throw new FormatException($"a trigger of '{template}' has no expression");
        (string predicate, string key) = Predicate(expression, template);
        if (!keys.TryGetValue(key, out (string Object, string Watch) known))
            throw new FormatException($"trigger '{Text(trigger, "name")}' of '{template}' refers to item '{key}', which the template does not define");
        string message = Text(trigger, "name") ?? string.Empty;
        if (prototype && message.EndsWith(" ({#SNMPINDEX})", StringComparison.Ordinal)) message = message[..^" ({#SNMPINDEX})".Length];
        configuration.Watches[known.Watch].Rules.Add(new FathomLogRuleOptions
        {
            When = $"Object.Name == \"{known.Object}\" && {predicate}",
            Level = Text(trigger, "priority") switch
            {
                "INFORMATION" => LogLevel.Information,
                "WARNING" or "AVERAGE" => LogLevel.Warning,
                "HIGH" => LogLevel.Error,
                "DISASTER" => LogLevel.Critical,
                _ => LogLevel.Debug,
            },
            Message = message,
        });
    }

    // The subset ZabbixTriggers writes, read back: last(/T/key)<op>literal, find(/T/key,,"like","x")=1, and/or/not.
    private static (string Predicate, string Key) Predicate(string expression, string template)
    {
        string? key = null;
        string predicate = Walk(expression.Trim());
        return (predicate, key ?? throw new FormatException($"'{expression}' names no item"));

        string Walk(string text)
        {
            text = text.Trim();
            while (text is ['(', ..] && Closes(text) == text.Length - 1) text = text[1..^1].Trim();
            if (Split(text, " or ") is { } or_) return $"({Walk(or_.Left)}) || ({Walk(or_.Right)})";
            if (Split(text, " and ") is { } and_) return $"({Walk(and_.Left)}) && ({Walk(and_.Right)})";
            if (text.StartsWith("not ", StringComparison.Ordinal)) return $"!({Walk(text[4..])})";

            Match last = Last().Match(text);
            if (last.Success && last.Groups["template"].Value == template)
            {
                key = Item(last.Groups["key"].Value);
                string literal = last.Groups["literal"].Value;
                string op = last.Groups["op"].Value switch { "=" => "==", "<>" => "!=", var same => same };
                return literal is ['"', ..] ? $"Value.ToString(null) {op} {literal}" : $"Value.ToInt64() {op} {literal}";
            }

            Match find = Find().Match(text);
            if (find.Success && find.Groups["template"].Value == template)
            {
                key = Item(find.Groups["key"].Value);
                string needle = find.Groups["needle"].Value;
                return find.Groups["mode"].Value switch
                {
                    "like" => $"Value.ToString(null).Contains(\"{needle}\")",
                    "regexp" when needle is ['^', ..] and not [.., '$'] => $"Value.ToString(null).StartsWith(\"{needle[1..].Replace("\\.", ".", StringComparison.Ordinal)}\")",
                    "regexp" when needle is [.., '$'] and not ['^', ..] => $"Value.ToString(null).EndsWith(\"{needle[..^1].Replace("\\.", ".", StringComparison.Ordinal)}\")",
                    var mode => throw new FormatException($"find(...,\"{mode}\") in '{expression}' is not one this reads back"),
                };
            }

            throw new FormatException($"'{text}' in '{expression}' is not a trigger this reads back: last(/{template}/key)<op>value, find(/{template}/key,,\"like\",\"x\")=1, and, or, not");
        }

        static string Item(string key) => key.EndsWith("[{#SNMPINDEX}]", StringComparison.Ordinal) ? key : key;
    }

    // Top-level split on an operator outside parentheses and quotes.
    private static (string Left, string Right)? Split(string text, string op)
    {
        int depth = 0;
        bool quoted = false;
        for (int i = 0; i + op.Length <= text.Length; i++)
        {
            char c = text[i];
            if (quoted && c == '\\') { i++; continue; }                                   // an escaped character inside a literal
            if (c == '"') quoted = !quoted;
            else if (!quoted && c == '(') depth++;
            else if (!quoted && c == ')') depth--;
            else if (!quoted && depth == 0 && string.CompareOrdinal(text, i, op, 0, op.Length) == 0)
                return (text[..i], text[(i + op.Length)..]);
        }

        return null;
    }

    private static int Closes(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return i;
        }

        return -1;
    }

    [GeneratedRegex(@"^last\(/(?<template>[^/]+)/(?<key>[^)]+)\)(?<op>=|<>|<=|>=|<|>)(?<literal>""(?:[^""\\]|\\.)*""|-?[0-9.]+)$")]
    private static partial Regex Last();

    [GeneratedRegex(@"^find\(/(?<template>[^/]+)/(?<key>[^,]+),,""(?<mode>like|regexp)"",""(?<needle>(?:[^""\\]|\\.)*)""\)=1$")]
    private static partial Regex Find();

    // The object's name and its instance -- sysUpTime.0, never the corpus's own name for the instance (sysUpTimeInstance).
    private static string Describe(SnmpMib mib, Oid oid)
    {
        if (TemplateShape.ObjectOf(mib, oid) is not { } node) return mib.Describe(oid);
        Oid instance = oid.Suffix(node.Oid);
        return instance.Length == 0 ? node.Name : $"{node.Name}.{instance}";
    }

    private static string GroupOf(Dictionary<object, object> item, SnmpMib mib)
    {
        if (Text(item, "snmp_oid") is not { } oid || !Oid.TryParse(oid, out Oid parsed)) return "scalars";
        // The scalar's parent is its group: sysName's is system.
        Oid parent = parsed.Length > 2 ? new Oid([.. parsed.Arcs[..^2]]) : parsed;
        return mib.Find(parent) is { } node && node.Oid.Equals(parent) ? node.Name : "scalars";
    }

    private static string Unique(string wanted, FathomConfiguration configuration)
    {
        string name = wanted;
        for (int i = 2; configuration.Watches.ContainsKey(name); i++) name = $"{wanted}-{i.ToString(CultureInfo.InvariantCulture)}";
        return name;
    }

    private static TimeSpan Delay(string delay)
    {
        delay = delay.Trim();
        if (delay.Length == 0) return TimeSpan.FromMinutes(1);
        double number = double.Parse(delay.TrimEnd('s', 'm', 'h', 'd'), CultureInfo.InvariantCulture);
        return delay[^1] switch
        {
            'm' => TimeSpan.FromMinutes(number),
            'h' => TimeSpan.FromHours(number),
            'd' => TimeSpan.FromDays(number),
            _ => TimeSpan.FromSeconds(number),
        };
    }

    private static IEnumerable<Dictionary<object, object>> Many(Dictionary<object, object>? at, string key)
        => at is not null && at.TryGetValue(key, out object? value) && value is List<object> list ? list.OfType<Dictionary<object, object>>() : [];

    private static string? Text(Dictionary<object, object>? at, string key)
        => at is not null && at.TryGetValue(key, out object? value) ? value?.ToString() : null;
}
