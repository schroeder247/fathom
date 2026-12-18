# Troubleshoot

SNMP gives you one failure signal, silence, for a dozen causes. This page is how to tell them apart: what
Fathom throws, what it logs, what it measures, and how to reproduce a fault without the device.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `context`, `factory`, `mib`,
`target`, `channel`, plus `using Microsoft.Extensions.Logging;`.

- **Minimum:** one `ISnmpChannel` and a logger.
- **Fits into:** the environment, where a failing target is a failed tick that the cadence survives (event
  1006) and says to its readers as a sample whose `Failure` is set, and the status every tier reports (§7).

## 1. Catch the family, not the members

Every failure Fathom raises derives from `SnmpException`. That is the one filter, and the one the SDK uses
itself wherever a read across many targets must survive one bad one.

<!-- snippet: troubleshoot-catch-the-family -->
```csharp
try
{
    await channel.ReadAsync(["sysName"]);
}
catch (SnmpException failure)
{
    Console.WriteLine($"{target.Name}: {failure.GetType().Name}: {failure.Message}");
}
```

Output:

```text
core-1: SnmpUnreachableException: '10.0.0.1:161' did not answer within 15s (3 attempts of 5s)
```

| Exception | Means | Usual cause |
| --- | --- | --- |
| `SnmpUnreachableException` | no answer after the retransmits, a passed deadline, or an open circuit; `EndPoint` names the device | wrong address or port; a firewall; nobody listening; a wrong community on a device that answers silence |
| `SnmpErrorException` | the agent answered with an error-status and the index of the varbind it refused | a write it will not do; an object it does not implement, at v1 |
| `SnmpProtocolException` | the bytes were not an SNMP message the codec accepts | a device that speaks a dialect; a reply truncated by the network |
| `SnmpOverloadedException` | this process's own limit refused the exchange: `InFlight` or `Rate` | the words are too tight for the cadence — see [Scale, buffer and back-pressure](scale-and-buffering.md#3-bound-the-wire) |
| `SnmpRefusedException` | a decorator of this process refused before the wire: read-only, or outside a subtree | policy, not the device |
| `SnmpUnknownObjectException` | a name no loaded MIB defines | a typo, or a vendor module not yet imported |

## 2. Turn on the log

Logging is a word at a level, like `Interval`: the context's `Logging:` applies to everything, an
environment's, a scope's or a target's narrows it. Four kinds exist — `Reads`, `Polls`, `Wire`, `Rules` — and `Wire` at
`Trace` prints every varbind that crosses the socket.

# [C#](#tab/csharp)

<!-- snippet: troubleshoot-logging -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithLogging(logging => logging.WithLevel(LogLevel.Information))
    .Environment("lab", lab => lab
        .Scope("dc-a", dc => dc
            .Target("edge-9", "10.0.0.9", edge => edge
                .WithLogging(logging => logging.WithKind("Wire", LogLevel.Trace)))));   // this one target: every PDU and varbind
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: troubleshoot-logging -->
```yaml
Fathom:
  Logging:
    Level: Information
  Environments:
    lab:
      Scopes:
        dc-a:
          Targets:
            - Name: edge-9
              Address: 10.0.0.9
              Logging:
                Kinds:
                  Wire: Trace         # this one target: every PDU and varbind
```

---

Output:

```text
info: Fathom.Polls.lab.dc-a.edge-9[1007] edge-9: polling 1 object(s) every 0.5s, offset 0s
dbug: Fathom.Wire.lab.dc-a.edge-9[1100] GetRequest to 10.0.0.9:161: 1 varbind(s), request-id 1868261965
trce: Fathom.Wire.lab.dc-a.edge-9[1108] 10.0.0.9:161: 1.3.6.1.2.1.2.2.1.8.1 = 2
```

The category is the kind and the path in the tree, so a filter on `Fathom.Wire.lab.dc-a` is the wire of
one site. Secrets never appear: a community or a passphrase renders as `***`. Every event id is in
[Diagnostics](../reference/diagnostics.md).

## 3. Nothing comes back at all

Event 1300 says a request went unanswered; 1305 says it was retransmitted. If neither appears, the datagram
never left: check the words. If 1305 appears and 1301 follows, the device answered late, after the timeout,
and the late reply was dropped as unmatched: raise `Timeout`. If 1302 appears, the reply came from another
address than the one asked, which a device with several interfaces does: address the interface it answers
from.

