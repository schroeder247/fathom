// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Fathom.Snmp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The context over HTTP.</b> <c>app.MapFathom()</c> mounts, where the configuration's <c>Api</c> section says:
/// the control plane — <c>GET /configuration</c>, <c>PUT /configuration/{key}</c> when writable, the tree under
/// <c>/environments</c> and <c>/targets</c> with reads through it, <c>POST /identify</c>, <c>POST /explore</c> — and
/// the data plane, <c>GET /plane</c>, one stream of server-sent events filtered in the plane's grammar. Every
/// route is a read of the tree or a write to the configuration; nothing here has logic the SDK does not.
/// </summary>
/// <remarks>
/// <b>Secure by default, composed the native way.</b> Every route carries <c>RequireAuthorization</c>: the
/// configuration's <c>Api: { AuthorizationPolicy }</c>, or the host's default policy. The reads of state the context
/// already holds (the redacted configuration, the tree, the plane) are an inventory of the estate and a live stream
/// of its data, so they are authorized like the routes that send SNMP or write. A plan for a loopback lab says
/// <c>Api: { AllowAnonymous: true }</c> to serve all of it to anyone. <c>MapFathom</c> returns the group, so a host
/// adds to it as to any endpoint group.
/// </remarks>
public static class FathomEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // How many samples may wait for a client of GET /plane: enough for a pause, little enough that clients which stop reading cost the server little.
    private const int LiveView = 1024;

    /// <summary>Mount the context's routes.</summary>
    /// <param name="endpoints">The route builder — the application.</param>
    /// <param name="path">Where to mount; the configuration's <c>Api: { Path }</c>, or <c>/snmp</c>, when <see langword="null"/>.</param>
    public static RouteGroupBuilder MapFathom(this IEndpointRouteBuilder endpoints, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        FathomApiOptions api = endpoints.ServiceProvider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Api ?? new FathomApiOptions();
        if (!api.AllowAnonymous && endpoints.ServiceProvider.GetService<IAuthorizationPolicyProvider>() is null)
            throw new InvalidOperationException(
                "MapFathom's routes (the configuration, the tree, the plane, a read through a target, a table, identify, explore, PUT /configuration) require authorization, "
                + "and this host has none: add builder.Services.AddAuthentication(...) and builder.Services.AddAuthorization() (naming a policy in Api: { AuthorizationPolicy }), "
                + "or say Api: { AllowAnonymous: true } to serve them to anyone, as a loopback lab may");
        RouteGroupBuilder group = endpoints.MapGroup(path ?? api.Path);
        // One convention on the group, so every route is authorized the same way -- the reads of held state too
        // (design review CFG-S02: they were left open, and are the estate's inventory and its data).
        if (!api.AllowAnonymous)
        {
            if (api.AuthorizationPolicy is { Length: > 0 } policy) group.RequireAuthorization(policy);
            else group.RequireAuthorization();
        }

        // ── the control plane: the configuration ────────────────────────────────────────────────────────
        group.MapGet("/configuration", (IOptionsMonitor<FathomConfiguration> options) => Results.Json(FathomConfiguration.ToRedactedDictionary(options.CurrentValue), Json));
        RouteHandlerBuilder write = group.MapPut("/configuration/{**key}", (string key, JsonElement value, HttpContext http, IOptionsMonitor<FathomConfiguration> options, IServiceProvider services, ILoggerFactory loggers) =>
        {
            if (options.CurrentValue.Api is not { Writable: true } writable) return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
            // Who wrote what, never the value: a write changes what the host runs, and one policy used to reach every
            // section of the graph with no record (design review CFG-S03).
            ILogger logger = loggers.CreateLogger("Fathom.Configuration");
            string path = key.Replace('/', ':');
            string user = http.User.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name } ? name : "anonymous";
            string section = path.Split(':', 2)[0];
            IEnumerable<string> sections = writable.WritableSections.Count > 0 ? writable.WritableSections : FathomApiOptions.DefaultWritableSections;
            if (!sections.Contains(section, StringComparer.OrdinalIgnoreCase))
            {
                string reason = $"'{section}' is not a section this API writes; it writes {string.Join(", ", sections)} (Api:WritableSections)";
                FathomLog.ConfigurationWriteRefused(logger, path, user, reason);
                return Results.Problem(reason, statusCode: StatusCodes.Status403Forbidden);
            }

            if (services.GetService<FathomContextAccessor>()?.Context is not { } context) return Results.Problem("this host has no writable configuration: compose it with builder.AddFathom() on its builder, or with FathomContext.From, to write over HTTP", statusCode: StatusCodes.Status409Conflict);
            if (Withheld(context, path, value) is { } withheld)
            {
                FathomLog.ConfigurationWriteRefused(logger, path, user, withheld);
                return Results.Problem(withheld, statusCode: StatusCodes.Status403Forbidden);
            }

            string? disclosing;
            try { disclosing = context.Set(new Dictionary<string, object?> { [path] = Plain(value) }, (sent, next) => Disclosing(path, value, sent, next)); }
            catch (InvalidOperationException refused)
            {
                FathomLog.ConfigurationWriteRefused(logger, path, user, refused.Message);
                return Results.Problem(refused.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            if (disclosing is not null)
            {
                FathomLog.ConfigurationWriteRefused(logger, path, user, disclosing);
                return Results.Problem(disclosing, statusCode: StatusCodes.Status403Forbidden);
            }

            FathomLog.ConfigurationWritten(logger, path, user);
            return Results.NoContent();
        });
        if (!api.AllowAnonymous && api.WritePolicy is { Length: > 0 } writePolicy) write.RequireAuthorization(writePolicy);

        // ── the control plane: the tree ────────────────────────────────────────────────────────────
        group.MapGet("/environments", (FathomEnvironments root) => Results.Json(root.Scopes.OfType<FathomEnvironment>().Select(e => new EnvironmentView(e.Name, e.Targets.Count, [.. e.Scopes.Select(s => s.Name)])), Json));
        group.MapGet("/environments/{environment}/targets", (string environment, FathomEnvironments root)
            => root.TryGetValue(environment, out FathomEnvironment? found) ? Results.Json(found.Targets.Select(node => node.Target).Select(View), Json) : Results.NotFound());
        group.MapGet("/targets", (FathomEnvironments root) => Results.Json(root.Targets.Select(node => node.Target).Select(View), Json));
        group.MapGet("/targets/{name}", (string name, FathomEnvironments root)
            => root.TryGet(name, out IFathomTargetNode? node) ? Results.Json(View(node.Target), Json) : Results.NotFound());
        group.MapGet("/targets/{name}/get", async (string name, string objects, FathomEnvironments root, CancellationToken cancellationToken) =>
        {
            if (!root.TryGet(name, out IFathomTargetNode? node)) return Results.NotFound();
            SnmpObjectReference[] asked;
            // A name no loaded MIB defines is the request's mistake, in its query: 400, naming it, before anything is sent.
            try { asked = [.. objects.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(name => root.Mib.Resolve(name))]; }
            catch (SnmpUnknownObjectException unknown) { return Results.Problem(unknown.Message, statusCode: StatusCodes.Status400BadRequest, title: "Unknown object"); }
            List<SampleView> read = await node.GetAsync(asked, cancellationToken).Select(sample => View(Placed(sample, node), root.Mib)).ToListAsync(cancellationToken).ConfigureAwait(false);
            return Results.Json(read, Json);
        });
        group.MapGet("/targets/{name}/table/{table}", async (string name, string table, FathomEnvironments root, CancellationToken cancellationToken) =>
        {
            if (!root.TryGet(name, out IFathomTargetNode? node)) return Results.NotFound();
            SnmpTable rows;
            // The table is the resource the path names: one the MIB does not define is not found, said as a problem naming it.
            try { rows = await node.GetTableAsync(table, root.Mib, cancellationToken).ConfigureAwait(false); }
            catch (SnmpUnknownObjectException unknown) { return Results.Problem(unknown.Message, statusCode: StatusCodes.Status404NotFound, title: "Unknown table"); }
            return Results.Json(rows.Select(row => new RowView(row.Index.ToString(), row.ToDictionary(cell => cell.Key, cell => cell.Value.ToString()))), Json);
        });
        group.MapPost("/identify", async (FathomEnvironments root, CancellationToken cancellationToken) => Results.Json(new { identified = await root.IdentifyAsync(cancellationToken).ConfigureAwait(false) }, Json));
        group.MapPost("/explore", async (int? hops, FathomEnvironments root, CancellationToken cancellationToken) => Results.Json(new { targets = await root.ExploreAsync(hops ?? 1, cancellationToken).ConfigureAwait(false) }, Json));

        // ── the data plane: one stream ─────────────────────────────────────────────────────────────
        group.MapGet("/plane/status", (IOptionsMonitor<FathomConfiguration> options, IServiceProvider services)
            => options.CurrentValue.Api?.Plane != false && Plane(services) is { } plane ? Results.Json(plane.Status, Json) : Results.NotFound());
        group.MapGet("/plane", async (HttpContext http, string? where, IOptionsMonitor<FathomConfiguration> options, FathomEnvironments root, IServiceProvider services, CancellationToken cancellationToken) =>
        {
            if (options.CurrentValue.Api?.Plane == false) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
            if (Plane(services) is not { } plane) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
            IAsyncEnumerable<SnmpVariableSample> samples;
            // A live view: a client that stops reading holds the latest of what it missed, not a history of it.
            IAsyncEnumerable<SnmpVariableSample> live = plane.WithBuffer(LiveView);
            try { samples = string.IsNullOrWhiteSpace(where) ? live : live.Where(where); }
            catch (ArgumentException refused)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                await http.Response.WriteAsync(refused.Message, cancellationToken).ConfigureAwait(false);
                return;
            }

            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            await http.Response.StartAsync(cancellationToken).ConfigureAwait(false);
            // A comment first, so the headers and an open stream reach the client before the first tick does --
            // a proxy, a browser and a test server all wait for bytes, not for a started response. Framed here rather
            // than by TypedResults.ServerSentEvents for that reason: the framework's result sends nothing until its first
            // item, and a plane that polls every minute would leave its client a minute without headers.
            await http.Response.WriteAsync(": connected\n\n", cancellationToken).ConfigureAwait(false);
            await http.Response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(View(sample, root.Mib), Json)}\n\n", cancellationToken).ConfigureAwait(false);
                    await http.Response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // the client went away
            }
        });

        return group;
    }

    // A read through the node itself is stamped by the node alone; the levels above it are its path, so the
    // sample says where it came from as a read through the root would have.
    private static SnmpVariableSample Placed(SnmpVariableSample sample, IFathomTargetNode node)
    {
        if (node is not FathomTargetNode composed) return sample;
        string[] path = composed.Path.Split('.');
        return sample with
        {
            Environment = sample.Environment ?? (path.Length > 1 ? path[0] : null),
            Scope = sample.Scope ?? (path.Length > 2 ? path[^2] : null),                       // the nearest scope, as the tree stamps it
        };
    }

    // The plane refuses to exist for a configuration that watches nothing; over HTTP that is a 404, not a fault.
    private static FathomDataPlane? Plane(IServiceProvider services)
    {
        try { return services.GetService<FathomDataPlane>(); }
        catch (InvalidOperationException) { return null; }
    }

    private static TargetView View(SnmpTarget target) => new(
        target.Name,
        SnmpAddress.Describe(target.EndPoint),
        target.Version.ToString(),
        target.Tags,
        target.Identity is { } who ? new IdentityView(who.ObjectId.ToString(), who.Model, who.Vendor, who.Enterprise, [.. who.Modules]) : null);

    private static SampleView View(SnmpVariableSample sample, SnmpMib mib)
        => new(sample.Environment, sample.Scope, sample.Target, mib.Describe(sample.Object.Oid), sample.Object.Oid.ToString(), sample.Value.Type.ToString(), sample.Value.ToString(sample.Definition?.DisplayHint), sample.At,
            sample.Failure is { } failure ? $"{failure.GetType().Name}: {failure.Message}" : null);

    // Where secrets come from is the file's to say. A caller allowed to write the configuration could otherwise point a
    // store at a vault of its own, or have any secret the host can read sent, as a community, to an address it chose; so
    // the route writes no store, and no reference but the one the configuration already has at that key.
    private static string? Withheld(FathomContext context, string key, JsonElement value)
    {
        if (key.Split(':', 2)[0].Equals(nameof(FathomConfiguration.Secrets), StringComparison.OrdinalIgnoreCase))
            return "the secret stores are not written over HTTP; declare them where the configuration is kept";
        return Leaves(key, value)
            .Where(said => FathomSecretReference.Is(said.Text) && context[said.Key] != said.Text)
            .Select(said => $"{said.Key} cannot be made to refer to a secret over HTTP; write the reference where the configuration is kept")
            .FirstOrDefault();
    }

    // A community is sent in clear text to whatever address the configuration gives, so a caller who may write an address
    // could read the communities GET /configuration withholds: point a device, or a new one beneath the same scope, at a
    // machine of their own and listen (beta round 3). A write may therefore send a community somewhere new only when it says
    // that community itself. The walk decides, not the key: an address, a cleared community that uncovers its scope's, a
    // version taken down from v3, a policy assigned and a Discover are all the same change.
    private static string? Disclosing(string key, JsonElement value, IReadOnlyCollection<FathomDisclosure> sent, IReadOnlyCollection<FathomDisclosure> next)
    {
        HashSet<ProtectedSecret> said = [.. Leaves(key, value).Where(leaf => FathomConfiguration.IsSecretKey(leaf.Key)).Select(leaf => (ProtectedSecret)leaf.Text)];
        return next.Except(sent).Where(one => !said.Contains(one.Community)).Select(one =>
            $"{one.Here} would have a community this configuration holds sent to {one.Where}, where it is not sent now; "
            + "say that device's own Community in the same write, or make the change where the configuration is kept").FirstOrDefault();
    }

    private static IEnumerable<(string Key, string Text)> Leaves(string key, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [(key, value.GetString()!)],
        JsonValueKind.Object => value.EnumerateObject().SelectMany(property => Leaves($"{key}:{property.Name}", property.Value)),
        JsonValueKind.Array => value.EnumerateArray().Index().SelectMany(item => Leaves($"{key}:{item.Index}", item.Item)),
        _ => [],
    };

    private static object? Plain(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => value.TryGetInt64(out long whole) ? whole : value.GetDouble(),
        JsonValueKind.Array => value.EnumerateArray().Select(Plain).ToList(),
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => Plain(p.Value), StringComparer.OrdinalIgnoreCase),
        _ => value.GetRawText(),
    };
}

