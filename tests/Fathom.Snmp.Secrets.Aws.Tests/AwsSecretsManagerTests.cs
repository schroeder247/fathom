// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Secrets.Tests;

/// <summary>
/// <b>The kind over Secrets Manager's own protocol</b>, with the client it makes for itself: a listener on this machine
/// answers <c>GetSecretValue</c> as the service does, found through <c>AWS_ENDPOINT_URL_SECRETS_MANAGER</c>, so the
/// credential chain and the region are the SDK's own.
/// </summary>
public sealed class AwsSecretsManagerTests : IDisposable
{
    private static readonly Dictionary<string, string> s_environment = new(StringComparer.Ordinal)
    {
        ["AWS_ACCESS_KEY_ID"] = "AKIDEXAMPLE",
        ["AWS_SECRET_ACCESS_KEY"] = "an-example-key",
        ["AWS_REGION"] = "us-east-1",
    };

    private readonly HttpListener _service = new();
    private readonly ConcurrentQueue<string> _asked = [];
    private readonly ConcurrentQueue<string> _signed = [];

    public AwsSecretsManagerTests()
    {
        string address = $"http://localhost:{FreePort()}/";
        foreach ((string name, string value) in s_environment) Environment.SetEnvironmentVariable(name, value);
        Environment.SetEnvironmentVariable("AWS_ENDPOINT_URL_SECRETS_MANAGER", address);
        _service.Prefixes.Add(address);
        _service.Start();
        _ = AnswerAsync();
    }

    public void Dispose()
    {
        _service.Close();
        foreach (string name in s_environment.Keys.Append("AWS_ENDPOINT_URL_SECRETS_MANAGER")) Environment.SetEnvironmentVariable(name, null);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task AnswerAsync()
    {
        while (_service.IsListening)
        {
            HttpListenerContext context;
            try { context = await _service.GetContextAsync(); }
            catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException) { return; }
            using JsonDocument request = await JsonDocument.ParseAsync(context.Request.InputStream);
            string name = request.RootElement.GetProperty("SecretId").GetString()!;
            _asked.Enqueue(name);
            _signed.Enqueue(context.Request.Headers["Authorization"] ?? "");
            (int status, object body) = name switch
            {
                "core-routers" or "snmp/core-routers" => (200, Held(name, """{"auth":"auth-pass-2026","priv":"priv-pass-2026"}""")),
                "lab" => (200, Held(name, "community-from-aws")),
                "sealed" => (400, new { __type = "AccessDeniedException", Message = "User: arn:aws:iam::123456789012:user/fathom is not authorized to perform: secretsmanager:GetSecretValue" }),
                _ => (400, (object)new { __type = "ResourceNotFoundException", Message = "Secrets Manager can't find the specified secret." }),
            };
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/x-amz-json-1.1";
            await using Stream output = context.Response.OutputStream;
            await JsonSerializer.SerializeAsync(output, body);
        }
    }

    private static object Held(string name, string text) => new { ARN = $"arn:aws:secretsmanager:us-east-1:123456789012:secret:{name}-a1b2c3", Name = name, SecretString = text, VersionId = "00000000-0000-0000-0000-000000000001" };

    private static FathomContext Context(string community = "secret://ops/lab", params (string Setting, string Value)[] settings)
        => FathomContext.From(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Secrets:ops:Kind"] = "aws-secrets-manager",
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
            services => services.AddFathomAwsSecretsManager());

    [Fact]
    public async Task A_key_is_the_last_part_and_a_secret_is_read_once_for_all_of_its_keys()
    {
        await using FathomContext context = Context();

        Assert.Equal("community-from-aws", context.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal("auth-pass-2026", context.Environments.Targets["core-2"].Target.User!.AuthPassword.Reveal());
        Assert.Equal("priv-pass-2026", context.Environments.Targets["core-2"].Target.User!.PrivPassword.Reveal());
        Assert.Equal(["core-routers", "lab"], _asked.Order(StringComparer.Ordinal));
        Assert.All(_signed, signature => Assert.Contains("AKIDEXAMPLE", signature, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_prefix_and_the_region_are_where_it_reads()
    {
        await using FathomContext context = Context("secret://ops/core-routers/auth", ("Prefix", "snmp/"), ("Region", "eu-west-1"));

        Assert.Equal("auth-pass-2026", context.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal(["snmp/core-routers"], _asked);
        Assert.Contains("/eu-west-1/secretsmanager/", Assert.Single(_signed), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("secret://ops/absent", "the store 'ops' (aws-secrets-manager) has no secret 'absent'")]
    [InlineData("secret://ops/core-routers/community", "the store 'ops' (aws-secrets-manager) has no secret 'core-routers/community'")]
    [InlineData("secret://ops/lab/community", "the store 'ops' (aws-secrets-manager) has no secret 'lab/community'")]
    [InlineData("secret://ops/sealed", "the store 'ops' (aws-secrets-manager) cannot be read: reading 'sealed': User: arn:aws:iam::123456789012:user/fathom is not authorized")]
    public void What_cannot_be_read_is_refused_naming_it(string community, string why)
        => Assert.Contains($"Fathom:Environments:lab:Community refers to a secret that cannot be read: {why}",
            Assert.Throws<InvalidOperationException>(() => Context(community)).Message, StringComparison.Ordinal);
}
