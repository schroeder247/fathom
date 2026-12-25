// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Fathom;

/// <summary>
/// <b>Targets put into a config file as a person would write them</b>: a line each, where the scope's others are, and every
/// other character of the file as it was — its comments, its order, its anchors. The file is a person's, so it is added to
/// and not written again from what it meant.
/// </summary>
/// <remarks>
/// The YAML parser says where each node is and the lines go in there; nothing is rendered but the new targets. JSON is YAML,
/// so a <c>.json</c> file takes them too. What the text reads as afterwards is compared with what was asked for before it is
/// given back, so a file this cannot add to is refused and never damaged.
/// </remarks>
public static class FathomConfigText
{
    private const string Targets = "Targets";

    /// <summary>The text with targets added to a scope, the environment and the scopes on the way made if they are not there.</summary>
    /// <param name="text">The file's text: YAML or JSON.</param>
    /// <param name="scope">Where: an environment (<c>campus</c>) or a scope's path beneath one (<c>campus/hq</c>).</param>
    /// <param name="targets">Each target's name and its words, <c>Address</c> first.</param>
    /// <exception cref="InvalidOperationException">The file cannot be added to as it is written; the message says why.</exception>
    /// <exception cref="FormatException">The text is not YAML.</exception>
    public static string AddTargets(string text, string scope, IReadOnlyList<KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>>> targets)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(targets);
        return targets.Count == 0 ? text : Add(text, PathOf(scope), scope, targets);
    }

    /// <summary>The text with a secret store declared, <c>Secrets</c> made if it is not there.</summary>
    /// <param name="text">The file's text: YAML or JSON.</param>
    /// <param name="store">Its name, which references say: <c>secret://ops/…</c>.</param>
    /// <param name="kind">Its kind.</param>
    /// <exception cref="InvalidOperationException">The file declares it already, or cannot be added to as it is written; the message says why.</exception>
    /// <exception cref="FormatException">The text is not YAML.</exception>
    public static string AddSecretStore(string text, string store, string kind)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (store.IndexOfAny([':', '/']) >= 0) throw new ArgumentException($"'{store}' cannot be a store's name; ':' and '/' are how a config writes a path", nameof(store));
        return Add(text, [FathomConfig.Section, "Secrets"], "Secrets", [new(store, [new("Kind", kind)])]);
    }

    private static string Add(string text, string[] path, string scope, IReadOnlyList<KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>>> targets)
    {
        Dictionary<string, string?> before = Read(text);
        string prefix = string.Join(':', path);
        foreach ((string name, _) in targets)
            if (before.Keys.Any(key => key.StartsWith($"{prefix}:{name}:", StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"'{name}' is already in {scope}");

        string added = Insert(text, path, targets);

        // What it reads as now is what it read as, and the targets; anything else is a file this does not know how to add to.
        var asked = new Dictionary<string, string?>(before, StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i <= path.Length; i++) asked.Remove(string.Join(':', path[..i]));            // an empty section that now holds some
        foreach ((string name, IReadOnlyList<KeyValuePair<string, string>> words) in targets)
            foreach ((string word, string value) in words) asked[$"{prefix}:{name}:{word}"] = value;
        Dictionary<string, string?> now;
        try { now = Read(added); }
        catch (FormatException broken) { throw Cannot("adding a line to it would leave it unreadable", broken); }
        return now.Count == asked.Count && now.All(key => asked.TryGetValue(key.Key, out string? value) && value == key.Value)
            ? added
            : throw Cannot($"adding to {scope} would change something else in it");
    }

    /// <summary>The text with an environment added: its name and its community, ready for targets.</summary>
    /// <param name="text">The file's text, whose <c>Environments</c> is still empty.</param>
    /// <param name="environment">Its name.</param>
    /// <param name="community">What its devices answer to; a <c>secret://</c> reference is written as it is.</param>
    public static string AddEnvironment(string text, string environment, string community)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(environment);
        ArgumentNullException.ThrowIfNull(community);
        if (environment.IndexOfAny([':', '/']) >= 0) throw new ArgumentException($"'{environment}' cannot be an environment's name; ':' and '/' are how a config writes a path", nameof(environment));
        return Ended(text, "\n") + $"    {Plain(environment)}:\n      Community: {Plain(community)}\n";
    }

    private static InvalidOperationException Cannot(string why, Exception? inner = null) => new($"the file cannot be added to as it is written: {why}. Add it by hand", inner);

    private static string[] PathOf(string scope)
    {
        string[] steps = scope.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (steps.Length == 0) throw new InvalidOperationException($"'{scope}' names no environment");
        return [FathomConfig.Section, "Environments", steps[0], .. steps[1..].SelectMany(step => (string[])["Scopes", step]), Targets];
    }

    private static Dictionary<string, string?> Read(string text) => YamlConfigurationParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    private static string Insert(string text, string[] path, IReadOnlyList<KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>>> targets)
    {
        string line = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));                                                       // read once already, so it is YAML
        if (yaml.Documents.FirstOrDefault()?.RootNode is not YamlMappingNode at) return Ended(text, line) + Block(path, targets, 0, line);

        Dictionary<long, Mark> braces = FlowEnds(text);

        // As far down the path as the file goes.
        int step = 0;
        while (step < path.Length && at.Children.FirstOrDefault(child => child.Key is YamlScalarNode key && string.Equals(key.Value, path[step], StringComparison.OrdinalIgnoreCase)) is { Key: YamlScalarNode key } child)
        {
            step++;
            if (child.Value is YamlMappingNode deeper)
            {
                if (deeper.Start.Index < key.End.Index) throw Cannot($"{string.Join(':', path[..step])} is shared with another place by an anchor");
                at = deeper;
                continue;
            }

            if (child.Value is not YamlScalarNode { Value: null or "" or "~" or "null", Style: ScalarStyle.Plain or ScalarStyle.Any }) throw Cannot($"{string.Join(':', path[..step])} is not a section");
            if (child.Value.End.Index > child.Value.Start.Index) throw Cannot($"{string.Join(':', path[..step])} is written as null");
            // A key with nothing after it: its section starts on the next line, one step in.
            return After(text, key.End.Line, Block(path[step..], targets, Column(key) + 2, line), line);
        }

        if (at.Style is MappingStyle.Flow)
        {
            int close = checked((int)braces[at.Start.Index].Index);                        // the closing brace itself
            int last = close;
            while (last > 0 && char.IsWhiteSpace(text[last - 1])) last--;                        // on the last entry's own line, before the space that closes it
            bool comma = at.Children.Count > 0 && text[last - 1] != ',';
            return $"{text[..last]}{(comma ? "," : string.Empty)} {Flow(path[step..], targets)}{(last == close ? " " : string.Empty)}{text[last..]}";
        }

        int indent = at.Children.Count > 0 ? Column((YamlScalarNode)at.Children[0].Key) : 0;
        return After(text, LastLine(at, braces), Block(path[step..], targets, indent, line), line);
    }

    private static int Column(YamlScalarNode key) => checked((int)key.Start.Column) - 1;

    // Where each section written in braces or brackets ends, by where it starts: the parser's events say, and the nodes made
    // from them keep only the start.
    private static Dictionary<long, Mark> FlowEnds(string text)
    {
        var ends = new Dictionary<long, Mark>();
        var open = new Stack<long>();
        var parser = new Parser(new StringReader(text));
        while (parser.MoveNext())
        {
            if (parser.Current is MappingStart or SequenceStart) open.Push(parser.Current.Start.Index);
            else if (parser.Current is MappingEnd or SequenceEnd) ends[open.Pop()] = parser.Current.End;
        }

        return ends;
    }

    // The last line a node is written on. A block's own end is where the next thing starts, past the blank lines and the
    // comments between, so it is its last child that says.
    private static long LastLine(YamlNode node, Dictionary<long, Mark> braces) => node switch
    {
        YamlMappingNode { Style: not MappingStyle.Flow, Children.Count: > 0 } map => map.Children[^1] is var (key, value) && value.Start.Index >= key.End.Index ? LastLine(value, braces) : LastLine(map.Children[^1].Key, braces),
        YamlSequenceNode { Style: not SequenceStyle.Flow, Children.Count: > 0 } list => Math.Max(list.Start.Line, LastLine(list.Children[^1], braces)),
        YamlMappingNode or YamlSequenceNode => braces[node.Start.Index].Line,
        YamlScalarNode { Style: ScalarStyle.Literal or ScalarStyle.Folded } => node.End.Column == 1 ? node.End.Line - 1 : node.End.Line,
        _ => node.End.Line,
    };

    private static string After(string text, long line, string block, string newLine)
    {
        int index = 0;
        for (long i = 0; i < line && index < text.Length; i++) index = text.AsSpan(index).IndexOf('\n') is >= 0 and int end ? index + end + 1 : text.Length;
        return Ended(text[..index], newLine) + block + text[index..];
    }

    private static string Ended(string text, string newLine) => text is "" or [.., '\n'] ? text : text + newLine;

    // The rest of the path, a key a line, and the targets beneath it, a target a line.
    private static string Block(string[] path, IReadOnlyList<KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>>> targets, int indent, string newLine)
    {
        var block = new StringBuilder();
        foreach (string key in path)
        {
            block.Append(' ', indent).Append(Plain(key)).Append(':').Append(newLine);
            indent += 2;
        }

        foreach ((string name, IReadOnlyList<KeyValuePair<string, string>> words) in targets)
            block.Append(' ', indent).Append(Plain(name)).Append(": { ").AppendJoin(", ", words.Select(word => $"{word.Key}: {Plain(word.Value)}")).Append(" }").Append(newLine);
        return block.ToString();
    }

    // Within braces everything is quoted, which is JSON, and so right in a .json file and in YAML's own braces.
    private static string Flow(string[] path, IReadOnlyList<KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>>> targets)
        => string.Concat(path.Select(key => $"{Quoted(key)}: {{ "))
            + string.Join(", ", targets.Select(target => $"{Quoted(target.Key)}: {{ {string.Join(", ", target.Value.Select(word => $"{Quoted(word.Key)}: {Quoted(word.Value)}"))} }}"))
            + string.Concat(path.Select(static _ => " }"));

    // Bare when nothing in it could be read as anything but itself; a JSON string otherwise, which YAML reads the same.
    private static string Plain(string value)
        => value.Length > 0 && char.IsAsciiLetterOrDigit(value[0]) && value.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_' or '.')
            && value.ToUpperInvariant() is not ("TRUE" or "FALSE" or "NULL")
            ? value
            : Quoted(value);

    private static string Quoted(string value) => $"\"{JsonEncodedText.Encode(value, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";
}
