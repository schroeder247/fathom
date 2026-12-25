// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;

namespace Fathom;

/// <summary>
/// <b>An operating system's store of secrets, open to be written</b>: what <c>fathom secret</c> and
/// <c>Set-FathomSecret</c> stand on, and what a program that provisions its own machine calls. A config only reads:
/// it names the store under <c>Secrets</c> and refers to what is in it.
/// </summary>
/// <remarks>
/// <para>A secret is known by its path in the store, <c>core-routers/auth</c>, and is one line of text.</para>
/// <para>
/// <b>Whom each keeps a secret from.</b> All three keep it from other users of the machine and from whoever has the disk.
/// None keeps it from every program the same user runs: DPAPI and the Secret Service give a secret to any of them, and
/// the Keychain asks the user before it gives one to a program that did not save it.
/// </para>
/// </remarks>
public abstract class FathomSecretVault
{
    /// <summary>What a store calls its secrets when its settings do not say.</summary>
    internal const string DefaultService = "fathom-snmp";

    // Text that is not Unicode is refused, not replaced: a passphrase with a replacement character in it is another one.
    private protected static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Only this package's stores derive from it.</summary>
    private protected FathomSecretVault()
    {
    }

    /// <summary>Its kind, as a config says it.</summary>
    public abstract string Kind { get; }

    // Whether Core/auth is core/auth is the store's to say: a list that said a secret is saved under a name the store does not
    // find it by would be wrong about the one thing it is read for.
    private protected virtual StringComparer Same => StringComparer.Ordinal;

