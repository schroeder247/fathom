// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The configuration's schema, derived from the options types.</b> The graph already cannot drift from the
/// file — the keys ARE the property names, the section list is generated, and an unknown key is refused at
/// startup. What that leaves is the moment before startup: an operator writing the configuration in an editor,
/// with nothing to tell them what a key is called until they run it.
/// </summary>
/// <remarks>
/// So the schema is rendered from the same types the binder fills and checked in beside them, the way
/// <c>docs/EVENT-IDS.md</c> is rendered from the <c>[LoggerMessage]</c> attributes. Nobody writes it; a
/// property added without it is a failing test carrying the text to paste. Reflection is the right tool here
/// and only here: this is a test, not the library, so nothing about it reaches an AOT build.
/// </remarks>
public sealed class ConfigurationSchemaTests
{
    [Fact]
    public void The_configurations_schema_is_generated_from_the_options_types()
    {
        string rendered = Render();
        string path = Path.Combine(Repository.Root, "docs", "fathom.schema.json");

        // Five hundred lines is not something a person pastes out of a failure message, so this one is
        // written rather than quoted -- the same bargain `dotnet format` offers, and the same guarantee:
        // without the switch it only ever compares, so drift still fails the build.
        if (Environment.GetEnvironmentVariable("FATHOM_WRITE_SCHEMA") == "1")
        {
            File.WriteAllText(path, rendered);
            return;
        }

        string actual = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
        Assert.True(
            rendered == actual,
            "docs/fathom.schema.json does not match the options types. Re-render it with "
            + "FATHOM_WRITE_SCHEMA=1 and review the diff; the schema is derived, never written by hand.");
    }

    /// <summary>Every section the graph declares is in the schema, so an operator's editor knows all of them.</summary>
    [Fact]
    public void Every_section_reaches_the_schema()
    {
        using JsonDocument schema = JsonDocument.Parse(Render());
        JsonElement fathom = schema.RootElement.GetProperty("properties").GetProperty("Fathom").GetProperty("properties");

        foreach (FathomConfigurationSection section in FathomConfigurationSections.InOrder)
            Assert.True(
                fathom.TryGetProperty(Pascal(FathomConfigurationSections.Key(section)), out _),
                $"the '{FathomConfigurationSections.Key(section)}' section is missing from the schema");
    }

    // ── rendering ──────────────────────────────────────────────────────────────────────────────────

    private static string Render()
    {
        // Every options type the root reaches, by following its properties: the definitions the refs need.
        var reached = new SortedDictionary<string, Type>(StringComparer.Ordinal);
        Reach(typeof(FathomConfiguration), reached);

        // The sections Fathom's own packages claim ([FathomSection]: Store, AgentX) sit beside the core's in the same file,
        // so an editor knows them too: each a property of the root, its options type reached as the core's are.
        SortedDictionary<string, Type> claimed = Claimed();
        foreach (Type options in claimed.Values)
            if (reached.TryAdd(options.Name, options)) Reach(options, reached);

        var text = new StringBuilder();
        text.AppendLine("{");
        text.AppendLine("  \"$schema\": \"https://json-schema.org/draft/2020-12/schema\",");
        text.AppendLine("  \"title\": \"Fathom\",");
        text.AppendLine("  \"description\": \"An SNMP environment: what is watched, how it is reached, and what is true of it. Generated from the options types by ConfigurationSchemaTests; do not edit.\",");
        text.AppendLine("  \"type\": \"object\",");
        text.AppendLine("  \"properties\": {");
        text.AppendLine("    \"Fathom\": {");
        Body(text, typeof(FathomConfiguration), indent: 6, claimed);
        text.AppendLine("    }");
        text.AppendLine("  },");
        text.AppendLine("  \"$defs\": {");

        string[] names = [.. reached.Keys];
        for (int i = 0; i < names.Length; i++)
        {
            text.AppendLine($"    \"{names[i]}\": {{");
            Body(text, reached[names[i]], indent: 6);
            text.AppendLine(i == names.Length - 1 ? "    }" : "    },");
        }

        text.AppendLine("  }");
        text.AppendLine("}");
        return text.ToString().ReplaceLineEndings("\n");
    }

    // Every options type a property can lead to, transitively. A section holding sections (a scope holds
    // scopes) reaches itself, which the dictionary stops.
    private static void Reach(Type options, SortedDictionary<string, Type> reached)
    {
        foreach (PropertyInfo property in options.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            Type? nested = Dictionary(type) ?? Element(type) ?? type;
            if (nested is null || !nested.Name.EndsWith("Options", StringComparison.Ordinal)) continue;
            if (!reached.TryAdd(nested.Name, nested)) continue;
            Reach(nested, reached);
        }
    }

