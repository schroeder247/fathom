// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Secrets.Tests;

/// <summary>
/// <b>The kind over Vault's own protocol</b>, with the client it makes for itself: a listener on this machine answers as
/// Vault's HTTP API does, so the address, the sign-in, the mount and the namespace are what went over the wire. The lab
/// runs the same kind against a real Vault (<c>HashiCorpVaultLabTests</c>).
/// </summary>
public sealed class HashiCorpVaultTests : IDisposable
{
    private readonly HttpListener _vault = new();
    private readonly string _address = $"http://127.0.0.1:{FreePort.Next()}/";
    private readonly ConcurrentQueue<string> _asked = [];

    public HashiCorpVaultTests()
    {
        Environment.SetEnvironmentVariable("VAULT_TOKEN", "a-token");
        _vault.Prefixes.Add(_address);
        _vault.Start();
        _ = AnswerAsync();
    }

    public void Dispose()
    {
        _vault.Close();
        foreach (string name in (string[])["VAULT_TOKEN", "VAULT_ADDR", "VAULT_SECRET_ID"]) Environment.SetEnvironmentVariable(name, null);
    }

    private async Task AnswerAsync()
    {
        while (_vault.IsListening)
        {
            HttpListenerContext context;
            try { context = await _vault.GetContextAsync(); }
            catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException) { return; }
            HttpListenerRequest request = context.Request;
            string token = request.Headers["X-Vault-Token"] ?? request.Headers["Authorization"]?.Replace("Bearer ", "", StringComparison.Ordinal) ?? "";
            string path = request.Url!.AbsolutePath;
            _asked.Enqueue($"{request.Headers["X-Vault-Namespace"]}{path}");
            if (path == "/v1/secret/data/redirect")
            {
                context.Response.StatusCode = (int)HttpStatusCode.Redirect;
                context.Response.RedirectLocation = $"{_address}v1/secret/data/lab";
                context.Response.Close();
                continue;
            }
            (int status, object body) = (path, token) switch
            {
                ("/v1/auth/approle/login", _) => (200, new { auth = new { client_token = "a-token", lease_duration = 60, renewable = true } }),
                (_, not "a-token") => (403, new { errors = (string[])["permission denied"] }),
                ("/v1/secret/data/core-routers" or "/v1/network/data/core-routers", _) => (200, Held(new { auth = "auth-pass-2026", priv = "priv-pass-2026" })),
                ("/v1/secret/data/lab", _) => (200, Held(new { value = "community-from-the-vault" })),
                ("/v1/secret/data/sealed", _) => (403, new { errors = (string[])["1 error occurred:\n\t* permission denied\n\n"] }),
                _ => (404, (object)new { errors = Array.Empty<string>() }),
            };
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            await using Stream output = context.Response.OutputStream;
            await JsonSerializer.SerializeAsync(output, body);
        }
    }

    private static object Held(object fields) => new { data = new { data = fields, metadata = new { version = 1, created_time = "2026-12-22T00:00:00Z", deletion_time = "", destroyed = false } } };

    private FathomHost Context(string community = "secret://ops/lab", params (string Setting, string Value)[] settings)
        => FathomHost.From(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Secrets:ops:Kind"] = "hashicorp-vault",
                ["Secrets:ops:Settings:Address"] = _address,
                ["Secrets:ops:Settings:AllowInsecureHttp"] = "true",
                ["Security:Users:0:Name"] = "ops",
                ["Security:Users:0:Auth"] = "HmacSha256",
                ["Security:Users:0:AuthPassword"] = "secret://ops/core-routers/auth",
                ["Security:Users:0:Priv"] = "Aes128",
                ["Security:Users:0:PrivPassword"] = "secret://ops/core-routers/priv",
                ["Environments:lab:Community"] = community,
                ["Environments:lab:Targets:core-1:Address"] = "127.0.0.1",
                ["Environments:lab:Targets:core-2:Address"] = "127.0.0.2",
                ["Environments:lab:Targets:core-2:User"] = "ops",
            }).AddInMemoryCollection(settings.Select(said => KeyValuePair.Create($"Secrets:ops:Settings:{said.Setting}", (string?)said.Value))).Build(),
            services => services.AddFathomHashiCorpVault());

    private string Refused(string community = "secret://ops/lab", params (string Setting, string Value)[] settings)
        => Assert.Throws<InvalidOperationException>(() => Context(community, settings)).Message;

    [Fact]
    public async Task A_field_is_the_last_part_and_a_secret_is_read_once_for_all_of_its_fields()
    {
        await using FathomHost fathom = Context();

        Assert.Equal("community-from-the-vault", fathom.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal("auth-pass-2026", fathom.Environments.Targets["core-2"].Target.User!.AuthPassword.Reveal());
        Assert.Equal("priv-pass-2026", fathom.Environments.Targets["core-2"].Target.User!.PrivPassword.Reveal());
        Assert.Equal(["/v1/secret/data/core-routers", "/v1/secret/data/lab"], _asked.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_mount_and_the_namespace_are_where_it_reads()
    {
        await using FathomHost fathom = Context("secret://ops/core-routers/auth", ("Mount", "network"), ("Namespace", "noc"));

        Assert.Equal("auth-pass-2026", fathom.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Contains("noc/v1/network/data/core-routers", _asked);
    }

    [Fact]
    public async Task A_role_id_signs_in_with_the_secret_id_of_the_environment()
    {
        Environment.SetEnvironmentVariable("VAULT_TOKEN", null);
        Assert.Contains("VAULT_SECRET_ID, which is not set", Refused(settings: ("RoleId", "fathom")), StringComparison.Ordinal);

        Environment.SetEnvironmentVariable("VAULT_SECRET_ID", "a-secret-id");
        await using FathomHost fathom = Context(settings: ("RoleId", "fathom"));

        Assert.Equal("community-from-the-vault", fathom.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Contains("/v1/auth/approle/login", _asked);
    }

    [Fact]
    public void Https_reaches_the_selected_sign_in()
    {
        Environment.SetEnvironmentVariable("VAULT_TOKEN", null);

        Assert.Contains("VAULT_SECRET_ID, which is not set", Refused("secret://ops/lab", ("Address", "https://vault.example.net:8200"), ("RoleId", "fathom")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://10.99.7.30:8200", "true")]
    [InlineData("http://localhost:8200", "true")]
    [InlineData("http://127.0.0.1:8200", "false")]
    [InlineData("http://127.0.0.1:8200", "not-a-boolean")]
    public void Plaintext_is_refused_before_reading_credentials_unless_opted_in_on_literal_loopback(string address, string allowed)
    {
        Environment.SetEnvironmentVariable("VAULT_TOKEN", null);

        string refused = Refused("secret://ops/lab", ("Address", address), ("AllowInsecureHttp", allowed), ("RoleId", "fathom"));

        Assert.Contains("must use HTTPS", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("VAULT_SECRET_ID", refused, StringComparison.Ordinal);
    }

    [Fact]
    public void A_redirect_is_not_followed()
    {
        Assert.Contains("cannot be read", Refused("secret://ops/redirect"), StringComparison.Ordinal);
        Assert.Contains("/v1/secret/data/redirect", _asked);
        Assert.DoesNotContain("/v1/secret/data/lab", _asked);                      // where it pointed
    }

    [Theory]
    [InlineData("secret://ops/absent", "the store 'ops' (hashicorp-vault) has no secret 'absent'")]
    [InlineData("secret://ops/core-routers/community", "the store 'ops' (hashicorp-vault) has no secret 'core-routers/community'")]
    [InlineData("secret://ops/sealed", "the store 'ops' (hashicorp-vault) cannot be read: reading 'sealed': 1 error occurred: * permission denied")]
    public void What_cannot_be_read_is_refused_naming_it(string community, string why)
        => Assert.Contains($"Fathom:Environments:lab:Community refers to a secret that cannot be read: {why}", Refused(community), StringComparison.Ordinal);

    [Theory]
    [InlineData("Address", "vault.example.net", "is not a vault's address")]
    [InlineData("Role", "fathom", "with the pod's service account, and this process has none")]
    public void Settings_that_cannot_sign_in_are_refused(string setting, string value, string why)
        => Assert.Contains(why, Refused(settings: (setting, value)), StringComparison.Ordinal);
}
