# Serve an agent

Fathom is a manager and an agent. Serving is the same composition pointed the other way: an `ISnmpAgent`
answers requests, decorators wrap it, and a `UdpSnmpListener` binds the socket — to expose your own
application over SNMP, to build a lab, or to stand in for a device.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `fathom`, `factory`, `mib`,
plus `using System.Net;`.

- **Minimum:** an `SnmpVariableSet` and `values.Serve()` — no container.
- **Fits into:** the config's `Agents:` section and `fathom.Agents.Create(name)` (§4), and the twins the
  data plane serves (§6) — see [Composition](../concepts/composition.md).

## 1. Serve a set

<!-- snippet: serve-an-agent-serve-a-set -->
```csharp
SnmpVariableSet values = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("app-1")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("exposing app state over SNMP")),
], mib);

await using ISnmpListener agent = values.Serve(new IPEndPoint(IPAddress.Any, 161), community: "public");
Console.WriteLine($"listening on {agent.EndPoint}");
```

Output:

```text
listening on 0.0.0.0:161
```

`community` is who may **read**. Nobody may write unless the agent is told who may: `writeCommunity` names
the community whose SET it applies (and which may read too), the way net-snmp's `rwcommunity` does. A SET
under any other community is refused with `authorizationError` (`noSuchName` to a v1 manager), and the value
is left alone. A lab that wants its read community to write says so in both words:

<!-- snippet: serve-an-agent-write-community -->
```csharp
await using ISnmpListener lab = values.Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public", writeCommunity: "public");
```

That is a real agent on a real socket; any manager can poll it, and net-snmp's `snmpwalk` is the usual
first check. `values.Serve()` with no arguments binds loopback on any free port, which is what every test in
the repository does. Binding 161 needs elevation on most systems.

## 2. Serve a twin that changes

A set is a moment; an `SnmpTwin` is a target's latest value of every object, and serving it serves whatever
was written last:

<!-- snippet: serve-an-agent-twin -->
```csharp
await using var twin = new SnmpTwin(new SnmpTarget { Name = "app-1", EndPoint = IPEndPoint.Parse("127.0.0.1:161") }, mib);
await using ISnmpListener live = twin.Serve(community: "public");

await twin.WriteAsync(new SnmpVariableSample(mib.Reference("sysName.0"), SnmpValue.OctetString("app-1"), DateTimeOffset.UtcNow));
```

A read through `live.EndPoint` now answers `app-1`; the next `WriteAsync` changes the wire answer at once.
The twin is also an `ISnmpChannel`, so it stands as a target's channel inside an environment — the
[Cookbook](../cookbook.md), recipe 23.

## 3. Decorate, then serve

`Serve` is a verb on `ISnmpAgent`, so the agent vocabulary chains before the socket opens:

<!-- snippet: serve-an-agent-decorate -->
```csharp
ISnmpAgent guarded = new SnmpAgent(values, community: "public")
    .WithVacm(new Vacm()
        .AddCommunity("public", "readers")
        .AddView("systemOnly", "1.3.6.1.2.1.1")
        .Grant("readers", readView: "systemOnly"));

await using ISnmpListener listener = guarded.Serve(new IPEndPoint(IPAddress.Loopback, 0));
```

