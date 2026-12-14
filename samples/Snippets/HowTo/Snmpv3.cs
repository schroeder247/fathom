// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/snmpv3.md: a USM user on the client, an engine identity kept on disk, a v3 agent.
internal static class Snmpv3
{
    public static async Task<UsmUser> ReadWithAuthPrivAsync(ISnmpChannelFactory factory)
    {
        #region snmpv3-read
        UsmUser user = UsmUsers.Define("ops", u => u
            .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
            .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

        await using ISnmpChannel channel = factory.Create(new SnmpTarget
        {
            Name = "vault-1",
            EndPoint = IPEndPoint.Parse("10.0.0.5:161"),
            Version = SnmpVersion.V3,
            User = user,
        });

        SnmpVariableSet read = await channel.ReadAsync(["sysName"]);
        Console.WriteLine(read.Get<string>("sysName"));
        #endregion
        return user;
    }

    [ConfigurationExample("snmpv3-configuration")]
    public static FathomConfiguration Configuration()
    {
        #region snmpv3-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("ops", AuthProtocol.HmacSha256, "auth-pass-1234", PrivProtocol.Aes128, "priv-pass-1234")
            .Environment("lab", lab => lab
                .Scope("secure", secure => secure
                    .Target("vault-1", "10.0.0.5", vault => vault.WithVersion(SnmpVersion.V3).WithUser("ops"))));
        #endregion
        return configuration;
    }

    public static SnmpEngineIdentity EngineIdentity()
    {
        #region snmpv3-engine-identity
        SnmpEngineIdentity identity = SnmpEngineIdentity.FromFile("/var/lib/fathom/engine.state", enterpriseNumber: 32473);
        Console.WriteLine(identity);
        #endregion
        return identity;
    }

    public static async Task ServeV3Async(SnmpVariableSet values, SnmpEngineIdentity identity, UsmUser user)
    {
        #region snmpv3-serve
        await using var listener = new UdpSnmpListener(
            new SnmpAgent(values),
            new IPEndPoint(IPAddress.Any, 161),
            usm: new UsmEngine(identity.EngineId.ToArray(), [user], engineBoots: identity.Boots));
        #endregion
    }
}
