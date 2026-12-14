// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Fathom.Snmp;

/// <summary>The keyring an operation targets — the kernel's special keyring IDs (keyctl(2)).</summary>
public enum KeyringScope
{
    /// <summary>The per-thread keyring.</summary>
    Thread = -1,
    /// <summary>The per-process keyring.</summary>
    Process = -2,
    /// <summary>The session keyring (the usual home for a daemon's own keys).</summary>
    Session = -3,
    /// <summary>The per-UID user keyring.</summary>
    User = -4,
}

/// <summary>
/// A native-OS user store backed by the <b>Linux kernel keyring</b> (keyctl(2), via <c>libkeyutils</c>). USM keys
/// live as <c>user</c>-type keys named <c>{prefix}{user}</c> in the agent's own keyring — kernel-managed, per-UID,
/// readable by the possessor without root. The store enumerates that keyring, filters by prefix, and parses each
/// payload as <see cref="UsmUserText"/>; <see cref="Write"/> is the admin/CLI side that provisions a key. This is
/// the "users in the kernel" store; on Windows the parallel is a machine-DPAPI blob store. Wrap in
/// <c>.WithCache(ttl)</c> so the keyring isn't walked on every request.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed partial class KeyringUsmUserStore : IUsmUserStore
{
    /// <summary>The default key-description prefix — keys are named <c>fathom:usm:{user}</c>.</summary>
    public const string DefaultPrefix = "fathom:usm:";
    private const string KeyType = "user";

    private readonly string _prefix;
    private readonly int _keyring;
    private readonly Microsoft.Extensions.Logging.ILogger _logger;

    /// <summary>Read <c>user</c> keys named <c>{prefix}{user}</c> from the <paramref name="scope"/> keyring.</summary>
    /// <param name="prefix">The key-description prefix, stripped to form the user name.</param>
    /// <param name="scope">The keyring to read.</param>
    /// <param name="logger">An optional logger — without one, a key that cannot be parsed is skipped silently.</param>
    public KeyringUsmUserStore(string prefix = DefaultPrefix, KeyringScope scope = KeyringScope.Session,
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        _prefix = prefix ?? string.Empty;
        _keyring = (int)scope;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    }

    private readonly System.Threading.Lock _gate = new();
    private string _fingerprint = string.Empty;
    private IReadOnlyDictionary<string, UsmUser> _snapshot = System.Collections.Frozen.FrozenDictionary<string, UsmUser>.Empty;

    /// <inheritdoc/>
    /// <remarks>
    /// Honours the interface's refresh contract — the same reference until the keyring's contents change.
    /// See <see cref="DirectoryUsmUserStore.GetUsers"/> for why that matters: a fresh reference makes
    /// the USM engine re-derive every localized key, and that work would then happen on every
    /// request. Listing and describing keys is cheap; reading their payloads is not, so the change stamp is
    /// built from the descriptions and the payloads are read only when it moves.
    /// </remarks>
    public IReadOnlyDictionary<string, UsmUser> GetUsers()
    {
        var present = new List<(int Serial, string UserName)>();
        foreach (int serial in ListKeyring(_keyring))
        {
            string describe = Describe(serial);
            if (!describe.StartsWith(KeyType + ";", StringComparison.Ordinal)) continue;
            int semi = describe.AsSpan().LastIndexOf(';');
            if (semi < 0) continue;
            string description = describe[(semi + 1)..];
            if (!description.StartsWith(_prefix, StringComparison.Ordinal)) continue;
            string name = description[_prefix.Length..];
            if (name.Length == 0) continue;
            present.Add((serial, name));
        }
        present.Sort(static (left, right) => string.CompareOrdinal(left.UserName, right.UserName));

        var stamp = new System.Text.StringBuilder();
        foreach ((int serial, string name) in present) stamp.Append(serial).Append('|').Append(name).Append(';');
        string fingerprint = stamp.ToString();

        lock (_gate)
        {
            // The stamp alone decides staleness — never "and have we any users": a keyring whose keys all
            // fail to parse would otherwise never match its own stamp and would re-read and re-localize
            // every key on every unauthenticated datagram (the same amplification the sibling
            // DirectoryUsmUserStore records and prevents).
            if (fingerprint == _fingerprint) return _snapshot;

            var rebuilt = new Dictionary<string, UsmUser>(StringComparer.Ordinal);
            foreach ((int serial, string name) in present)
            {
                try
                {
                    rebuilt[name] = UsmUserText.Parse(name, ReadKey(serial));
                }
                catch (Exception ex) when (ex is FormatException or IOException)
                {
                    // One unreadable key must not take the others with it — the throw would escape GetUsers,
                    // which UsmEngine calls before its own decode guard, and drop EVERY v3 request from every
                    // user. A skipped user simply does not exist (usmStatsUnknownUserNames), never a weaker
                    // credential. Same rule, same reason as DirectoryUsmUserStore.
                    _logger.UsmCredentialUnreadable(name, ex.Message);
                }
            }

            _fingerprint = fingerprint;
            // Published FROZEN (CONVENTIONS §3: read-mostly data is a copy-on-write frozen snapshot) — the
            // same shape the empty initial value and UsmEngine's own key cache already use.
            _snapshot = System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(rebuilt, StringComparer.Ordinal);
            return _snapshot;
        }
    }

    /// <summary>Provision (or update) a user's key in the keyring — the admin/CLI side of the store.</summary>
    public static void Write(UsmUser user, string prefix = DefaultPrefix, KeyringScope scope = KeyringScope.Session)
    {
        ArgumentNullException.ThrowIfNull(user);
        byte[] payload = Encoding.UTF8.GetBytes(UsmUserText.Format(user));
        int serial = add_key(KeyType, prefix + user.UserName, payload, (nuint)payload.Length, (int)scope);
        if (serial < 0) throw new IOException($"add_key failed for '{user.UserName}' (errno {Marshal.GetLastPInvokeError()})");
    }

    private static int[] ListKeyring(int keyring)
    {
        long size = keyctl_read(keyring, null, 0);
        if (size <= 0) return Array.Empty<int>();
        var buffer = new byte[size];
        long read = keyctl_read(keyring, buffer, (nuint)buffer.Length);
        if (read <= 0) return Array.Empty<int>();
        int count = (int)(Math.Min(read, size) / sizeof(int));
        var serials = new int[count];
        Buffer.BlockCopy(buffer, 0, serials, 0, count * sizeof(int));
        return serials;
    }

    private static byte[] ReadKey(int serial)
    {
        long size = keyctl_read(serial, null, 0);
        if (size <= 0) return Array.Empty<byte>();
        var buffer = new byte[size];
        long read = keyctl_read(serial, buffer, (nuint)buffer.Length);
        if (read >= 0 && read < size) Array.Resize(ref buffer, (int)read);
        return buffer;
    }

    private static string Describe(int serial)
    {
        long size = keyctl_describe(serial, null, 0);
        if (size <= 0) return string.Empty;
        var buffer = new byte[size];
        long read = keyctl_describe(serial, buffer, (nuint)buffer.Length);
        if (read <= 0) return string.Empty;
        int nul = Array.IndexOf(buffer, (byte)0);
        // UTF-8, to match the marshalling add_key writes the description with (see the LibraryImport below).
        // Decoding it as ASCII made the round trip lossy in one direction only: a user provisioned as
        // "opérateur" came back "op??rateur" and so matched no name that ever arrives on the wire.
        return Encoding.UTF8.GetString(buffer, 0, nul >= 0 ? nul : (int)Math.Min(read, size));
    }

    // [LibraryImport]: source-generated marshalling — AOT-safe, no runtime IL stub, and EXPLICIT UTF-8 for the
    // key type/description strings (the legacy DllImport default was platform-ANSI, wrong for non-ASCII prefixes).
    // DefaultDllImportSearchPaths: the library is resolved by the loader's own rules (dlopen on Linux), never
    // from the working directory — CA5392's one demand, and the AssemblyDirectory bit is the only one Linux honours.
    [LibraryImport("libkeyutils.so.1", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int add_key(string type, string description, byte[] payload, nuint plen, int keyring);

    [LibraryImport("libkeyutils.so.1", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long keyctl_read(int id, byte[]? buffer, nuint buflen);

    [LibraryImport("libkeyutils.so.1", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long keyctl_describe(int id, byte[]? buffer, nuint buflen);
}
