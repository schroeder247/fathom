// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom.Snmp;

/// <summary>
/// A caching decorator over an <see cref="IUsmUserStore"/> — the same decorator-over-interface shape used for
/// channels. It reads the inner store at most once per <c>ttl</c> and serves a stable snapshot in between, so an
/// expensive backend (a kernel keyring, a directory) isn't hit on every lookup. It returns a <b>new</b> snapshot
/// reference only when it actually refreshes, which is exactly the signal the USM engine uses to re-read
/// and re-localize — so key rotations take effect after one TTL, with no restart. Uses <see cref="TimeProvider"/>
/// for a testable clock.
/// </summary>
public sealed class CachingUsmUserStore : IUsmUserStore
{
    private readonly IUsmUserStore _inner;
    private readonly TimeSpan _ttl;
    private readonly TimeProvider _time;

    // The published snapshot and its expiry, as ONE immutable record swapped by a volatile write — a reader
    // sees a coherent pair or the previous one, never a torn mix, and never takes a lock.
    private sealed record Entry(IReadOnlyDictionary<string, UsmUser> Users, DateTimeOffset ExpiresAt);
    private volatile Entry? _entry;

    // The refresh in flight, if any: Lazy<T> is the BCL's single-flight — however many readers notice the
    // expiry at once, the inner store is read once, and the reader that started it publishes the result.
    // Not volatile: it is exchanged with Interlocked and read with Volatile.Read (a volatile field cannot be
    // passed by ref to Interlocked without CS0420).
    private Lazy<Entry>? _refresh;

    /// <summary>Cache <paramref name="inner"/> for <paramref name="ttl"/>, on the optional <paramref name="timeProvider"/> clock.</summary>
    public CachingUsmUserStore(IUsmUserStore inner, TimeSpan ttl, TimeProvider? timeProvider = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ttl), "ttl must be positive");
        _ttl = ttl;
        _time = timeProvider ?? TimeProvider.System;
    }

    // §0a considered: MemoryCache is an eviction cache with per-entry policies — this needs exactly one
    // snapshot with a reference-identity refresh contract (the engine re-localizes on a NEW reference),
    // which no BCL cache expresses. What it borrows from the BCL instead is the SHAPE: Lazy<T> for the
    // single-flight refresh and a volatile-published immutable entry for the read path (the same shape as
    // UsmEngine.EnsureCurrent). The inner store is never called under a lock — a slow keyring or directory
    // read stalls the one reader that is refreshing, while every other reader keeps the current snapshot.
    /// <inheritdoc/>
    public IReadOnlyDictionary<string, UsmUser> GetUsers()
    {
        DateTimeOffset now = _time.GetUtcNow();
        Entry? current = _entry;
        if (current is not null && now < current.ExpiresAt) return current.Users;

        // Expired, or nothing cached yet. Join the refresh in flight or start the one refresh.
        Lazy<Entry>? refresh = Volatile.Read(ref _refresh);
        if (refresh is null)
        {
            var mine = new Lazy<Entry>(Load, LazyThreadSafetyMode.ExecutionAndPublication);
            refresh = Interlocked.CompareExchange(ref _refresh, mine, null) ?? mine;
            if (ReferenceEquals(refresh, mine))
            {
                // This reader owns the refresh: run it, publish, and clear the in-flight slot even when the
                // inner store threw, so the next reader retries instead of re-throwing a cached failure.
                try
                {
                    Entry fresh = refresh.Value;
                    _entry = fresh;                   // one volatile write publishes users + expiry together
                    return fresh.Users;
                }
                finally { Interlocked.CompareExchange(ref _refresh, null, refresh); }
            }
        }

        // Another reader is refreshing. With a snapshot in hand, serve it — stale by at most the inner
        // store's latency past the TTL, and never blocked behind it; with none, there is nothing to serve
        // but the result of that one in-flight read, so wait for it.
        return current is not null ? current.Users : refresh.Value.Users;
    }

    private Entry Load()
    {
        IReadOnlyDictionary<string, UsmUser> users = _inner.GetUsers();   // new reference → UsmEngine will re-localize
        return new Entry(users, _time.GetUtcNow() + _ttl);
    }
}

/// <summary>Fluent composition for user stores (mirrors the channel decorator extensions).</summary>
public static class UsmUserStoreExtensions
{
    /// <summary>Cache this store for <paramref name="ttl"/> — <c>store.WithCache(TimeSpan.FromMinutes(5))</c>.</summary>
    public static IUsmUserStore WithCache(this IUsmUserStore inner, TimeSpan ttl, TimeProvider? timeProvider = null)
        => new CachingUsmUserStore(inner, ttl, timeProvider);