    /// <summary>Open a store of a kind, with the settings a config would give it.</summary>
    /// <param name="kind">One of <see cref="FathomSystemSecrets.Kinds"/>, most often <see cref="FathomSystemSecrets.Kind"/>.</param>
    /// <param name="settings">Its settings; what it uses by itself when none are given.</param>
    /// <exception cref="PlatformNotSupportedException">The kind is another operating system's.</exception>
    /// <exception cref="InvalidOperationException">There is no such kind, or a setting is not one of its own.</exception>
    public static FathomSecretVault Open(string kind, IReadOnlyDictionary<string, string>? settings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        IReadOnlyDictionary<string, string> said = settings ?? new Dictionary<string, string>();
        if (!FathomSystemSecrets.Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"'{kind}' is not a store of the operating system's; those are {string.Join(", ", FathomSystemSecrets.Kinds)}, and any other is written with its own tool");
        if (OperatingSystem.IsWindows() && Is(FathomSystemSecrets.Dpapi)) return DpapiVault.Open(Known(said, "Path", "Scope"));
        if (OperatingSystem.IsMacOS() && Is(FathomSystemSecrets.Keychain)) return KeychainVault.Open(Known(said, "Service", "Keychain"));
        if (OperatingSystem.IsLinux() && Is(FathomSystemSecrets.SecretService)) return SecretServiceVault.Open(Known(said, "Service"));
        throw new PlatformNotSupportedException($"'{kind}' is {(Is(FathomSystemSecrets.Dpapi) ? "Windows's" : Is(FathomSystemSecrets.Keychain) ? "macOS's" : "Linux's")}, and this machine does not run it; its own is '{FathomSystemSecrets.Kind}'");

        bool Is(string one) => string.Equals(kind, one, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Open a store a config declares.</summary>
    /// <param name="config">The config.</param>
    /// <param name="store">The store's name under <c>Secrets</c>.</param>
    /// <exception cref="InvalidOperationException">The config declares no such store, or it is not the operating system's.</exception>
    public static FathomSecretVault Open(FathomConfig config, string store)
    {
        ArgumentNullException.ThrowIfNull(config);
        FathomSecretStoreOptions declared = Declared(config, store);
        return Open(declared.Kind, new Dictionary<string, string>(declared.Settings, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Open the store a reference names, for the secret it names.</summary>
    /// <param name="config">The config that declares the store.</param>
    /// <param name="reference">The reference.</param>
    /// <exception cref="InvalidOperationException">As <see cref="Open(FathomConfig, string)"/>, or the store's <c>Allow</c> does not let the config read that secret, so saving it would be for nothing.</exception>
    public static FathomSecretVault Open(FathomConfig config, FathomSecretReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        Named(reference.Path);                                                            // now, before a caller asks anyone for the secret
        FathomSecretVault vault = Open(config, reference.Store);
        return Declared(config, reference.Store).Allows(reference.Path)
            ? vault
            : throw new InvalidOperationException($"'{reference}' is not among what Fathom:Secrets:{reference.Store}:Allow lets this config read ({string.Join(", ", Declared(config, reference.Store).Allow)})");
    }

    /// <summary>
    /// <b>The secrets a config is about</b>: those saved in the operating system's stores it declares, and those it refers
    /// to that are not saved. What each is, never its value; no secret is read.
    /// </summary>
    /// <param name="config">The config.</param>
    /// <param name="store">One store, or every one the config declares that is the operating system's.</param>
    public static IReadOnlyList<FathomSecretEntry> List(FathomConfig config, string? store = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ILookup<string, string> used = Referred(config).ToLookup(static reference => reference.Store, static reference => reference.Path, StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> stores = store is not null ? [store]
            : config.Secrets.Where(static declared => FathomSystemSecrets.Kinds.Contains(declared.Value.Kind, StringComparer.OrdinalIgnoreCase)).Select(static declared => declared.Key);
        var entries = new List<FathomSecretEntry>();
        foreach (string name in stores)
        {
            FathomSecretVault vault = Open(config, name);
            var saved = vault.Names().ToHashSet(vault.Same);
            var wanted = used[name].ToHashSet(vault.Same);
            entries.AddRange(saved.Union(wanted, vault.Same).Order(StringComparer.OrdinalIgnoreCase)
                .Select(path => new FathomSecretEntry(new FathomSecretReference(name, path), vault.Kind, saved.Contains(path), wanted.Contains(path))));
        }

        return entries;
    }

    /// <summary>Whether a config refers to a secret, so that it would be missed.</summary>
    /// <param name="config">The config.</param>
    /// <param name="reference">The secret.</param>
    public static bool IsReferredTo(FathomConfig config, FathomSecretReference reference)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reference);
        // As a config's keys are compared: said too often is a needless warning, too seldom a secret removed from under a host.
        return Referred(config).Any(one => string.Equals(one.ToString(), reference.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<FathomSecretReference> Referred(FathomConfig config)
        => FathomSecretWords.In(config).Where(static said => FathomSecretReference.Is(said.Word)).Select(static said => FathomSecretReference.Parse(said.Word!));

    /// <summary>The secret, or <see langword="null"/> when the store has none by that name.</summary>
    /// <param name="name">Its path in the store.</param>
    /// <exception cref="InvalidOperationException">The store cannot be read; the message says why.</exception>
    public string? Get(string name) => Read(Named(name));

    /// <summary>Save a secret, in place of the one of that name.</summary>
    /// <param name="name">Its path in the store.</param>
    /// <param name="secret">The secret: one line of text.</param>
    /// <exception cref="ArgumentException">The name or the secret is not one a config could refer to or use.</exception>
    /// <exception cref="InvalidOperationException">The store cannot be written; the message says why.</exception>
    public void Set(string name, string secret)
    {
        Named(name);
        ArgumentNullException.ThrowIfNull(secret);
        // Refused here for what the config would refuse, or silently cut short, when it reads it. Never quoting it.
        if (FathomSecretStores.Fault(secret) is { } fault) throw new ArgumentException($"the secret {fault}", nameof(secret));
        if (secret.AsSpan().ContainsAny('\0', '\r', '\n')) throw new ArgumentException("the secret is more than one line, or holds a null; a secret is one line of text", nameof(secret));
        try { _ = Utf8.GetByteCount(secret); }
        catch (EncoderFallbackException) { throw new ArgumentException("the secret holds half a character, which cannot be stored as it is", nameof(secret)); }
        Write(name, secret);
    }

    /// <summary>Remove a secret.</summary>
    /// <param name="name">Its path in the store.</param>
    /// <returns>Whether there was one.</returns>
    /// <exception cref="InvalidOperationException">The store cannot be written; the message says why.</exception>
    public bool Remove(string name) => Delete(Named(name));

    /// <summary>Whether the store has a secret, without reading it.</summary>
    /// <param name="name">Its path in the store.</param>
    /// <exception cref="InvalidOperationException">The store cannot be read; the message says why.</exception>
    public bool Contains(string name) => Names().Contains(Named(name), Same);

    /// <summary>The names of the secrets in the store. No secret is read to say them.</summary>
    /// <exception cref="InvalidOperationException">The store cannot be read; the message says why.</exception>
    // A name no reference can say is another program's, or one put there to be printed: neither is a secret of a config's.
    public IReadOnlyList<string> Names() => [.. Listed().Where(static name => Unsaid(name) is null).Order(StringComparer.OrdinalIgnoreCase)];

    private protected abstract IEnumerable<string> Listed();

    private protected abstract string? Read(string name);

    private protected abstract void Write(string name, string secret);

    private protected abstract bool Delete(string name);

    // A name a reference can say, and no other: what cannot be referred to could never be read, and a control character in
    // one would be a terminal's to interpret when it is listed.
    private static string Named(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Unsaid(name) is { } why ? throw new ArgumentException(why, nameof(name)) : name;
    }

    private static string? Unsaid(string name)
    {
        // Format as well as control characters: one that turns the text around it (U+202E) shows a name that is not there.
        if (name.Any(static letter => char.IsControl(letter) || char.GetUnicodeCategory(letter) is System.Globalization.UnicodeCategory.Format))
            return "the secret's name holds a control character";
        try { _ = (FathomSecretReference.Parse($"secret://store/{name}"), Utf8.GetByteCount(name)); }
        catch (Exception unnamed) when (unnamed is InvalidOperationException or EncoderFallbackException)
        {
            return $"'{name}' cannot be a secret's name; write its parts separated by '/', none empty and none with a ':'";
        }

        return null;
    }

    private static FathomSecretStoreOptions Declared(FathomConfig config, string store)
        => config.Secrets.TryGetValue(store, out FathomSecretStoreOptions? declared)
            ? declared
            : throw new InvalidOperationException($"the config's Secrets section declares no store '{store}' ({(config.Secrets.Count > 0 ? $"it declares {string.Join(", ", config.Secrets.Keys)}" : "it declares none")})");

    // A setting that is not the kind's is refused: a misspelt Scope or Keychain would keep the secret somewhere else than was
    // asked, and say nothing.
    private static Dictionary<string, string> Known(IReadOnlyDictionary<string, string> said, params string[] known)
        => said.Keys.FirstOrDefault(key => !known.Contains(key, StringComparer.OrdinalIgnoreCase)) is { } unknown
            ? throw new InvalidOperationException($"Settings:{unknown} is not a setting of this kind; it has {string.Join(" and ", known)}")
            : new Dictionary<string, string>(said, StringComparer.OrdinalIgnoreCase);

    /// <summary>A setting, or <see langword="null"/> when it is not said.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="setting">Its name.</param>
    private protected static string? Said(IReadOnlyDictionary<string, string> settings, string setting)
        => settings.GetValueOrDefault(setting) is { Length: > 0 } said ? said : null;
}

/// <summary>A secret as <see cref="FathomSecretVault.List"/> says it: where it is and whether it is needed, never what it is.</summary>
/// <param name="Reference">How a config refers to it.</param>
/// <param name="Kind">The store's kind.</param>
/// <param name="Saved">Whether the store has it.</param>
/// <param name="Used">Whether the config refers to it.</param>
public sealed record FathomSecretEntry(FathomSecretReference Reference, string Kind, bool Saved, bool Used);
