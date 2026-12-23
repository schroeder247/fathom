// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>The configuration as a configuration source: a tree of dictionaries, lists and values, held live.</b> The
/// framework's storage is flat — every provider is a dictionary of <c>Section:Key</c> paths to strings, and a
/// JSON or YAML provider walks its parsed tree into those paths on <c>Load</c>. This is the same provider for
/// the tree a PowerShell hashtable is, a parsed file is, and <see cref="FathomConfiguration.ToDictionary"/>
/// gives: one walk, one flattening, the third sibling of the file providers. Unlike them it holds the tree
/// itself rather than a copy it parsed, so a write goes to the object the caller already has, and it
/// announces its own changes — a write followed by <c>Announce</c> raises the reload token every
/// <c>IOptionsMonitor</c> bound to the root is listening for.
/// </summary>
/// <param name="configuration">The tree; an empty one when <see langword="null"/>. Nested dictionaries are sections, lists are indexed, everything else is a value.</param>
public sealed class FathomConfigurationSource(IDictionary? configuration = null) : IConfigurationSource
{
    /// <summary>
    /// The tree, live: what the provider projects and what a write changes. Not public: it holds credentials as they were
    /// written, and a context's sources are reachable from every item a shell hands on, so a serializer would write them.
    /// </summary>
    internal IDictionary Tree { get; } = configuration ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new FathomConfigurationProvider(this);

    // Held while a change is made and heard out: a write to this layer, or a followed configuration taken beneath it. The
    // framework listens for the next change only when the last one's listeners have returned, so a write announced in
    // the middle of a reload would be read back only some time later.
    internal System.Threading.Lock Commit { get; } = new();
}

/// <summary>
/// The provider over a <see cref="FathomConfigurationSource"/>. The one member every real provider writes is
/// <c>Load</c>: project the source of truth into the flat map. A <c>Set</c> writes the tree and re-projects,
/// keeping the framework's contract that a set is silent until a reload is announced.
/// </summary>
internal sealed class FathomConfigurationProvider(FathomConfigurationSource source) : FathomIndexedProvider
{
    /// <summary>The tree this provider projects.</summary>
    internal IDictionary Tree => source.Tree;

    /// <summary>
    /// What the layer holds for a key removed over a live configuration beneath it: the base's value at that key is
    /// hidden, the way a list the layer owns hides the base's list, rather than shown through again.
    /// </summary>
    internal static readonly object Removed = new();

    /// <inheritdoc/>
    public override void Load() => Data = Project(source.Tree);

    /// <inheritdoc/>
    public override void Set(string key, string? value) => Write(key, value);

    /// <summary>
    /// Write a key of the tree — a value, or a whole section as a dictionary or list — and re-project. A
    /// <see langword="null"/> removes it. The path is the configuration path: <c>Scopes:dc-a:Interval</c>.
    /// </summary>
    /// <param name="key">The key, sections joined by <c>:</c>.</param>
    /// <param name="value">What to write.</param>
    public void Write(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        string[] segments = key.Split(ConfigurationPath.KeyDelimiter);
        object container = Descend(source.Tree, segments);
        string last = segments[^1];
        switch (container)
        {
            case IDictionary dictionary:
                if (value is null) dictionary.Remove(last);
                else dictionary[last] = value;
                break;
            case IList list:
                int index = int.Parse(last, NumberStyles.None, CultureInfo.InvariantCulture);
                if (value is null) { if (index < list.Count) list.RemoveAt(index); }
                else if (index < list.Count) list[index] = value;
                else if (index == list.Count) list.Add(value);
                else throw new ArgumentOutOfRangeException(nameof(key), $"'{key}' skips index {list.Count}");
                break;
        }

        Data = Project(source.Tree);
    }

    /// <summary>A copy of the tree as it stands, to restore from if a write is refused.</summary>
    public object? Snapshot() => Copy(source.Tree);

    /// <summary>Put the tree back as a snapshot had it, and re-project.</summary>
    /// <param name="snapshot">What <see cref="Snapshot"/> gave.</param>
    public void Restore(object? snapshot)
    {
        source.Tree.Clear();
        if (snapshot is IDictionary previous)
            foreach (DictionaryEntry entry in previous) source.Tree[entry.Key] = entry.Value;
        Data = Project(source.Tree);
    }

