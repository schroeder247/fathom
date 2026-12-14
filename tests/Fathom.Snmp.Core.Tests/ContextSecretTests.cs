// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Text.Json;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Every view of a context withholds what the SDK classifies as secret (M12).</b> The context's
/// <c>Options</c>, its <c>ToDictionary()</c>, its indexer and anything serialised from them carry the
/// <c>[Secret]</c> values as the registered redactor renders them; the paths that need the value -- the channel
/// a target is read through, USM key derivation, a deliberate <c>FathomConfiguration.ToDictionary</c> for an
/// export with its secrets -- still have it.
/// </summary>
public sealed class ContextSecretTests
{
    private static FathomContext Lab() => FathomContext.From(new Hashtable
    {
        ["Environments"] = new Hashtable
        {
            ["lab"] = new Hashtable
            {
                ["Community"] = "lab-secret",
                ["Targets"] = new object[]
                {
                    new Hashtable { ["Name"] = "core-1", ["Address"] = "127.0.0.1", ["Community"] = "row-secret" },
                    new Hashtable { ["Name"] = "vault-1", ["Address"] = "127.0.0.2", ["User"] = "ops" },
                },
            },
        },
        ["Security"] = new Hashtable
        {
            ["Users"] = new object[]
            {
                new Hashtable { ["Name"] = "ops", ["Auth"] = "HmacSha1", ["AuthPassword"] = "auth-secret", ["Priv"] = "Aes128", ["PrivKey"] = "00112233445566778899AABBCCDDEEFF" },
            },
        },
        ["Agents"] = new Hashtable { ["sim"] = new Hashtable { ["Bind"] = "127.0.0.1:0", ["Communities"] = new Hashtable { ["10.0.0.0/8"] = "net-secret" } } },
    });

    private static readonly string[] Secrets = ["lab-secret", "row-secret", "auth-secret", "00112233445566778899AABBCCDDEEFF", "net-secret"];

    [Fact]
    public async Task The_options_view_withholds_every_secret()
    {
        await using FathomContext context = Lab();

        FathomConfiguration options = context.Options;

        Assert.Equal("***", options.Environments["lab"].Community);
        Assert.Equal("***", options.Environments["lab"].Targets[0].Community);
        Assert.Equal("***", options.Security!.Users[0].AuthPassword);
        Assert.Equal("***", options.Security.Users[0].PrivKey);
        Assert.Null(options.Security.Users[0].AuthKey);                                                  // unset stays unset
        Assert.Equal("***", options.Agents["sim"].Communities["10.0.0.0/8"]);
        Assert.Equal("127.0.0.1", options.Environments["lab"].Targets[0].Address);                       // the rest is the configuration
    }

    [Fact]
    public async Task A_serialised_options_view_and_the_contexts_dictionary_carry_no_secret()
    {
        await using FathomContext context = Lab();

        string json = JsonSerializer.Serialize(context.Options, FathomConfigurationJson.Default.FathomConfiguration);
        string dictionary = JsonSerializer.Serialize(context.ToDictionary());

        foreach (string secret in Secrets)
        {
            Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, dictionary, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_indexer_withholds_a_secret_key_and_reads_every_other()
    {
        await using FathomContext context = Lab();

        Assert.Equal("***", context["Environments:lab:Community"]);
        Assert.Equal("***", context["Environments:lab:Targets:0:Community"]);
        Assert.Equal("***", context["Security:Users:0:AuthPassword"]);
        Assert.Equal("***", context["Agents:sim:Communities:10.0.0.0/8"]);
        Assert.Equal("127.0.0.1", context["Environments:lab:Targets:0:Address"]);
        Assert.Null(context["Environments:lab:User"]);
    }

    [Fact]
    public async Task What_needs_the_secret_still_has_it()
    {
        await using FathomContext context = Lab();

        Assert.Equal("row-secret", context.Environments.Targets["core-1"].Target.Community.Reveal());     // the channel's credential
        Assert.Equal("ops", context.Environments.Targets["vault-1"].Target.User?.UserName);                // USM keys derived
        IReadOnlyDictionary<string, object?> working = FathomConfiguration.ToDictionary(context.Options);  // a deliberate export with secrets
        Assert.Contains("row-secret", JsonSerializer.Serialize(working), StringComparison.Ordinal);
    }
}
