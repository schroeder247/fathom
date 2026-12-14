<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Write safely

A write is one awaited call: `SetValueAsync` writes through the object's handle, so the value goes out as the MIB
types it, and answers what the agent now holds. Beneath it, `SetAsync` is the protocol's verb: bindings in, the
Response streamed back like every other read, and like every stream it sends nothing until it is enumerated. The
safety comes from composition — a channel that cannot write, a channel confined to a subtree — refused by the SDK
before a datagram leaves, never filtered silently.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `channel`, `factory`, `target`.

- **Minimum:** one `ISnmpChannel` and one `Varbind`.
- **Fits into:** every channel a container mints, through `AddSnmpChannelDecorator` (§6) — see
  [Write handlers and decorators](handlers-and-decorators.md).

## 1. Write one object

<!-- snippet: write-safely-one-object -->
```csharp
string now = await channel.SetValueAsync(SnmpV2Mib.SysName, "edge-9");     // one SET, typed by the MIB, awaited
Console.WriteLine($"sysName.0 is now {now}");
```

A cell takes its row's INDEX, and its column's type: `await channel.SetValueAsync(IfMib.IfAdminStatus, Oid.Parse("3"),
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

## 4. Make a channel that cannot write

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

## 5. Confine a channel to a subtree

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

## 6. Apply the rule to every channel the container mints

`services` is the application's `IServiceCollection`, before it is built:

<!-- snippet: write-safely-every-channel -->
```csharp
services.AddFathom().AddSnmpChannelDecorator(channel => channel.AsReadOnly());
```

Every channel from `ISnmpChannelFactory` — the tree's and a cmdlet's alike — is read-only from then on.

## 7. Require encryption for writes

At v3, a target with a user whose privacy protocol is set speaks authPriv, and a write travels encrypted.
See [Use SNMPv3](snmpv3.md).

## Next steps

- [Write handlers and decorators](handlers-and-decorators.md)
- [Control access (VACM)](access-control.md)