    // The options types Fathom's packages claim a section with, by the section's name.
    private static SortedDictionary<string, Type> Claimed()
    {
        var claimed = new SortedDictionary<string, Type>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(AppContext.BaseDirectory, "Fathom.Snmp*.dll").Where(path => !Path.GetFileNameWithoutExtension(path).EndsWith(".Tests", StringComparison.Ordinal)))
        {
            Type[] types;
            try { types = Assembly.Load(AssemblyName.GetAssemblyName(path)).GetTypes(); }
            catch (ReflectionTypeLoadException partial) { types = [.. partial.Types.OfType<Type>()]; }
            foreach (Type type in types)
                if (type.GetCustomAttribute<FathomSectionAttribute>() is { } section) claimed[section.Name] = type;
        }

        return claimed;
    }

    // One options type as a schema object: its properties, their types, and their bounds. A scope's own Scopes is left
    // out: it binds only so that a scope inside a scope is refused naming its path, and an editor should mark it as the
    // start does.
    private static void Body(StringBuilder text, Type options, int indent, SortedDictionary<string, Type>? claimed = null)
    {
        string pad = new(' ', indent);
        text.AppendLine($"{pad}\"type\": \"object\",");
        text.AppendLine($"{pad}\"additionalProperties\": false,");
        text.AppendLine($"{pad}\"properties\": {{");

        (string Name, string Shape)[] properties = [.. options
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0)
            .Where(property => !(options.Name == "FathomScopeOptions" && property.Name == "Scopes"))
            .Select(property => (Name: property.Name, Shape: Shape(property)))
            .Concat((claimed ?? []).Select(section => (Name: section.Key, Shape: $"\"$ref\": \"#/$defs/{section.Value.Name}\"")))
            .OrderBy(property => property.Name, StringComparer.Ordinal)];

        for (int i = 0; i < properties.Length; i++)
        {
            text.Append($"{pad}  \"{properties[i].Name}\": {{ ");
            text.Append(properties[i].Shape);
            text.AppendLine(i == properties.Length - 1 ? " }" : " },");
        }

        text.AppendLine($"{pad}}}");
    }

    // What one property accepts. Nested option types are described inline; a leaf takes the JSON type its
    // CLR type binds from, and any [Range] it carries becomes the schema's own bounds.
    private static string Shape(PropertyInfo property)
    {
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var parts = new List<string>();

        if (type == typeof(string)) parts.Add("\"type\": \"string\"");
        else if (type == typeof(bool)) parts.Add("\"type\": \"boolean\"");
        else if (type == typeof(int) || type == typeof(long) || type == typeof(uint)) parts.Add("\"type\": \"integer\"");
        else if (type == typeof(double)) parts.Add("\"type\": \"number\"");
        else if (type == typeof(TimeSpan)) parts.Add("\"type\": \"string\", \"pattern\": \"^(0|([0-9]*[1-9][0-9]*(\\\\.[0-9]+)?|[0-9]+\\\\.[0-9]*[1-9][0-9]*)(ms|s|m|h|d)|([0-9]+\\\\.)?[0-9]{1,2}:[0-9]{2}(:[0-9]{2}(\\\\.[0-9]+)?)?)$\"");   // a positive number with its unit (500ms, 1.5s, 2m, 1h, 1d), a time span, or zero: never a bare number, never 0s
        else if (type.IsEnum) parts.Add($"\"enum\": [{string.Join(", ", Enum.GetNames(type).Select(name => $"\"{name}\""))}]");
        else if (Dictionary(type) is { } valued) parts.Add($"\"type\": \"object\", \"additionalProperties\": {{ \"$ref\": \"#/$defs/{valued.Name}\" }}");
        else if (Element(type) is { } element) parts.Add(element == typeof(string)
            ? "\"type\": \"array\", \"items\": { \"type\": \"string\" }"
            : $"\"type\": \"array\", \"items\": {{ \"$ref\": \"#/$defs/{element.Name}\" }}");
        else parts.Add($"\"$ref\": \"#/$defs/{type.Name}\"");

        if (property.GetCustomAttribute<RangeAttribute>() is { Minimum: { } low, Maximum: { } high })
            parts.Add($"\"minimum\": {Number(low)}, \"maximum\": {Number(high)}");
        if (property.GetCustomAttribute<RequiredAttribute>() is not null) parts.Add("\"x-required\": true");

        return string.Join(", ", parts);
    }

    private static string Number(object value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "0";

    private static Type? Dictionary(Type type) => type.GetInterfaces()
        .Concat([type])
        .FirstOrDefault(face => face.IsGenericType && face.GetGenericTypeDefinition() == typeof(IDictionary<,>))
        ?.GetGenericArguments()[1];

    private static Type? Element(Type type) => type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type)
        ? type.GetInterfaces().Concat([type])
            .FirstOrDefault(face => face.IsGenericType && face.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0]
        : null;

    private static string Pascal(string key) => string.Concat(char.ToUpperInvariant(key[0]), key[1..]);

}
