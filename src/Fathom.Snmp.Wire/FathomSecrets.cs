// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using Microsoft.Extensions.Compliance.Classification;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Fathom.Snmp;

/// <summary>
/// Marks a model property as a <em>secret</em> — a community string, a USM passphrase — a value that must never
/// leave the process in the clear. It is the one place that knowledge is declared: the property carries the
/// mark, and everything that redacts, encrypts or audits config reads it from <see cref="FathomSecrets"/> instead
/// of keeping its own list. Add a secret field to a model and it is covered without a second edit.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = true)]
public sealed class SecretAttribute() : DataClassificationAttribute(FathomTaxonomy.Secret)
{
    /// <summary>
    /// <b>Where in the member the secret actually is.</b> Almost always the value — but an RFC 3415 com2sec
    /// table is a <c>Dictionary&lt;string, string&gt;</c> mapping <em>community → group</em>, so the credential
    /// is the dictionary's <b>key</b> and the value is a group name that is not secret at all. A mark that can
    /// only say "this property's value" cannot describe that member, and a member nothing can describe is a
    /// member nothing redacts (see <see cref="FathomSecrets.KeyedSecrets"/>).
    /// </summary>
    public SecretPosition Position { get; set; } = SecretPosition.Value;
}

/// <summary>Which half of a marked member holds the credential — see <see cref="SecretAttribute.Position"/>.</summary>
public enum SecretPosition
{
    /// <summary>The property's value is the secret: a community string, a passphrase, a connection string.</summary>
    Value,

    /// <summary>
    /// The property is a map whose <b>keys</b> are the secrets (<c>agents: … access: communities:</c>, whose
    /// keys are community strings and whose values are group names).
    /// </summary>
    Key,
}

/// <summary>
/// <b>Fathom's data-classification taxonomy</b> — the vocabulary <see cref="SecretAttribute"/> and the
/// registered redactors speak. <b>One classification</b>, and the argument for it is that classifying a value
/// is not free, which was measured rather than assumed.
/// <para>
/// A classified tag is written to the redacting logger's classified-tag array, and <em>only</em> the redacting
/// logger factory reads it. So classifying a value means: with redaction installed it is redacted, and with
/// redaction not installed it <b>does not appear at all</b>. For a credential that is exactly right — the
/// failure mode of an unconfigured host is a missing field, never a leaked one. For anything an operator
/// actually queries it is data loss, which is why an agent's address carries no classification: it is the
/// dimension every dashboard groups by, and it would have vanished for every consumer who had not yet turned
/// redaction on (and, with redaction on and a pass-through redactor, come out as
/// <c>10.0.0.5:server.address</c>, because the discriminator appends the tag name).
/// </para>
/// <para>
/// Also deliberately unclassified: an OID, a value, a MIB name. An OID is the <em>name of a metric</em>, and
/// redacting the thing you are monitoring makes the telemetry useless.
/// </para>
/// </summary>
public static class FathomTaxonomy
{
    /// <summary>The taxonomy name carried by every classification below.</summary>
    public const string Name = "Fathom";

    /// <summary>A credential: a community string, a USM passphrase, a store connection string.</summary>
    public static DataClassification Secret => new(Name, nameof(Secret));
}

/// <summary>
/// The SDK's authority on which configuration fields are secret. It discovers every <see cref="SecretAttribute"/>
/// in the model once, by reflection, and exposes their config-key names (camel-cased, the shape the file and the
/// hashtable use) as a frozen set. A serializer, an exporter or an audit asks <see cref="IsSecret"/> rather than
/// re-listing <c>community</c>/<c>authPassword</c>/<c>privPassword</c> — so the list cannot drift out of sync
/// with the model, and a new secret field falls out of the mark, not out of a remembered edit somewhere else.
/// </summary>
public static class FathomSecrets
{
    // The marks live in more than one assembly (the wire models here, the file-config models in Fathom.Mib),
    // and this assembly cannot see the others — so discovery is a REGISTRATION seam, not a hard-coded list:
    // each model-bearing assembly registers itself once (this one from its static constructor, Fathom.Mib from
    // a [ModuleInitializer], which the runtime runs before any of that module's code — so there is no Add*
    // call a consumer could forget). The key set is a copy-on-write frozen snapshot published by a volatile
    // write (CONVENTIONS §3: read-mostly data is a frozen snapshot, never a lock on every read); registration
    // is rare and serializes on the gate.
    private static readonly System.Threading.Lock Gate = new();
    private static readonly HashSet<Assembly> Registered = new();
    private static readonly HashSet<Type> Named = new();
    private static volatile FrozenSet<string> s_keys = FrozenSet<string>.Empty;
    private static volatile FrozenSet<string> s_keyed = FrozenSet<string>.Empty;

    // This assembly's marked models, named: a type named with DynamicallyAccessedMembers is one whose public
    // properties, and the marks on them, a trimmer and the native AOT compiler keep. No scan, so nothing to
    // suppress, and a key cannot go missing from a trimmed binary (SecretRegistrationTests holds this list to
    // what a scan of the assembly finds, so a mark on a new type cannot be forgotten here).
    static FathomSecrets()
    {
        Register<SnmpTarget>();
        Register<UsmUser>();
    }

