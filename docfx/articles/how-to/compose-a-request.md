# Compose a request

One read is one verb at any depth of the tree: a channel, a target, a scope, the whole environment. What
changes is how far the request travels and where the answers are stamped from. This page is the read verbs
and the shapes they return.

## Prerequisites

The Setup block every how-to on this site starts from — with `using Fathom;` and `using Fathom.Snmp;`, a
context over one target and the names it answers in:

<!-- snippet: compose-a-request-setup -->
```csharp
using FathomContext context = FathomContext.From(new FathomConfiguration()
    .Environment("lab", lab => lab.Target("core-1", "10.0.0.1", target => target.WithCommunity("public"))));

ISnmpChannelFactory factory = context.Channels;        // mints channels over the context's one socket set
SnmpMib mib = context.Mib;                             // the names the context resolves against
SnmpTarget target = context.Environments.Targets["core-1"].Target;
await using ISnmpChannel channel = factory.Create(target);
```

- **Minimum:** one `ISnmpChannel` — §1 to §3 need no environment.
- **Fits into:** the same verbs on a target node, a scope and the environment (§4), which is where a
  configuration's targets live — see [The environment](../tutorial/04-the-environment.md).

## 1. Read several objects in one PDU

`ReadAsync` takes any number of objects, asks for them in one GET, and hands back an `SnmpVariableSet`:
keyed by OID, typed by the MIB, readable by name.

<!-- snippet: compose-a-request-read-several -->
```csharp
SnmpVariableSet read = await channel.ReadAsync(["sysName.0", "sysUpTime.0", "sysContact.0"]);

Console.WriteLine($"{read.Get<string>("sysName.0")} up {read.Get<TimeSpan>("sysUpTime.0")}");
```

Output:

```text
core-1 up 00:20:34.5600000
```

A name resolves through the MIB the channel was minted with; a dotted OID works anywhere a name does.
`TryGet<T>` is the non-throwing form, and `read.Entries` is the set as a list of `SnmpVariableEntry`.

"One GET" is one PDU for as many objects as fit RFC 3417's 1472 bytes — the size a datagram crosses an
Ethernet path in without fragmenting, and the smaller of that and the engine's own `msgMaxSize` at v3.
Three hundred objects are a few PDUs, asked one after another and answered in the order they were asked,
exactly as one GET would be. An agent that still answers `tooBig` is asked again for half as much, and the
rest of the read keeps to the size that fitted (event 1107). A request that cannot be made smaller and
will not fit a datagram — one enormous binding, or a SET, which is one transaction — is refused as
`SnmpMessageSizeException` before anything is sent.

## 2. Stream the answers instead of collecting them

`GetAsync` is the same request as a stream of `SnmpVariableSample`: the first varbind is yours before the
last is decoded, and every sample carries the object, the value and the time it was read.

<!-- snippet: compose-a-request-stream -->
```csharp
await foreach (SnmpVariableSample sample in channel.GetAsync([mib.Reference("sysName.0"), mib.Reference("ifNumber.0")]))
    Console.WriteLine($"{sample.Object.Name} = {sample.Value} at {sample.At:HH:mm:ss}");
```

Output:

```text
sysName.0 = core-1 at 18:07:46
ifNumber.0 = 2 at 18:07:46
```

`SnmpObjectReference` is what every verb takes: a name (`mib.Reference("sysName.0")`) or an OID, and a
string converts to it implicitly, which is why `ReadAsync(["sysName.0"])` needs no ceremony.

## 3. Snapshot a branch

`SnapshotAsync` walks a subtree and materializes it as one `SnmpVariableSet`, the shape you diff, serve or
export:

<!-- snippet: compose-a-request-snapshot -->
```csharp
SnmpVariableSet system = await channel.SnapshotAsync("system");
SnmpVariableSet later = await channel.SnapshotAsync("system");

foreach (SnmpVariableDelta change in system.Diff(later).Changed)
    Console.WriteLine(change);                          // sysUpTimeInstance: 00:20:34.5700000 → 00:20:34.5800000
```

A walk that streams is `WalkAsync` — see [Walk a subtree and read tables](walk-and-tables.md).

## 4. Run the same request at any depth

Every node of the tree is an `ISnmpQueryable`: the target node, its scope, the environment. The verb is the
same; the request fans out to every target beneath, and each sample is stamped with where it came from.

<!-- snippet: compose-a-request-any-depth -->
```csharp
SnmpEnvironments environment = context.Environments;

await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName.0"]))
    Console.WriteLine($"{sample.Environment}/{sample.Target}: {sample.Value}");

SnmpVariableSetCollection systems = await environment.SnapshotAsync("system");   // one set per target, by name
Console.WriteLine(systems["core-1"].Get<string>("sysDescr.0"));
```

Output:

```text
lab/core-1: core-1
cookbook switch core-1
```

`environment.Where(target => ...)` narrows to a scope with the same verbs, and `environment.Scopes["dc-a"]`
is a scope the configuration declared — see the [Cookbook](../cookbook.md), recipes 4 and 5.

## Options

| Word | Where | Meaning |
| --- | --- | --- |
| `Timeout`, `Retries` | the environment, a scope, a target's `Channel`, a profile | how long one exchange may take and how many retransmits follow silence; the nearest word wins |
| `Community`, `Version`, `User` | a target | how the target is spoken to |
| `Mibs` | the configuration root | the corpus every name resolves against, beyond the embedded standard set |

The words are the same in code (`.WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1)`) and in a configuration
(`Timeout: 00:00:02`, `Retries: 1`) — see [the configuration file](../reference/config-file.md).

## Next steps

- [Walk a subtree and read tables](walk-and-tables.md)
- [Write safely](write-safely.md)
- [Add resilience](resilience.md)
