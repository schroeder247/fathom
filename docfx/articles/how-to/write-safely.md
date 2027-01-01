# Write safely

`SetAsync(object, value)` sends a typed write and returns the value in the response. A successful
SET echoes the submitted bindings. Use a separate GET to check the resulting state, especially
for objects that change as a side effect of the SET.

`SetAsync(bindings)` returns a stream. Enumerating it starts the write, and enumerating it again
can send another SET. Use `AsReadOnly()` or `WithinSubtree(...)` to limit writes before they
reach the exchange.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `channel`, `factory`, `target`.

- **Minimum:** one `ISnmpChannel`.
- **Fits into:** every channel a container mints, through `AddSnmpChannelDecorator` (step 7) — see
  [Write handlers and decorators](handlers-and-decorators.md).

## 1. Write one object

<!-- snippet: write-safely-one-object -->
```csharp
string now = await channel.SetAsync(SnmpV2Mib.SysName, "edge-9");     // one SET, typed by the MIB, awaited
Console.WriteLine($"sysName.0 is now {now}");
```

A cell takes its row's INDEX, and its column's type: `await channel.SetAsync(IfMib.IfAdminStatus, Oid.Parse("3"),
IfMib.IfAdminStatusValue.Down)` sends the number 2, and a `[Flags]` BITS column goes out as its octets. The
examples below use `SetAsync` with `newName`, the same write as a raw binding: `sysName.0` as an OCTET STRING.

Output:

```text
sysName.0 is now edge-9
```

## 2. Handle a refused write

An agent that refuses answers with an error-status, and the channel raises `SnmpErrorException` naming the
status and the index of the varbind that failed. A device that does not answer raises
`SnmpUnreachableException`. Both are `SnmpException`, which is what a caller filters on.

<!-- snippet: write-safely-refused -->
```csharp
try
{
    await foreach (SnmpVariableSample _ in channel.SetAsync([newName])) { }
}
catch (SnmpErrorException refused)
{
    Console.WriteLine($"the agent refused: {refused.Message}");
}
```

## 3. Put related changes in one PDU

