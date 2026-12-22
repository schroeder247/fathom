// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The one place a secret in the configuration is read.</b> A <c>[Secret]</c> word is either the secret itself or an
/// <c>enc.v1.</c> token; everything that builds a target, a user, a policy or an agent from the graph reads the word
/// here, and gets the secret sealed in a <see cref="ProtectedSecret"/> or a refusal naming the key. The graph itself
/// keeps the token, so an export, a log and a read-back show what the operator wrote.
/// </summary>
/// <remarks>
/// A token is opened once: the password-to-key step is 600,000 rounds by design, and the walk over the graph runs on
/// every reload, every channel created by name and every read-back. What is kept is the sealed value, by its token.
/// </remarks>
internal sealed class FathomSecretReader
{
    private readonly Func<IFathomSecretProtector>? _protector;
    private readonly ConcurrentDictionary<string, ProtectedSecret> _opened = new(StringComparer.Ordinal);

    /// <summary>Read tokens with a protector, asked for when the first token is met: a passphrase may be a prompt, and a configuration without a token needs none.</summary>
    /// <param name="protector">Resolves the protector.</param>
    public FathomSecretReader(Func<IFathomSecretProtector> protector) => _protector = protector ?? throw new ArgumentNullException(nameof(protector));

    private FathomSecretReader() { }

    /// <summary>Reads plain words and refuses every token: a graph settled where no protector was composed.</summary>
    public static FathomSecretReader Plain { get; } = new(static () => UncomposedSecretProtector.Instance);

    /// <summary>
    /// Passes a token on unread. For checking a configuration's shape where no container exists yet, and so nothing
    /// that could open it: whatever is built from these values is discarded, never spoken with.
    /// </summary>
    public static FathomSecretReader Unopened { get; } = new();

    /// <summary>A reader over a protector a caller may not have; without one, a token is refused.</summary>
    /// <param name="protector">The protector, or <see langword="null"/>.</param>
    public static FathomSecretReader Over(IFathomSecretProtector? protector) => protector is null ? Plain : new(() => protector);

    /// <summary>The secret a word holds, sealed; <see langword="null"/> when the word was not said.</summary>
    /// <param name="word">The word as the configuration has it.</param>
    /// <param name="key">Where it is, for the refusal.</param>
    /// <exception cref="InvalidOperationException">It is a token, and what was composed cannot open it.</exception>
    public ProtectedSecret? Read(string? word, string key)
    {
        if (word is null) return null;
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

    /// <summary>Whether this reader passes one of these words on unread, so what is built from them cannot be judged yet.</summary>
    /// <param name="words">The words.</param>
    public bool Leaves(params ReadOnlySpan<string?> words)
    {
        if (_protector is not null) return false;
        foreach (string? word in words)
            if (FathomSecretProtector.IsProtected(word)) return true;
        return false;
    }

    /// <summary>The same words, each read: a map whose values are secrets, as text, for a part that compares them.</summary>
    /// <param name="words">The map.</param>
    /// <param name="key">Where the map is, for a refusal.</param>
    /// <exception cref="InvalidOperationException">One is a token, and what was composed cannot open it.</exception>
    public Dictionary<string, string> Read(IDictionary<string, string> words, string key)
        => words.ToDictionary(pair => pair.Key, pair => Read(pair.Value, $"{key}:{pair.Key}")?.Reveal() ?? string.Empty, StringComparer.Ordinal);
}
