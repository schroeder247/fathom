// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Fathom.Snmp;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Fathom;

/// <summary>
/// <b>The one place a secret in the configuration is read.</b> A <c>[Secret]</c> word is the secret itself, an
/// <c>enc.v1.</c> token, or a reference to a store (<c>secret://ops/core-routers/auth</c>); everything that builds a
/// target, a user, a policy or an agent from the graph reads the word here, and gets the secret sealed in a
/// <see cref="ProtectedSecret"/> or a refusal naming the key. The graph itself keeps the word, so an export, a log and a
/// read-back show what the operator wrote.
/// </summary>
/// <remarks>
/// A token is opened once: the password-to-key step is 600,000 rounds by design, and the walk over the graph runs on
/// every reload, every channel created by name and every read-back. What is kept is the sealed value, by its token. A
/// reference is read from a store its own configuration declares, so a reader is taken <see cref="For">for one</see>.
/// </remarks>
internal sealed class FathomSecretReader
{
    private readonly Func<IFathomSecretProtector>? _protector;
    private readonly FathomSecretStores? _stores;
    private readonly ConcurrentDictionary<string, ProtectedSecret> _opened;
    private readonly FathomConfiguration? _configuration;
    // What this reader has asked of each store: a store that cannot be reached is asked once for a configuration, not
    // once for every secret in it.
    private readonly Dictionary<string, Asked> _asked = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Asked(FathomSecretStores.Opened store)
    {
        public FathomSecretStores.Opened Store { get; } = store;
        public HashSet<string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Faults { get; } = new(StringComparer.OrdinalIgnoreCase);
        // What it gave, kept here: a refresh meanwhile changes the store and not the secrets of one configuration being made.
        public Dictionary<string, ProtectedSecret> Read { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Exception? Failed { get; set; }
    }

    /// <summary>Read tokens with a protector, asked for when the first token is met (a passphrase may be a prompt, and a configuration without a token needs none), and references from the stores.</summary>
    /// <param name="protector">Resolves the protector.</param>
    /// <param name="stores">The stores the process has open.</param>
    public FathomSecretReader(Func<IFathomSecretProtector> protector, FathomSecretStores stores)
        : this(protector ?? throw new ArgumentNullException(nameof(protector)), stores ?? throw new ArgumentNullException(nameof(stores)), new(StringComparer.Ordinal), null) { }

    private FathomSecretReader(Func<IFathomSecretProtector>? protector, FathomSecretStores? stores, ConcurrentDictionary<string, ProtectedSecret> opened, FathomConfiguration? configuration)
        => (_protector, _stores, _opened, _configuration) = (protector, stores, opened, configuration);

    // One set of stores for every reader made without a container: the built-in kinds, whose stores hold no connection.
    private static FathomSecretStores Shared { get; } = new([]);

    /// <summary>Refuses every token, and reads references from the built-in kinds: a graph settled where nothing was composed.</summary>
    public static FathomSecretReader Plain { get; } = new(static () => UncomposedSecretProtector.Instance, Shared);

    /// <summary>
    /// Passes a token or a well-formed reference on unread. For checking a configuration's shape where no container
    /// exists yet, and so nothing that could open it: whatever is built from these values is discarded, never spoken with.
    /// </summary>
    public static FathomSecretReader Unopened { get; } = new(null, null, new(StringComparer.Ordinal), null);

    /// <summary>A reader over a protector a caller may not have; without one, a token is refused.</summary>
    /// <param name="protector">The protector, or <see langword="null"/>.</param>
    public static FathomSecretReader Over(IFathomSecretProtector? protector) => protector is null ? Plain : new(() => protector, Shared);

    /// <summary>This reader, for one configuration: its references are read from the stores it declares.</summary>
    /// <param name="configuration">The configuration.</param>
    public FathomSecretReader For(FathomConfiguration configuration) => new(_protector, _stores, _opened, configuration);

    /// <summary>What is wrong with a declared store before anything is asked of it; <see langword="null"/> when nothing is.</summary>
    /// <param name="options">The store.</param>
    public string? Fault(FathomSecretStoreOptions options)
        => string.IsNullOrWhiteSpace(options.Kind) || _stores is null || _stores.Has(options.Kind)
            ? null
            : $"'{options.Kind}' is not a registered secret store kind; the kinds here are {string.Join(", ", _stores.Kinds)} (AddFathomSecretStore)";

    /// <summary>
    /// Ask each store for everything a configuration refers to in it, in one go, before the words are read one by one: a
    /// vault is then reached once for a configuration, however many secrets it names. What fails is said where each word is read.
    /// </summary>
    /// <param name="words">The configuration's secret words.</param>
    public void Gather(IEnumerable<string?> words)
    {
        if (_stores is null) return;
        var wanted = new List<FathomSecretReference>();
        foreach (string? word in words.Where(FathomSecretReference.Is))
        {
            try { wanted.Add(FathomSecretReference.Parse(word!)); }
            catch (InvalidOperationException) { }                                            // said, with its key, when it is read
        }

        foreach (IGrouping<string, FathomSecretReference> store in wanted.GroupBy(reference => reference.Store, StringComparer.OrdinalIgnoreCase))
        {
            try { Ask(store.Key, Declared(store.First()), [.. store.Select(reference => reference.Key)]); }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>The secret a word holds, sealed; <see langword="null"/> when the word was not said.</summary>
    /// <param name="word">The word as the configuration has it.</param>
    /// <param name="key">Where it is, for the refusal.</param>
    /// <exception cref="InvalidOperationException">It is a token or a reference, and what was composed cannot read it.</exception>
    public ProtectedSecret? Read(string? word, string key)
    {
        if (word is null) return null;
        if (FathomSecretReference.Is(word)) return Fetch(word, key);
        if (_protector is null || !FathomSecretProtector.IsProtected(word)) return ProtectedSecret.FromString(word);
        if (_opened.TryGetValue(word, out ProtectedSecret opened)) return opened;
        try
        {
            return _opened.GetOrAdd(word, ProtectedSecret.FromString(FathomSecretProtector.Open(_protector(), word)));
        }
        catch (Exception unread) when (unread is CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidOperationException($"{key} is an encrypted secret (enc.v1.) that cannot be read: {unread.Message}", unread);
        }
    }

    private ProtectedSecret Fetch(string word, string key)
    {
        try
        {
            FathomSecretReference reference = FathomSecretReference.Parse(word);
            FathomSecretStoreOptions options = Declared(reference);
            if (_stores is null) return ProtectedSecret.FromString(word);

            Asked asked = Ask(reference.Store, options, [reference.Key]);
            if (asked.Read.TryGetValue(reference.Key, out ProtectedSecret secret)) return secret;
            if (asked.Failed is { } failed)
                throw new InvalidOperationException($"the store '{reference.Store}' ({options.Kind}) cannot be read: {FathomSecretStores.Said(failed)}", failed);
            throw new InvalidOperationException(asked.Faults.TryGetValue(reference.Key, out string? fault)
                ? $"the secret '{reference.Path}' in the store '{reference.Store}' ({options.Kind}) {fault}"
                : $"the store '{reference.Store}' ({options.Kind}) has no secret '{reference.Path}'");
        }
        catch (InvalidOperationException unread)
        {
            throw new InvalidOperationException($"{key} refers to a secret that cannot be read: {unread.Message}", unread);
        }
    }

    // The declaration a reference reads from: declared, and allowed to hand out what is asked of it.
    private FathomSecretStoreOptions Declared(FathomSecretReference reference)
    {
        IDictionary<string, FathomSecretStoreOptions>? declared = _configuration?.Secrets;
        if (declared is null || !declared.TryGetValue(reference.Store, out FathomSecretStoreOptions? options))
            throw new InvalidOperationException(
                $"'{reference}' names the store '{reference.Store}', which Fathom:Secrets does not declare ({(declared is { Count: > 0 } ? $"it declares {string.Join(", ", declared.Keys)}" : "it declares none")})");
        if (options.Allow.Count > 0)
        {
            var allowed = new Matcher(StringComparison.OrdinalIgnoreCase);
            allowed.AddIncludePatterns(options.Allow);
            if (!allowed.Match(reference.Path).HasMatches)
                throw new InvalidOperationException($"'{reference}' is not among what Fathom:Secrets:{reference.Store}:Allow lets this configuration read ({string.Join(", ", options.Allow)})");
        }

        return options;
    }

    private Asked Ask(string name, FathomSecretStoreOptions options, IReadOnlyCollection<string> keys)
    {
        if (!_asked.TryGetValue(name, out Asked? asked)) _asked[name] = asked = new Asked(_stores!.Of(name, options));
        string[] unasked = [.. keys.Where(asked.Keys.Add)];
        if (unasked.Length == 0 || asked.Failed is not null) return asked;
        // Whatever a provider throws when its vault does not answer is that provider's own, so every kind of failure is
        // caught here, once, and becomes a fault of the configuration with the provider's words.
        try
        {
            IReadOnlyDictionary<string, ProtectedSecret> held = asked.Store.Load(unasked, asked.Faults);
            foreach (string key in unasked)
                if (held.TryGetValue(key, out ProtectedSecret secret)) asked.Read[key] = secret;
        }
        catch (Exception failed) when (failed is not OutOfMemoryException) { asked.Failed = failed; }
        return asked;
    }

    /// <summary>Whether this reader passes one of these words on unread, so what is built from them cannot be judged yet.</summary>
    /// <param name="words">The words.</param>
    public bool Leaves(params ReadOnlySpan<string?> words)
    {
        if (_protector is not null) return false;
        foreach (string? word in words)
            if (FathomSecretProtector.IsProtected(word) || FathomSecretReference.Is(word)) return true;
        return false;
    }

    /// <summary>The same words, each read: a map whose values are secrets, as text, for a part that compares them.</summary>
    /// <param name="words">The map.</param>
    /// <param name="key">Where the map is, for a refusal.</param>
    /// <exception cref="InvalidOperationException">One is a token or a reference, and what was composed cannot read it.</exception>
    public Dictionary<string, string> Read(IDictionary<string, string> words, string key)
        => words.ToDictionary(pair => pair.Key, pair => Read(pair.Value, $"{key}:{pair.Key}")?.Reveal() ?? string.Empty, StringComparer.Ordinal);
}
