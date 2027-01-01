# Send and receive traps and informs

A trap is unconfirmed. An inform requests acknowledgement and has a finite retry budget. Fathom receives both on one
stream and supports both through the same builder.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `fathom`, plus
`using System.Net;` and `using System.Threading.Channels;`. Binding UDP/162 needs elevation on most systems; the examples bind loopback port `0`
(any free port) so they run anywhere.

- **Minimum:** `new UdpSnmpNotificationReceiver(bind)` to receive; a sender from
  `ISnmpNotificationSenderFactory` to send.
- **Fits into:** the config's `Receivers:` section and `fathom.Receivers.Create(name)` (§2), and a
  hosted service's `await foreach` — see [Run as a service](run-as-a-service.md).

## 1. Send a trap and receive it

A MIB's `NOTIFICATION-TYPE` is a C# type: `IfMib.LinkDown` names it, and `IfMib.LinkDownNotification` is a record of the
objects it carries. A project's own `.mib` files give the same (see [MIBs as types](../reference/mibs-as-types.md)).
The sender is minted for the manager to tell; the receiver is an `IAsyncEnumerable<SnmpNotification>`, and `OfType` keeps one kind, typed.

<!-- snippet: traps-and-informs-trap -->
```csharp
await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
ISnmpNotificationSender sender = fathom.Services.GetRequiredService<ISnmpNotificationSenderFactory>()
    .Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint });

await sender.Trap(new IfMib.LinkDownNotification
{
    IfIndex = 7,                                                          // also says which row the other two are of
    IfAdminStatus = IfMib.IfAdminStatusValue.Up,
    IfOperStatus = IfMib.IfOperStatusValue.Down,
}).SendAsync();

await foreach (SnmpNotificationSample<IfMib.LinkDownNotification> down in receiver.OfType(IfMib.LinkDown))
{
    Console.WriteLine($"port {down.Value.IfIndex} on {down.Received.Source}: admin {down.Value.IfAdminStatus}, oper {down.Value.IfOperStatus}");
    break;
}
```

Output:

```text
port 7 on 127.0.0.1:58491: admin Up, oper Down
```

A column goes with the INDEX of its row. `linkDown` carries `ifIndex`, so its record already says the row; for a notification
that doesn't, set it: `Index = AcmeFanMib.AcmeFanEntry.Key(2, 5).Index`. For a notification no MIB of yours defines,
`sender.Trap(oid).Add(oid, value)` sends any OID with any varbinds.

`SnmpNotifications.Trap(...)` without a sender builds an `SnmpNotification` to send later, through any
sender, with `.Build()` or `.SendAsync(sender)`. `WithUptime`, `WithCommunity` and `WithVersion` set the
three things a notification carries beyond its varbinds; the defaults are the process's uptime (how long
this process has been running when the notification is built — `SnmpNotifications.ProcessUptime`), the
sender target's community, and v2c. `WithUptime(TimeSpan.Zero)` sends zero, if that is what you mean.

## 2. Declare the receiver in the config

`Receivers:` is a map: the name is the key, and one name is one socket.

# [C#](#tab/csharp)

<!-- snippet: traps-and-informs-receiver-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .Receiver("traps", traps => traps.WithBind("0.0.0.0:162").WithBuffer(1000, BoundedChannelFullMode.DropOldest));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: traps-and-informs-receiver-configuration -->
```yaml
Fathom:
  Receivers:
    traps:
      Bind: 0.0.0.0:162
      Buffer: 1000
      WhenFull: DropOldest
```

---

The host opens it by name:

<!-- snippet: traps-and-informs-receivers -->
```csharp
await using ISnmpNotificationReceiver traps = fathom.Receivers.Create("traps");
await foreach (SnmpNotification notification in traps)
    Console.WriteLine($"{notification.Kind} {fathom.Mib.Describe(notification.TrapOid)} from {notification.Source}");
```

On a service collection the same words are `AddFathom(fathom => fathom.Receiver("traps", …))`. The receiver is also a
keyed singleton: `GetRequiredKeyedService<ISnmpNotificationReceiver>("traps")`.
A receiver owns its socket, so one name is one listener; when the config changes a receiver's words in
place (a new `Bind`, buffer or engine ID, through `$config['Receivers:…']` or a saved file), the next
`Receivers.Create("traps")` closes the old socket — its reader's stream ends — and opens the one the words now
describe. Closing a reader is always safe, even with a `MoveNextAsync` still waiting (a reader that timed out), and
closing it closes its socket: the next `Receivers.Create("traps")` opens the socket again for the next reader.

## 3. Consume the stream