| Decorator | Effect |
| --- | --- |
| `WithVacm(vacm)` | RFC 3415 views over what each community or user may read and write — [Control access](access-control.md) |
| `new SnmpNetworkCommunities(agent, map)` | a community per source network: `10.0.0.0/8` says `ops`, everyone else says `public` |
| your own `ISnmpAgent` over an inner one | anything the request context can decide — [Write handlers and decorators](handlers-and-decorators.md#5-decorate-an-agent) |

A request from a community an agent does not know is answered with silence, the way a real agent answers a
wrong community: the caller learns nothing from it. A known community asking for what it was not granted —
a SET without write access, an object outside its view — gets the RFC's error instead, because it is already
known to be talking to an agent and needs to know why it was refused. A `WithVacm` write view, when there
is one, decides writes in place of `writeCommunity`.

## 4. Serve from the config

The config names an agent, says where it binds and who may read and write it, and — with `Serves` — what it
answers from: a variable set saved with `set.ToJson()`. `Agents:` is a map, so the name is the key and one name is
one listener.

# [C#](#tab/csharp)

<!-- snippet: serve-an-agent-agents -->
```csharp
FathomConfig config = new FathomConfig()
    .Agent("sim", sim => sim
        .WithBind("0.0.0.0:1161")
        .WithServes("captures/core-1.json")                     // File.WriteAllText("captures/core-1.json", set.ToJson())
        .WithCommunity("public")
        .WithWriteCommunity("private")                          // rwcommunity; WithWriteUsers("ops") is rwuser
        .WithConcurrency(4)
        .WithNetworkCommunity("10.0.0.0/8", "ops")              // optional: a community per source network
        .WithNetworkWriteCommunity("10.0.0.0/8", "ops-rw"));    // optional: a listed network writes only with its own entry
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: serve-an-agent-agents -->
```yaml
Fathom:
  Agents:
    sim:
      Bind: 0.0.0.0:1161
      Serves: captures/core-1.json   # File.WriteAllText("captures/core-1.json", set.ToJson())
      Community: public
      WriteCommunity: private        # rwcommunity; WriteUsers: [ops] is rwuser
      Concurrency: 4
      Communities:                   # optional: a community per source network
        10.0.0.0/8: ops
      WriteCommunities:              # optional: a write community per source network;
        10.0.0.0/8: ops-rw           # a listed network writes only with its own entry
```

---

With `Serves`, `fathom.Agents.Create("sim")` (or the host starting) binds it with no code at all. State richer
than a saved set — a live twin, an implementation of your own — is supplied in code instead of `Serves` (an agent
given both is refused), the rest of its section read as before:

<!-- snippet: serve-an-agent-configuration -->
```csharp
FathomHost fathom = FathomHost.From(settings.GetSection("Fathom"),     // the agent's section, without Serves
    services => services.AddSnmpAgent("sim", _ => new SnmpAgent(values, community: "public")));

await using ISnmpListener sim = fathom.Agents.Create("sim");
```

`AddSnmpAgent(name, factory)` on a service collection is the same registration for a host of your own;
`Create` binds on first use and the container disposes the listener with the provider. Asking for a name the
config does not declare is refused with the names it does.

## 5. Tune the listener

`UdpSnmpListener` is the general form, and `SnmpListenerOptions` is how it copes with a flood:

<!-- snippet: serve-an-agent-listener-options -->
```csharp
await using var listener = new UdpSnmpListener(
    new SnmpAgent(values, community: "public"),
    new IPEndPoint(IPAddress.Any, 161),
    options: new SnmpListenerOptions { Concurrency = 8, Queue = 4096, ReceiveBuffer = 4 * 1024 * 1024 });
```

| Word | Default | Meaning |
| --- | --- | --- |
| `Concurrency` | the processor count | requests handled at once |
| `Queue` | 1024 | datagrams waiting to be handled; when it is full reception waits, the kernel buffer absorbs the burst, and beyond that the kernel drops and the manager retransmits |
| `ReceiveBuffer` | 4 MB | the socket's kernel buffer, so a burst is absorbed before anything is dropped |

The receive loop hands each datagram to the queue and returns to the socket, so one slow handler never
blocks reception. `DisposeAsync` lets accepted requests answer before the socket closes.

## 6. Serve every polled target as a twin

The data plane's samples served: one twin per target on its own socket, fed for as long as the plane runs.
Managers read the twins; the devices see one poll.

<!-- snippet: serve-an-agent-twins -->
```csharp
await using SnmpServedTwins proxies = fathom.Plane!.Serve();
IPEndPoint core1 = proxies.EndPoints["core-1"];
```

That is the [Cookbook](../cookbook.md), recipe 22, and `SnmpServe.Serve` on any
`IAsyncEnumerable<SnmpVariableSample>` is the same verb for a stream you built yourself.

## 7. Serve v3

A `UsmEngine` beside the agent makes the listener answer v3 as well: discovery, time synchronisation, and
authentication and privacy under each user's localized keys. A user the engine serves may **read**; it may
write only if the agent names it among `writeUsers`, the way net-snmp's `rwuser` does — every other user's
SET is refused with `authorizationError`, as a read community's is:

<!-- snippet: serve-an-agent-v3 -->
```csharp
UsmUser user = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));
SnmpEngineIdentity identity = SnmpEngineIdentity.FromFile("/var/lib/fathom/engine.state", enterpriseNumber: 32473);

await using var listener = new UdpSnmpListener(
    new SnmpAgent(values, writeUsers: ["ops"]),
    new IPEndPoint(IPAddress.Any, 161),
    usm: new UsmEngine(identity.EngineId.ToArray(), [user], engineBoots: identity.Boots));
```

A `WithVacm` write view, when there is one, decides a user's writes in place of `writeUsers`, as it does a
community's. Read [Use SNMPv3](snmpv3.md#3-persist-the-engine-identity) before serving v3 from anything that restarts.

## 8. Serve over TCP

Some managers reach an agent over TCP instead of UDP (RFC 3430). A `TcpSnmpListener` answers each message on a
connection as the UDP listener answers a datagram. It takes the same agent and, for v3, the same `UsmEngine`:

<!-- snippet: serve-an-agent-tcp -->
```csharp
await using var listener = new TcpSnmpListener(new SnmpAgent(values), new IPEndPoint(IPAddress.Any, 161));
```

A manager reads over TCP by giving the ordinary channel a `TcpSnmpExchange`, which keeps one connection per agent.
TCP delivers or fails, so the target wants no retransmissions:

<!-- snippet: serve-an-agent-tcp-read -->
```csharp
await using var exchange = new TcpSnmpExchange();
await using var channel = new SnmpChannel(
    new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("192.0.2.10:161"), Retries = 0 },
    exchange,
    new BerSnmpCodec());
SnmpVariableSet system = await channel.GetVariablesAsync(["sysDescr.0"]);
```

## 9. Row lifecycles and other transports

- **Row lifecycles (`RowStatus`, `StorageType`, `TestAndIncr`):** `SnmpAgent` validates row transitions before applying the SET. Both `SNMP-TARGET-MIB` tables also have required-column checks. See
  [Write safely §9](write-safely.md#9-create-and-delete-conceptual-table-rows-rowstatus-storagetype-testandincr).
- **TLS and DTLS 1.2 (RFC 6353):** serve mutual-TLS or DTLS 1.2 agents with `TlsSnmpListener` and `DtlsSnmpListener`
  (`Fathom.Snmp.Dtls`) using `SnmpTlsCertificateMap` — see [Use SNMPv3](snmpv3.md).
- **Writable notification tables (RFC 3413 §4–§7):** call `SnmpNotifyConfiguration.ServeOn(agent, targets)` to expose
  `SNMP-TARGET-MIB` and `SNMP-NOTIFICATION-MIB` read-write — see [Send and receive traps and informs](traps-and-informs.md).
- **AgentX (RFC 2741):** extend an agent with subagents or serve it under another master — see
  [Extend an agent with AgentX](agentx.md).

## Next steps

- [Control access (VACM)](access-control.md)
- [Use SNMPv3](snmpv3.md)
- [Extend an agent with AgentX](agentx.md)
- [Test SNMP code](test-snmp-code.md) — serving is the fastest test rig there is
