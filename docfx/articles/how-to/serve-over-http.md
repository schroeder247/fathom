# Serve the host over HTTP

`Fathom.Snmp.AspNetCore` mounts the Fathom host in an ASP.NET Core host as minimal API endpoints: the config, the
tree, reads through it, identify and explore, and the data plane as server-sent events. Who may call them is
ASP.NET Core's authorization, composed the way every endpoint is; this page wires it.

## Prerequisites

- An ASP.NET Core host (`WebApplication`) with `AddFathom()` in it — the [Run as a service](run-as-a-service.md) shape, as a web host.
- The `Fathom.Snmp.AspNetCore` package, and an authentication scheme for your users (JWT bearer, cookies, Negotiate, certificates — any `AddAuthentication` handler).

## 1. Authorize the routes that reach devices

Some routes send SNMP to a device or write the config: `GET /targets/{name}/get`,
`GET /targets/{name}/table/{table}`, `POST /identify`, `POST /explore`, `PUT /config/{key}`. They require
authorization **by default**: the policy the config's `Api: { AuthorizationPolicy }` names, or the host's
default policy (an authenticated user) when it names none. An HTTP request that makes a switch answer — or
makes the host follow LLDP or an ARP table across a network — is an operation, and an anonymous caller should not be able to
start one because a host forgot a line. `POST /identify` and `POST /explore` can
[scan a network](../reference/network-requirements.md#what-scans-a-network), depending on what the config discovers.

<!-- snippet: serve-over-http-authorize -->
```csharp
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme).AddBearerToken();
builder.Services.AddAuthorization(policies => policies.AddPolicy("snmp-operators", p => p.RequireRole("netops")));
builder.Services.AddFathom();                       // the host's Fathom section; Api: { AuthorizationPolicy: snmp-operators }

WebApplication app = builder.Build();
app.MapFathom();
app.Run();
```

The policy is the config's `Api` word — said in code in place of the bare `AddFathom()`, or in the host's file:

# [C#](#tab/csharp)

<!-- snippet: serve-over-http-api -->
```csharp
builder.Services.AddFathom(fathom => fathom.WithApi(api =>
{
    api.Path = "/snmp";
    api.AuthorizationPolicy = "snmp-operators";
}));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: serve-over-http-api -->
```yaml
Fathom:
  Api:
    Path: /snmp
    AuthorizationPolicy: snmp-operators
```

---

No user is `401` and nothing is sent; a user the policy refuses is `403`. A host with no authorization at all
cannot mount these routes by accident: `MapFathom()` throws at startup, naming `AddAuthorization` and the way
out below.

## 2. The reads are authorized too

The other routes read what the host already holds: the config (always with its secrets redacted), the
tree, the plane. They send nothing, but they are the estate's inventory and a live stream of its data, so they
require the same authorization as the routes above. `MapFathom()` returns the `RouteGroupBuilder`, so the native
conventions apply to the whole API at once, a further policy among them:

<!-- snippet: serve-over-http-require-authorization -->
```csharp
app.MapFathom().RequireAuthorization("snmp-readers");   // every route, on top of the configuration's policy
```

`RequireCors`, `RequireRateLimiting`, `WithTags` and the rest compose the same way.

## 3. A lab on loopback

A lab bound to `127.0.0.1` may serve every route to anyone. The config says so; nothing else in the host
changes:

# [C#](#tab/csharp)

<!-- snippet: serve-over-http-anonymous -->
```csharp
builder.Services.AddFathom(fathom => fathom.WithApi(api => api.AllowAnonymous = true));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: serve-over-http-anonymous -->
```yaml
Fathom:
  Api: { AllowAnonymous: true }
```

---

## 4. Write the config over HTTP

`PUT /config/{key}` writes the config when it says `Api: { Writable: true }`, through a Fathom host over the
application's. Compose the host with `builder.AddFathom()` in place of `builder.Services.AddFathom()`: the host's own `Fathom`
section, with a writable layer over it, and `FathomHost.Over(app)`, the Fathom host over the application's, as a service.

# [C#](#tab/csharp)

<!-- snippet: serve-over-http-writable -->
```csharp
builder.Configuration["Fathom:Api:Writable"] = "true";
builder.AddFathom();                                // the host's Fathom section, written through the Fathom host over it
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: serve-over-http-writable -->
```yaml
Fathom:
  Api: { Writable: true }
```

---

A write is validated as the config would then stand: one that would not compose is `400` with the reason, and
changes nothing. A write that would send a community the config holds to an address it does not go to now is
`403`: SNMPv1 and v2c carry the community in clear text, so moving a device to an address of the caller's would hand it
over. Say the device's own `Community` in the same write, as `{ "Address": "10.0.0.9", "Community": "…" }`, or make the
change where the config is kept. The rule covers a new device that would inherit its scope's community, and a
`Discover`. The tree follows a write, and a list written replaces the host's list whole. A host composed with
`builder.Services.AddFathom()` has no host to write through and answers `409`, naming the fix; with `Writable` unset,
the route is `405`.

## 5. What a caller gets wrong

A name the loaded MIBs do not define is the caller's mistake, said as RFC 9457 problem details naming it:
`GET /targets/core-1/get?objects=noSuchObject` is `400`, `GET /targets/core-1/table/noSuchTable` is `404`, and
a target the tree does not hold is `404`. With `Api: { Plane: false }`, neither `/plane` nor `/plane/status` is served.

## Next steps

- [Config reference: `Api`](../reference/config-file.md#api)
- [Run as a service](run-as-a-service.md)