A received notification is an `SnmpNotification`: `Kind` (`PduType.TrapV2` or `PduType.InformRequest`),
`TrapOid`, `Uptime`, `Varbinds`, `Source`, `Version`, `Community`, `ReceivedAt`, and `IsInform`. `Uptime`
and `TrapOid` are the preamble RFC 3416 §4.2.6 puts in the first two bindings, by position; a `sysUpTime.0` or
`snmpTrapOID.0` later in the list is the sender's payload and stays in `Varbinds`. It is also
`IReadOnlyList<Varbind>`, so one loop can take the kinds it knows as types and describe the rest:

<!-- snippet: traps-and-informs-consume -->
```csharp
await foreach (SnmpNotification notification in traps)
{
    if (notification.As(IfMib.LinkDown) is { } down)
        Console.WriteLine($"port {down.IfIndex} on {notification.Source} went down at {notification.ReceivedAt:HH:mm:ss}");
    else
        Console.WriteLine($"{fathom.Mib.Describe(notification.TrapOid)}: {string.Join(", ", notification.Select(v => $"{fathom.Mib.Describe(v.Oid)} = {v.Value}"))}");
}
```

A v1 trap arrives on the same stream, translated as RFC 3584 §3.1 says: its generic and specific trap
numbers become a `TrapOid`, and its agent address and uptime come with it. The community it arrived with is
`Community`, a secret that every view shows as `***` and `Community.Reveal()` reads; the `snmpTrapCommunity.0` varbind RFC 3584 appends is
in the payload too, but it carries `***` rather than the community, so printing or exporting the varbinds
never shows the credential.

## 4. Send an inform and know it arrived

<!-- snippet: traps-and-informs-inform -->
```csharp
bool acknowledged = await SnmpNotifications.Inform(linkDown, sender)
    .Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), SnmpValue.Integer(7))
    .SendAsync();

Console.WriteLine(acknowledged ? "acknowledged" : "no successful acknowledgement");
```

For this v2c sender, a missing reply can trigger up to `Retries` additional attempts after `Timeout`.
`false` can mean the retry budget expired or the receiver returned an error. It does not prove
the notification was lost. An acknowledgement can itself be lost, so handle duplicate deliveries.
An oversized inform can receive `tooBig` without reaching the application.

## 5. Tell every manager at once

<!-- snippet: traps-and-informs-every-manager -->
```csharp
var primary = new SnmpTarget { Name = "nms-1", EndPoint = IPEndPoint.Parse("10.0.0.20:162") };
var secondary = new SnmpTarget { Name = "nms-2", EndPoint = IPEndPoint.Parse("10.0.0.21:162") };
SnmpNotificationSenderCollection managers = fathom.Services.GetRequiredService<ISnmpNotificationSenderFactory>()
    .CreateSenders([primary, secondary]);

IReadOnlyList<(SnmpTarget Target, bool Ok)> results = await SnmpNotifications.Inform(linkDown).SendAsync(managers);
foreach ((SnmpTarget manager, bool ok) in results)
    Console.WriteLine($"{manager.Name}: {(ok ? "acknowledged" : "silent")}");
```

### Choose who hears what

RFC 3413 configures this with tags. A notify entry names a tag and says trap or inform; every target whose `Tags`
holds that key is selected. A filter profile holds back what a target should not see: it is sent a notification
only if the profile holds the trap OID and every object in it.

<!-- snippet: traps-and-informs-by-tag -->
```csharp
var notify = new SnmpNotifyConfiguration()
    .AddNotify("to-nms", tag: "nms", SnmpNotifyType.Inform)
    .AddNotify("to-ops", tag: "ops")
    .AddFilter("links-only", f => f.Include("1.3.6.1.6.3.1.1.5.3").Include("1.3.6.1.6.3.1.1.5.4").Include("1.3.6.1.2.1.2"))
    .Filter("ops-pager", "links-only");
SnmpNotificationSenderCollection senders = notify.Senders(
    fathom.Services.GetRequiredService<ISnmpNotificationSenderFactory>(), targets);

await SnmpNotifications.Trap(linkDown).SendAsync(senders);
```

The entry decides trap or inform, whatever the builder began. A v1 target always gets traps. A filtered-out send
answers `false` and is logged (event 1508). To let managers read this config, serve
`notify.ToVarbinds(targets)` from your agent: they are SNMP-TARGET-MIB's and SNMP-NOTIFICATION-MIB's rows, read-only.
A community is never served; a v1 or v2c target's security name is served as its name.

To let managers change it too, serve it writable with `ServeOn`. The rows become the agent's, and from then on the
config reads them. A manager adds a destination with a `createAndGo` address and parameters row, turns traps
into informs with `snmpNotifyType`, or filters a target through a profile, and the next notification follows:

<!-- snippet: traps-and-informs-served -->
```csharp
var agent = new SnmpAgent(SnmpVariableSet.Empty(), writeCommunity: "private");
var notify = new SnmpNotifyConfiguration()
    .AddNotify("to-nms", tag: "nms", SnmpNotifyType.Inform)
    .ServeOn(agent, targets);          // the rows are the agent's now, nonVolatile: a manager's SET changes them

// Per notification: the senders the tables name as they stand.
await SnmpNotifications.Trap(linkDown).SendAsync(
    notify.Senders(fathom.Services.GetRequiredService<ISnmpNotificationSenderFactory>()));
```

