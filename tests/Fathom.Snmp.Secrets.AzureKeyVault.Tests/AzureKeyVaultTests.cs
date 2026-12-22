// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Secrets.Tests;

/// <summary>
/// <b>The kind over the vault's own protocol.</b> The client and the provider are Microsoft's; what answers is a handler
/// that speaks the Key Vault REST API: a page of names, then each secret asked for.
/// </summary>
public sealed class AzureKeyVaultTests
{
    private const string Vault = "https://example.vault.azure.net";

    private sealed class KeyVault : HttpMessageHandler
    {
        public Dictionary<string, string> Held { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["lab"] = "community-from-the-vault",
            ["core-routers--auth"] = "auth-pass-2026",
            ["payroll"] = "not-this-configurations",
        };

        public ConcurrentQueue<string> Fetched { get; } = [];
        public HttpStatusCode? Refusing { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Answer(request));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => Answer(request);

        private HttpResponseMessage Answer(HttpRequestMessage request)
        {
            if (request.Headers.Authorization is null)
            {
                var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request };
                challenge.Headers.WwwAuthenticate.ParseAdd("Bearer authorization=\"https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111\", resource=\"https://vault.azure.net\"");
                return challenge;
            }

            if (Refusing is { } status) return Said(request, status, new { error = new { code = status.ToString(), message = "The identity does not have secrets list permission on key vault 'example'." } });
            string[] path = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (path is ["secrets"])
                return Said(request, HttpStatusCode.OK, new { value = Held.Keys.Select(name => new { id = $"{Vault}/secrets/{name}", attributes = new { enabled = true } }), nextLink = (string?)null });
            Fetched.Enqueue(path[1]);
            return Said(request, HttpStatusCode.OK, new { value = Held[path[1]], id = $"{Vault}/secrets/{path[1]}/0123456789abcdef", attributes = new { enabled = true } });
        }

        private static HttpResponseMessage Said(HttpRequestMessage request, HttpStatusCode status, object body)
            => new(status) { RequestMessage = request, Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    private sealed class Identity : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("a-token", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }

    private static FathomContext Context(KeyVault vault, string community = "secret://ops/lab")
        => FathomContext.From(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Secrets:ops:Kind"] = "azure-key-vault",
                ["Secrets:ops:Settings:Uri"] = Vault,
                ["Security:Users:0:Name"] = "ops",
                ["Security:Users:0:Auth"] = "HmacSha256",
                ["Security:Users:0:AuthPassword"] = "secret://ops/core-routers/auth",
                ["Environments:lab:Community"] = community,
                ["Environments:lab:Targets:core-1:Address"] = "127.0.0.1",
                ["Environments:lab:Targets:core-2:Address"] = "127.0.0.2",
                ["Environments:lab:Targets:core-2:User"] = "ops",
            }).Build(),
            services => services.AddFathomAzureKeyVault(store => new SecretClient(new Uri(store.Required("Uri")), new Identity(),
                new SecretClientOptions { Transport = new HttpClientTransport(vault), Retry = { MaxRetries = 0 } })));

    [Fact]
    public async Task The_secrets_referred_to_are_read_and_no_other_is_fetched()
    {
        using var vault = new KeyVault();
        await using FathomContext context = Context(vault);

        Assert.Equal("community-from-the-vault", context.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal("auth-pass-2026", context.Environments.Targets["core-2"].Target.User!.AuthPassword.Reveal());
        Assert.Equal(["core-routers--auth", "lab"], vault.Fetched.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_secret_the_vault_does_not_hold_is_refused_naming_it()
    {
        using var vault = new KeyVault();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Context(vault, "secret://ops/absent"));

        Assert.Contains("Fathom:Environments:lab:Community refers to a secret that cannot be read: the store 'ops' (azure-key-vault) has no secret 'absent'", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>What the vault answers is said in a line: the exception's own message goes on with the response's headers.</summary>
    [Fact]
    public void A_vault_that_refuses_says_why_in_a_line()
    {
        using var vault = new KeyVault { Refusing = HttpStatusCode.Forbidden };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Context(vault));

        Assert.Contains("the store 'ops' (azure-key-vault) cannot be read: The identity does not have secrets list permission", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Headers", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "Settings:Uri is missing")]
    [InlineData("http://example.vault.azure.net", "is not a vault's address")]
    public void The_vaults_address_is_checked(string? address, string why)
        => Assert.Contains(why, Assert.Throws<InvalidOperationException>(() => FathomContext.From(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Secrets:ops:Kind"] = "azure-key-vault",
                ["Secrets:ops:Settings:Uri"] = address,
                ["Environments:lab:Community"] = "secret://ops/lab",
            }).Build(),
            services => services.AddFathomAzureKeyVault())).Message, StringComparison.Ordinal);
}
