// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>A key the configuration has no word for, said by its path.</b> The binder's strict switch refuses a typo, but names
/// only the type it was binding and the stray word -- "not found on the instance of Fathom.SnmpVariableOptions:
/// 'Objcets'" -- so in an estate of a hundred variables nobody can tell which (beta CFG-001, PS-013). The configuration's
/// generated JSON contract is its shape (<see cref="FathomConfigurationJson"/>), so the section is walked against it and
/// every stray key is said at once, by its full path, with the word it most likely meant, or where that word is said
/// when it belongs to another level.
/// </summary>
internal static class FathomConfigurationKeys
{
    /// <summary>Bind strictly; a stray key is refused naming every stray key by its path.</summary>
    /// <param name="section">The section to bind.</param>
    /// <param name="options">What it binds into.</param>
    /// <exception cref="InvalidOperationException">A key the configuration has no word for.</exception>
    public static void Bind(IConfiguration section, FathomConfiguration options)
    {
        try
        {
            section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException strict) when (strict.Message.Contains(nameof(BinderOptions.ErrorOnUnknownConfiguration), StringComparison.Ordinal))
        {
            List<string> stray = Unknown(section);
            if (stray.Count == 0) throw;                                     // the contract and the binder disagree: say the binder's words
            throw new InvalidOperationException(string.Join(Environment.NewLine, stray), strict);
        }
    }

