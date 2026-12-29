# 5. AddSnmp and keyed clients

In an application, a container composes the same parts, as `AddHttpClient` does for HTTP. `AddSnmp()` registers one
engine, the channel factory, the MIB and the config graph, and every device the graph declares as a keyed
channel. `AddClient<T>()` adds a keyed module client for each of them. No tree, no polling: only the devices.

## Prerequisites

The [Setup](index.md#setup) devices. The code needs `using Fathom;`, `using Fathom.Mibs;` and
`using Microsoft.Extensions.DependencyInjection;`, with a reference to `Fathom.Snmp.Hosting`.

## Register the devices

# [C#](#tab/csharp)

<!-- snippet: parts-add-snmp -->
```csharp
var services = new ServiceCollection();
services.AddSnmp(snmp => snmp
        .Target("core-1", "127.0.0.1:17161")
        .Target("core-2", "127.0.0.1:17162"))
    .AddClient<SnmpV2Mib.Client>()
    .ConfigureChannelDefaults(channel => channel.AsReadOnly());
await using ServiceProvider provider = services.BuildServiceProvider();
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: parts-add-snmp -->
```yaml
Fathom:                                   # AddSnmp() binds this section; the client and the channel defaults are code
  Targets:
    core-1: { Address: 127.0.0.1:17161 }
    core-2: { Address: 127.0.0.1:17162 }
```

---

`ConfigureChannelDefaults` wraps every channel the container mints, as `ConfigureHttpClientDefaults` does: here every
device is read-only.

## Resolve a client by name

<!-- snippet: parts-add-snmp-read -->
```csharp
SnmpV2Mib.Client core2 = provider.GetRequiredKeyedService<SnmpV2Mib.Client>("core-2");
Console.WriteLine(await core2.GetSysNameAsync());
```

Output:

```text
core-2
```

The key is the device's name. A client and a channel are one view per name for the container's life: they own
nothing, and follow the config when it reloads.

## Inject them

Put `Inventory` at the end of `Program.cs`. To run the injection example, replace the original
`await using ServiceProvider provider = …` line and the direct lookup above with the registration,
provider and lookup block below. Register `Inventory` before building the provider.

<!-- snippet: parts-add-snmp-inject -->
```csharp
public sealed class Inventory([FromKeyedServices("core-1")] SnmpV2Mib.Client core, [FromKeyedServices("core-2")] ISnmpChannel edge)
{
    public async Task<string> NamesAsync()
        => $"{await core.GetSysNameAsync()}, {(await edge.GetVariablesAsync(["sysName"])).Get<string>("sysName")}";
}
```

<!-- snippet: parts-add-snmp-resolve -->
```csharp
services.AddSingleton<Inventory>();
await using ServiceProvider provider = services.BuildServiceProvider();
Console.WriteLine(await provider.GetRequiredService<Inventory>().NamesAsync());
```

Output:

```text
core-1, core-2
```

## Next steps

- [6. Lift into an environment](06-lift-into-an-environment.md): the same devices in a tree.
- [Inject devices into an app](../how-to/inject-devices.md): keyed devices in ASP.NET Core.
- [The config file](../reference/config-file.md): every key `Targets:` takes.