A row carries no secrets. A security name that names one of your targets takes its community or user. Any other v1
or v2c security name is the community itself. A v3 one is a user of the store you hand `ServeOn`.

## 6. Send and receive under SNMPv3

A `UsmEngine` beside the receiver makes it receive v3 too, the way one beside a listener makes an agent
serve it. Its users are who may notify; its engine identity is the one an inform is addressed to:

<!-- snippet: traps-and-informs-v3-receiver -->
```csharp
IUsmUserStore users = UsmUsers.Inline(u => u
    .AddUser("ops", x => x.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234")));
var usm = new UsmEngine(SnmpEngineIdentity.FromFile("/var/lib/fathom/receiver.state", enterpriseNumber: 32473), users);

await using var v3 = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), usm: usm);
```

A v3 target from the same factory as §1 gets the v3 sender, `V3SnmpNotificationSender`: the target's user, and
the host's own engine identity as the authoritative engine of a trap (RFC 3414 §1.5.1). The builder is the same:

<!-- snippet: traps-and-informs-v3-sender -->
```csharp
UsmUser ops = UsmUsers.Define("ops", u => u
    .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
    .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

ISnmpNotificationSender secure = fathom.Services.GetRequiredService<ISnmpNotificationSenderFactory>().Create(new SnmpTarget
{
    Name = "manager",
    EndPoint = v3.EndPoint,
    Version = SnmpVersion.V3,
    User = ops,
});
await SnmpNotifications.Trap(linkDown, secure).SendAsync();
```

[RFC 3414](https://www.rfc-editor.org/rfc/rfc3414.html#section-1.5.1) identifies the authoritative USM engine for each notification.

- **A trap is under its sender's engine.** The receiver derives the user's keys for whatever engine ID the
  trap names, so a trap from any device that knows the user is received — net-snmp's `snmptrapd` needs a
  `createUser -e <engineID>` per sending engine for the same thing. The receiver checks authenticated traps against the time window for that engine.
- **An inform is under the receiver's engine.** The sender discovers it (the receiver answers with its engine
  id, boots and time), sends the inform under keys localized to it, and gets a v3 Response under the same
  user and level as the acknowledgement.

A notification arrives at `Version = V3` with no `Community`. One that USM refuses — an unknown user, a wrong
passphrase, a level the user is not provisioned for, a trap below the user's level, a stale clock, a payload
that does not decrypt — is not delivered: it is counted in `usm.Stats` (the RFC 3414 `usmStats` counters) and
logged as event 1506 naming the reason. A refused inform gets the RFC's Report where one is owed, so
net-snmp's `snmpinform` says "Authentication failure" rather than timing out; an inform below its user's level
gets no answer.

From the config, a receiver receives v3 under the users of the `Security:` section — the same store an agent
serves — with no other word. Its engine identity is `EngineId` (hex) or `EngineIdFile` on the receiver; with
neither, one is minted for the process, which is enough for traps and means inform senders re-discover after
a restart:

# [C#](#tab/csharp)

<!-- snippet: traps-and-informs-v3-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .AddUser("ops", AuthProtocol.HmacSha256, "auth-pass-1234", PrivProtocol.Aes128, "priv-pass-1234")
    .Receiver("traps", traps =>
    {
        traps.WithBind("0.0.0.0:162");
        traps.EngineIdFile = "/var/lib/fathom/receiver.state";
    });
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: traps-and-informs-v3-configuration -->
```yaml
Fathom:
  Security:
    Users:
      - { Name: ops, Auth: HmacSha256, AuthPassword: auth-pass-1234, Priv: Aes128, PrivPassword: priv-pass-1234 }
  Receivers:
    traps:
      Bind: 0.0.0.0:162
      EngineIdFile: /var/lib/fathom/receiver.state
```

---

## 7. Bound the stream

A receiver never blocks the socket: notifications are parked in a `Channel<T>` between the socket and the
reader, and `FathomStreamPolicy` says how big it is and what happens when it is full — see
[Scale, buffer and back-pressure](scale-and-buffering.md#1-choose-a-stream-policy).

From a shell, `fathom trap send` sends one and `fathom trap listen` prints what a receiver hears: see
[Use the CLI](cli.md#send-and-receive-traps).

To send or receive notifications over mutual TLS or DTLS 1.2 (port 10162, `TlsSnmpNotificationReceiver` /
`DtlsSnmpNotificationReceiver`), see [Use SNMPv3](snmpv3.md).

## Next steps

- [Scale, buffer and back-pressure](scale-and-buffering.md)
- [Use SNMPv3](snmpv3.md)
- [Run as a service](run-as-a-service.md)
