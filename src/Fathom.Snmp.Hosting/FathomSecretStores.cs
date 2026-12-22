// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>The stores a process has open.</b> Each is a configuration of its own over the kind's provider, never merged into
/// Fathom's, so nothing in a vault can become a key of the configuration. One is opened the first time a secret in it is
/// asked for and shared by everything that declares the same store, so a reload that changes nothing about it asks the
/// vault nothing.
/// </summary>
internal sealed class FathomSecretStores(IEnumerable<FathomSecretStoreKind> kinds)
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

    /// <summary>Close every store but these: one no configuration declares any more holds no secret of it.</summary>
    /// <param name="declared">The stores in use.</param>
    public void Keep(IEnumerable<Opened> declared)
    {
        HashSet<Opened> kept = [.. declared];
        foreach ((string identity, Opened store) in _open)
            if (!kept.Contains(store)) _open.TryRemove(new(identity, store));
    }

    /// <summary>The stores whose last refresh did not give every secret, each with why; what they gave before is in use.</summary>
    public IEnumerable<(string Name, string Reason)> Stale
        => _open.Values.Where(store => store.Stale is not null).Select(store => (store.Name, store.Stale!));

    /// <summary>
    /// A provider's failure in one line. A cloud SDK's message goes on with the response, its headers among it, which is
    /// for the exception carried inside and not for a refusal, a log line or a health check.
    /// </summary>
    /// <param name="failed">What the provider threw.</param>
    public static string Said(Exception failed) => failed.Message.AsSpan().TrimStart().EnumerateLines() is var lines && lines.MoveNext() ? lines.Current.TrimEnd().ToString() : failed.GetType().Name;

    /// <summary>What is wrong with a value a store gave, or <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    // One step from the configuration to the secret: a store that answers with another reference, or a token, would have
    // its text used as the secret.
    public static string? Fault(string value)
        => value.Length == 0 ? "is empty"
            : FathomSecretReference.Is(value) || FathomSecretProtector.IsProtected(value) ? "is itself a reference or an encrypted value; store the secret"
            : null;

    /// <summary>
    /// One store, and what was read from it, sealed. The provider that read it is let go at once, so no plaintext stays
    /// behind and nothing of the kind's is held between two reads.
    /// </summary>
    internal sealed class Opened(string name, FathomSecretStoreKind kind, IReadOnlyDictionary<string, string> settings)
    {
        private readonly Lock _loading = new();
        private ImmutableDictionary<string, ProtectedSecret> _held = ImmutableDictionary.Create<string, ProtectedSecret>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Its name in the configuration.</summary>
        public string Name => name;

        /// <summary>Its kind.</summary>
        public string Kind => kind.Kind;

        /// <summary>Why the last refresh did not give every secret; <see langword="null"/> when it did.</summary>
        public string? Stale { get; set; }

        /// <summary>
        /// The secrets at these keys. Asks the store only for those not held yet: a secret that was missing is looked for
        /// again, and one that is held is not, so a configuration that changed elsewhere asks the vault nothing. A key is
        /// absent from the answer when the store has nothing there.
        /// </summary>
        /// <param name="keys">The keys.</param>
        /// <param name="faults">What is wrong with a value that was read and cannot be a secret, by its key.</param>
        public IReadOnlyDictionary<string, ProtectedSecret> Load(IReadOnlyCollection<string> keys, IDictionary<string, string> faults)
        {
            lock (_loading)
            {
                string[] missing = [.. keys.Where(key => !_held.ContainsKey(key))];
                if (missing.Length == 0) return _held;
                Dictionary<string, ProtectedSecret> read = Read(missing, faults);
                // Never over one held already: what changed is a refresh's to find, or a rotation would go unsaid.
                return _held = _held.AddRange(read);
            }
        }

        /// <summary>
        /// Read these again, and hold no others. A secret the store cannot give stays as it was last read, and
        /// <see cref="Stale"/> says why.
        /// </summary>
        /// <param name="keys">The keys the configuration refers to.</param>
        /// <returns>How many changed.</returns>
        public int Refresh(IReadOnlyCollection<string> keys)
        {
            var faults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ProtectedSecret> read = [];
            string? stale = null;
            // Whatever a provider throws when its vault does not answer is that provider's own; every kind is this store being stale.
            try { read = Read(keys, faults); }
            catch (Exception failed) when (failed is not OutOfMemoryException) { stale = Said(failed); }
            lock (_loading)
            {
                ImmutableDictionary<string, ProtectedSecret> held = _held.RemoveRange(_held.Keys.Except(keys, StringComparer.OrdinalIgnoreCase));
                int rotated = read.Count(pair => held.TryGetValue(pair.Key, out ProtectedSecret was) && was != pair.Value);
                _held = held.SetItems(read);
                Stale = stale ?? (keys.Where(key => !read.ContainsKey(key)).Order(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } lost
                    ? string.Join("; ", lost.Select(key => $"'{key.Replace(':', '/')}' {faults.GetValueOrDefault(key) ?? "is no longer there"}"))
                    : null);
                return rotated;
            }
        }

        private Dictionary<string, ProtectedSecret> Read(IReadOnlyCollection<string> keys, IDictionary<string, string> faults)
        {
            var builder = new ConfigurationBuilder();
            kind.Add(builder, new FathomSecretStore(name, settings, keys));
            using var root = new ConfigurationRoot([.. builder.Sources.Select(source => source.Build(builder))]);
            var read = new Dictionary<string, ProtectedSecret>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in keys)
            {
                // Without the line end an editor or a shell left after it: the file provider takes off this machine's own,
                // and a file written on Linux and mounted on Windows ends in the other.
                if (root[key]?.TrimEnd('\r', '\n') is not { } value) continue;
                if (Fault(value) is { } fault) faults[key] = fault;
                else read[key] = ProtectedSecret.FromString(value);
            }

            return read;
        }
    }
}