Put related bindings in one request. Fathom validates them against one twin revision and
publishes the changes together. A rejected binding leaves the twin unchanged. See
[SET processing](https://www.rfc-editor.org/rfc/rfc3416.html#section-4.2.5) and
[AgentX transaction boundaries](agentx.md#write-through-a-subagent).

<!-- snippet: write-safely-one-pdu -->
```csharp
await foreach (SnmpVariableSample _ in channel.SetAsync(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("edge-9")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("DC1 rack A")),
])) { }
```

## 4. Write many devices at once

On a scope or environment, the same call targets each device beneath it and returns the
response values by device name.

<!-- snippet: write-safely-many -->
```csharp
try
{
    IReadOnlyDictionary<string, string> contacts = await environment.SetAsync(SnmpV2Mib.SysContact, "noc@example.net");
    Console.WriteLine($"{contacts.Count} devices written");
}
catch (FathomSetException partly)
{
    foreach ((string device, Exception why) in partly.Failures) Console.WriteLine($"{device}: {why.Message}");
    Console.WriteLine($"written: {string.Join(", ", partly.Written)}");
}
```

Each device receives a separate SET. A failure at one device does not roll back the others.
After trying the devices, `FathomSetException` reports any `Failures` and lists the devices
that acknowledged the write in `Written`. A device may have applied a write and lost the reply.
Read the value back before deciding whether to retry.

A read leaves out a device that failed and a write does not, because a device missing from the answer would read as
one that was written. To see each outcome as it arrives, or to put several objects in each device's SET, enumerate
`site.SetAsync(bindings)`: a device that failed answers a sample whose `Failure` says why.

## 5. Make a level that cannot write

`AsReadOnly` is a decorator: reads pass through, a SET is refused with `SnmpRefusedException` before it is
encoded.

<!-- snippet: write-safely-read-only -->
```csharp
ISnmpChannel readOnly = factory.Create(target).AsReadOnly();

try
{
    await foreach (SnmpVariableSample _ in readOnly.SetAsync([newName])) { }
}
catch (SnmpRefusedException refused)
{
    Console.WriteLine(refused.Message);
}
```

Output:

```text
'core-1' is a read-only channel; SET is refused
```

`SnmpRefusedException` is not the agent's answer and not a transport failure: it is this process's own
policy, and retrying never changes it.

The same call guards any level, and holds for everything you reach from it — a scope, a target, a branch, a module
client:

<!-- snippet: write-safely-read-only-site -->
```csharp
IFathomScope dallas = environment["dallas"].AsReadOnly();

string name = await dallas["core-1"].GetAsync(SnmpV2Mib.SysName);               // reads as before
try
{
    await dallas["core-1"].SetAsync(SnmpV2Mib.SysName, "edge-9");               // refused, however far down
}
catch (SnmpRefusedException refused)
{
    Console.WriteLine($"{name}: {refused.Message}");
}
```

What comes back is a view. Whoever holds the environment itself can still write, so hand out the guarded one, or
apply the rule to every channel ([step 7](#7-apply-the-rule-to-every-channel-the-container-mints)).

## 6. Confine a channel or a level to a subtree

`WithinSubtree` refuses, rather than filters, anything outside the subtrees it was given — a read, a walk
or a write:

<!-- snippet: write-safely-subtree -->
```csharp
ISnmpChannel confined = factory.Create(target).WithinSubtree("system");

try
{
    await foreach (SnmpVariableSample _ in confined.WalkAsync("ifTable")) { }
}
catch (SnmpRefusedException refused)
{
    Console.WriteLine(refused.Message);
}
```

## 7. Apply the rule to every channel the container mints

`services` is the application's `IServiceCollection`, before it is built:

<!-- snippet: write-safely-every-channel -->
```csharp
services.AddFathom().AddSnmpChannelDecorator(channel => channel.AsReadOnly());
```

Every channel from `ISnmpChannelFactory` — the tree's and a cmdlet's alike — is read-only from then on.

## 8. Require encryption for writes

At v3, a target with a user whose privacy protocol is set speaks authPriv, and a write travels encrypted.
See [Use SNMPv3](snmpv3.md).

## 9. Create and delete conceptual table rows (`RowStatus`, `StorageType`, `TestAndIncr`)

Send the row's initial values and its `RowStatus` in one SET. Fathom checks required columns and
active-row restrictions for both `SNMP-TARGET-MIB` tables. Other tables use the generic
[RowStatus transitions](https://www.rfc-editor.org/rfc/rfc2579.html#section-2). Read the row back
with a GET to see its new state. A successful SET echoes the submitted values.

- **`RowStatus`:** send `createAndGo(4)` with all required columns to create an `active(1)` row atomically,
  `createAndWait(5)` to stage a `notInService(2)` (or `notReady(3)` when incomplete) row, or `destroy(6)` to remove a
  row. Writing `notReady(3)` directly returns `wrongValue`; creating an existing row or activating a missing one
  returns `inconsistentValue`.
- **`StorageType`** protects `permanent(4)` and `readOnly(5)` rows from destruction
  (`inconsistentValue`). Assigning a protected storage type or changing one gives `wrongValue`.
  Other writes to a read-only row can return `notWritable`.
- **`TestAndIncr`:** advisory spin-locks (such as `snmpSetSerialNo.0` if served by the agent) succeed only when the SET carries the current
  value, advancing it by one (wrapping at `2147483647` to `0`) within the same atomic SET revision.

See [Serve an agent](serve-an-agent.md) and [RFC conformance](../reference/rfc-conformance.md) for the exact rules.

## Next steps

- [Write handlers and decorators](handlers-and-decorators.md)
- [Control access (VACM)](access-control.md)
