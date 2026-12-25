// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;

namespace Fathom;

/// <summary>
/// <b>A Zabbix export read back as a config.</b> The inverse of <see cref="ZabbixTemplateExporter.Export(IFathomScope, FathomConfig, SnmpMib)"/>:
/// a template's items and discovery rules are the variables a target pulls, their delays the variables' intervals, its
/// triggers the rules of a watch named after the template; a host is a target, its group the environment, its tags the
/// labels, the templates it links the variables it pulls. A template is what a target pulls, so a pull is a template.
/// </summary>
/// <remarks>
/// A variable's name is not in a template — Zabbix has items and rules, not the grouping the config had — so
/// imported variables are named by what they pull: a discovery rule by its table, a template's scalars by
/// the MIB group they sit in (<c>system</c>, <c>snmp</c>). Exporting the imported config gives the same
/// items, rules and triggers again; that is the round trip, and the test of the model being complete.
/// </remarks>
public static partial class ZabbixTemplateImporter
{
    /// <summary>Read an export as the config it describes.</summary>
    /// <param name="yaml">The export, as Zabbix writes it.</param>
    /// <param name="mib">How the OIDs are named; the standard corpus by default.</param>
    /// <exception cref="FormatException">The export is not one this reads: a trigger expression outside the subset, an item without an OID.</exception>
    public static FathomConfig Import(string yaml, SnmpMib? mib = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(yaml);
        mib ??= SnmpMib.Default;
        var configuration = new FathomConfig();
        Dictionary<object, object> export = (Dictionary<object, object>)(new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml)?["zabbix_export"]
            ?? throw new FormatException("the export has no zabbix_export"));

        // template name -> the variables it became
        var linked = new Dictionary<string, List<SnmpVariableOptions>>(StringComparer.Ordinal);
        foreach (Dictionary<object, object> template in Many(export, "templates"))
        {
            string name = Text(template, "template") ?? Text(template, "name") ?? throw new FormatException("a template has no name");
            linked[name] = Variables(configuration, template, name, mib);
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
            string name = Text(host, "host") ?? address;
            string reached = port is null or "161" ? address : $"{address}:{port}";
            var target = new SnmpTargetOptions
            {
                Address = string.Equals(reached, name, StringComparison.OrdinalIgnoreCase) ? string.Empty : reached,
                Version = Text(details, "version") switch { "SNMPV1" or "1" => SnmpVersion.V1, "SNMPV3" or "3" => SnmpVersion.V3, _ => null },
            };
            foreach (Dictionary<object, object> tag in Many(host, "tags"))
                if (Text(tag, "tag") is { } key) target.Tags[key] = Text(tag, "value") ?? string.Empty;
            foreach (Dictionary<object, object> link in Many(host, "templates"))
                if (Text(link, "name") is { } templateName && linked.TryGetValue(templateName, out List<SnmpVariableOptions>? variables))
                    foreach (SnmpVariableOptions variable in variables) target.Variables.Add(Copy(variable));
            scope.Targets[name] = target;
        }