/// <summary>An environment, as the API shows it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Targets">How many devices it holds.</param>
/// <param name="Scopes">Its scopes' names.</param>
public sealed record EnvironmentView(string Name, int Targets, IReadOnlyList<string> Scopes);

/// <summary>A device, as the API shows it: never its credential.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Address">Where it is.</param>
/// <param name="Version">Which SNMP it speaks.</param>
/// <param name="Tags">Its labels.</param>
/// <param name="Identity">What it said it is, once asked.</param>
public sealed record TargetView(string Name, string Address, string Version, IReadOnlyDictionary<string, string> Tags, IdentityView? Identity);

/// <summary>What a device said it is.</summary>
/// <param name="ObjectId">Its sysObjectID.</param>
/// <param name="Model">What that names.</param>
/// <param name="Vendor">The enterprise, by name.</param>
/// <param name="Enterprise">The enterprise number.</param>
/// <param name="Modules">The modules it implements.</param>
public sealed record IdentityView(string ObjectId, string Model, string? Vendor, uint? Enterprise, IReadOnlyList<string> Modules);

/// <summary>A sample, as the API shows it.</summary>
/// <param name="Environment">Where it came from.</param>
/// <param name="Scope">Where it came from.</param>
/// <param name="Target">The device.</param>
/// <param name="Object">The object, named.</param>
/// <param name="Oid">The object's OID.</param>
/// <param name="Type">Its SMI type.</param>
/// <param name="Value">Its value, rendered through the display hint.</param>
/// <param name="At">When.</param>
/// <param name="Failure">Why the object could not be read, when it could not: the failure's type and message; <see langword="null"/> for a value.</param>
public sealed record SampleView(string? Environment, string? Scope, string? Target, string Object, string Oid, string Type, string Value, DateTimeOffset At, string? Failure = null);

/// <summary>A table row, as the API shows it.</summary>
/// <param name="Index">The row's INDEX.</param>
/// <param name="Columns">Its cells, by column.</param>
public sealed record RowView(string Index, IReadOnlyDictionary<string, string> Columns);