A read of many objects is never one oversized datagram: the client packs a GET into PDUs of at most 1472
bytes (RFC 3417's unfragmented size), so an agent is not handed a request whose answer its own host will not
send — the silence that once read as "did not answer". If a device answers small reads but not large ones,
it is dropping what it should answer `tooBig`; event 1107 shows a device that does answer it, and the read
asking again for less.

`SnmpProbe.ProbeAsync` asks the two questions in order — does the host answer a ping, does the agent answer
a GET — and returns both with round trips:

<!-- snippet: troubleshoot-probe -->
```csharp
SnmpTargetProbe probe = await SnmpProbe.ProbeAsync(target, factory);
Console.WriteLine($"{probe.Target}: reachable={probe.Reachable} ({probe.PingRoundTrip}) answers={probe.Answers} ({probe.RoundTrip}) {probe.SysName}{probe.Error}");
```

Output:

```text
core-1: reachable=True (00:00:00.0010000) answers=False () '10.0.0.1:161' did not answer within 15s (3 attempts of 5s)
```

That is `Test-SnmpTarget` in PowerShell.

## 4. SNMPv3 authentication failures

At v3 a wrong passphrase is not silence: the agent answers with a `usmStatsWrongDigests` Report, which the
client raises as `SnmpAuthenticationException` naming the counter; a stale clock draws a signed
`usmStatsNotInTimeWindows` Report, which the client re-synchronises from on its own. The client side logs 1104 when discovery succeeds, 1105
on a time re-synchronisation, and 1106 when the reply's authentication fails. On the agent side
`UsmEngine.Stats` counts the `usmStats` objects: unknown user names, wrong digests, not-in-time-window — and
the listener logs each refusal as warning 1603, naming the source and the counter (never a key or a
passphrase), so a v3 scan or a mistyped passphrase is visible without polling `usmStats`. A
restarted agent whose boots did not increase is rediscovered by the client, which logs warning 1110 — if it
appears on every restart of a device, that device keeps no `snmpEngineBoots`; if it appears without a
restart, something is replaying the agent's Reports. Other managers may refuse such an agent outright — see
[Use SNMPv3](snmpv3.md#3-persist-the-engine-identity).

## 5. Walks that behave oddly

A walk that never ends is an agent that returns an OID not greater than the one asked; the channel stops at
the subtree's boundary, so a walk of `ifTable` cannot run into `ifXTable`, but a broken agent inside the
subtree loops. A walk that ends early is a v1 agent or a `noSuchName`; ask at v2c. A table with holes is
normal: a row need not implement every column, and `SnmpRow.TryGetValue` is the honest read.

## 6. Reproduce it without the device

Serve what `SnapshotAsync` read from the device, and the fault is on loopback:

<!-- snippet: troubleshoot-reproduce -->
```csharp
SnmpVariableSet set = await channel.SnapshotAsync("system");
await using ISnmpListener replica = set.Serve();
ISnmpChannel local = factory.Create(new SnmpTarget { Name = "replica", EndPoint = replica.EndPoint, Community = "public" });
```

An `ISnmpExchange` of your own stands in for the socket where the fault is on the wire — the
`Silent` exchange in `tests/Fathom.Snmp.Core.Tests/ResilienceTests.cs` is the pattern — and a
`FakeTimeProvider` makes a timeout happen now. See [Test SNMP code](test-snmp-code.md).

## 7. Read the status

Every tier reports `FathomPollStatus`: `Polls`, `Answering`, `Broken` (circuits open right now), `Ticks`,
`Failures`, the last tick, its duration, and the last failure with its message.

<!-- snippet: troubleshoot-status -->
```csharp
FathomPollStatus status = context.Status;
Console.WriteLine($"{status.Answering}/{status.Polls} answering, {status.Broken} broken, last failure: {status.LastFailure}");
```

Output:

```text
5/6 answering, 1 broken, last failure: SnmpUnreachableException: '10.0.0.6:161' did not answer within 3s (3 attempts of 1s)
```

The health check named `fathom` reports the same as Degraded when any target is silent, and the meter's
`fathom.poll.failed` counts failures by node and error type — see
[Run as a service](run-as-a-service.md#5-health).

## 8. Notifications that do not arrive

Bind the receiver to the address the device sends to, on a port the process may open (162 needs
elevation). Event 1502 says a datagram arrived that was not a notification; a v1 trap is translated, not
dropped. An inform the receiver could not acknowledge logs 1504, and the sender sends it again.

## 9. Configuration that does not bind

The binder is strict: a key no property has stops the process at start, naming the key. `Objcets` under a
variable in `Variables:` is refused as `Objcets`, not silently ignored; so is a watch written the old way, with
`Objects` or `Interval` under `Watches:`, naming them: a watch no longer pulls, so move them to a `Variables:` entry
on the level whose devices should be asked, or let `fathom config migrate --config <file>` rewrite the file with
the meaning it had ([the configuration file](../reference/config-file.md#a-file-written-before-variables-pulled)). A breaker ratio outside 0..1, or a deadline shorter
than one attempt, is refused the same way — see [the configuration file](../reference/config-file.md).

## Next steps

- [Add resilience](resilience.md)
- [Test SNMP code](test-snmp-code.md)
- [Diagnostics](../reference/diagnostics.md)