    /// <summary>Raise the reload token: the tree changed, and everything bound to the root re-binds.</summary>
    public void Announce() => OnReload();

    /// <summary>One change at a time to this layer, whichever context makes it: a host's own and one borrowed from it share the layer.</summary>
    public System.Threading.Lock Commit => source.Commit;

    // The container the last segment lives in, creating what is missing on the way: a list where the next
    // segment is an index, a dictionary otherwise.
    private static object Descend(IDictionary root, string[] segments)
    {
        object current = root;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            string segment = segments[i];
            bool nextIsIndex = int.TryParse(segments[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out _);
            switch (current)
            {
                case IDictionary dictionary:
                    if (dictionary[segment] is not (IDictionary or IList))
                        dictionary[segment] = nextIsIndex ? new List<object?>() : new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    current = dictionary[segment]!;
                    break;
                case IList list:
                    int index = int.Parse(segment, NumberStyles.None, CultureInfo.InvariantCulture);
                    if (index == list.Count) list.Add(nextIsIndex ? new List<object?>() : new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase));
                    current = list[index]!;
                    break;
                default:
                    throw new InvalidOperationException($"'{string.Join(':', segments[..i])}' is a value, not a section");
            }
        }

        return current;
    }

    /// <summary>The tree as the flat map: configuration keys are colon-delimited paths, a list contributes its index as a segment, exactly as the file providers key an array.</summary>
    internal static Dictionary<string, string?> Project(IDictionary configuration)
    {
        var flat = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in configuration)
            Flatten(Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty, entry.Value, flat);
        return flat;
    }

    private static void Flatten(string path, object? value, Dictionary<string, string?> flat)
    {
        switch (value)
        {
            case null:
                break;
            case var removed when ReferenceEquals(removed, Removed):
                break;
            case string text:
                flat[path] = text;
                break;
            case IDictionary nested:
                foreach (DictionaryEntry entry in nested)
                    Flatten(ConfigurationPath.Combine(path, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty), entry.Value, flat);
                break;
            case IEnumerable items:
                int index = 0;
                foreach (object? item in items) Flatten(ConfigurationPath.Combine(path, (index++).ToString(CultureInfo.InvariantCulture)), item, flat);
                break;
            case TimeSpan span:
                flat[path] = span.ToString("c", CultureInfo.InvariantCulture);
                break;
            case IFormattable formattable:
                flat[path] = formattable.ToString(null, CultureInfo.InvariantCulture);
                break;
            default:
                flat[path] = value.ToString();
                break;
        }
    }

    private static object? Copy(object? value) => value switch
    {
        string text => text,
        IDictionary dictionary => Copied(dictionary),
        IEnumerable items => items.Cast<object?>().Select(Copy).ToList(),
        _ => value,
    };

    private static Dictionary<string, object?> Copied(IDictionary dictionary)
    {
        var copy = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in dictionary)
            copy[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = Copy(entry.Value);
        return copy;
    }
}

/// <summary>
/// <b>A live configuration beneath a context's writable layer, layered by name — and only ever its last good self.</b>
/// The framework layers configuration key by key, which is right for a map — a watch written in place is added
/// beside the file's — and wrong for a list, whose keys are its indices: a user written over a file's two users
/// became the file's first user renamed, its keys and all. So the layer that writes a list owns the whole list,
/// and this base hides its own items at that key.
/// </summary>
/// <remarks>
/// <para>
/// It follows the configuration's reload token, as the framework's <see cref="ChainedConfigurationProvider"/> would,
/// but takes a change only when the configuration would then validate (M8). A saved file that does not — a bad value,
/// a key the graph does not have — leaves the last good configuration live and is reported through
/// <see cref="FathomLayeredProvider.Refused"/>; one that goes empty — its file deleted, unreadable, or without a <c>Fathom</c> root —
/// is a lost configuration, not an order to drop every target, and is refused the same way. The next good save is
/// taken. The snapshot it serves is a plain <see cref="ConfigurationProvider"/>'s data, so reading it is the
/// framework's own key lookup.
/// </para>
/// <para>
/// The one thing it adds is the question the framework has no word for: "does the layer above own this list?",
/// asked of the writable tree on every read, so it follows every write.
/// </para>
/// </remarks>
/// <param name="configuration">The live configuration: a followed file's section, another context.</param>
/// <param name="over">The writable layer above it.</param>
/// <param name="origin">
/// The root the configuration is a section of, when it is one: its file layers are what "went empty" asks about, since the
/// layers over them -- environment variables, a credentials directory -- still speak when the file is gone.
/// </param>
internal sealed class FathomLayeredSource(IConfiguration configuration, FathomConfigurationSource over, IConfigurationRoot? origin = null) : IConfigurationSource
{
    /// <inheritdoc/>
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new FathomLayeredProvider(configuration, over, origin);
}

