# 1. Read a device

The first read goes through the front door: a configuration names the device, a context realises it, and the device
is read by name. Everything after this step adds to these few lines; nothing replaces them.

## Prerequisites

The [Setup](index.md#setup) block: `core-1` served on `127.0.0.1:17161`. The page's code needs `using Fathom;`, and
`using Fathom.Mibs;` for the typed read.

## Name the device

A configuration says where a device is and how it is reached. Here it is one environment, `lab`, whose community
every target beneath inherits, and one target in it:

# [C#](#tab/csharp)

<!-- snippet: tutorial-read-a-device-configuration -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab.WithCommunity("public")
        .Target("core-1", "127.0.0.1:17161"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-read-a-device-configuration -->
```yaml
Fathom:
  Environments:
    lab:
      Community: public          # said once: every target beneath inherits it
      Targets:
        core-1:
          Address: 127.0.0.1:17161
```

---

## Read it by name

`FathomContext.From` realises the configuration: the environment tree, the MIB that names every object, and the
sockets every read shares. `context.Environments.Targets["core-1"]` is the device wherever the tree put it, and
`GetVariablesAsync` reads any objects by name in one request:

<!-- snippet: tutorial-read-a-device-read -->
```csharp
await using FathomContext context = FathomContext.From(configuration);
IFathomTargetNode core = context.Environments.Targets["core-1"];

SnmpVariableSet system = await core.GetVariablesAsync(["sysName", "sysDescr", "sysUpTime"]);
Console.WriteLine($"{system.Get<string>("sysName")}: {system.Get<string>("sysDescr")}, up {system.Get<TimeSpan>("sysUpTime")}");
```

Output:

```text
core-1: lab switch core-1, up 00:20:34.5600000
```

A name means every instance it names: `sysName` is its one instance, `sysName.0`. `Get<T>` converts by the SMI type,
so `TimeTicks` comes back as a `TimeSpan`, a counter as a number and an `OCTET STRING` as text. A device that does not
answer within the target's `Timeout` is asked again `Retries` times, then the read throws `SnmpUnreachableException`.

## Read it typed

The standard modules ship as C# types (`Fathom.Mibs`), so a read can say what it means and get the type back with no
string at all:

<!-- snippet: tutorial-read-a-device-typed -->
```csharp
string name = await core.GetAsync(SnmpV2Mib.SysName);
int interfaces = await core.GetAsync(IfMib.IfNumber);
Console.WriteLine($"{name} has {interfaces} interfaces");
```

Output:

```text
core-1 has 2 interfaces
```

## What you have

`core` is a node of the tree, and every node reads the same way: `GetVariablesAsync`, `GetAsync`, `WalkAsync`,
`GetTableAsync` and `GetSubtreeAsync`, on one device or, in the next step, on a whole environment at once. Channels, OIDs
and the exchange are underneath, and you never had to name them; [step 10](10-channels-by-hand.md) opens that
layer for when you want to build on it directly.

## Next steps

[2. The environment](02-the-environment.md): many devices as one tree, read with the same verbs.