        return configuration;
    }

    // One template's items and rules as the variables a linking host pulls; its triggers as rules on a watch named after it.
    private static List<SnmpVariableOptions> Variables(FathomConfig configuration, Dictionary<object, object> template, string templateName, SnmpMib mib)
    {
        var made = new List<SnmpVariableOptions>();
        var keyToObject = new Dictionary<string, string>(StringComparer.Ordinal);

        // Scalars, grouped by the MIB group they sit in and the delay they poll at: sysName and sysUpTime at 5m
        // are one variable called system.
        // Zabbix's own check of the host is no object of the device: a rule asks it as IsUnreachable, and any poll answers.
        foreach (IGrouping<(string Group, string Delay), Dictionary<object, object>> group in Many(template, "items").Where(item => Text(item, "type") is not "INTERNAL")
            .GroupBy(item => (GroupOf(item, mib), Text(item, "delay") ?? "1m")))
        {
            var variable = new SnmpVariableOptions { Name = Unique(group.Key.Group, made), Interval = Delay(group.Key.Delay) };
            foreach (Dictionary<object, object> item in group)
            {
                string oid = Text(item, "snmp_oid") ?? throw new FormatException($"item '{Text(item, "key")}' of '{templateName}' has no snmp_oid");
                string objectName = Describe(mib, Oid.Parse(oid));
                variable.Objects.Add(objectName);
                if (Text(item, "key") is { } key) keyToObject[key] = objectName;
            }

            made.Add(variable);
        }

        // A discovery rule is a table: its prototypes are the columns, and the rule's delay the interval.
        var triggers = new List<(Dictionary<object, object> Trigger, bool Prototype)>();
        foreach (Dictionary<object, object> rule in Many(template, "discovery_rules"))
        {
            string? table = Text(rule, "name");
            if (table is null) continue;
            var variable = new SnmpVariableOptions { Name = Unique(table, made), Interval = Delay(Text(rule, "delay") ?? "1m") };
            variable.Objects.Add(table);
            foreach (Dictionary<object, object> prototype in Many(rule, "item_prototypes"))
                if (Text(prototype, "key") is { } key && Text(prototype, "snmp_oid") is { } oid)
                    keyToObject[key] = Describe(mib, Oid.Parse(oid.Replace(".{#SNMPINDEX}", "", StringComparison.Ordinal)));
            made.Add(variable);
            triggers.AddRange(Many(rule, "trigger_prototypes").Select(trigger => (trigger, true)));
        }

        triggers.AddRange(Many(template, "triggers").Select(trigger => (trigger, false)));
        if (triggers.Count > 0)
        {
            // The template's triggers are what its subscribers react to: one watch, named after it, holding them.
            var watch = new FathomWatchOptions();
            foreach ((Dictionary<object, object> trigger, bool prototype) in triggers) watch.Rules.Add(Rule(trigger, templateName, keyToObject, prototype, mib));
            configuration.Watches[templateName] = watch;
        }

        return made;
    }

    // A trigger back into the rule it was: the expression's item names the object, its condition the predicate.
    private static FathomLogRuleOptions Rule(Dictionary<object, object> trigger, string template, Dictionary<string, string> keys, bool prototype, SnmpMib mib)
    {
        string expression = Text(trigger, "expression") ?? throw new FormatException($"a trigger of '{template}' has no expression");
        string message = Text(trigger, "name") ?? string.Empty;
        if (prototype && message.EndsWith(" ({#SNMPINDEX})", StringComparison.Ordinal)) message = message[..^" ({#SNMPINDEX})".Length];
        return new FathomLogRuleOptions
        {
            When = Condition(expression, template, prototype, Named, item => mib.TryResolve(Named(item), out Oid oid) ? TemplateShape.ObjectOf(mib, oid) : null),
            Level = Text(trigger, "priority") switch
            {
                "INFORMATION" => LogLevel.Information,
                "WARNING" or "AVERAGE" => LogLevel.Warning,
                "HIGH" => LogLevel.Error,
                "DISASTER" => LogLevel.Critical,
                _ => LogLevel.Debug,
            },
            Message = message,
        };

        string Named(string item) => keys.TryGetValue(item, out string? @object) ? @object
            : throw new FormatException($"trigger '{Text(trigger, "name")}' of '{template}' refers to item '{item}', which the template does not define");
    }

    // A trigger's expression as a rule's condition. The first item it reads is the object the rule is about, and any other is a
    // column beside it; alternatives about different objects each name their own.
    private static string Condition(string expression, string template, bool prototype, Func<string, string> named, Func<string, MibNode?> defined)
    {
        string text = Bare(expression);
        string[] alternatives = [.. Alternatives(text)];
        if (alternatives.Select(Subject).Distinct(StringComparer.Ordinal).Count() > 1)
            return string.Join(" || ", alternatives.Select(one => $"({Condition(one, template, prototype, named, defined)})"));

        string? subject = Subject(text);
        if (subject is ZabbixTriggers.Availability) return Predicate(text, template, subject, named, defined);
        if (subject is null) throw new FormatException($"'{expression}' names no item");
        string predicate = Predicate(text, template, subject, named, defined);
        if (alternatives.Length > 1) predicate = $"({predicate})";                         // && binds before ||
        // A column's rows are named with their index, ifOperStatus.5, and a scalar as its item is.
        return prototype ? $"Object.Name.StartsWith(\"{named(subject)}.\") && {predicate}" : $"Object.Name == \"{named(subject)}\" && {predicate}";

        string? Subject(string part) => Reference().Matches(part).FirstOrDefault(match => match.Groups["template"].Value == template)?.Groups["key"].Value;

        static IEnumerable<string> Alternatives(string either)
            => Split(Bare(either), " or ") is { } or_ ? Alternatives(or_.Left).Concat(Alternatives(or_.Right)) : [either];
    }

    private static string Bare(string text)
    {
        text = text.Trim();
        while (text is ['(', ..] && Closes(text) == text.Length - 1) text = text[1..^1].Trim();
        return text;
    }

    // The subset ZabbixTriggers writes, read back: last(/T/key)<op>literal, last(/T/key)*8>literal, find(/T/key,,"like","x")=1, and/or/not.
    private static string Predicate(string expression, string template, string subject, Func<string, string> named, Func<string, MibNode?> defined)
    {
        return Walk(expression);

        string Walk(string text)
        {
            text = Bare(text);
            if (Split(text, " or ") is { } or_) return $"({Walk(or_.Left)}) || ({Walk(or_.Right)})";
            if (Split(text, " and ") is { } and_) return $"({Walk(and_.Left)}) && ({Walk(and_.Right)})";
            if (text.StartsWith("not ", StringComparison.Ordinal)) return $"!({Walk(text[4..])})";
            if (text is "1=1" or "1=0") return text is "1=1" ? "true" : "false";

            Match last = Last().Match(text);
            if (last.Success && last.Groups["template"].Value == template)
            {
                string key = last.Groups["key"].Value, literal = last.Groups["literal"].Value;
                string op = last.Groups["op"].Value switch { "=" => "==", "<>" => "!=", var same => same };
                (string before, string after) = (last.Groups["before"].Value, last.Groups["after"].Value);
                bool sum = before.Length + after.Length > 0;
                if (key is ZabbixTriggers.Availability && !sum && (op, literal) is ("==", "0")) return "IsUnreachable";
                if (key != subject)
                {
                    if (!sum && literal is ['"', ..]) return $"Column(\"{named(key)}\") {op} {literal}";
                    if (!sum && op is "==" or "!=" && defined(key)?.Enumeration.FirstOrDefault(label => label.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) == literal) is { Name: { } name })
                        return $"Column(\"{named(key)}\") {op} \"{name}\"";
                    throw Unread(text);
                }

                // Zabbix keeps a counter as its change per second, so what is compared is the rate.
                bool counted = op is not ("==" or "!=") && defined(key)?.Syntax is SmiType.Counter32 or SmiType.Counter64;
                if (sum && !counted) throw Unread(text);
                return literal is ['"', ..] ? $"Value.ToString(null) {op} {literal}" : $"{before}{(counted ? "Rate" : "Value")}{after} {op} {literal}";
            }

            Match find = Find().Match(text);
            if (find.Success && find.Groups["template"].Value == template)
            {
                string key = find.Groups["key"].Value, needle = find.Groups["needle"].Value;
                bool found = find.Groups["found"].Value is "1";
                if (find.Groups["mode"].Value is "iregexp" && needle is ['^', .. var word, '$'])
                    return $"{(found ? "" : "!")}string.Equals({(key == subject ? "Text" : $"Column(\"{named(key)}\")")}, \"{Regex.Unescape(word.Replace("\\\"", "\"", StringComparison.Ordinal)).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\", StringComparison.OrdinalIgnoreCase)";
                if (key != subject || !found) throw Unread(text);
                return find.Groups["mode"].Value switch
                {
                    "like" => $"Value.ToString(null).Contains(\"{needle}\")",
                    "regexp" when needle is ['^', ..] and not [.., '$'] => $"Value.ToString(null).StartsWith(\"{needle[1..].Replace("\\.", ".", StringComparison.Ordinal)}\")",
                    "regexp" when needle is [.., '$'] and not ['^', ..] => $"Value.ToString(null).EndsWith(\"{needle[..^1].Replace("\\.", ".", StringComparison.Ordinal)}\")",
                    var mode => throw new FormatException($"find(...,\"{mode}\") in '{expression}' is not one this reads back"),
                };
            }

            throw Unread(text);
        }

        FormatException Unread(string text)
            => new($"'{text}' in '{expression}' is not a trigger this reads back: last(/{template}/key)<op>value, last(/{template}/key)*8>value of a counter, find(/{template}/key,,\"like\",\"x\")=1, and, or, not");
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

    // An item a function reads; the key's own brackets and commas are its: zabbix[host,snmp,available].
    private const string Item = @"/(?<template>[^/]+)/(?<key>[^\[\],)]+(?:\[[^\]]*\])?)";

    [GeneratedRegex(@"(?:last|find)\(" + Item)]
    private static partial Regex Reference();

    [GeneratedRegex(@"^(?<before>[0-9.+*/(-]*)last\(" + Item + @"\)(?<after>[0-9.+*/)-]*)(?<op><>|<=|>=|=|<|>)(?<literal>""(?:[^""\\]|\\.)*""|-?[0-9.]+)$")]
    private static partial Regex Last();

    [GeneratedRegex(@"^find\(" + Item + @",,""(?<mode>like|regexp|iregexp)"",""(?<needle>(?:[^""\\]|\\.)*)""\)=(?<found>[01])$")]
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

    private static string Unique(string wanted, List<SnmpVariableOptions> made)
    {
        string name = wanted;
        for (int i = 2; made.Exists(v => v.Name == name); i++) name = $"{wanted}-{i.ToString(CultureInfo.InvariantCulture)}";
        return name;
    }

    // Each linking host gets its own copy: an options object belongs to one place in the tree.
    private static SnmpVariableOptions Copy(SnmpVariableOptions variable)
    {
        var copy = new SnmpVariableOptions { Name = variable.Name, Interval = variable.Interval };
        foreach (string @object in variable.Objects) copy.Objects.Add(@object);
        return copy;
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
