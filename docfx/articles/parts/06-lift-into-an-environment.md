# 6. Lift into an environment

`AddFathom()` is `AddSnmp()` plus the environment: the devices grouped into a tree of scopes, with monitors, the data
plane, watches and policies on top. Nothing below changes. A keyed client now reads over the tree's own channel for its
name, so it shares the tree's breaker and settled reach.

## Prerequisites

The [Setup](index.md#setup) devices. The code needs `using Fathom;`, `using Fathom.Mibs;` and
`using Microsoft.Extensions.DependencyInjection;`, with a reference to `Fathom.Snmp.Environment`.

## Add the tree

# [C#](#tab/csharp)

<!-- snippet: parts-lift -->
```csharp
var services = new ServiceCollection();
services.AddFathom(snmp => snmp.Environment("lab", lab => lab
    .Scope("core", core => core
        .Target("core-1", "127.0.0.1:17161")
        .Target("core-2", "127.0.0.1:17162"))
    .Target("edge-1", "127.0.0.1:17163")));
services.AddSnmp().AddClient<SnmpV2Mib.Client>();
await using ServiceProvider provider = services.BuildServiceProvider();
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: parts-lift -->
```yaml
Fathom:                                   # AddFathom() binds this section; the client is code
  Environments:
    lab:
      Scopes:
        core:
          Targets:
            core-1: { Address: 127.0.0.1:17161 }
            core-2: { Address: 127.0.0.1:17162 }
      Targets:
        edge-1: { Address: 127.0.0.1:17163 }
```

---

## Read a device, then a scope

<!-- snippet: parts-lift-read -->
```csharp
SnmpV2Mib.Client core1 = provider.GetRequiredKeyedService<SnmpV2Mib.Client>("core-1");   // the tree's channel now
Console.WriteLine(await core1.GetSysNameAsync());

FathomEnvironments environments = provider.GetRequiredService<FathomEnvironments>();
foreach ((string name, string sysName) in await environments["lab"]["core"].GetValueAsync(SnmpV2Mib.SysName))
    Console.WriteLine($"{name}: {sysName}");
```

Output:

```text
core-1
core-1: core-1
core-2: core-2
```

The client reads one device. A scope reads every target beneath it in one call, and answers by target name.

## Next steps

You have climbed every layer. From here the [first tutorial](../tutorial/index.md) takes over at the top: an
environment watched, served, exported and kept.

- [The model](../concepts/model.md): what the tree is.
- [Watch the environment](../tutorial/05-watch.md): monitors and the data plane.
