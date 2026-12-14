// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Snmp;

/// <summary>
/// The source of an agent's SNMPv3/USM users — the pluggable seam behind the USM engine (RFC 3414). The agent
/// doesn't care whether the users are defined inline, read from a kernel keyring / systemd credential, or looked
/// up in a directory: it takes the <see cref="GetUsers"/> snapshot and localizes each to its engine ID. Alternative
/// backends are new <see cref="IUsmUserStore"/> implementations (a caching/refreshing store is a decorator over
/// this interface), registered through DI like every other Fathom service.
/// </summary>
public interface IUsmUserStore
{
    /// <summary>
    /// Returns a snapshot of the USM users this store provides, keyed by user name — the RFC 3414
    /// <c>usmUserTable</c> shape, so consumers index instead of re-building the map (and a duplicate user
    /// name fails loudly at the store, not later at the engine). A method, not a property: backends read
    /// files, make syscalls, or query directories. <b>Refresh contract:</b> return the <i>same</i> dictionary
    /// reference until the backing data changes — the USM engine re-localizes credentials only when the
    /// returned reference differs (wrap expensive backends in <c>.WithCache(ttl)</c> to get this for free).
    /// </summary>
    IReadOnlyDictionary<string, UsmUser> GetUsers();
}

/// <summary>An <see cref="IUsmUserStore"/> over a fixed set of users — what the inline fluent builder produces.</summary>
public sealed class InMemoryUsmUserStore : IUsmUserStore
{
    /// <summary>Wrap a fixed set of users (a duplicate user name throws here, at configuration).</summary>
    public InMemoryUsmUserStore(IEnumerable<UsmUser> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        _users = users.ToDictionary(u => u.UserName, StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, UsmUser> GetUsers() => _users;

    private readonly IReadOnlyDictionary<string, UsmUser> _users;
}

/// <summary>
/// Fluent, per-user USM configuration — the security level follows from what you set: nothing → noAuthNoPriv,
/// <see cref="WithAuth"/> only → authNoPriv, <see cref="WithAuth"/> + <see cref="WithPriv"/> → authPriv.
/// </summary>
public sealed class UsmUserSpec
{
    private AuthProtocol _auth = AuthProtocol.None;
    private string? _authPassword;
    private PrivProtocol _priv = PrivProtocol.None;
    private string? _privPassword;
    private string? _authKey;
    private string? _privKey;
    private string _context = string.Empty;
    private string _engineId = string.Empty;

    /// <summary>Authenticate with <paramref name="protocol"/> keyed from <paramref name="password"/> (RFC 3414/7860).</summary>
    public UsmUserSpec WithAuth(AuthProtocol protocol, string password)
    {
        _auth = protocol;
        _authPassword = password ?? throw new ArgumentNullException(nameof(password));
        return this;
    }

    /// <summary>The authentication key outright (RFC 3414 §2.6's Ku, as hex) rather than the passphrase it came from.</summary>
    /// <param name="protocol">The authentication protocol.</param>
    /// <param name="key">The key, as hex.</param>
    public UsmUserSpec WithAuthKey(AuthProtocol protocol, string key)
    {
        _auth = protocol;
        _authKey = key;
        return this;
    }

    /// <summary>The privacy key outright, as hex.</summary>
    /// <param name="protocol">The privacy protocol.</param>
    /// <param name="key">The key, as hex.</param>
    public UsmUserSpec WithPrivKey(PrivProtocol protocol, string key)
    {
        _priv = protocol;
        _privKey = key;
        return this;
    }

    /// <summary>Encrypt with <paramref name="protocol"/> keyed from <paramref name="password"/> (RFC 3414/3826). Requires <see cref="WithAuth"/>.</summary>
    public UsmUserSpec WithPriv(PrivProtocol protocol, string password)
    {
        _priv = protocol;
        _privPassword = password ?? throw new ArgumentNullException(nameof(password));
        return this;
    }

    /// <summary>Set the user's context name (default: the empty default context).</summary>
    public UsmUserSpec WithContext(string contextName)
    {
        _context = contextName ?? string.Empty;
        return this;
    }

    /// <summary>The authoritative engine's identity, as hex, when it is known (see <see cref="UsmUser.EngineId"/>).</summary>
    /// <param name="engineId">The engine ID, as hex.</param>
    public UsmUserSpec WithEngineId(string engineId)
    {
        _engineId = engineId ?? string.Empty;
        return this;
    }

    internal UsmUser ToUser(string userName)
    {
        var user = new UsmUser
        {
            UserName = userName,
            Auth = _auth,
            AuthPassword = _authPassword,
            AuthKey = _authKey,
            PrivKey = _privKey,
            Priv = _priv,
            PrivPassword = _privPassword,
            ContextName = _context,
            EngineId = _engineId,
        };
        // The rule lives on UsmUser, not here. This builder used to carry its own copy of the
        // priv-without-auth check — which is how the client path, building a UsmUser directly, ended up with
        // no check at all: the rule was a property of one construction route rather than of the type. Fail
        // at materialization (the OptionsBuilder.Validate moment), never at the first v3 exchange.
        user.Validate(nameof(userName));
        return user;
    }
}

/// <summary>
/// Fluent builder for a set of USM users — <c>u =&gt; u.AddUser("admin", x =&gt; x.WithAuth(AuthProtocol.HmacSha256, "…")
/// .WithPriv(PrivProtocol.Aes128, "…"))</c>. Passed inline to <c>AddSnmpAgent</c>, or built into an
/// <see cref="IUsmUserStore"/> with <see cref="ToStore"/>.
/// </summary>
public sealed class UsmUserBuilder
{
    private readonly List<UsmUser> _users = new();

    /// <summary>Define a user with an auth/priv configuration.</summary>
    public UsmUserBuilder AddUser(string userName, Action<UsmUserSpec> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentNullException.ThrowIfNull(configure);
        var spec = new UsmUserSpec();
        configure(spec);
        _users.Add(spec.ToUser(userName));
        return this;
    }

    /// <summary>Define a noAuthNoPriv user (a bare security name).</summary>
    public UsmUserBuilder AddUser(string userName) => AddUser(userName, static _ => { });

    /// <summary>The users defined so far (a read-only view; <see cref="AddUser(string, Action{UsmUserSpec})"/> is the one way in).</summary>
    public IReadOnlyList<UsmUser> Users => _users.AsReadOnly();

    /// <summary>Materialize the defined users as an in-memory store.</summary>
    public IUsmUserStore ToStore() => new InMemoryUsmUserStore(_users);
}

/// <summary>Entry points for defining USM users fluently, on the agent (a store) and on the client (one user).</summary>
public static class UsmUsers
{
    /// <summary>An in-memory store defined inline — <c>UsmUsers.Inline(u =&gt; u.AddUser("admin", x =&gt; x.Auth(...).Priv(...)))</c>.</summary>
    public static IUsmUserStore Inline(Action<UsmUserBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new UsmUserBuilder();
        configure(builder);
        return builder.ToStore();
    }

    /// <summary>Define a single USM user fluently — for a client target's <see cref="SnmpTarget.User"/>.</summary>
    public static UsmUser Define(string userName, Action<UsmUserSpec> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentNullException.ThrowIfNull(configure);
        var spec = new UsmUserSpec();
        configure(spec);
        return spec.ToUser(userName);
    }

    // The stores below are constructible directly; these exist because this class is the vocabulary front
    // door. Someone typing "UsmUsers." should see every place credentials can come from without first
    // knowing the type name of each — the same reason JsonSerializer has Deserialize rather than making you
    // find the converter.

    /// <summary>
    /// Users from a directory, one file per user — the shape a config-management system or a mounted secret
    /// produces. Pair with <see cref="UsmUserStoreExtensions.Cached"/> so a rotated file is picked up without
    /// a restart.
    /// </summary>
    /// <param name="directory">The directory to read.</param>
    /// <param name="prefix">An optional filename prefix, so one directory can hold more than one app's users.</param>
    public static IUsmUserStore FromDirectory(string directory, string prefix = "")
        => new DirectoryUsmUserStore(directory, prefix);

    /// <summary>
    /// Users from the kernel keyring — credentials that never touch a filesystem and vanish with the
    /// session or the user, depending on <paramref name="scope"/>.
    /// </summary>
    /// <param name="prefix">The key-description prefix identifying this application's users.</param>
    /// <param name="scope">Which keyring to read.</param>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public static IUsmUserStore FromKeyring(
        string prefix = KeyringUsmUserStore.DefaultPrefix, KeyringScope scope = KeyringScope.Session)
        => new KeyringUsmUserStore(prefix, scope);

    /// <summary>
    /// Users from systemd's credential directory (<c>$CREDENTIALS_DIRECTORY</c>) — the unit file provisions
    /// them and the kernel keeps them out of the process image.
    /// </summary>
    /// <param name="prefix">The credential-name prefix identifying this application's users.</param>
    public static IUsmUserStore FromSystemdCredentials(string prefix = "usm.")
        => DirectoryUsmUserStore.FromSystemdCredentials(prefix);
}

/// <summary>
/// A request-id source that hands out a known sequence — for tests that assert on encoded bytes, where a
/// random id makes the expected encoding unknowable.
/// </summary>
/// <remarks>
/// Not for production: RFC 3413 wants request-ids that are hard to guess, and a predictable one makes
/// response spoofing easier on an unauthenticated version. Use <see cref="RandomRequestIds"/> there.
/// </remarks>
public sealed class FixedRequestIdSource : IRequestIdSource
{
    private int _next;

    /// <summary>Start the sequence at <paramref name="first"/>, incrementing by one per request.</summary>
    /// <param name="first">The first request-id to hand out.</param>
    public FixedRequestIdSource(int first = 1) => _next = first;

    /// <inheritdoc/>
    public int NextId() => Interlocked.Increment(ref _next) - 1;
}
