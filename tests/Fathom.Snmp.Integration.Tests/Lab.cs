// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>A fact that needs the lab.</b> Skipped unless <c>FATHOM_LAB=1</c> and the lab's agents answer, so
/// the suite passes on a machine without the lab and says why the lab facts did not run.
/// </summary>
public sealed class LabFactAttribute : FactAttribute
{
    public LabFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (Environment.GetEnvironmentVariable("FATHOM_LAB") != "1")
            Skip = "the lab is opt-in: tests/Fathom.Snmp.Integration.Tests/lab/test.sh (runs the facts with FATHOM_LAB=1 on the lab's network)";
        else if (!Lab.IsReachable)
            Skip = $"the lab agent at {Lab.Agents[0]} does not answer; is the lab up, and is this process on the lab's network (docker compose exec workspace ...)?";
    }
}

/// <summary>Where the lab is. Every knob has a default that matches the standing lab, and an environment variable that overrides it.</summary>
public static class Lab
{
    private static readonly Lazy<bool> s_reachable = new(Probe);

    private static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;

    /// <summary>The Zabbix API (<c>FATHOM_LAB_ZABBIX_URL</c>).</summary>
    public static Uri ZabbixUrl { get; } = new(Env("FATHOM_LAB_ZABBIX_URL", "http://10.99.7.10:8080/api_jsonrpc.php"));

    /// <summary>The Zabbix user and password.</summary>
    public static string ZabbixUser { get; } = Env("FATHOM_LAB_ZABBIX_USER", "Admin");

    /// <summary>The Zabbix password.</summary>
    public static string ZabbixPassword { get; } = Env("FATHOM_LAB_ZABBIX_PASSWORD", "zabbix");

    /// <summary>The Zabbix host the exported template is linked to; its SNMP interface is one of <see cref="Agents"/>.</summary>
    public static string ZabbixHost { get; } = Env("FATHOM_LAB_ZABBIX_HOST", "lab-fw-edge-06");

    /// <summary>The lab's net-snmp agents (<c>FATHOM_LAB_AGENTS</c>, comma-separated).</summary>
    public static IReadOnlyList<string> Agents { get; } =
        [.. Env("FATHOM_LAB_AGENTS", "10.99.7.101,10.99.7.102,10.99.7.103,10.99.7.104,10.99.7.105,10.99.7.106").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>The network the agents live in, for a sweep.</summary>
    public static string Network { get; } = Env("FATHOM_LAB_NETWORK", "10.99.7.96/27");

    /// <summary>The v2c community.</summary>
    public static string Community { get; } = Env("FATHOM_LAB_COMMUNITY", "public");

    /// <summary>The v3 user every lab agent has (SHA, AES).</summary>
    public static string V3User { get; } = Env("FATHOM_LAB_V3_USER", "zbxmon");

    /// <summary>The v3 authentication passphrase.</summary>
    public static string V3Auth { get; } = Env("FATHOM_LAB_V3_AUTH", "ZbxAuth2026!");

    /// <summary>The v3 privacy passphrase.</summary>
    public static string V3Priv { get; } = Env("FATHOM_LAB_V3_PRIV", "ZbxPriv2026!");

    /// <summary>A second kind of agent, started beside the lab for diversity: a v3 user on MD5 and DES (<c>FATHOM_LAB_LEGACY_AGENT</c>), and one on SHA-256 and AES.</summary>
    public static string LegacyAgent { get; } = Env("FATHOM_LAB_LEGACY_AGENT", "10.99.7.121");

    /// <summary>The snmp_exporter compose.yaml starts with the golden module, built by snmp_exporter's own generator (<c>FATHOM_LAB_SNMP_EXPORTER</c>).</summary>
    public static Uri SnmpExporter { get; } = new(Env("FATHOM_LAB_SNMP_EXPORTER", "http://10.99.7.20:9116"));

    /// <summary>The HashiCorp Vault server compose.yaml starts in development mode (<c>FATHOM_LAB_VAULT</c>).</summary>
    public static Uri Vault { get; } = new(Env("FATHOM_LAB_VAULT", "http://10.99.7.30:8200"));

    /// <summary>Its root token (<c>FATHOM_LAB_VAULT_TOKEN</c>).</summary>
    public static string VaultToken { get; } = Env("FATHOM_LAB_VAULT_TOKEN", "fathom-lab");

    /// <summary>The address this process has on the lab's network, where an agent can send a trap to (<c>FATHOM_LAB_SELF</c>).</summary>
    public static string Self { get; } = Env("FATHOM_LAB_SELF", "10.99.7.2");

    /// <summary>Whether the first agent answers a v2c read right now.</summary>
    public static bool IsReachable => s_reachable.Value;

    private static bool Probe() => ProbeAsync().GetAwaiter().GetResult();

    private static async Task<bool> ProbeAsync()
    {
        try
        {
            await using var exchange = new UdpSnmpExchange();
            var target = new SnmpTarget { Name = "probe", EndPoint = IPEndPoint.Parse($"{Agents[0]}:161"), Community = Community, Timeout = TimeSpan.FromSeconds(2), Retries = 1 };
            await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());
            return (await channel.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"])).Count == 1;
        }
        catch (SnmpException) { return false; }
        catch (System.Net.Sockets.SocketException) { return false; }
    }

    /// <summary>The configuration the lab is: the six agents as one scope, v2c.</summary>
    public static FathomConfig Configuration(TimeSpan? interval = null, TimeSpan? stagger = null)
        => new LabEstate().Configuration(interval, stagger);
}

/// <summary>
/// Serialize the imports against one Zabbix server. Each test also owns a different template
/// group because a timed-out import can finish on the server after the next test starts.
/// </summary>
public static class ZabbixLab
{
    /// <summary>The xUnit collection the Zabbix facts share, so they do not run in parallel.</summary>
    public const string Collection = "zabbix";
}

/// <summary>The Zabbix JSON-RPC API, the two calls a test needs: log in, and call.</summary>
public sealed class ZabbixApi(Uri url) : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private string? _token;
    private int _id;

    public async Task LoginAsync(string user, string password)
        => _token = (await CallAsync("user.login", new { username = user, password })).GetString();

    public async Task<JsonElement> CallAsync(string method, object parameters)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Content = JsonContent.Create(new { jsonrpc = "2.0", method, @params = parameters, id = ++_id });
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json-rpc");
        if (_token is not null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        // A projection imports hosts, templates, rules and their items together. A cold server
        // can take longer than an ordinary lookup. Never retry a timed-out mutation.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(method == "configuration.import" ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(30));
        using HttpResponseMessage response = await _http.SendAsync(request, deadline.Token);
        response.EnsureSuccessStatusCode();
        JsonElement body = JsonElement.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
        if (body.TryGetProperty("error", out JsonElement error)) throw new InvalidOperationException($"{method}: {error}");
        return body.GetProperty("result").Clone();
    }

    public void Dispose() => _http.Dispose();
}
