// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Fathom.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The configuration's users, as a store that keeps the store's contract.</b> <see cref="IUsmUserStore.GetUsers"/>
/// hands back the same dictionary until the data behind it changes, because a USM engine asks on every
/// inbound datagram and localizes every user again whenever the reference differs — RFC 3414 §2.6's
/// password-to-key, a megabyte hashed per passphrase.
/// </summary>
public sealed class SnmpGraphUsmUserStoreTests
{
    private static Dictionary<string, string?> User(int at, string name) => new()
    {
        [$"Fathom:Security:Users:{at}:Name"] = name,
        [$"Fathom:Security:Users:{at}:Auth"] = "HmacSha256",
        [$"Fathom:Security:Users:{at}:AuthPassword"] = "auth-pass-2026",
    };

    /// <summary>
    /// One snapshot per configuration. The store built a new dictionary, and new users, on every call, so an
    /// engine over it derived every user's keys again for every datagram that arrived — authenticated or not,
    /// under one lock — and three users cost an unauthenticated probe some fifty milliseconds of the agent.
    /// The reference now moves when the configuration does, and only then: a reload still rotates the users.
    /// </summary>
    [Fact]
    public async Task The_same_users_are_handed_back_until_the_configuration_changes()
    {
        IConfigurationRoot root = new ConfigurationBuilder().AddInMemoryCollection(User(0, "ops")).Build();
        await using ServiceProvider services = new ServiceCollection().AddFathom(root.GetSection("Fathom")).BuildValidated();
        IUsmUserStore store = services.GetRequiredService<IUsmUserStore>();

        IReadOnlyDictionary<string, UsmUser> first = store.GetUsers();

        Assert.IsType<SnmpGraphUsmUserStore>(store);
        Assert.Equal(["ops"], first.Keys);
        Assert.Same(first, store.GetUsers());

        foreach ((string key, string? value) in User(1, "reader")) root[key] = value;
        root.Reload();

        Assert.True(await Eventually.TrueAsync(() => store.GetUsers().ContainsKey("reader")), "the reloaded configuration's user never reached the store");
        IReadOnlyDictionary<string, UsmUser> reloaded = store.GetUsers();
        Assert.NotSame(first, reloaded);
        Assert.Same(reloaded, store.GetUsers());
    }
    /// <summary>
    /// A configuration file names a user's protocols as snmpd.conf does — <c>Auth: SHA-256</c>, <c>Priv: AES</c> — and
    /// the binder, which knew only the enumeration's names, refused them while the command line took them.
    /// </summary>
    [Fact]
    public async Task A_file_names_a_users_protocols_as_snmpd_conf_does()
    {
        IConfigurationRoot root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Security:Users:0:Name"] = "ops",
            ["Fathom:Security:Users:0:Auth"] = "SHA-256",
            ["Fathom:Security:Users:0:AuthPassword"] = "auth-pass-2026",
            ["Fathom:Security:Users:0:Priv"] = "aes",
            ["Fathom:Security:Users:0:PrivPassword"] = "priv-pass-2026",
        }).Build();
        await using ServiceProvider services = new ServiceCollection().AddFathom(root.GetSection("Fathom")).BuildValidated();

        UsmUser user = services.GetRequiredService<IUsmUserStore>().GetUsers()["ops"];

        Assert.Equal((AuthProtocol.HmacSha256, PrivProtocol.Aes128), (user.Auth, user.Priv));
    }
}
