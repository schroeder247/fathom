// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fathom;

/// <summary>
/// <b>The identities, from the directory.</b> A USM user is an entry: its name, its protocols and its
/// passphrases, read where the organisation already keeps identities rather than copied into a file beside
/// the estate. The store is what the engine asks for credentials, so a passphrase changed in AD LDS reaches
/// the next localisation without a restart — and nothing has to be written into the configuration at all.
/// </summary>
/// <remarks>
/// Reading a directory per request would be absurd, and the interface says so: a store returns the same
/// dictionary reference until the data changes, and the engine re-localises only when the reference differs.
/// This one searches, compares what it read to what it holds, and hands back the same instance when they
/// agree — wrap it in <c>.Cached(ttl)</c> to put a floor under how often that search happens.
/// </remarks>
public sealed class LdapUsmUserStore : IUsmUserStore
{
    private readonly LdapDirectoryOptions _options;
    private readonly System.Threading.Lock _reading = new();
    private IReadOnlyDictionary<string, UsmUser> _users = new Dictionary<string, UsmUser>(StringComparer.Ordinal);
    private string _read = string.Empty;

    /// <summary>Create the store.</summary>
    /// <param name="options">Where the directory is, and which attributes hold a user.</param>
    public LdapUsmUserStore(LdapDirectoryOptions options) => _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, UsmUser> GetUsers()
    {
        LdapAttributeMap map = _options.Attributes;
        using ILdapDirectory directory = _options.Open();
        IReadOnlyList<LdapEntry> entries = directory.Search(_options.BaseDn, $"(objectClass={map.UserClass})", LdapSearchScope.Subtree, map.Wanted());

        lock (_reading)
        {
            // What was read, as text: the same users read again are the same string, and the engine keeps the
            // credentials it localised. A passphrase that changed changes the text, and it localises again.
            string read = string.Join('\n', entries
                .Select(entry => $"{entry.Value(map.Name) ?? entry.Rdn}\t{entry.Value(map.UserAuth)}\t{entry.Value(map.UserAuthPassword)}\t{entry.Value(map.UserAuthKey)}\t{entry.Value(map.UserPriv)}\t{entry.Value(map.UserPrivPassword)}\t{entry.Value(map.UserPrivKey)}")
                .Order(StringComparer.Ordinal));
            if (read == _read) return _users;

            _users = entries.ToDictionary(
                entry => entry.Value(map.Name) ?? entry.Rdn,
                entry => UsmUsers.Define(entry.Value(map.Name) ?? entry.Rdn, define =>
                {
                    // The key where the directory holds one, the passphrase otherwise: a directory that keeps
                    // only keys never holds a passphrase anyone typed, and localisation is the same either way.
                    if (Protocol<AuthProtocol>(entry.Value(map.UserAuth)) is { } auth and not AuthProtocol.None)
                    {
                        if (entry.Value(map.UserAuthKey) is { Length: > 0 } authKey) define.WithAuthKey(auth, authKey);
                        else define.WithAuth(auth, entry.Value(map.UserAuthPassword) ?? string.Empty);
                    }

                    if (Protocol<PrivProtocol>(entry.Value(map.UserPriv)) is { } priv and not PrivProtocol.None)
                    {
                        if (entry.Value(map.UserPrivKey) is { Length: > 0 } privKey) define.WithPrivKey(priv, privKey);
                        else define.WithPriv(priv, entry.Value(map.UserPrivPassword) ?? string.Empty);
                    }
                }),
                StringComparer.Ordinal);
            _read = read;
            return _users;
        }
    }

    private static T? Protocol<T>(string? value) where T : struct, Enum
        => Enum.TryParse(value, ignoreCase: true, out T parsed) ? parsed : null;
}

/// <summary>Registering the directory as the source of identities.</summary>
public static class LdapServiceCollectionExtensions
{
    /// <summary>
    /// <b>USM users from the directory.</b> A device that names a user the configuration does not declare is
    /// composed with the credential the directory holds, so a plan may name <c>User: ops</c> and carry no
    /// passphrase at all. A user the configuration <i>does</i> declare wins, which leaves a local override open.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="configure">Where the directory is, and which attributes hold a user.</param>
    /// <param name="cache">How long a read stands before the directory is asked again; a minute by default.</param>
    public static IServiceCollection AddSnmpDirectoryUsers(this IServiceCollection services, Action<LdapDirectoryOptions> configure, TimeSpan? cache = null)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new LdapDirectoryOptions();
        configure(options);
        return services.AddSnmpDirectoryUsers(options, cache);
    }

    /// <summary>Credentials from a directory described once; see <c>AddFathomDirectory(IConfigurationBuilder, LdapDirectoryOptions)</c>.</summary>
    /// <param name="services">The services.</param>
    /// <param name="options">Where the directory is, and which attributes hold a user.</param>
    /// <param name="cache">How long a read stands before the directory is asked again; a minute by default.</param>
    public static IServiceCollection AddSnmpDirectoryUsers(this IServiceCollection services, LdapDirectoryOptions options, TimeSpan? cache = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.RemoveAll<IUsmUserStore>();
        services.AddSingleton<IUsmUserStore>(provider => new LdapUsmUserStore(options).WithCache(cache ?? TimeSpan.FromMinutes(1), provider.GetService<TimeProvider>()));
        return services;
    }
}
