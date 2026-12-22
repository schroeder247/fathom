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
    /// Refuse what the binder takes without a word and nothing reads as it was meant:
    /// <list type="bullet">
    /// <item>keys beneath a word that is one value (<c>Rate: { PerSecond: 50 }</c>), and a value where a section or a list
    /// belongs (<c>Discover: 10.0.0.0/30</c>, <c>Variables: [ sysName ]</c>): the binder skips both, so the word is not said
    /// at all (beta PSX-005, BRK-005);</item>
    /// <item>a reference to a secret at a key that is not one, in any section, a claimed one's included: its text would be
    /// used as the name, the path or the setting it stands for — and were it read, the secret would show wherever that
    /// key does.</item>
    /// </list>
    /// </summary>
    /// <param name="section">The configuration's section, whole.</param>
    /// <exception cref="InvalidOperationException">Something is said in a shape that nothing reads, each named by its key.</exception>
    public static void Refuse(IConfiguration section)
    {
        var refused = new List<string>();
        // What each key is, by its path: a section is enumerated before what is in it, so a key's owner is always here
        // first. A key not in it is another part's section, or is beneath one already refused.
        var shapes = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase) { [string.Empty] = typeof(FathomConfiguration) };
        if (section is IConfigurationSection whole && Valued(whole) is { } valued) refused.Add(valued);

        foreach ((string key, string? value) in section.AsEnumerable(makePathsRelative: section is IConfigurationSection))
        {
            if (FathomSecretReference.Is(value) && !FathomConfiguration.IsSecretKey(key) && !IsSetting(key))
                refused.Add($"{FathomConfiguration.Section}:{key} is not a secret, so it cannot refer to one ({value}); a reference stands where a community, a v3 passphrase or a key does");
            else if (key.Length > 0 && Misshapen(key, value, shapes) is { } misshapen)
                refused.Add(misshapen);
        }

        if (refused.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, refused));
    }

    /// <summary>What to say of a <c>Fathom</c> that is a value (<c>Fathom: hello</c>) and so describes nothing; <see langword="null"/> when it is a section.</summary>
    /// <param name="section">The <c>Fathom</c> section.</param>
    public static string? Valued(IConfigurationSection section)
        => section.Value is { Length: > 0 } text ? $"{section.Path} is a section, and here it is the value '{text}'; its words go beneath it" : null;

    // What is wrong with the shape a key is said in, or null; the key's own type is kept in shapes for what is beneath it.
    private static string? Misshapen(string key, string? value, Dictionary<string, Type> shapes)
    {
        string parent = ConfigurationPath.GetParentPath(key) ?? string.Empty;
        if (!shapes.TryGetValue(parent, out Type? owner) || Info(owner) is not { } info) return null;
        if (info.Kind == JsonTypeInfoKind.None)
        {
            shapes.Remove(parent);                                           // said once, however much is beneath it
            return $"{FathomConfiguration.Section}:{parent} is one value, and here it has '{ConfigurationPath.GetSectionKey(key)}' beneath it; say the value itself";
        }

        Type? type = info.Kind == JsonTypeInfoKind.Object
            ? info.Properties.FirstOrDefault(property => string.Equals(property.Name, ConfigurationPath.GetSectionKey(key), StringComparison.OrdinalIgnoreCase))?.PropertyType
            : info.ElementType;
        if (type is null) return null;                                       // another part's section, or a word the binder has refused
        type = Nullable.GetUnderlyingType(type) ?? type;
        shapes[key] = type;
        if (value is not { Length: > 0 }) return null;

        return Info(type)?.Kind switch
        {
            JsonTypeInfoKind.Object when Written(type) is { } words => $"{FathomConfiguration.Section}:{key} is {Noun(type)}, and here it is the value '{value}'; its words go beneath it, as {{ {words} }}",
            JsonTypeInfoKind.Object => $"{FathomConfiguration.Section}:{key} is {Noun(type)}, and here it is the value '{value}'; its words go beneath it",
            JsonTypeInfoKind.Enumerable => $"{FathomConfiguration.Section}:{key} is a list, and here it is the value '{value}'; say it as a list, [ {value} ]",
            JsonTypeInfoKind.Dictionary => $"{FathomConfiguration.Section}:{key} is a section of named items, and here it is the value '{value}'; each goes beneath it by its name",
            _ => null,
        };
    }

    // How an item most often mistaken for a value is written: a variable by its objects, a target by its address.
    private static string? Written(Type type) => type == typeof(SnmpVariableOptions) ? "Objects: [ … ]"
        : type == typeof(SnmpTargetOptions) ? "Address: …"
        : null;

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
        string word = string.Concat(name.Select((letter, at) => char.IsUpper(letter) ? $"{(at == 0 ? "" : " ")}{char.ToLowerInvariant(letter)}" : letter.ToString()));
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
