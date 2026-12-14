// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.AspNetCore.Tests;

/// <summary>
/// <b>A credential must not leave by a door that was opened to show configuration.</b> The configuration is the
/// whole plan, and the plan names the community strings and USM passphrases the estate is reached with. The
/// SDK is careful with them everywhere else: <c>ProtectedSecret</c> holds them as AES-256-GCM ciphertext,
/// <c>ToString</c> is redacted, and the HTTP target view deliberately omits the community.
/// <para>
/// <c>[Secret]</c> is a <c>DataClassificationAttribute</c>, which governs logging redaction and has no effect
/// on <c>System.Text.Json</c> — so the one route that serialises the configuration whole is the one place none of
/// that care applies. Defect ids are from the September 2026 review.
/// </para>
/// </summary>
public sealed class ConfigurationSecretTests
{
    private const string Community = "s3cret-community";
    private const string AuthPassword = "s3cret-auth-passphrase";
    private const string PrivPassword = "s3cret-priv-passphrase";

    private static ISnmpListener Device() =>
        SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();

    private static async Task<(WebApplication App, HttpClient Client)> HostAsync(ISnmpListener agent)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddFathom(snmp =>
        {
            snmp.Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString(), t => t.WithCommunity(Community)))
                .WithApi(api => { api.Path = "/snmp"; api.AllowAnonymous = true; });   // a loopback test host
            snmp.Security ??= new SnmpSecurityOptions();
            snmp.Security.Users.Add(new SnmpUserOptions
            {
                Name = "ops",
                Auth = AuthProtocol.HmacSha1,
                AuthPassword = AuthPassword,
                Priv = PrivProtocol.Aes128,
                PrivPassword = PrivPassword,
            });
        });
        WebApplication app = builder.Build();
        app.MapFathom();
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    /// <summary>
    /// <b>C1.</b> <c>GET /snmp/configuration</c> is an anonymous read of the running configuration. Whatever it
    /// is useful for, it must not be a way to collect the credentials for every device in the estate.
    /// </summary>
    [Fact]
    public async Task The_configuration_endpoint_never_returns_a_secret()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client) = await HostAsync(agent);
        await using (app)
        {
            string configuration = await client.GetStringAsync(new Uri("/snmp/configuration", UriKind.Relative));

            Assert.DoesNotContain(Community, configuration, StringComparison.Ordinal);
            Assert.DoesNotContain(AuthPassword, configuration, StringComparison.Ordinal);
            Assert.DoesNotContain(PrivPassword, configuration, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <b>C1.</b> The rule belongs to the serialiser, not to the route — every caller of
    /// <see cref="FathomConfiguration.ToJson"/> is a way out of the process. Stating it here as well as at the
    /// endpoint is deliberate: a fix applied only to the route would leave the CLI's configuration export, the
    /// PowerShell <c>Export-FathomConfiguration</c> and any future caller still leaking.
    /// </summary>
    [Fact]
    public void The_configuration_serialiser_redacts_what_the_taxonomy_classifies()
    {
        var configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1:161", t => t.WithCommunity(Community)));

        string json = FathomConfiguration.ToRedactedJson(configuration);

        Assert.DoesNotContain(Community, json, StringComparison.Ordinal);

        // The raw face still carries it, and must: composition, rebinding and round-trip equality all read
        // this form, and a configuration that cannot be rebound is not the same configuration. The rule is that a
        // secret never leaves the *process*, not that it never appears in memory.
        Assert.Contains(Community, FathomConfiguration.ToJson(configuration), StringComparison.Ordinal);
    }
}
