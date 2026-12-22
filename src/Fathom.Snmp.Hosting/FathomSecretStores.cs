// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>The stores a process has open.</b> Each is a configuration of its own over the kind's provider, never merged into
/// Fathom's, so nothing in a vault can become a key of the configuration. One is opened the first time a secret in it is
/// asked for and shared by everything that declares the same store, so a reload that changes nothing about it asks the
/// vault nothing.
/// </summary>
internal sealed class FathomSecretStores(IEnumerable<FathomSecretStoreKind> kinds) : IDisposable
{
    // The last registration of a kind is the one used, as the container's own rule is.
    private readonly FrozenDictionary<string, FathomSecretStoreKind> _kinds = FathomSecretStoreKind.BuiltIn.Concat(kinds)
        .GroupBy(kind => kind.Kind, StringComparer.OrdinalIgnoreCase)
        .ToFrozenDictionary(same => same.Key, same => same.Last(), StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, Opened> _open = new(StringComparer.Ordinal);

    /// <summary>The kinds a configuration may name.</summary>
    public IEnumerable<string> Kinds => _kinds.Keys.Order(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a kind is registered.</summary>
    /// <param name="kind">The alias.</param>
    public bool Has(string kind) => _kinds.ContainsKey(kind);

    /// <summary>The store a declaration means, opened when first asked for something.</summary>
    /// <param name="name">Its name in the configuration.</param>
    /// <param name="options">Its declaration.</param>
    /// <exception cref="InvalidOperationException">Its kind is not registered.</exception>
    public Opened Of(string name, FathomSecretStoreOptions options)
    {
        if (!_kinds.TryGetValue(options.Kind, out FathomSecretStoreKind? kind))
            throw new InvalidOperationException($"'{options.Kind}' is not a registered secret store kind; the kinds here are {string.Join(", ", Kinds)} (AddFathomSecretStore)");
        // The declaration is the identity: a store that moves to another vault is another store, whatever it is called.
        string declared = string.Join('\n', options.Settings.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}").Prepend(kind.Kind).Prepend(name));
        return _open.GetOrAdd(declared, _ => new Opened(name, kind, options.Settings.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (Opened store in _open.Values) store.Dispose();
        _open.Clear();
    }

    /// <summary>One store, and what was read from it.</summary>
    internal sealed class Opened(string name, FathomSecretStoreKind kind, IReadOnlyDictionary<string, string> settings) : IDisposable
    {
        private readonly Lock _loading = new();
        private ImmutableHashSet<string> _keys = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);
        private ConfigurationRoot? _root;

        /// <summary>The secret at a key, or <see langword="null"/> when what was read holds none there.</summary>
        /// <remarks>
        /// Without the line end an editor or a shell left after it: the file provider takes off this machine's own, and a
        /// file written on Linux and mounted on Windows ends in the other, which would be sent as part of the passphrase.
        /// </remarks>
        /// <param name="key">The key.</param>
        public string? this[string key] => Volatile.Read(ref _root)?[key]?.TrimEnd('\r', '\n');

        /// <summary>
        /// Have these keys read, together with every one read before. Asks the store only when one of them is not held yet:
        /// a secret that was missing is looked for again, and one that is held is not.
        /// </summary>
        /// <param name="keys">The keys.</param>
        public void Load(IReadOnlyCollection<string> keys)
        {
            lock (_loading)
            {
                if (_root is { } held && keys.All(key => held[key] is not null)) return;
                ImmutableHashSet<string> wanted = _keys.Union(keys);
                var builder = new ConfigurationBuilder();
                kind.Add(builder, new FathomSecretStore(name, settings, wanted));
                var read = new ConfigurationRoot([.. builder.Sources.Select(source => source.Build(builder))]);
                // Only what it holds is asked for again: a name mistyped once is not carried for as long as the process runs.
                _keys = wanted.Except(wanted.Where(key => read[key] is null));
                Interlocked.Exchange(ref _root, read)?.Dispose();
            }
        }

        /// <inheritdoc/>
        public void Dispose() => Interlocked.Exchange(ref _root, null)?.Dispose();
    }
}