    /// <summary>
    /// Refuse a reference to a secret at a key that is not one, in any section, a claimed one's included: nothing reads
    /// it there, so its text would be used as the name, the path or the setting it stands for — and were it read, the
    /// secret would show wherever that key does.
    /// </summary>
    /// <param name="section">The configuration's section, whole.</param>
    /// <exception cref="InvalidOperationException">A reference stands where no secret does.</exception>
    public static void Refuse(IConfiguration section)
    {
        string[] misplaced = [.. section.AsEnumerable(makePathsRelative: section is IConfigurationSection)
            .Where(said => FathomSecretReference.Is(said.Value) && !FathomConfiguration.IsSecretKey(said.Key)
                && !IsSetting(said.Key))
            .Select(said => $"{FathomConfiguration.Section}:{said.Key} is not a secret, so it cannot refer to one ({said.Value}); a reference stands where a community, a v3 passphrase or a key does")];
        if (misplaced.Length > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, misplaced));
    }

    // A kind's own words: a sink's may be secrets, as its kind says, and a store's may not and are refused with their reason.
    private static bool IsSetting(string key)
        => key.Split(ConfigurationPath.KeyDelimiter) is [var section, _, var settings, _, ..]
            && settings.Equals("Settings", StringComparison.OrdinalIgnoreCase)
            && (section.Equals("Sinks", StringComparison.OrdinalIgnoreCase) || section.Equals("Secrets", StringComparison.OrdinalIgnoreCase));

    /// <summary>Every key under <paramref name="section"/> the configuration has no word for, each said by its path.</summary>
    /// <param name="section">The configuration's section.</param>
    public static List<string> Unknown(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var found = new List<string>();
        JsonTypeInfo root = Info(typeof(FathomConfiguration))!;
        Dictionary<string, string> said = Places(root);
        foreach (IConfigurationSection child in section.GetChildren()) Walk(child, root, said, found);
        return found;
    }

    private static void Walk(IConfigurationSection section, JsonTypeInfo owner, Dictionary<string, string> said, List<string> found)
    {
        switch (owner.Kind)
        {
            case JsonTypeInfoKind.Object:
                JsonPropertyInfo? word = owner.Properties.FirstOrDefault(property => string.Equals(property.Name, section.Key, StringComparison.OrdinalIgnoreCase));
                if (word is null)
                {
                    found.Add(Stray(section, owner, said));
                    return;
                }

                if (Info(word.PropertyType) is { } inner)
                    foreach (IConfigurationSection child in section.GetChildren()) Walk(child, inner, said, found);
                return;
            case JsonTypeInfoKind.Dictionary or JsonTypeInfoKind.Enumerable when owner.ElementType is { } element && Info(element) is { } item:
                foreach (IConfigurationSection child in section.GetChildren()) Walk(child, item, said, found);
                return;
            default:
                return;                                                      // a value: nothing beneath it is a key
        }
    }

    private static string Stray(IConfigurationSection section, JsonTypeInfo owner, Dictionary<string, string> said)
    {
        string[] words = [.. owner.Properties.Select(property => property.Name)];
        string? near = words
            .Select(name => (Name: name, Distance: Distance(section.Key, name)))
            .Where(candidate => candidate.Distance <= Math.Max(1, section.Key.Length / 3))
            .OrderBy(candidate => candidate.Distance)
            .Select(candidate => candidate.Name)
            .FirstOrDefault();
        string hint = near is not null ? $"; did you mean '{near}'?"
            : said.TryGetValue(section.Key, out string? elsewhere) ? $"; '{section.Key}' is said at {elsewhere}, not here"
            : $"; the words here are {string.Join(", ", words.Order(StringComparer.Ordinal))}";
        return $"{section.Path}: '{section.Key}' is not a word of {Noun(owner.Type)}{hint}";
    }

    // Where each word is said, by its first path from the root: a word one level has that another lacks is pointed at.
    private static Dictionary<string, string> Places(JsonTypeInfo root)
    {
        var places = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<Type>();
        var queue = new Queue<(JsonTypeInfo Info, string Path)>([(root, FathomConfiguration.Section)]);
        while (queue.TryDequeue(out var next))
        {
            if (!seen.Add(next.Info.Type)) continue;
            JsonTypeInfo info = next.Info;
            string path = next.Path;
            while (info.Kind is JsonTypeInfoKind.Dictionary or JsonTypeInfoKind.Enumerable && info.ElementType is { } element && Info(element) is { } item)
            {
                path += info.Kind == JsonTypeInfoKind.Dictionary ? ":<name>" : ":<n>";
                info = item;
            }

            if (info.Kind != JsonTypeInfoKind.Object) continue;
            foreach (JsonPropertyInfo property in info.Properties)
            {
                places.TryAdd(property.Name, $"{path}:{property.Name}");
                if (Info(property.PropertyType) is { } inner) queue.Enqueue((inner, $"{path}:{property.Name}"));
            }
        }

        return places;
    }

    private static JsonTypeInfo? Info(Type type)
    {
        try
        {
            return FathomConfiguration.DataOptions.GetTypeInfo(Nullable.GetUnderlyingType(type) ?? type);
        }
        catch (Exception unknown) when (unknown is NotSupportedException or InvalidOperationException or JsonException)
        {
            return null;                                                     // a type the contract does not describe: a value
        }
    }

    // FathomEnvironmentOptions -> an environment; SnmpVariableOptions -> a variable: the word the configuration uses.
    private static string Noun(Type type)
    {
        string name = type.Name;
        foreach (string prefix in (string[])["Fathom", "Snmp"]) if (name.StartsWith(prefix, StringComparison.Ordinal) && name.Length > prefix.Length) name = name[prefix.Length..];
        if (name.EndsWith("Options", StringComparison.Ordinal)) name = name[..^"Options".Length];
        if (name.Length == 0 || type == typeof(FathomConfiguration)) return "the configuration";
        string word = string.Concat(char.ToLowerInvariant(name[0]).ToString(), name[1..]);
        return $"{("aeiou".Contains(word[0], StringComparison.Ordinal) ? "an" : "a")} {word}";
    }

    // Levenshtein over the two words ignoring case: the BCL has no edit distance, and a typo is a letter or two out
    // (Objcets, Intreval) where a prefix test would miss a transposition in the middle.
    private static int Distance(string a, string b)
    {
        a = a.ToUpperInvariant();
        b = b.ToUpperInvariant();
        int[] previous = [.. Enumerable.Range(0, b.Length + 1)];
        int[] current = new int[b.Length + 1];
        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
