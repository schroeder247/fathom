// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Microsoft.Extensions.Configuration;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Fathom;

/// <summary>
/// <b>YAML into the flat <c>Section:Key</c> map, JSON-compliant.</b> Every JSON document is a YAML 1.2 document, and
/// read here it gives the map the JSON provider gives: a mapping is an object, a sequence an array indexed from
/// <c>0</c>, an empty mapping a key whose value is <see langword="null"/> and an empty sequence a key whose value is
/// empty, a key said twice — in any case, as the configuration's keys are — refused. A plain scalar resolves by the
/// YAML 1.2 core schema, the one JSON's types are the subset of: <c>null</c>, <c>~</c> or nothing is null, as JSON's
/// <c>null</c> is; <c>true</c> and <c>false</c> in any of the schema's spellings are <c>True</c> and <c>False</c>,
/// as the JSON provider writes JSON's; everything else is its text — so YAML 1.1's <c>on</c>, <c>yes</c>, <c>0123</c>
/// and <c>1:30</c> stay exactly what they say. A quoted, literal or folded scalar is always its text.
/// </summary>
internal static class YamlConfigurationParser
{
    public static Dictionary<string, string?> Parse(Stream input)
    {
        var yaml = new YamlStream();
        try
        {
            using var reader = new StreamReader(input, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            yaml.Load(reader);
        }
        catch (YamlException wrong)
        {
            throw new FormatException($"Could not parse the YAML at line {wrong.Start.Line}, column {wrong.Start.Column}: {wrong.Message}", wrong);
        }

        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        switch (yaml.Documents.FirstOrDefault()?.RootNode)
        {
            case null:
                break;                                                              // an empty file: no configuration
            case YamlMappingNode root:
                Mapping(root, path: null, data);
                break;
            case YamlScalarNode root when Scalar(root) is null:
                break;                                                              // a document that says only null
            case YamlNode root:
                throw new FormatException($"The top-level YAML node must be a mapping, as the top-level JSON element must be an object; it is a {Kind(root)}.");
        }

        return data;
    }

    private static void Node(YamlNode node, string path, Dictionary<string, string?> data)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                Mapping(mapping, path, data);
                break;
            case YamlSequenceNode sequence when sequence.Children.Count == 0:
                Set(data, path, string.Empty);                                      // [] -- as the JSON provider reads it
                break;
            case YamlSequenceNode sequence:
                for (int index = 0; index < sequence.Children.Count; index++)
                    Node(sequence.Children[index], ConfigurationPath.Combine(path, index.ToString(CultureInfo.InvariantCulture)), data);
                break;
            case YamlScalarNode scalar:
                Set(data, path, Scalar(scalar));
                break;
        }
    }

    private static void Mapping(YamlMappingNode mapping, string? path, Dictionary<string, string?> data)
    {
        if (mapping.Children.Count == 0)
        {
            if (path is not null) Set(data, path, null);                            // {} -- as the JSON provider reads it
            return;
        }

        foreach ((YamlNode key, YamlNode value) in mapping.Children)
        {
            if (key is not YamlScalarNode { Value: { } name })
                throw new FormatException($"A key under '{path ?? "the top level"}' is a {Kind(key)}; a configuration key is text.");
            Node(value, path is null ? name : ConfigurationPath.Combine(path, name), data);
        }
    }

    // The YAML 1.2 core schema's null and bool, for a plain scalar; every other scalar is its text.
    private static string? Scalar(YamlScalarNode scalar) => scalar.Style is ScalarStyle.Plain or ScalarStyle.Any
        ? scalar.Value switch
        {
            null or "" or "~" or "null" or "Null" or "NULL" => null,
            "true" or "True" or "TRUE" => bool.TrueString,
            "false" or "False" or "FALSE" => bool.FalseString,
            string text => text,
        }
        : scalar.Value;

    private static void Set(Dictionary<string, string?> data, string key, string? value)
    {
        if (!data.TryAdd(key, value)) throw new FormatException($"A duplicate key '{key}' was found.");
    }

    private static string Kind(YamlNode node) => node switch
    {
        YamlSequenceNode => "sequence",
        YamlMappingNode => "mapping",
        _ => "scalar",
    };
}