    /// <summary>Renamed: an instance decorator is a <c>With{Knob}</c> verb (CONVENTIONS §6), not an adjective. Use <see cref="WithCache"/>.</summary>
    [Obsolete("Renamed to WithCache(ttl); Cached(ttl) forwards to it and will be removed.")]
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IUsmUserStore Cached(this IUsmUserStore inner, TimeSpan ttl, TimeProvider? timeProvider = null)
        => inner.WithCache(ttl, timeProvider);
}

/// <summary>
/// The ONE key=value line reader every Fathom text credential shares — <c>usm.*</c> files, keyring payloads,
/// and the engine state file all speak it: <c>key = value</c> lines, <c>#</c> comments, blanks ignored, keys
/// matched case-insensitively by their consumers. One reader, so the family cannot drift apart again.
/// </summary>
internal static class KeyValueText
{
    /// <summary>Enumerate the <c>key = value</c> pairs of <paramref name="text"/> (comments and blanks skipped).</summary>
    public static IEnumerable<(string Key, string Value)> Lines(string text)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            yield return (line[..eq].Trim(), line[(eq + 1)..].Trim());
        }
    }
}

/// <summary>
/// The on-disk / in-blob text form of a USM user's secret material — a few <c>key = value</c> lines, so a kernel
/// keyring payload and a systemd credential file share one format. The user <b>name</b> comes from outside (the
/// file name / key description); this carries the protocols and passphrases.
/// </summary>
public static class UsmUserText
{
    /// <summary>Render a user's secret material (name is carried by the file/key, not here).</summary>
    public static string Format(UsmUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var sb = new StringBuilder();
        sb.Append("auth=").Append(user.Auth).Append('\n');
        if (!user.AuthPassword.IsEmpty) sb.Append("authPassword=").Append(user.AuthPassword.Reveal()).Append('\n');
        sb.Append("priv=").Append(user.Priv).Append('\n');
        if (!user.PrivPassword.IsEmpty) sb.Append("privPassword=").Append(user.PrivPassword.Reveal()).Append('\n');
        if (user.ContextName.Length > 0) sb.Append("context=").Append(user.ContextName).Append('\n');
        return sb.ToString();
    }

    /// <summary>Parse a user named <paramref name="userName"/> from its text material.</summary>
    public static UsmUser Parse(string userName, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentNullException.ThrowIfNull(text);
        AuthProtocol auth = AuthProtocol.None;
        PrivProtocol priv = PrivProtocol.None;
        string? authPassword = null, privPassword = null, context = string.Empty;

        foreach ((string key, string value) in KeyValueText.Lines(text))
        {
            // OrdinalIgnoreCase comparisons — no per-line lowercase allocation.
            if (key.Equals("auth", StringComparison.OrdinalIgnoreCase)) auth = Protocol<AuthProtocol>(userName, key, value);
            else if (key.Equals("authPassword", StringComparison.OrdinalIgnoreCase)) authPassword = value;
            else if (key.Equals("priv", StringComparison.OrdinalIgnoreCase)) priv = Protocol<PrivProtocol>(userName, key, value);
            else if (key.Equals("privPassword", StringComparison.OrdinalIgnoreCase)) privPassword = value;
            else if (key.Equals("context", StringComparison.OrdinalIgnoreCase)) context = value;
        }

        return new UsmUser
        {
            UserName = userName,
            Auth = auth,
            AuthPassword = authPassword,
            Priv = priv,
            PrivPassword = privPassword,
            ContextName = context ?? string.Empty,
        };
    }

    // Enum.Parse said only "Requested value 'SHA-256' was not found" — no user, no field, no list of what
    // WOULD have worked — and it also accepts bare numbers, so `auth = 4` silently meant HmacSha256 and
    // `auth = 999` threw OverflowException. A credential file is written by hand; the message it gets back
    // when it is wrong is the whole difference between a two-minute fix and an afternoon.
    private static T Protocol<T>(string userName, string key, string value) where T : struct, Enum
        => Enum.TryParse(value, ignoreCase: true, out T parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new FormatException(
                $"USM user '{userName}': '{value}' is not a valid {key} protocol (expected one of: {string.Join(", ", Enum.GetNames<T>())})");

    /// <summary>Parse from a raw UTF-8 payload (a keyring key's value).</summary>
    public static UsmUser Parse(string userName, ReadOnlySpan<byte> payload)
        => Parse(userName, Encoding.UTF8.GetString(payload));
}

/// <summary>
/// A native-OS user store backed by a <b>directory of credential files</b> — one file per user, its name the user
/// name (after an optional prefix), its content <see cref="UsmUserText"/>. This is the systemd-credentials model:
/// <c>LoadCredential=</c> drops TPM-sealed files into <c>$CREDENTIALS_DIRECTORY</c>, which
/// <see cref="FromSystemdCredentials"/> reads. No interop, no external service. Wrap it in <c>.WithCache(ttl)</c> so
/// the directory isn't re-scanned on every request.
/// </summary>
public sealed class DirectoryUsmUserStore : IUsmUserStore
{
    private readonly string _directory;
    private readonly string _prefix;
    private readonly ILogger _logger;
    private readonly System.Threading.Lock _gate = new();
    private string? _fingerprint;
    private IReadOnlyDictionary<string, UsmUser> _snapshot = System.Collections.Frozen.FrozenDictionary<string, UsmUser>.Empty;