    /// <summary>The config-key names of every <see cref="SecretAttribute"/>-marked property in every registered model assembly.</summary>
    public static IReadOnlySet<string> Keys => s_keys;

    /// <summary>Whether a config key names a secret value (case-insensitive) — the one membership test.</summary>
    public static bool IsSecret(string key) => s_keys.Contains(key);

    /// <summary>
    /// The config-key names of every member marked <see cref="SecretPosition.Key"/> — a map whose <b>keys</b>
    /// are the credentials. Kept apart from <see cref="Keys"/> because the treatment differs: a value can be
    /// omitted, kept or encrypted in place, while a key can only be omitted or kept — encrypting it would
    /// produce a configuration the decrypting import cannot read back, because a configuration key is a binding
    /// path and the decrypting view unprotects values only.
    /// </summary>
    public static IReadOnlySet<string> KeyedSecrets => s_keyed;

    /// <summary>Whether a config key names a map whose keys are secrets (case-insensitive).</summary>
    /// <param name="key">The config-key name.</param>
    public static bool IsKeyedSecret(string key) => s_keyed.Contains(key);

    /// <summary>
    /// Register an assembly whose public models carry <see cref="SecretAttribute"/> marks, so its secrets are
    /// redacted, encrypted and audited exactly like this assembly's. Idempotent; the SDK's own assemblies
    /// register themselves, so this is for a consumer that declares secret fields on models of its own.
    /// </summary>
    /// <param name="assembly">The assembly to scan for marked properties.</param>
    /// <remarks>Under trimming or native AOT, name each model with <see cref="Register{T}"/> instead: a scan finds only what the trimmer kept.</remarks>
    // Scans every public type of an assembly for [Secret]-marked properties, which is exactly what a trimmer
    // removes the evidence for. The SDK's own assemblies register their keys eagerly and statically, so a
    // trimmed application only needs this when it declares secret fields on models of its own.
    [RequiresUnreferencedCode("Enumerates the assembly's types and their properties to find [Secret] marks; a trimmer may have removed them. Name each model with Register<T>() instead when trimming.")]
    public static void Register(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        lock (Gate)
        {
            if (!Registered.Add(assembly)) return;
            s_keys = s_keys.Concat(Discover(assembly, SecretPosition.Value)).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
            s_keyed = s_keyed.Concat(Discover(assembly, SecretPosition.Key)).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Register one model whose public properties carry <see cref="SecretAttribute"/> marks. The trim-safe way to
    /// say it: naming the type keeps its properties and their marks in a trimmed or native AOT binary, where
    /// <see cref="Register(Assembly)"/> can only find what happened to survive. Idempotent.
    /// </summary>
    /// <typeparam name="T">The model type.</typeparam>
    public static void Register<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>()
    {
        lock (Gate)
        {
            if (!Named.Add(typeof(T))) return;
            s_keys = s_keys.Concat(Marked(typeof(T), SecretPosition.Value)).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
            s_keyed = s_keyed.Concat(Marked(typeof(T), SecretPosition.Key)).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static IEnumerable<string> Marked([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type, SecretPosition position) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetCustomAttribute<SecretAttribute>(inherit: true) is { } mark && mark.Position == position)
            .Select(property => CamelCase(property.Name));

    [RequiresUnreferencedCode("Enumerates the assembly's types and their properties to find [Secret] marks; a trimmer may have removed them.")]
    private static IEnumerable<string> Discover(Assembly assembly, SecretPosition position) =>
        assembly.GetTypes()
            .SelectMany([UnconditionalSuppressMessage("Trimming", "IL2070:UnrecognizedReflectionPattern",
                Justification = "The types come from Assembly.GetTypes(), whose own RequiresUnreferencedCode this method already carries; there is no narrower annotation for a type discovered at run time.")]
    (type) => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Select(property => (property, mark: property.GetCustomAttribute<SecretAttribute>(inherit: true)))
            .Where(marked => marked.mark is not null && marked.mark.Position == position)
            .Select(marked => CamelCase(marked.property.Name));

    // The config binder keys off camelCase names (Community → community, AuthPassword → authPassword), so the
    // secret key set must speak that shape to line up with what a serializer writes and a file provider reads.
    private static string CamelCase(string name) =>
        name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

/// <summary>
/// Encrypts and decrypts a secret at rest with a passphrase — the mechanism behind "export my environment with the
/// secrets carried, but readable only by whoever holds the credential." Every primitive is the BCL's:
/// PBKDF2 (<see cref="Rfc2898DeriveBytes.Pbkdf2(ReadOnlySpan{byte}, ReadOnlySpan{byte}, int, HashAlgorithmName, int)"/>,
/// SHA-256) stretches the passphrase into a 256-bit key against a per-token random salt, and AES-256-GCM
/// (<see cref="AesGcm"/>) encrypts under a per-token random nonce with an authentication tag. A token is
/// <c>enc.v1.</c> followed by base64(<c>salt ‖ nonce ‖ tag ‖ ciphertext</c>) — self-describing, so decryption
/// needs only the same passphrase, and the wrong passphrase fails the GCM tag rather than returning garbage.
/// <para>
/// Symmetric and passphrase-only by design: it is not DPAPI (no machine/user binding), so an export encrypted
/// on one host decrypts on another with the same credential. Derived key material is zeroed the moment it is
/// used; dispose the protector to zero the retained passphrase.
/// </para>
/// </summary>
public sealed class FathomSecretProtector : IFathomSecretProtector, IDisposable
{
    private const string Marker = "enc.v1.";
    private const int SaltLength = 16;
    private const int NonceLength = 12;   // AesGcm.NonceByteSizes.MaxSize
    private const int TagLength = 16;     // AesGcm.TagByteSizes.MaxSize
    private const int KeyLength = 32;     // AES-256
    // OWASP's Password Storage Cheat Sheet gives 600,000 for PBKDF2-HMAC-SHA256; 210,000 is the figure for
    // PBKDF2-HMAC-SHA512, and it was applied to a SHA-256 derivation. .NET ships no Argon2id or scrypt, so
    // PBKDF2 remains the platform's password KDF and the parameter is the thing to get right (C9).
    private const int Iterations = 600_000;

    private readonly byte[] _passphrase;
    private bool _disposed;

    /// <summary>Build a protector from a passphrase (retained as UTF-8 octets, zeroed on <see cref="Dispose"/>).</summary>
    /// <exception cref="ArgumentException">The passphrase is empty — nothing to derive a key from.</exception>
    public FathomSecretProtector(string passphrase)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("a secret protector needs a non-empty passphrase", nameof(passphrase));
        _passphrase = Encoding.UTF8.GetBytes(passphrase);
    }

    /// <summary>Whether a value is one of this scheme's tokens (so import decrypts it and passes everything else through).</summary>
    public static bool IsProtected(string? value) => value is not null && value.StartsWith(Marker, StringComparison.Ordinal);

    /// <inheritdoc/>
    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var blob = new byte[SaltLength + NonceLength + TagLength + plaintext.Length];
        Span<byte> salt = blob.AsSpan(0, SaltLength);
        Span<byte> nonce = blob.AsSpan(SaltLength, NonceLength);
        Span<byte> tag = blob.AsSpan(SaltLength + NonceLength, TagLength);
        Span<byte> cipher = blob.AsSpan(SaltLength + NonceLength + TagLength);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(_passphrase, salt, Iterations, HashAlgorithmName.SHA256, KeyLength);
        try
        {
            using var gcm = new AesGcm(key, TagLength);
            gcm.Encrypt(nonce, plaintext, cipher, tag);
            return blob;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <inheritdoc/>
    public byte[] Unprotect(ReadOnlySpan<byte> ciphertext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ciphertext.Length < SaltLength + NonceLength + TagLength)
            throw new CryptographicException("ciphertext is too short to hold a salt, nonce and tag");
        ReadOnlySpan<byte> salt = ciphertext[..SaltLength];
        ReadOnlySpan<byte> nonce = ciphertext.Slice(SaltLength, NonceLength);
        ReadOnlySpan<byte> tag = ciphertext.Slice(SaltLength + NonceLength, TagLength);
        ReadOnlySpan<byte> cipher = ciphertext[(SaltLength + NonceLength + TagLength)..];

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(_passphrase, salt, Iterations, HashAlgorithmName.SHA256, KeyLength);
        var plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(key, TagLength);
            gcm.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
        catch (AuthenticationTagMismatchException ex)
        {
            CryptographicOperations.ZeroMemory(plain);
            throw new CryptographicException("the secret could not be decrypted — wrong credential, or the token was altered", ex);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Encrypt a plaintext secret into a self-describing, portable <c>enc.v1.</c> text token.</summary>
    public string ProtectToken(string plaintext)
    {
        byte[] plain = Encoding.UTF8.GetBytes(plaintext);
        try { return Marker + Convert.ToBase64String(Protect(plain)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>Decrypt an <c>enc.v1.</c> token produced by <see cref="ProtectToken"/> under the same passphrase.</summary>
    /// <exception cref="FormatException">The value is not a token of this scheme, or is malformed.</exception>
    /// <exception cref="CryptographicException">The passphrase is wrong, or the token was tampered with (GCM tag mismatch).</exception>
    public string UnprotectToken(string token) => Open(this, token);

    /// <summary>
    /// The token form over any protector: the marker and the base64 are the text's, the cryptography is
    /// <paramref name="protector"/>'s, so a host that registers its own <see cref="IFathomSecretProtector"/> reads tokens
    /// with it.
    /// </summary>
    internal static string Open(IFathomSecretProtector protector, string token)
    {
        if (!IsProtected(token)) throw new FormatException("not a Fathom secret token (missing 'enc.v1.' marker)");
        byte[] blob;
        try { blob = Convert.FromBase64String(token[Marker.Length..]); }
        catch (FormatException ex) { throw new FormatException("secret token is not valid base64", ex); }

        byte[] plain = protector.Unprotect(blob);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(_passphrase);
    }
}
