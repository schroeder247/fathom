# One set of verbs, at every level

A channel to one device and an environment of thousands have the same verbs, take the same MIB types and keep the same
guards. What changes is how many devices are beneath the thing you hold. This page shows where you can start, and what
each verb does there.

## Where to start

| Start from | When | You get it from |
| --- | --- | --- |
| a channel, `ISnmpChannel` | one device, no configuration: a script, a tool, your own SDK | `engine.CreateChannel(target)` |
| a module client, `IfMib.Client` | one device, one MIB, its objects as methods | `new IfMib.Client(channel)`, `target.GetClient<IfMib.Client>()`, or injected |
| a target, a scope or an environment | devices a configuration declares | `FathomContext.From(configuration)`, or `AddFathom()` in a host |
| a scope composed by hand | several devices, no configuration | `FathomScope.Of(name, targets)` |

The command line and the PowerShell module start from the same public types, so anything they do your code can do too.

## The verbs

| Verb | On one device | On a scope or an environment |
| --- | --- | --- |
| `GetAsync(object)` | the value, the row, or the table | the same by device name; a device that did not answer has no entry |
| `GetOrDefaultAsync(object)` | the value, or `null` when the device does not have the object | the same as `GetAsync`: a device without the object has no entry |
| `SetAsync(object, value)` | what the device now holds | what each device now holds; `FathomSetException` names the ones that failed and the ones written |
| `Watch(object)` | each poll's value or rows | the same, stamped with the device |
| `AsReadOnly()`, `WithinSubtree(oid)` | that device, guarded | everything beneath, guarded |

A failure follows the same split. One device is request and reply, so a failure throws an `SnmpException` that names
the device. A scope answers per device: in the untyped stream a device that failed says so as samples
(`sample.IsFailure`, `sample.Failure`; `sample.TryGetValue(out var value)` is true only for a value), and the typed
verbs leave it out. A mistake in your own code beneath a scope, such as a disposed object, is thrown and never said as
a missing device, and so is a device this process had no room to ask (`SnmpOverloadedException`).

`object` is a MIB type: `SnmpV2Mib.SysName`, `IfMib.IfTable`, or one from a `.mib` file in your project
([MIBs as types](../reference/mibs-as-types.md)). A name or an OID works too, untyped, with `GetVariablesAsync(["sysName"])`.

## One device

<!-- snippet: every-level-channel -->
```csharp
await using var engine = new SnmpEngine();
await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "private" });

string name = await channel.GetAsync(SnmpV2Mib.SysName);                                        // one device answers a value
string held = await channel.SetAsync(SnmpV2Mib.SysContact, "noc@example.net");                  // what it holds now
await foreach (SnmpRowSample<IfMib.IfEntry> port in channel.Watch(IfMib.IfTable, TimeSpan.FromSeconds(30)))
    Console.WriteLine($"{port.Row.IfDescr} is {port.Row.IfOperStatus}");
```

## Every device beneath

<!-- snippet: every-level-environment -->
```csharp
FathomEnvironment site = context.Environments["lab"];

IReadOnlyDictionary<string, string> names = await site.GetAsync(SnmpV2Mib.SysName);              // every device beneath, by its name
try
{
    await site.SetAsync(SnmpV2Mib.SysContact, "noc@example.net");
}
catch (FathomSetException partly)                                                                // some took it, some did not: which, and why
{
    foreach ((string device, Exception why) in partly.Failures) Console.WriteLine($"{device}: {why.Message}");
}

await foreach (SnmpRowSample<IfMib.IfEntry> port in site.Watch(IfMib.IfTable))                   // the poll its Variables declare
    Console.WriteLine($"{port.Target} {port.Row.IfDescr} is {port.Row.IfOperStatus}");
```

A write is tried on every device at once. One refusal does not stop the others, and it cannot be missed: the call throws,
with an answer for each device.

A result keyed by name needs one device per name. Two sites may each have a `core-1`, and then a read across both would have
to choose, so it is refused before anything is sent, naming both paths (`acme/core-1`, `globex/core-1`). Read one scope at a
time, or stream samples, which say the environment and scope they came from.

## Composed by hand

<!-- snippet: every-level-by-hand -->
```csharp
await using FathomScope dallas = FathomScope.Of("dallas", [new FathomTargetNode(core1.Target, core1), new FathomTargetNode(core2.Target, core2)]);

IReadOnlyDictionary<string, string> names = await dallas.GetAsync(SnmpV2Mib.SysName);
IFathomScope readOnly = dallas.AsReadOnly();                                                     // holds for both devices, and for clients they mint
```

## Who says how often

Under a configuration, `Variables` say what is polled and how often, so `site.Watch(IfMib.IfTable)` joins that poll. Watching
what nothing polls is an error that spells out the variable to add. A part used by itself has no configuration to say it,
so the call does: `channel.Watch(IfMib.IfTable, TimeSpan.FromSeconds(30))`. Either way, everyone watching the same thing on
one device shares one poll.

## Next

- [MIBs as types](../reference/mibs-as-types.md): what the build makes of a MIB, traps included.
- [How watching works](watching.md): the tick, the plan and the data plane.
- [Write safely](../how-to/write-safely.md): guards, and what a refused write says.
- [Components, used alone](components.md): every part beneath these, on its own.