/// <summary>The provider over a <see cref="FathomLayeredSource"/>: the configuration's last good snapshot, less the lists the writable layer owns.</summary>
internal sealed class FathomLayeredProvider : IConfigurationProvider, IDisposable
{
    private readonly IConfiguration? _configuration;
    private readonly FathomConfigurationSource _over;
    private readonly Snapshot _good = new();
    private readonly ConfigurationRoot _view;
    private readonly IDisposable? _following;
    private ConfigurationReloadToken _reload = new();
    private readonly FileConfigurationProvider[] _files = [];

    public FathomLayeredProvider(IConfiguration configuration, FathomConfigurationSource over, IConfigurationRoot? origin = null)
        : this(Flat(configuration), over)
    {
        _configuration = configuration;
        _files = [.. origin?.Providers.OfType<FileConfigurationProvider>() ?? []];
        _following = Microsoft.Extensions.Primitives.ChangeToken.OnChange(configuration.GetReloadToken, Follow);
    }

    // A fixed snapshot, followed by nothing: the configuration as a change would leave it, put to the validator.
    private FathomLayeredProvider(Dictionary<string, string?> snapshot, FathomConfigurationSource over)
    {
        _over = over;
        _good.Take(snapshot);
        _view = new ConfigurationRoot([_good]);
    }

    /// <summary>Why the configuration's latest change was not taken; <see langword="null"/> while the live configuration is the source's own.</summary>
    public Exception? Refused { get; private set; }

    /// <summary>Told when a change is refused, and when a good one is taken after a refusal (with <see langword="null"/>).</summary>
    public Action<Exception?>? Reported { get; set; }

    /// <summary>The sections parts beyond the core claim in the context this layer is under: left to them when a change is checked.</summary>
    public IReadOnlyCollection<string> Claimed { get; set; } = [];

    /// <summary>What opens an encrypted secret in the context this layer is under: a change holding one it cannot open is refused.</summary>
    public FathomSecretReader? Secrets { get; set; }

    /// <summary>What refuses a configuration the tree could not follow, in the context this layer is under.</summary>
    public Action<FathomConfiguration>? Composes { get; set; }

    /// <inheritdoc/>
    public bool TryGet(string key, out string? value)
    {
        if (Owned(key))
        {
            value = null;
            return false;
        }

        return _good.TryGet(key, out value);
    }

    /// <inheritdoc/>
    public void Set(string key, string? value)
    {
        _good.Set(key, value);
        if (_configuration is not null) _configuration[key] = value;
    }

    /// <inheritdoc/>
    public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => _reload;

    /// <inheritdoc/>
    public void Load()
    {
        // The snapshot was taken when the provider was built, and every change since is a Follow.
    }

    /// <inheritdoc/>
    public IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
    {
        List<string> keys = [.. _good.GetChildKeys([], parentPath).Where(key => !Owned(parentPath is null ? key : ConfigurationPath.Combine(parentPath, key)))];
        keys.AddRange(earlierKeys);
        keys.Sort(ConfigurationKeyComparer.Instance);
        return keys;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _following?.Dispose();
        _view.Dispose();
    }

    // The configuration changed: take it if it would validate as the context would then stand, keep the last good
    // one and say why if not.
    private void Follow()
    {
        // The change token calls back under the span of whoever built the configuration; a change is a trace of its own.
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();
        using Activity? activity = FathomHostingTelemetry.Source.StartActivity(FathomTelemetryNames.SpanConfigurationReload);
        long started = TimeProvider.System.GetTimestamp();
        Exception? refused;
        lock (_over.Commit) refused = Take();
        TimeSpan took = TimeProvider.System.GetElapsedTime(started);
        if (refused is null)
        {
            FathomHostingTelemetry.ReloadDuration.Record(took.TotalSeconds);
            return;
        }

        FathomHostingTelemetry.ReloadDuration.Record(took.TotalSeconds, new KeyValuePair<string, object?>(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(refused)));
        activity.Fail(refused);
    }

