# Write safely

A write is one awaited call: `SetAsync(object, value)` sends the value as the MIB types it and answers what the
agent now holds. It is the same call at every level, and it writes every device beneath the level you call it on.
`SetAsync(bindings)` is the protocol's own form: bindings in, the Response streamed back like every read, and like
every stream it sends nothing until it is enumerated. The safety comes from composition — a channel, a site or an
environment that cannot write, or is confined to a subtree — refused by the SDK before a datagram leaves, never
filtered silently.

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

One `SetAsync` call is one PDU, and RFC 3416 §4.2.5 makes a SET atomic: every varbind is applied or none is.

<!-- snippet: write-safely-one-pdu -->
```csharp
await foreach (SnmpVariableSample _ in channel.SetAsync(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("edge-9")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("DC1 rack A")),
])) { }
```

## 4. Write many devices at once

On a scope or an environment, the same call writes every device beneath it at once, and answers what each now
holds, by name:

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

A SET is atomic on one device and never across several, so every device is tried even when one refuses. If any did
not take the value, the call throws `FathomSetException` after the last one has answered: `Failures` says which
devices and why, and `Written` which ones now hold the value. A device that did not answer may have applied the write
and lost the reply, so read it back before trying again.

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

## Next steps

- [Write handlers and decorators](handlers-and-decorators.md)
- [Control access (VACM)](access-control.md)
