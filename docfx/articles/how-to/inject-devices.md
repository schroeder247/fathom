# Inject devices into an app

The tree, its channels and its modules' clients are services. Declare the devices once — in `appsettings.json` or in
code on the service collection — then inject the part of the tree a class needs: one device's typed client, its
channel, its node, a site, or every device at once. A name in the configuration is the key every part is injected by,
as `[FromKeyedServices("github")] HttpClient` is.

## Prerequisites

- A host with a service collection: `WebApplication.CreateBuilder(args)`, `Host.CreateApplicationBuilder(args)`, or a
  bare `ServiceCollection`.
- The `Fathom.Snmp.Environment` package (and `Fathom.Snmp.AspNetCore` for `MapFathom()` in §6), with `using Fathom;`, `using Fathom.Mibs;`
  and `using Microsoft.Extensions.DependencyInjection;`.
- For the typed client: a compiled module, `AcmeFanMib`, from its `.mib` file as in [MIBs as types](../reference/mibs-as-types.md#your-own-module-the-file-is-enough).
- **Minimum:** `AddFathom()` and one target; every other line on this page is optional.
- **Fits into:** any class the container builds — a controller, a minimal API handler, a hosted service.

## 1. Declare the devices in appsettings.json

The host's configuration is the configuration: a `Fathom` section beside the host's own.

```json
{
  "Logging": { "LogLevel": { "Default": "Information" } },
  "Fathom": {
    "Environments": {
      "lab": {
        "Scopes": {
          "dallas": {
            "Targets": {
              "fan-1": { "Address": "10.0.0.5" },
              "fan-2": { "Address": "10.0.0.6" }
            }
          }
        },
        "Targets": { "core-1": { "Address": "10.0.0.1", "Community": "private" } }
      }
    }
  }
}
```

<!-- snippet: inject-devices-appsettings -->
```csharp
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddFathom();                                    // the tree: appsettings.json's Fathom section
builder.Services.AddSnmpClient<AcmeFanMib.Client>();           // ACME-FAN-MIB's client, keyed by any device's name
```

`AddFathom()` binds the host's `Fathom` section and follows it as the host reloads it; `AddSnmpClient<T>()` makes the
module's client injectable by the name of any device the section declares.

## 2. Or declare them in code

The same tree, on the service collection. The verbs write the same configuration the file does, so code and a file
layer — a file for the estate, code for what one deployment adds:

<!-- snippet: inject-devices-in-code -->
```csharp
services.AddFathom(snmp => snmp.Environment("lab", lab => lab
    .Scope("dallas", dallas => dallas
        .Target("fan-1", "10.0.0.5")
        .Target("fan-2", "10.0.0.6"))
    .Target("core-1", "10.0.0.1", core => core.WithCommunity("private"))));
services.AddSnmpClient<AcmeFanMib.Client>();
```

Verified by `MibClientTests.Every_part_of_the_tree_injects_from_a_code_first_setup`, which declares this tree over
devices served on loopback and injects every part below; `MibClientTests.The_appsettings_example_on_the_injection_page_composes`
binds §1's JSON, as it stands on this page, into the same tree.

## 3. Inject one device

Its typed client, by the device's name — the module's objects as methods, what arrives named by the module:

<!-- snippet: inject-devices-client -->
```csharp
public sealed class FanMonitor([FromKeyedServices("fan-1")] AcmeFanMib.Client fan)
{
    public async Task<uint> SpeedAsync(int tray, int slot) => (await fan.GetAcmeFanEntryAsync(tray, slot)).AcmeFanSpeed;
}
```

Its channel, untyped — any object, named as far as the MIB knows; the device needs no compiled module:

<!-- snippet: inject-devices-channel -->
```csharp
public sealed class Inventory([FromKeyedServices("core-1")] ISnmpChannel core)
{
    public async Task<string> NameAsync() => (await core.GetVariablesAsync(["sysName"])).Get<string>("sysName");
}
```

Its node in the tree — the device as the tree settled it (reach, policies, branches), to watch what the configuration polls:

<!-- snippet: inject-devices-node -->
```csharp
public sealed class FanWatch([FromKeyedServices("fan-1")] IFathomTargetNode fan)
{
    public IAsyncEnumerable<SnmpRowSample<AcmeFanMib.AcmeFanEntry>> Speeds() => fan.Watch(AcmeFanMib.AcmeFanTable);   // what its Variables poll
}
```

The client and the channel a device in the tree hands out read over the node's own channel and borrow it: a container
scope that disposes what it resolved leaves the wire the tree polls over.

## 4. Inject a site, or every device

An environment by its name; a site is its indexer, and a site is its targets, so its clients are LINQ beside the one
read that answers once per target:

<!-- snippet: inject-devices-site -->
```csharp
public sealed class SiteReport([FromKeyedServices("lab")] IFathomEnvironment lab)
{
    public async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry>>> FansAsync()
        => await lab["dallas"].GetAsync(AcmeFanMib.AcmeFanTable);                                       // one read, one answer per fan

    public Dictionary<string, AcmeFanMib.Client> Clients()
        => lab["dallas"].ToDictionary(target => target.Name, target => target.GetClient<AcmeFanMib.Client>());   // a client per fan
}
```

The root is every environment at once — one read across the whole estate, answered per target:

<!-- snippet: inject-devices-everything -->
```csharp
public sealed class Estate(FathomEnvironments environments)
{
    public async Task<IReadOnlyDictionary<string, string>> NamesAsync() => await environments.GetAsync(SnmpV2Mib.SysName);   // every target, by name
}
```

## 5. A device outside your environments

A bench device, a jump host, a box someone plugs in: a target declared in code (the top-level `Targets:` a file can
also say), injected by its name, with no variable pulling it. A typed client gets one with its name; a decorator on the
returned builder wraps that device's channels only:

<!-- snippet: inject-devices-outside -->
```csharp
services.AddSnmpClient<AcmeFanMib.Client>("bench", "10.9.0.5")     // [FromKeyedServices("bench")] AcmeFanMib.Client
    .AddDecorator(channel => channel.AsReadOnly());
services.AddSnmpTarget("uplink", "10.0.0.254");                      // [FromKeyedServices("uplink")] ISnmpChannel
```

A name means one device — the container refuses a name two targets share when it is resolved, and says so for a name
none has.

## 6. Endpoints in ASP.NET Core

A device fixed in code is a keyed parameter; a device chosen by the route is a lookup in the tree, which is a keyed
collection — `Targets` and a site's indexer answer by name, and `TryGetValue` is the 404:

<!-- snippet: inject-devices-endpoints -->
```csharp
WebApplication app = builder.Build();
app.MapFathom();                                               // the built-in tree, reads and data plane

app.MapGet("/core/name", async ([FromKeyedServices("core-1")] ISnmpChannel core) =>
    (await core.GetVariablesAsync(["sysName"])).Get<string>("sysName"));

app.MapGet("/fans/{name}/{tray:int}/{slot:int}", async (string name, int tray, int slot, FathomEnvironments environments) =>
    environments.Targets.TryGetValue(name, out IFathomTargetNode? node)
        ? Results.Ok((await node.GetClient<AcmeFanMib.Client>().GetAcmeFanEntryAsync(tray, slot)).AcmeFanSpeed)
        : Results.NotFound());

app.MapGet("/sites/{site}/speeds", async (string site, [FromKeyedServices("lab")] IFathomEnvironment lab) =>
    lab.TryGetValue(site, out IFathomScope? scope)
        ? Results.Ok((await scope.GetAsync(AcmeFanMib.AcmeFanTable)).ToDictionary(fan => fan.Key, fan => fan.Value.Values.Select(row => row.AcmeFanSpeed).ToArray()))
        : Results.NotFound());

app.Run();
```

An endpoint answers what JSON can say: a typed table is keyed by its INDEX — `(tray, slot)` here — so it is projected
to plain values before it is returned.

## Next steps

- [MIBs as types](../reference/mibs-as-types.md#a-module-is-a-client) — the module client, by hand and from the tree.
- [Composition](../concepts/composition.md) — what the container adds, and the same graph built by hand.
- [Serve the context over HTTP](serve-over-http.md) — `MapFathom()` and its authorization.