    private Exception? Take()
    {
        Dictionary<string, string?> candidate = Flat(_configuration!);
        bool emptied = !candidate.Values.Any(value => value is not null) || FilesEmptied();
        Exception? fault = emptied && _good.HasValues
            ? Unparsed() is { } unparsed
                ? new InvalidOperationException(
                    $"{unparsed}; the last good configuration stays live until the file parses again")
                : new InvalidOperationException(
                    "the followed configuration is now empty -- its file deleted, unreadable, or without a Fathom root; "
                    + "the last good configuration stays live until a configuration is saved there again")
            : Validate(candidate);

        if (fault is not null)
        {
            Refused = fault;
            Reported?.Invoke(fault);
            return fault;
        }

        bool recovered = Refused is not null;
        Refused = null;
        _good.Take(candidate);
        if (recovered) Reported?.Invoke(null);
        Interlocked.Exchange(ref _reload, new ConfigurationReloadToken()).OnReload();
        return null;
    }

    // Whether every file the configuration is followed from now holds nothing under Fathom -- deleted, emptied, or without
    // the root -- whatever the layers over it still say: one environment variable is not a configuration the file meant.
    private bool FilesEmptied()
        => _files.Length > 0 && _files.All(file => !file.GetChildKeys([], FathomConfiguration.Section).Any());

    // A followed file saved so that it does not parse reloads to nothing, and the framework keeps why to itself; read it
    // again, with a provider of its own, for the parser's reason and where (beta PS-005: it was said to be "now empty").
    internal string? Unparsed()
    {
        foreach (FileConfigurationProvider file in _files)
        {
            if (file.Source is not { FileProvider: { } files, Path: { } path, Optional: false } source
                || files.GetFileInfo(path) is not { Exists: true, PhysicalPath: var physical } info) continue;
            try
            {
                using var probe = (FileConfigurationProvider)source.Build(new ConfigurationBuilder());
                using Stream text = info.CreateReadStream();
                probe.Load(text);
            }
            catch (Exception unread) when (unread is FormatException or InvalidDataException or InvalidOperationException or IOException
                or System.Text.Json.JsonException)
            {
                var said = new List<string>();
                for (Exception? layer = unread; layer is not null; layer = layer.InnerException)
                    if (layer.Message.TrimEnd('.') is { Length: > 0 } message && !said.Exists(earlier => earlier.Contains(message, StringComparison.Ordinal))) said.Add(message);
                return $"'{physical ?? path}' does not parse: {string.Join(": ", said)}";
            }
        }

        return null;
    }

    private Exception? Validate(Dictionary<string, string?> candidate)
    {
        using var probe = new FathomLayeredProvider(candidate, _over);
        using var root = new ConfigurationRoot([probe, new FathomConfigurationProvider(_over)]);
        try
        {
            FathomConfiguration bound = FathomConfiguration.Bind(root, Claimed, Secrets);
            Composes?.Invoke(bound);
            return null;
        }
        catch (Exception failure) when (failure is InvalidOperationException or FormatException or ArgumentException)
        {
            return failure;
        }
    }

