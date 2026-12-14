// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/credentials-at-scale.md: v3 users from a store, cached; a store of your own.
internal static class CredentialsAtScale
{
    [ConfigurationExample("credentials-at-scale-community")]
    public static FathomConfiguration CommunityOnce()
    {
        #region credentials-at-scale-community
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .WithCommunity("ops")                                               // said once, for everything beneath
                .Scope("dc-a", dc => dc
                    .Target("core-1", "10.0.0.1")
                    .Target("core-2", "10.0.0.2")
                    .Target("legacy-1", "10.0.0.9", legacy => legacy.WithCommunity("public"))));   // the exception says its own
        #endregion
        return configuration;
    }

    public static async Task DirectoryStoreAsync(SnmpVariableSet values, IPEndPoint bind, SnmpEngineIdentity identity)
    {
        #region credentials-at-scale-directory
        IUsmUserStore users = UsmUsers.FromDirectory("/etc/fathom/users", prefix: "usm.").WithCache(TimeSpan.FromMinutes(5));
        await using var listener = new UdpSnmpListener(new SnmpAgent(values), bind, usm: new UsmEngine(identity, users));
        #endregion
    }

    #region credentials-at-scale-own-store
    public sealed class VaultUsmUserStore(VaultClient vault) : IUsmUserStore
    {
        public IReadOnlyDictionary<string, UsmUser> GetUsers() => vault.Read("snmp/users")
            .ToDictionary(entry => entry.Name, entry => UsmUsers.Define(entry.Name, u => u.WithAuth(entry.Auth, entry.AuthPassword).WithPriv(entry.Priv, entry.PrivPassword)));
    }
    #endregion

    // Stands for the client of the reader's own secret store; the page shows only the IUsmUserStore over it.
    public sealed class VaultClient
    {
        public Dictionary<string, VaultEntry[]> Secrets { get; } = [];

        public IEnumerable<VaultEntry> Read(string path) => Secrets.TryGetValue(path, out VaultEntry[]? entries) ? entries : [];
    }

    public sealed record VaultEntry(string Name, AuthProtocol Auth, string AuthPassword, PrivProtocol Priv, string PrivPassword);
}
