# 1. Values and targets

The smallest parts are values: an object identifier, a typed value, the pair the wire carries, and a description of
a device. None of them opens a socket, so you can build, compare and test them anywhere.

## Prerequisites

The [Setup](index.md#setup) devices are not needed yet. The code needs `using System.Net;` and `using Fathom.Snmp;`
from `Fathom.Snmp.Wire`.

## A value

<!-- snippet: parts-values -->
```csharp
Oid sysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
var varbind = new Varbind(sysName, SnmpValue.OctetString("core-1"));
SnmpValue speed = SnmpValue.Gauge32(4200);

Console.WriteLine($"{varbind.Oid} = {varbind.Value.As<string>()}");
Console.WriteLine($"{speed.Type} {speed.As<uint>()}, over 4000: {speed > 4000}");
```

Output:

```text
1.3.6.1.2.1.1.5.0 = core-1
Gauge32 4200, over 4000: True
```

A `Varbind` is the pair a PDU carries (RFC 3416 §3). An `SnmpValue` keeps its SMI type, and `As<T>()` converts it.
It also compares with numbers, so a threshold reads as one.

## A target

An `SnmpTarget` says where a device is and how to speak to it. Two targets with the same values are the same target.

<!-- snippet: parts-target -->
```csharp
var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("127.0.0.1:17161"), Community = "public" };
Console.WriteLine($"{target.Name} {target.Version} {target.Community}");
```

Output:

```text
core-1 V2c ***
```

The community is a `ProtectedSecret`, so it prints as `***` and never reaches a log.

## An SNMPv3 target

Give a target a `UsmUser` and it speaks v3: the version follows from the user.

<!-- snippet: parts-target-v3 -->
```csharp
var secure = new SnmpTarget
{
    Name = "core-2",
    EndPoint = IPEndPoint.Parse("127.0.0.1:17162"),
    User = new UsmUser { UserName = "monitor", Auth = AuthProtocol.HmacSha256, AuthPassword = "auth-secret", Priv = PrivProtocol.Aes128, PrivPassword = "priv-secret" },
};
Console.WriteLine($"{secure.Name} {secure.Version} {secure.User.UserName}");
```

Output:

```text
core-2 V3 monitor
```

## Next steps

- [2. An engine and a channel](02-engine-and-channel.md): read the target.
- [Use SNMPv3](../how-to/snmpv3.md): users, keys and engine discovery.
