// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>A community HashiCorp's own Vault holds, read by a role that may read nothing else.</b> compose.yaml runs a Vault
/// server in development mode; this writes the lab's community into it, makes an AppRole whose policy is that one secret,
/// and reads a lab agent through a configuration that names the secret.
/// </summary>
public sealed class HashiCorpVaultLabTests
{
    [LabFact]
    public async Task An_agent_answers_a_community_vault_holds()
    {
        // Its own names in each run: a standing lab keeps what the last one left.
        string run = Guid.NewGuid().ToString("N")[..8], secret = $"lab-{run}", mount = $"approle-{run}";
        using var admin = new HttpClient { BaseAddress = Lab.Vault, Timeout = TimeSpan.FromSeconds(30) };
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Lab.VaultToken);
        async Task<JsonElement> Post(string path, object body)
        {
            using HttpResponseMessage response = await admin.PostAsJsonAsync($"v1/{path}", body, TestContext.Current.CancellationToken);
            string said = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{path}: {said}");
            return said.Length == 0 ? default : JsonElement.Parse(said);
        }

        await Post($"secret/data/{secret}", new { data = new { community = Lab.Community } });
        await Post($"secret/data/{secret}-other", new { data = new { community = "not-for-this-role" } });
        await Post($"sys/policies/acl/{secret}", new { policy = $"path \"secret/data/{secret}\" {{ capabilities = [\"read\"] }}" });
        await Post($"sys/auth/{mount}", new { type = "approle" });
        await Post($"auth/{mount}/role/fathom", new { token_policies = secret, token_ttl = "1m" });
        string roleId = (await admin.GetFromJsonAsync<JsonElement>($"v1/auth/{mount}/role/fathom/role-id", TestContext.Current.CancellationToken)).GetProperty("data").GetProperty("role_id").GetString()!;
        string secretId = (await Post($"auth/{mount}/role/fathom/secret-id", new { })).GetProperty("data").GetProperty("secret_id").GetString()!;

        FathomContext Context(string community) => FathomContext.From(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Secrets:ops:Kind"] = "hashicorp-vault",
                ["Secrets:ops:Settings:Address"] = Lab.Vault.AbsoluteUri,
                ["Secrets:ops:Settings:RoleId"] = roleId,
                ["Secrets:ops:Settings:AuthMount"] = mount,
                ["Environments:lab:Community"] = community,
                ["Environments:lab:Targets:agent-01:Address"] = Lab.Agents[0],
            }).Build(),
            services => services.AddFathomHashiCorpVault());

        Environment.SetEnvironmentVariable("VAULT_SECRET_ID", secretId);
        try
        {
            await using FathomContext context = Context($"secret://ops/{secret}/community");
            await using ISnmpChannel channel = context.Channels.Create(context.Environments.Targets["agent-01"].Target);
            Assert.Single(await channel.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"], cancellationToken: TestContext.Current.CancellationToken));

            string refused = Assert.Throws<InvalidOperationException>(() => Context($"secret://ops/{secret}-other/community")).Message;
            Assert.Contains($"the store 'ops' (hashicorp-vault) cannot be read: reading '{secret}-other': ", refused, StringComparison.Ordinal);
            Assert.Contains("permission denied", refused, StringComparison.Ordinal);
        }
        finally { Environment.SetEnvironmentVariable("VAULT_SECRET_ID", null); }
    }
}
