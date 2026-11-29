// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;

namespace Fathom.Samples.Snippets.HowTo;

// docfx/articles/how-to/credentials-at-scale.md: v3 users from a store, cached; a store of your own.
internal static class CredentialsAtScale
{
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