    /// <summary>Read user files from <paramref name="directory"/>; only files whose name starts with <paramref name="prefix"/> (stripped to form the user name).</summary>
    /// <param name="directory">The directory to read.</param>
    /// <param name="prefix">An optional filename prefix, stripped to form the user name.</param>
    /// <param name="logger">An optional logger — without one, a credential file that cannot be read is skipped silently.</param>
    public DirectoryUsmUserStore(string directory, string prefix = "", ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _directory = directory;
        _prefix = prefix ?? string.Empty;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>Read from the systemd credentials directory (<c>$CREDENTIALS_DIRECTORY</c>), user files named <c>{prefix}{user}</c>.</summary>
    public static DirectoryUsmUserStore FromSystemdCredentials(string prefix = "usm.")
    {
        string? dir = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
        if (string.IsNullOrEmpty(dir))
            throw new InvalidOperationException("not running under systemd LoadCredential= (CREDENTIALS_DIRECTORY is unset).");
        return new DirectoryUsmUserStore(dir, prefix);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Honours the interface's refresh contract: the SAME reference comes back until the directory's contents
    /// actually change. It must, because the USM engine re-localizes every credential whenever the
    /// reference differs, and localization is RFC 3414 §2.6 key derivation — a repeated-hash operation. A
    /// store that returned a fresh dictionary per call made a v3 agent re-read the directory and re-derive
    /// every key <b>on every request</b>, which is not merely slow: the work is triggered by unauthenticated
    /// input, so it is an amplification vector.
    /// <para>
    /// The change stamp is name + last-write + length per matching file, so an unchanged directory costs one
    /// enumeration and no file reads.
    /// </para>
    /// </remarks>
    public IReadOnlyDictionary<string, UsmUser> GetUsers()
    {
        if (!Directory.Exists(_directory)) return System.Collections.Frozen.FrozenDictionary<string, UsmUser>.Empty;

        var matching = new List<FileInfo>();
        foreach (FileInfo file in new DirectoryInfo(_directory).EnumerateFiles())
        {
            if (!file.Name.StartsWith(_prefix, StringComparison.Ordinal)) continue;
            if (file.Name.Length == _prefix.Length) continue;
            matching.Add(file);
        }
        matching.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));

        var stamp = new System.Text.StringBuilder();
        foreach (FileInfo file in matching)
            stamp.Append(file.Name).Append('|').Append(file.LastWriteTimeUtc.Ticks).Append('|').Append(file.Length).Append(';');
        string fingerprint = stamp.ToString();

        lock (_gate)
        {
            // Compare against a NULL initial fingerprint rather than "have we any users": a directory whose
            // files are all unreadable would otherwise never match its own stamp and would re-read every file
            // on every request — the amplification the remarks above exist to prevent, reached by the one
            // case where re-reading changes nothing.
            if (_fingerprint is not null && fingerprint == _fingerprint) return _snapshot;

            var users = new Dictionary<string, UsmUser>(StringComparer.Ordinal);
            foreach (FileInfo file in matching)
            {
                string user = file.Name[_prefix.Length..];
                try
                {
                    users[user] = UsmUserText.Parse(user, File.ReadAllText(file.FullName));
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    // One unreadable file must not take the others with it. It used to: the throw escaped
                    // GetUsers, which UsmEngine calls before its own decode guard, so a typo in one user's
                    // file dropped EVERY v3 request from every user and left nothing behind but a
                    // per-datagram "v3 processing failed". A skipped user simply does not exist, so their
                    // requests draw usmStatsUnknownUserNames — diagnosable, and never a weaker credential.
                    _logger.UsmCredentialUnreadable(user, ex.Message);
                }
            }

            _fingerprint = fingerprint;
            // Published FROZEN (CONVENTIONS §3) — the same shape as the empty initial value.
            _snapshot = System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(users, StringComparer.Ordinal);
            return _snapshot;
        }
    }
}
