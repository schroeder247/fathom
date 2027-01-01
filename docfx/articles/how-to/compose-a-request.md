# Compose a request

One read is one verb at any depth of the tree: a target, a scope, the whole environment — and the channel
beneath them. What
changes is how far the request travels and where the answers are stamped from. This page is the read verbs
and the shapes they return.

## Prerequisites

The Setup block every how-to on this site starts from, with `using Fathom;` and `using Fathom.Snmp;`. The
config is one target — in code, or the YAML a file says for the same thing:

# [C#](#tab/csharp)

<!-- snippet: compose-a-request-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab.Target("core-1", "10.0.0.1", target => target.WithCommunity("public")));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: compose-a-request-configuration -->
```yaml
Fathom:
  Environments:
    lab:
      Targets:
        core-1: { Address: 10.0.0.1, Community: public }
```

---

A host over it, and the names it answers in (from a file, `FathomHost.From(section)` takes the bound
`Fathom` section instead — see [Configure from a file](../tutorial/06-configure-from-a-file.md)):

<!-- snippet: compose-a-request-setup -->
```csharp
await using FathomHost fathom = FathomHost.From(config);

IFathomTargetNode core = fathom.Environments.Targets["core-1"];   // the device, by its name
SnmpMib mib = fathom.Mib;                                         // the names the host resolves against
```

A page that writes, decorates or builds exchanges works a layer down, on the channel the target reads
through (see [Channels by hand](../tutorial/10-channels-by-hand.md)). To speak SNMP over TCP (RFC 3430) instead of UDP,
pass a `TcpSnmpExchange` as shown in [Serve an agent §8](serve-an-agent.md#8-serve-over-tcp):

<!-- snippet: compose-a-request-setup-channel -->
```csharp
ISnmpChannelFactory factory = fathom.Channels;        // mints channels over the host's one socket set
SnmpTarget target = core.Target;
await using ISnmpChannel channel = factory.Create(target);
```

- **Minimum:** a host and one target node; §1 to §3 read one device.
- **Fits into:** the same verbs on a scope and the environment (§4), which is where a config's
  targets live — see [The environment](../tutorial/02-the-environment.md).

## 1. Read several objects in one PDU

`GetVariablesAsync` takes any number of objects, asks for them in one GET, and hands back an `SnmpVariableSet`:
keyed by OID, typed by the MIB, readable by name.

<!-- snippet: compose-a-request-read-several -->
```csharp
SnmpVariableSet read = await core.GetVariablesAsync(["sysName", "sysUpTime", "sysContact"]);

Console.WriteLine($"{read.Get<string>("sysName")} up {read.Get<TimeSpan>("sysUpTime")}");
```

Output:

```text
core-1 up 00:20:34.5600000
```

A name resolves through the host's MIB, and means every instance it names: a scalar's
name is its one instance (`sysName` reads `sysName.0`), a column's or a table's is every row. A dotted OID works
anywhere a name does. The set is keyed by instance and looked up by the same names — `read.Get<string>("sysName")`
finds the scalar's one instance, and a row is named by its index (`ifDescr.2`);
`TryGet<T>` is the non-throwing form, and `read.Entries` is the set as a list of `SnmpVariableEntry`.

A single call can produce several GET requests. Fathom starts with a 1,472-byte target, the
receive size [RFC 3417 §3.2](https://www.rfc-editor.org/rfc/rfc3417.html#section-3.2) recommends
for UDP, and uses a smaller USM peer limit when advertised. This does not guarantee that packets
fit every path without fragmentation.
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
await foreach (SnmpVariableSample sample in core.GetAsync([mib.Reference("sysName"), mib.Reference("ifNumber")]))
    Console.WriteLine($"{sample.Object.Name} = {sample.Value} at {sample.At:HH:mm:ss}");
```

Output:

```text
sysName.0 = core-1 at 18:07:46
ifNumber.0 = 2 at 18:07:46
```

`SnmpObjectReference` is what every verb takes: a name (`mib.Reference("sysName")`) or an OID, and a
string converts to it implicitly, which is why `GetVariablesAsync(["sysName"])` needs no ceremony.

## 3. Snapshot a branch

`GetSubtreeAsync` walks a subtree and materializes it as one `SnmpVariableSet`, the shape you diff, serve or
export:

<!-- snippet: compose-a-request-snapshot -->
```csharp
SnmpVariableSet system = await core.GetSubtreeAsync("system");
SnmpVariableSet later = await core.GetSubtreeAsync("system");

foreach (SnmpVariableDelta change in system.Diff(later).Changed)
    Console.WriteLine(change);                          // sysUpTimeInstance: 00:20:34.57 → 00:20:34.58
```

A walk that streams is `WalkAsync` — see [Walk a subtree and read tables](walk-and-tables.md).

## 4. Run the same request at any depth

Every node of the tree is an `ISnmpQueryable`: the target node above, its scope, the environment. The verb is
the same; the request fans out to every target beneath, and each sample is stamped with where it came from.

<!-- snippet: compose-a-request-any-depth -->
```csharp
FathomEnvironments environment = fathom.Environments;

await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName"]))
    Console.WriteLine($"{sample.Environment}/{sample.Target}: {sample.Value}");

SnmpVariableSetCollection systems = await environment.GetSubtreeAsync("system");   // one set per target, by name
Console.WriteLine(systems["core-1"].Get<string>("sysDescr"));
```

Output:

```text
lab/core-1: core-1
cookbook switch core-1
```

`environment.Where(target => ...)` narrows to a scope with the same verbs, and `environment.Scopes["dc-a"]`
is a scope the config declared — see the [Cookbook](../cookbook.md), recipes 4 and 5.

## Options

| Word | Where | Meaning |
| --- | --- | --- |
| `Timeout`, `Retries` | the environment, a scope, a target's `Channel` | how long one exchange may take and how many retransmits follow silence; the nearest word wins |
| `Community`, `Version`, `User` | a target | how the target is spoken to |
| `Mibs` | the configuration root | the corpus every name resolves against, beyond the embedded standard set |

The words are the same in code (`.WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1)`) and in a config
(`Timeout: 00:00:02`, `Retries: 1`) — see [the config file](../reference/config-file.md).

## Next steps

- [Walk a subtree and read tables](walk-and-tables.md)
- [Write safely](write-safely.md)
- [Add resilience](resilience.md)
