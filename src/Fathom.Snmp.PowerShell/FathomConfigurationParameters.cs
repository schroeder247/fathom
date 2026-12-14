// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Text.Json.Serialization.Metadata;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The configuration's keys, as parameters.</b> One dynamic parameter per top-level key of the configuration —
/// <c>-Name</c>, <c>-Interval</c>, <c>-Scopes</c>, <c>-Targets</c>, <c>-Watch</c>… — read from the shape the
/// SDK already generated for the configuration (<see cref="FathomConfigurationJson"/>), so the shell restates nothing:
/// a key added to <see cref="FathomConfiguration"/> is a parameter, with completion, on the next build.
/// Each is typed as the key is: a scalar as itself, an interval through the interval transform, a section as
/// a hashtable and a list of sections as hashtables — the form PowerShell writes and the SDK's one
/// flattening reads.
/// </summary>
/// <remarks>
/// Dynamic rather than declared because a declared list of parameters is the list CONVENTIONS §2a exists to
/// delete: it would restate the configuration's keys beside the configuration. Runtime reflection was declined for the
/// same reason the generator declines it — the JSON contract is generated metadata, read here, not the
/// options type walked by hand.
/// </remarks>
internal static class FathomConfigurationParameters
{
    /// <summary>The parameters, one per key of the configuration.</summary>
    public static RuntimeDefinedParameterDictionary Define()
    {
        var words = new RuntimeDefinedParameterDictionary();
        foreach (JsonPropertyInfo key in FathomConfigurationJson.Default.FathomConfiguration.Properties)
        {
            (Type type, Attribute? transform) = Shape(key.PropertyType);
            var attributes = new Collection<Attribute>
            {
                new ParameterAttribute { ValueFromPipelineByPropertyName = true, HelpMessage = $"The configuration's {key.Name} key." },
            };
            if (transform is not null) attributes.Add(transform);
            words.Add(key.Name, new RuntimeDefinedParameter(key.Name, type, attributes));
        }

        return words;
    }

    /// <summary>The keys that were given, as a configuration: what layers over whatever else was handed in.</summary>
    public static IDictionary Given(RuntimeDefinedParameterDictionary words)
    {
        var configuration = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (RuntimeDefinedParameter word in words.Values)
            if (word.IsSet) configuration[word.Name] = ConfigurationTransformationAttribute.Plain(word.Value);
        return configuration;
    }

    // What the shell binds for a key of that type: the type PowerShell can write, in the form the flattening reads.
    private static (Type Type, Attribute? Transform) Shape(Type type)
    {
        Type bare = Nullable.GetUnderlyingType(type) ?? type;
        if (bare == typeof(string)) return (typeof(string), null);
        if (bare == typeof(TimeSpan)) return (typeof(TimeSpan), new IntervalTransformationAttribute());
        if (bare.IsPrimitive || bare.IsEnum) return (bare, null);
        if (typeof(IDictionary).IsAssignableFrom(bare) || Implements(bare, typeof(IDictionary<,>))) return (typeof(IDictionary), null);
        if (Element(bare) is { } element) return (element == typeof(string) ? typeof(string[]) : typeof(IDictionary[]), null);
        return (typeof(IDictionary), null);                    // a nested options type is a hashtable
    }

    private static bool Implements(Type type, Type definition)
        => type.GetInterfaces().Prepend(type).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == definition);

    private static Type? Element(Type type)
        => type.GetInterfaces().Prepend(type)
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];
}
