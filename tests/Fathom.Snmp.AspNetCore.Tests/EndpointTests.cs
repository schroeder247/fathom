// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Fathom.Mibs;
using Fathom.Snmp;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.AspNetCore.Tests;

/// <summary>
/// <b>The context over HTTP, where the configuration says.</b> The control plane is the configuration and the tree; the data
/// plane is one stream. Every route is a read of the tree or a write to the configuration.
/// </summary>
public sealed class EndpointTests
{
    /// <summary>
    /// The lab host. Its operating routes are served to anyone (<c>AllowAnonymous</c>), as a loopback lab may;
    /// <paramref name="secured"/> instead composes ASP.NET Core authorization with a header scheme, and leaves the default posture.
    /// </summary>
    private static async Task<(WebApplication App, HttpClient Client, FakeTimeProvider Clock)> HostAsync(ISnmpListener agent, Action<FathomConfiguration>? more = null, bool secured = false, ILoggerProvider? log = null)
    {
        var clock = new FakeTimeProvider();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (log is not null) builder.Logging.AddProvider(log);
        builder.Services.AddSingleton<TimeProvider>(clock);
        if (secured)
        {
            builder.Services.AddAuthentication(HeaderAuthentication.Name).AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.Name, null);
            builder.Services.AddAuthorization(policies =>
            {
                policies.AddPolicy("snmp-operators", p => p.RequireAuthenticatedUser().RequireRole("operator"));
                policies.AddPolicy("snmp-admins", p => p.RequireAuthenticatedUser().RequireRole("admin"));
            });
        }
        builder.Services.AddFathom(snmp =>
        {
            snmp.Environment("lab", lab => lab.Scope("hq", hq => hq.Target("core-1", agent.EndPoint.ToString(), t => t.WithTags("role=core"))))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithInterval(TimeSpan.FromSeconds(10))))
                .WithApi(api => { api.Path = "/snmp"; api.AllowAnonymous = !secured; });
            more?.Invoke(snmp);
        });
        WebApplication app = builder.Build();
        app.MapFathom();
        await app.StartAsync();
        return (app, app.GetTestClient(), clock);
    }

    /// <summary>A test scheme: the <c>X-User</c> header is the user, <c>X-Role</c> its role; no header, no user.</summary>
    private sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "Header";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-User", out Microsoft.Extensions.Primitives.StringValues user)) return Task.FromResult(AuthenticateResult.NoResult());
            Claim[] claims = [new(ClaimTypes.Name, user.ToString()), .. Request.Headers["X-Role"].Select(role => new Claim(ClaimTypes.Role, role!))];
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Name)), Name)));
        }
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string path)
        => JsonElement.Parse(await client.GetStringAsync(new Uri(path, UriKind.Relative)));

    private static ISnmpListener Device() => SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1", SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), SysUpTime = TimeSpan.FromMinutes(2) })
        .With(SnmpVariableSet.From([new SnmpV2Mib.SysOREntry { Index = Oid.Parse("1"), SysORID = IfMib.Module.Identity!.Value, SysORDescr = "IF-MIB", SysORUpTime = TimeSpan.Zero }]))
        .Serve();

    [Fact]
    public async Task The_tree_is_browsed_and_read_through_where_the_plan_mounts_it()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client, _) = await HostAsync(agent);
        await using (app)
        {
            JsonElement environments = await ReadAsync(client, "/snmp/environments");
            Assert.Equal("lab", environments[0].GetProperty("name").GetString());
            Assert.Equal("hq", environments[0].GetProperty("scopes")[0].GetString());

            JsonElement target = await ReadAsync(client, "/snmp/targets/core-1");
            Assert.Equal("core", target.GetProperty("tags").GetProperty("role").GetString());
            Assert.False(target.TryGetProperty("community", out _));                            // never the credential

            JsonElement read = await ReadAsync(client, "/snmp/targets/core-1/get?objects=sysName.0,sysUpTime.0");
            Assert.Equal("core-1", read[0].GetProperty("value").GetString());
            Assert.Equal("sysName.0", read[0].GetProperty("object").GetString());
            Assert.Equal("lab", read[0].GetProperty("environment").GetString());

            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/snmp/targets/edge-9", UriKind.Relative))).StatusCode);
        }
    }

    [Fact]
    public async Task Identify_is_a_post_and_the_configuration_is_read_only_unless_the_plan_says_otherwise()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client, _) = await HostAsync(agent);
        await using (app)
        {
            JsonElement identified = JsonElement.Parse(await (await client.PostAsync(new Uri("/snmp/identify", UriKind.Relative), content: null)).Content.ReadAsStringAsync());
            Assert.Equal(1, identified.GetProperty("identified").GetInt32());
            JsonElement target = await ReadAsync(client, "/snmp/targets/core-1");
            Assert.Contains("IF-MIB", target.GetProperty("identity").GetProperty("modules").EnumerateArray().Select(m => m.GetString()));

            JsonElement configuration = await ReadAsync(client, "/snmp/configuration");
            Assert.True(configuration.GetProperty("Environments").TryGetProperty("lab", out _));
            HttpResponseMessage refused = await client.PutAsync(new Uri("/snmp/configuration/Environments/lab/Interval", UriKind.Relative), new StringContent("\"00:00:05\"", System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.MethodNotAllowed, refused.StatusCode);
        }
    }

    [Fact]
    public async Task The_plane_is_one_stream_of_events_filtered_in_its_own_grammar()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client, FakeTimeProvider clock) = await HostAsync(agent);
        await using (app)
        {
            JsonElement status = await ReadAsync(client, "/snmp/plane/status");
            Assert.True(status.ValueKind is JsonValueKind.Object);

            using var request = new HttpRequestMessage(HttpMethod.Get, "/snmp/plane?where=" + Uri.EscapeDataString("Object.Name == \"sysName.0\""));
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            using var ticking = new CancellationTokenSource();
            Task ticks = Task.Run(async () => { while (!ticking.IsCancellationRequested) { clock.Advance(TimeSpan.FromSeconds(10)); await Task.Delay(50); } });
            string? line;
            do line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            while (line is not null && !line.StartsWith("data: ", StringComparison.Ordinal));   // past the comment that opens the stream
            await ticking.CancelAsync();
            await ticks;
            Assert.NotNull(line);
            JsonElement sample = JsonSerializer.Deserialize<JsonElement>(line["data: ".Length..]);
            Assert.Equal("core-1", sample.GetProperty("target").GetString());
            Assert.Equal("core-1", sample.GetProperty("value").GetString());
        }
    }
    /// <summary>
    /// A target that cannot be read is said on the plane as a failure, with its reason, beside the values -- where a
    /// failed tick used to say nothing (PHILOSOPHY-APPLIED §7.3).
    /// </summary>
    [Fact]
    public async Task The_plane_says_which_target_could_not_be_read_and_why()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client, FakeTimeProvider clock) = await HostAsync(agent, snmp =>
            snmp.Environment("lab", lab => lab.Scope("hq", hq => hq.Target("dark-1", "127.0.0.1:9", t => t.WithTimeout(TimeSpan.FromMilliseconds(500)).WithRetries(0)))));
        await using (app)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/snmp/plane?where=" + Uri.EscapeDataString("Target == \"dark-1\""));
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            using var ticking = new CancellationTokenSource();
            Task ticks = Task.Run(async () => { while (!ticking.IsCancellationRequested) { clock.Advance(TimeSpan.FromSeconds(10)); await Task.Delay(50); } });
            string? line;
            do line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            while (line is not null && !line.StartsWith("data: ", StringComparison.Ordinal));
            await ticking.CancelAsync();
            await ticks;
            Assert.NotNull(line);
            JsonElement failed = JsonSerializer.Deserialize<JsonElement>(line["data: ".Length..]);
            Assert.Equal("dark-1", failed.GetProperty("target").GetString());
            Assert.False(string.IsNullOrEmpty(failed.GetProperty("failure").GetString()));
        }
    }

    /// <summary>
    /// A server composed with <c>builder.AddFathom()</c> writes its own configuration over HTTP: the context over its host
    /// is the one the API writes through, so a <c>PUT</c> changes what the host runs -- where such a host used to answer
    /// 409, having no writable configuration (design/SERVER-DESIGN.md §13).
    /// </summary>
    [Fact]
    public async Task A_host_composed_with_AddFathom_on_its_builder_writes_its_configuration_over_http()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        using var log = new Microsoft.Extensions.Logging.Testing.FakeLoggerProvider();
        builder.Logging.AddProvider(log);
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration, new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:hq:Targets:core-1:Address"] = "10.0.0.1",
            ["Fathom:Api:Path"] = "/snmp",
            ["Fathom:Api:AllowAnonymous"] = "true",
            ["Fathom:Api:Writable"] = "true",
        });
        builder.AddFathom();
        WebApplication app = builder.Build();
        app.MapFathom();
        await app.StartAsync();
        await using (app)
        {
            using HttpClient client = app.GetTestClient();
            using var renamed = new StringContent("\"core-9\"", System.Text.Encoding.UTF8, "application/json");

            HttpResponseMessage written = await client.PutAsync(new Uri("/snmp/configuration/Environments/lab/Scopes/hq/Targets/0/Name", UriKind.Relative), renamed);

            Assert.Equal(HttpStatusCode.NoContent, written.StatusCode);
            Assert.Equal(["core-9"], app.Services.GetRequiredService<FathomEnvironments>().Targets.Select(node => node.Target.Name));
            // Who wrote which key, and not what: event 1046.
            Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1046
                && record.Message.Contains("Environments:lab:Scopes:hq:Targets:0:Name", StringComparison.Ordinal) && !record.Message.Contains("core-9", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// A caller who may write the configuration may not reach for the host's secrets with it: a reference is written
    /// back where it already stands and nowhere else, and a store is not written at all -- or a secret could be sent, as
    /// a community, to an address the caller chose.
    /// </summary>
    [Fact]
    public async Task A_write_over_http_points_no_new_key_at_a_secret()
    {
        const string held = "secret://ops/lab";
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration, new Dictionary<string, string?>
        {
            ["Fathom:Secrets:ops:Kind"] = "memory",
            ["Fathom:Environments:lab:Community"] = held,
            ["Fathom:Environments:lab:Targets:core-1:Address"] = "10.0.0.1",
            ["Fathom:Api:Path"] = "/snmp",
            ["Fathom:Api:AllowAnonymous"] = "true",
            ["Fathom:Api:Writable"] = "true",
            // Named writable, and still not: no list of sections hands a caller the stores.
            ["Fathom:Api:WritableSections:0"] = "Environments",
            ["Fathom:Api:WritableSections:1"] = "Secrets",
        });
        builder.Services.AddFathomSecretStore("memory", static (store, _) =>
            Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(store, new Dictionary<string, string?> { ["lab"] = "the-secret" }));
        builder.AddFathom();
        WebApplication app = builder.Build();
        app.MapFathom();
        await app.StartAsync();
        await using (app)
        {
            using HttpClient client = app.GetTestClient();
            async Task<HttpStatusCode> PutAsync(string key, string json)
            {
                using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                return (await client.PutAsync(new Uri("/snmp/configuration/" + key, UriKind.Relative), body)).StatusCode;
            }

            Assert.Equal(HttpStatusCode.Forbidden, await PutAsync("Environments/lab/Targets/core-1/Community", $"\"{held}\""));
            Assert.Equal(HttpStatusCode.Forbidden, await PutAsync("Environments/lab/Targets/mine", $"{{ \"Address\": \"10.9.9.9\", \"Community\": \"{held}\" }}"));
            Assert.Equal(HttpStatusCode.Forbidden, await PutAsync("Environments/lab/Community", "\"secret://ops/other\""));
            Assert.Equal(HttpStatusCode.Forbidden, await PutAsync("Secrets/ops/Settings/Uri", "\"https://elsewhere.example\""));
            Assert.Equal(HttpStatusCode.Forbidden, await PutAsync("secrets/mine", "{ \"Kind\": \"environment\" }"));

            Assert.Equal(HttpStatusCode.NoContent, await PutAsync("Environments/lab/Community", $"\"{held}\""));
            string shown = await client.GetStringAsync(new Uri("/snmp/configuration", UriKind.Relative));
            Assert.Contains(held, shown, StringComparison.Ordinal);
            Assert.DoesNotContain("the-secret", shown, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <b>A caller who may write the configuration may not read its communities by moving a device</b> (beta round 3). A
    /// community goes in clear text to whatever address the configuration gives, so a write that would send one it does not
    /// itself say to a place it does not go now is refused, whichever key does it, and changes nothing.
    /// </summary>
    [Fact]
    public async Task A_write_over_http_sends_no_held_community_anywhere_new()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        using var log = new Microsoft.Extensions.Logging.Testing.FakeLoggerProvider();
        builder.Logging.AddProvider(log);
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration, new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Community"] = "held-by-lab",
            ["Fathom:Environments:lab:Targets:core-1:Address"] = "192.0.2.10",
            ["Fathom:Environments:lab:Targets:core-2:Address"] = "192.0.2.11",
            ["Fathom:Environments:lab:Targets:core-2:Community"] = "held-by-core-2",
            ["Fathom:Environments:lab:Scopes:edge:Discover:Service"] = "lldp://core-2",
            ["Fathom:Environments:lab:Scopes:edge:Discover:Networks:0"] = "192.0.2.0/24",
            ["Fathom:Environments:lab:Scopes:v3:User"] = "ops",
            ["Fathom:Environments:lab:Scopes:v3:Version"] = "V3",
            ["Fathom:Environments:lab:Scopes:v3:Targets:core-3:Address"] = "192.0.2.12",
            ["Fathom:Environments:bare:Targets:open:Address"] = "192.0.2.20",
            ["Fathom:Security:Users:0:Name"] = "ops",
            ["Fathom:Policies:legacy:When"] = "Vendor == \"acme\"",
            ["Fathom:Policies:legacy:Set:Community"] = "held-by-policy",
            ["Fathom:Environments:lab:Scopes:old:Policies:0"] = "legacy",
            ["Fathom:Environments:lab:Scopes:old:Targets:core-4:Address"] = "192.0.2.13",
            ["Fathom:Api:Path"] = "/snmp",
            ["Fathom:Api:AllowAnonymous"] = "true",
            ["Fathom:Api:Writable"] = "true",
        });
        builder.AddFathom();
        WebApplication app = builder.Build();
        app.MapFathom();
        await app.StartAsync();
        await using (app)
        {
            using HttpClient client = app.GetTestClient();
            FathomEnvironments tree = app.Services.GetRequiredService<FathomEnvironments>();
            async Task<HttpResponseMessage> PutAsync(string key, string json)
            {
                using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                return await client.PutAsync(new Uri("/snmp/configuration/Environments/" + key, UriKind.Relative), body);
            }

            string before = await client.GetStringAsync(new Uri("/snmp/configuration", UriKind.Relative));
            foreach ((string key, string json) in ((string, string)[])
            [
                ("lab/Targets/core-1/Address", "\"192.0.2.66\""),                                              // the device moved
                ("lab/Targets/core-1/Address", "\"192.0.2.10:1161\""),                                         // to another port of its host
                ("lab/Targets/core-1/Channel/Port", "1161"),
                ("lab/Targets/core-2/Address", "\"192.0.2.66\""),                                              // its own community, not its environment's
                ("lab/Targets/mine", "{ \"Address\": \"192.0.2.66\" }"),                                       // a new device inherits one
                ("lab/Scopes/edge/Targets/mine/Address", "\"192.0.2.66\""),
                ("lab/Targets/core-2/Community", "null"),                                                      // uncovers its environment's
                ("lab/Scopes/v3/Targets/core-3/Version", "\"V2c\""),                                           // taken down to clear text
                ("lab/Discover", "{ \"Service\": \"192.0.2.64/30\" }"),                                        // a sweep
                ("lab/Scopes/edge/Discover/Networks/0", "\"198.51.100.0/24\""),
                ("lab/Targets/core-2", "{ \"Address\": \"192.0.2.66\", \"Community\": \"mine\" }"),            // the seed says where lldp goes next
                ("lab/Scopes/old/Targets/mine", "{ \"Address\": \"192.0.2.66\", \"Community\": \"mine\" }"),   // a policy would give it one, once it says it is acme's
            ])
            {
                HttpResponseMessage refused = await PutAsync(key, json);
                string said = await refused.Content.ReadAsStringAsync();
                Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"{key} = {json}: {refused.StatusCode} {said}");
                Assert.Contains("Community in the same write", said, StringComparison.Ordinal);
                Assert.DoesNotContain("held-by", said, StringComparison.Ordinal);
            }

            Assert.Equal(before, await client.GetStringAsync(new Uri("/snmp/configuration", UriKind.Relative)));
            Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1047 && record.Message.Contains("Targets:core-1:Address", StringComparison.Ordinal));
            Assert.DoesNotContain(log.Collector.GetSnapshot(), record => record.Message.Contains("held-by", StringComparison.Ordinal));

            // What sends nothing new is written: other words, a name, a device given its own community, one with none to
            // withhold, and a v3 device, whose passphrases are never sent.
            foreach ((string key, string json) in ((string, string)[])
            [
                ("lab/Targets/core-1/Timeout", "\"00:00:02\""),
                ("lab/Targets/core-1/Name", "\"core-one\""),
                ("lab/Targets/core-1", "{ \"Address\": \"192.0.2.66\", \"Community\": \"mine\" }"),
                ("lab/Targets/new", "{ \"Address\": \"192.0.2.67\", \"Community\": \"mine\" }"),
                ("lab/Scopes/v3/Targets/core-3/Address", "\"192.0.2.68\""),
                ("bare/Targets/open/Address", "\"192.0.2.69\""),
            ])
            {
                HttpResponseMessage written = await PutAsync(key, json);
                Assert.True(written.StatusCode == HttpStatusCode.NoContent, $"{key} = {json}: {written.StatusCode} {await written.Content.ReadAsStringAsync()}");
            }

            Assert.Contains(tree.Targets, node => node.Target.EndPoint.ToString() == "192.0.2.66:161");
        }
    }

    /// <summary>
    /// <b>Secure by default (M13).</b> Without <c>AllowAnonymous</c>, every route requires ASP.NET Core
    /// authorization: no user is 401 and nothing is sent, a user the policy refuses is 403, a user it admits is
    /// served. The reads of held state are covered too: they are the estate's inventory, its redacted configuration
    /// and a live stream of its data, and a named policy that left them to anyone was not the policy an operator
    /// believed they had set.
    /// </summary>
    [Fact]
    public async Task Every_route_requires_authorization_unless_the_plan_allows_anonymous()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client, _) = await HostAsync(agent, snmp => snmp.WithApi(api => api.AuthorizationPolicy = "snmp-operators"), secured: true);
        await using (app)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(new Uri("/snmp/identify", UriKind.Relative), content: null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(new Uri("/snmp/explore", UriKind.Relative), content: null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/snmp/targets/core-1/get?objects=sysName.0", UriKind.Relative))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/snmp/targets/core-1/table/ifTable", UriKind.Relative))).StatusCode);
            foreach (string held in (string[])["/snmp/configuration", "/snmp/environments", "/snmp/environments/lab/targets", "/snmp/targets", "/snmp/targets/core-1", "/snmp/plane/status", "/snmp/plane"])
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(held, UriKind.Relative))).StatusCode);

            using var reader = new HttpRequestMessage(HttpMethod.Get, "/snmp/targets/core-1") { Headers = { { "X-User", "ops" }, { "X-Role", "operator" } } };
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(reader)).StatusCode);

            using var stranger = new HttpRequestMessage(HttpMethod.Post, "/snmp/identify") { Headers = { { "X-User", "guest" } } };
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(stranger)).StatusCode);

            using var operatorRequest = new HttpRequestMessage(HttpMethod.Post, "/snmp/identify") { Headers = { { "X-User", "ops" }, { "X-Role", "operator" } } };
            HttpResponseMessage served = await client.SendAsync(operatorRequest);
            Assert.Equal(HttpStatusCode.OK, served.StatusCode);
            Assert.Equal(1, JsonElement.Parse(await served.Content.ReadAsStringAsync()).GetProperty("identified").GetInt32());
        }
    }

    /// <summary>
    /// A write reaches the sections the plan names and no others, under its own policy, and says who wrote what (design
    /// review CFG-S03). One policy used to reach every key of the graph: the users, an agent's write community, the
    /// MIB assemblies the host loads. A reader of tables is not thereby a writer, a writer cannot leave
    /// <c>Environments</c> and <c>Watches</c> unless the plan says so, and each write or refusal is an event naming
    /// the user and the key, never the value.
    /// </summary>
    [Fact]
    public async Task A_write_reaches_only_the_sections_the_plan_names_under_its_own_policy_and_is_logged()
    {
        await using ISnmpListener agent = Device();
        using var log = new Microsoft.Extensions.Logging.Testing.FakeLoggerProvider();
        (WebApplication app, HttpClient client, _) = await HostAsync(agent, snmp => snmp.WithApi(api =>
        {
            api.AuthorizationPolicy = "snmp-operators";
            api.WritePolicy = "snmp-admins";
            api.Writable = true;
        }), secured: true, log: log);
        await using (app)
        {
            HttpRequestMessage Put(string key, string json, params string[] roles)
            {
                var request = new HttpRequestMessage(HttpMethod.Put, key) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
                request.Headers.Add("X-User", "dana");
                foreach (string role in roles) request.Headers.Add("X-Role", role);
                return request;
            }

            using HttpRequestMessage byReader = Put("/snmp/configuration/Environments/lab/Interval", "\"00:00:05\"", "operator");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(byReader)).StatusCode);

            using HttpRequestMessage outside = Put("/snmp/configuration/Mibs/Modules/0", "\"/tmp/key.pem\"", "operator", "admin");
            HttpResponseMessage refused = await client.SendAsync(outside);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("Api:WritableSections", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            using HttpRequestMessage within = Put("/snmp/configuration/Environments/lab/Interval", "\"00:00:05\"", "operator", "admin");
            HttpResponseMessage written = await client.SendAsync(within);
            // 204 where the host's configuration is writable, 409 where it was composed without one: the write was let through either way.
            Assert.Contains(written.StatusCode, (HttpStatusCode[])[HttpStatusCode.NoContent, HttpStatusCode.Conflict]);

            Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1047
                && record.Message.Contains("Mibs:Modules:0", StringComparison.Ordinal) && record.Message.Contains("dana", StringComparison.Ordinal)
                && !record.Message.Contains("key.pem", StringComparison.Ordinal));
        }
    }

    /// <summary>A host with no authorization cannot mount the secured routes by accident: MapFathom refuses, naming both ways out.</summary>
    [Fact]
    public void MapFathom_without_authorization_refuses_to_serve_the_routes_that_cause_traffic()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddFathom(snmp => snmp.Environment("lab", lab => lab.Target("core-1", "127.0.0.1:9")));
        using WebApplication app = builder.Build();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => app.MapFathom());

        Assert.Contains("AddAuthorization", refused.Message, StringComparison.Ordinal);
        Assert.Contains("AllowAnonymous", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>MapFathom returns the group, so the native composition applies to every route: <c>RequireAuthorization()</c> on the whole API.</summary>
    [Fact]
    public async Task The_returned_group_composes_with_RequireAuthorization()
    {
        await using ISnmpListener agent = Device();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(HeaderAuthentication.Name).AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.Name, null);
        builder.Services.AddAuthorization();
        builder.Services.AddFathom(snmp => snmp.Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        await using WebApplication app = builder.Build();
        app.MapFathom().RequireAuthorization();
        await app.StartAsync();
        HttpClient client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/snmp/targets", UriKind.Relative))).StatusCode);
        using var signedIn = new HttpRequestMessage(HttpMethod.Get, "/snmp/targets") { Headers = { { "X-User", "ops" } } };
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(signedIn)).StatusCode);
    }

    /// <summary>A name the MIB does not define is the caller's mistake, said as a problem naming it — never a 500.</summary>
    [Fact]
    public async Task An_unknown_object_or_table_is_a_problem_naming_it()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client, _) = await HostAsync(agent);
        await using (app)
        {
            HttpResponseMessage unknownObject = await client.GetAsync(new Uri("/snmp/targets/core-1/get?objects=sysName.0,noSuchObject", UriKind.Relative));
            HttpResponseMessage unknownTable = await client.GetAsync(new Uri("/snmp/targets/core-1/table/noSuchTable", UriKind.Relative));

            Assert.Equal(HttpStatusCode.BadRequest, unknownObject.StatusCode);
            Assert.Equal("application/problem+json", unknownObject.Content.Headers.ContentType?.MediaType);
            Assert.Contains("noSuchObject", JsonElement.Parse(await unknownObject.Content.ReadAsStringAsync()).GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.NotFound, unknownTable.StatusCode);
            Assert.Equal("application/problem+json", unknownTable.Content.Headers.ContentType?.MediaType);
            Assert.Contains("noSuchTable", JsonElement.Parse(await unknownTable.Content.ReadAsStringAsync()).GetProperty("detail").GetString(), StringComparison.Ordinal);
        }
    }

    /// <summary><c>Api: { Plane: false }</c> turns off the plane's status as well as its stream.</summary>
    [Fact]
    public async Task The_plane_status_is_not_served_when_the_plan_turns_the_plane_off()
    {
        await using ISnmpListener agent = Device();
        (WebApplication app, HttpClient client, _) = await HostAsync(agent, snmp => snmp.WithApi(api => api.Plane = false));
        await using (app)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/snmp/plane/status", UriKind.Relative))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/snmp/plane", UriKind.Relative))).StatusCode);
        }
    }
}