    /// <summary>
    /// Before a key is written into one item of a list this configuration holds, hand the writable layer that list as
    /// it stands — so the layer owns it whole and the write changes one key of one item, no item lost and none
    /// mixed with another.
    /// </summary>
    /// <param name="key">The key about to be written.</param>
    /// <param name="writable">The writable layer.</param>
    public void Adopt(string key, FathomConfigurationProvider writable)
    {
        string[] segments = key.Split(ConfigurationPath.KeyDelimiter);
        object? node = _over.Tree;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (node is IList) return;                                                  // already the layer's list
            node = node is IDictionary dictionary ? Entry(dictionary, segments[i]) : null;
            if (!int.TryParse(segments[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;

            // segments[..(i + 1)] is a list, and the first one on the path: the layer adopts it unless it has it.
            if (node is IList) return;
            string path = string.Join(ConfigurationPath.KeyDelimiter, segments[..(i + 1)]);
            List<object?> items = [.. _view.GetSection(path).GetChildren().Select(Tree)];
            if (items.Count > 0) writable.Write(path, items);
            return;
        }
    }

    // What this configuration said beneath each key as the layer above first wrote it: what the write was made over.
    private readonly Dictionary<string, Dictionary<string, string?>> _written = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Before a key is written over this configuration, keep what it says there, so <see cref="Conflicts"/> can tell whether
    /// it has said something else since. A key into a list is the list: the layer owns it whole (<see cref="Adopt"/>).
    /// </summary>
    /// <param name="key">The key about to be written.</param>
    /// <returns>The key kept, or <see langword="null"/> when it already was: what <see cref="Forget(string)"/> takes back if the write is refused.</returns>
    public string? Remember(string key)
    {
        string[] segments = key.Split(ConfigurationPath.KeyDelimiter);
        int item = Array.FindIndex(segments, 1, segment => int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out _));
        string path = item < 0 ? key : string.Join(ConfigurationPath.KeyDelimiter, segments[..item]);
        return _written.TryAdd(path, Beneath(path)) ? path : null;
    }

    /// <summary>Forget one key a refused write remembered.</summary>
    /// <param name="path">What <see cref="Remember"/> gave.</param>
    public void Forget(string path) => _written.Remove(path);

    /// <summary>Forget every key: the layer above holds nothing written over this configuration any more.</summary>
    public void Forget() => _written.Clear();

    /// <summary>
    /// The keys the layer above holds that this configuration has changed too since they were written, each side saying
    /// something else: what writing the layered whole back would undo.
    /// </summary>
    /// <param name="writable">The writable layer.</param>
    public IReadOnlyList<string> Conflicts(FathomConfigurationProvider writable)
        => [.. _written
            .SelectMany(entry =>
            {
                Dictionary<string, string?> now = Beneath(entry.Key);
                return entry.Value.Keys.Union(now.Keys, StringComparer.OrdinalIgnoreCase)
                    .Where(key => !string.Equals(entry.Value.GetValueOrDefault(key), now.GetValueOrDefault(key), StringComparison.Ordinal))
                    .Where(key => writable.TryGet(key, out string? over) ? !string.Equals(over, now.GetValueOrDefault(key), StringComparison.Ordinal) : now.ContainsKey(key) && Owned(key));
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(ConfigurationKeyComparer.Instance)];

    // Every value this configuration has at a key and beneath it.
    private Dictionary<string, string?> Beneath(string path)
        => new(_view.GetSection(path).AsEnumerable().Where(pair => pair.Value is not null), StringComparer.OrdinalIgnoreCase);

    // The configuration as flat keys relative to it, the shape every provider stores.
    private static Dictionary<string, string?> Flat(IConfiguration configuration)
        => new(configuration.AsEnumerable(makePathsRelative: true), StringComparer.OrdinalIgnoreCase);

    // Whether the writable layer holds a list at this key or above it.
    private bool Owned(string key)
    {
        object? node = _over.Tree;
        foreach (string segment in key.Split(ConfigurationPath.KeyDelimiter))
        {
            if (node is not IDictionary dictionary) return false;
            node = Entry(dictionary, segment);
            if (node is IList || ReferenceEquals(node, FathomConfigurationProvider.Removed)) return true;
            if (node is null) return false;
        }

        return false;
    }

    // A configuration key is case-insensitive; a caller's dictionary may not be.
    private static object? Entry(IDictionary dictionary, string key)
    {
        if (dictionary.Contains(key)) return dictionary[key];
        foreach (DictionaryEntry entry in dictionary)
            if (string.Equals(Convert.ToString(entry.Key, CultureInfo.InvariantCulture), key, StringComparison.OrdinalIgnoreCase)) return entry.Value;
        return null;
    }

    // A section as the tree the writable layer holds: a value, or its children by key (a list's are its indices, which project the same).
    private static object? Tree(IConfigurationSection section)
    {
        List<IConfigurationSection> children = [.. section.GetChildren()];
        if (children.Count == 0) return section.Value;
        var tree = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (IConfigurationSection child in children) tree[child.Key] = Tree(child);
        return tree;
    }

    // The last good configuration's keys: the framework's own provider storage and lookup, replaced whole on a good change.
    private sealed class Snapshot : FathomIndexedProvider
    {
        public bool HasValues => Data.Values.Any(value => value is not null);

        public void Take(Dictionary<string, string?> data) => Data = data;
    }
}
