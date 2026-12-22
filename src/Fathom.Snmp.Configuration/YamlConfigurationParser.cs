// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
    /// <summary>
    /// How many nodes an alias may make a file read as, past those it writes: an alias repeats a node where it is named, so
    /// nine lines of anchors each naming the last ten times read as a hundred million keys (beta SEC-006, "billion laughs").
    /// A file is read as at most this many nodes more than a hundred times those it holds, which no file that shares a
    /// list or two by anchor comes near.
    /// </summary>
    internal const int AliasBudget = 100_000;

    public static Dictionary<string, string?> Parse(Stream input)
    {
        var yaml = new YamlStream();
        string text;
        using (var reader = new StreamReader(input, detectEncodingFromByteOrderMarks: true, leaveOpen: true)) text = reader.ReadToEnd();
        var parser = new Parser(new StringReader(text));
        try
        {
            yaml.Load(parser);
        }
        catch (YamlException wrong)
        {
            // The scanner marks where what it was reading began and where it gave up; a tab under a mapping begun on line 1 is
            // found on line 2, so both are said when they differ.
            string to = wrong.End.Line > wrong.Start.Line ? $" (found at line {wrong.End.Line}, column {wrong.End.Column})"
                : wrong.Message.Contains("tab", StringComparison.OrdinalIgnoreCase) && TabIndented(text) is int line ? $" (a tab indents line {line}; YAML indents with spaces)"
                : string.Empty;
            throw new FormatException($"Could not parse the YAML at line {wrong.Start.Line}, column {wrong.Start.Column}{to}: {wrong.Message}", wrong);
        }
        catch (InvalidOperationException wrong)
        {
            // What the representation model throws for a document the parser ended early -- an unclosed '{' or '[' at the end
            // of the file -- says nothing of where. The parser's last event does.
            Mark at = parser.Current?.End ?? Mark.Empty;
            throw new FormatException($"Could not parse the YAML at line {at.Line}, column {at.Column}: the file ends inside an unclosed '{{', '[' or quoted text", wrong);
        }

        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var walk = new Walk();
        switch (yaml.Documents.FirstOrDefault()?.RootNode)
        {
            case null:
                break;                                                              // an empty file: no configuration
            case YamlMappingNode root:
                Mapping(root, path: null, data, walk);
                break;
            case YamlScalarNode root when Scalar(root) is null:
                break;                                                              // a document that says only null
            case YamlNode root:
                throw new FormatException($"The top-level YAML node must be a mapping, as the top-level JSON element must be an object; it is a {Kind(root)}.");
        }

        return data;
    }

    // The first line a tab indents: the scanner names the mapping it was reading, not the line.
    private static int? TabIndented(string text)
    {
        int line = 1;
        foreach (ReadOnlySpan<char> each in text.AsSpan().EnumerateLines())
        {
            if (each[..(each.Length - each.TrimStart().Length)].Contains('\t')) return line;
            line++;
        }

        return null;
    }

    // The nodes the walk has read, and how many of them it had not read before: an alias reads its node again.
    private sealed class Walk
    {
        private readonly HashSet<YamlNode> _seen = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<YamlNode> _open = new(ReferenceEqualityComparer.Instance);
        private long _read;

        /// <summary>
        /// Go into a mapping or a sequence. One already being read is named again inside itself: its content has no end, and
        /// following it ran the process out of stack, which nothing can catch (beta PSX-001).
        /// </summary>
        public void Enter(YamlNode node, string? path)
        {
            if (!_open.Add(node))
                throw new FormatException(
                    $"The YAML at '{path}' is an alias of the {Kind(node)} it is inside (line {node.Start.Line}, column {node.Start.Column}): "
                    + "what it says would never end; write out the part meant");
        }

        public void Leave(YamlNode node) => _open.Remove(node);

        public void Read(YamlNode node, string path)
        {
            _seen.Add(node);
            if (++_read > AliasBudget + (100L * _seen.Count))
                throw new FormatException(
                    $"The YAML reads as more than {_read} nodes from {_seen.Count} it writes (at '{path}', line {node.Start.Line}): "
                    + "its aliases repeat nodes past what a configuration says; write the repeated part out, or anchor less");
        }
    }

    private static void Node(YamlNode node, string path, Dictionary<string, string?> data, Walk walk)
    {
        walk.Read(node, path);
        switch (node)
        {
            case YamlMappingNode mapping:
                Mapping(mapping, path, data, walk);
                break;
            case YamlSequenceNode sequence when sequence.Children.Count == 0:
                Set(data, path, string.Empty);                                      // [] -- as the JSON provider reads it
                break;
            case YamlSequenceNode sequence:
                walk.Enter(sequence, path);
                for (int index = 0; index < sequence.Children.Count; index++)
                    Node(sequence.Children[index], ConfigurationPath.Combine(path, index.ToString(CultureInfo.InvariantCulture)), data, walk);
                walk.Leave(sequence);
                break;
            case YamlScalarNode scalar:
                Set(data, path, Scalar(scalar));
                break;
        }
    }

    private static void Mapping(YamlMappingNode mapping, string? path, Dictionary<string, string?> data, Walk walk)
    {
        if (mapping.Children.Count == 0)
        {
            if (path is not null) Set(data, path, null);                            // {} -- as the JSON provider reads it
            return;
        }

        walk.Enter(mapping, path);
        foreach ((YamlNode key, YamlNode value) in mapping.Children)
        {
            if (key is not YamlScalarNode { Value: { } name })
                throw new FormatException($"A key under '{path ?? "the top level"}' is a {Kind(key)}; a configuration key is text.");
            Node(value, path is null ? name : ConfigurationPath.Combine(path, name), data, walk);
        }

        walk.Leave(mapping);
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
        if (!data.TryAdd(key, value)) throw new FormatException($"A duplicate key '{key}' was found (keys are told apart ignoring case).");
    }

    private static string Kind(YamlNode node) => node switch
    {
        YamlSequenceNode => "sequence",
        YamlMappingNode => "mapping",
        _ => "scalar",
    };
}
