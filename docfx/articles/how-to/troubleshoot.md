# Troubleshoot

SNMP gives you one failure signal, silence, for a dozen causes. This page is how to tell them apart: what
Fathom throws, what it logs, what it measures, and how to reproduce a fault without the device.

## Start here: by symptom

Find what you see in the first column. The first checks need no C#: the `fathom` command line and the cmdlets say
the same things the SDK throws.

| What you see | Usual cause | Do |
| --- | --- | --- |
| A timeout: `SnmpUnreachableException`, `fathom` exit `3` (or `6` when only some targets are silent), event 1300 | wrong address or port, a firewall, a wrong community (most agents answer one with silence), a device that only speaks v3, or the device is down | `fathom probe <host>` or `Test-SnmpTarget` tells a dead host from a silent agent; then [§3](#3-nothing-comes-back-at-all) |
| Small reads answer, large ones time out | a device that drops what it should answer `tooBig` | [§3](#3-nothing-comes-back-at-all), and [Too big is not unreachable](resilience.md#too-big-is-not-unreachable) |
| Refused at v3: `SnmpAuthenticationException`, exit `4`, `usmStatsWrongDigests` | wrong passphrase or authentication protocol for that user | [§4](#4-snmpv3-authentication-failures) |
| v3 authenticates, then values will not decrypt | the other AES-192/256 dialect (`Aes256` against `Aes256Reeder`) | [Security: USM](../concepts/security.md#usm-v3) |
| Event 1110 on a device's every restart | the device does not keep its boots counter | [§4](#4-snmpv3-authentication-failures) |
| A name is refused as unknown, exit `2` | the vendor's MIB is not loaded | [Your MIBs](../tutorial/03-your-mibs.md) |
| A value reads `noSuchObject` or `noSuchInstance` | the device does not implement that object, or not at that index; this is an answer, not a failure | [Errors: what is not an exception](../reference/errors.md#what-is-not-an-exception) |
| The agent answers with an error-status, exit `5` | the device refused the request: `notWritable`, `wrongType`, `noAccess` | read the status name; for writes, [Write safely](write-safely.md) |
| A walk never ends, or ends early | a broken agent, or a v1 agent | [§5](#5-walks-that-behave-oddly) |
| Traps or informs do not arrive | the receiver's address or port, privilege for port 162, a firewall | [§8](#8-notifications-that-do-not-arrive), [Network requirements](../reference/network-requirements.md) |
| The process stops at start, naming a key | a typo or an invalid value in the config | `fathom config validate --config <file>`; [§9](#9-config-that-does-not-bind) |
| Samples go missing; event 1032 | a reader slower than the polls | [Scale, buffer and back-pressure](scale-and-buffering.md) |
| `Broken` above zero in the status | a circuit breaker is open for a device that stopped answering | [§7](#7-read-the-status), [Add resilience](resilience.md#3-catch-an-open-circuit) |
| TLS connection refusal (1615) or DTLS handshake refusal (1620) | untrusted chain, fingerprint mismatch, or no matching `SnmpTlsCertificateMap` rule | check `Statistics` (`snmpTlstmSession*` counters) and [Use SNMPv3](snmpv3.md) |
| AgentX master/subagent failure, events 1805, 1809, 1810, 1851, 1852 | unreachable master, duplicate registration, or session timeout | verify socket path/port and [Extend an agent with AgentX](agentx.md) |
| `fathom` exit `1`: another program holds that address and port | a second lab, agent or receiver on the same port | stop the other one, or choose another port |
| `dotnet --version` fails inside the repository | an older SDK is first on the PATH | [Install: build from source](../get-started/install.md#build-from-source) |

To see what is on the wire from a shell, add `-Verbose` to any cmdlet, or raise the log level in the config's
`Logging` section; [§2](#2-turn-on-the-log) does the same in C#. When you open an issue, include the event IDs you
saw, the exit code or exception type, the SNMP version, and the output of `fathom config show` (secrets print as `***`).

## Prerequisites

The sections below are C#, and use the Setup block from [Compose a request](compose-a-request.md#prerequisites): `fathom`, `core`, `mib`,
and from its channel block `factory` and `target`, plus `using Microsoft.Extensions.Logging;`.

- **Minimum:** one target node and a logger.
- **Fits into:** the environment, where a failing target is a failed tick that the cadence survives (event
  1006) and says to its readers as a sample whose `Failure` is set, and the status every tier reports (§7).

## 1. Catch the family, not the members

Every failure Fathom raises derives from `SnmpException`. That is the one filter, and the one the SDK uses
itself wherever a read across many targets must survive one bad one.

<!-- snippet: troubleshoot-catch-the-family -->
```csharp
try
{
    await core.GetVariablesAsync(["sysName"]);
}
catch (SnmpException failure)
{
    Console.WriteLine($"{core.Name}: {failure.GetType().Name}: {failure.Message}");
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

Logging is a word at a level, like `Interval`: the host's `Logging:` applies to everything, an
environment's, a scope's or a target's narrows it. Four kinds exist — `Reads`, `Polls`, `Wire`, `Rules` — and `Wire` at
`Trace` prints every varbind that crosses the socket.

# [C#](#tab/csharp)

<!-- snippet: troubleshoot-logging -->
```csharp
FathomConfig config = new FathomConfig()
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
            edge-9:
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

At Debug level, event 1300 records an unanswered UDP attempt and 1305 records a retry. Event
1301 indicates an unmatched reply, which may have arrived late. Event 1302 indicates an
unexpected source address. Check which interface a device with several addresses uses for replies.

If small reads work but larger ones time out, check the device's size limits and the path MTU.
The channel aims for 1,472-byte GET messages and honors a smaller advertised USM limit.
A reply can be much larger than the request. Event 1107 records a split when the channel
tries fewer bindings. See [Request sizing](compose-a-request.md).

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

Serve what `GetSubtreeAsync` read from the device, and the fault is on loopback:

<!-- snippet: troubleshoot-reproduce -->
```csharp
SnmpVariableSet set = await core.GetSubtreeAsync("system");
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
FathomPollStatus status = fathom.Status;
Console.WriteLine($"{status.Answering}/{status.Polls} answering, {status.Broken} broken, last failure: {status.LastFailure}");
```

Output:

```text
5/6 answering, 1 broken, last failure: SnmpUnreachableException: '10.0.0.6:161' did not answer within 3s (3 attempts of 1s)
```

The health check named `fathom` reports the same as Degraded when any target is silent, and
`fathom.poll.duration` tags the ticks that failed with `error.type` — see
[Run as a service](run-as-a-service.md#5-health).

## 8. Notifications that do not arrive

Bind the receiver to the address the device sends to, on a port the process may open (162 needs
elevation). Event 1502 says a datagram arrived that was not a notification; a v1 trap is translated, not
dropped. An inform the receiver could not acknowledge logs 1504, and the sender sends it again.

## 9. Config that does not bind

The binder is strict: a key no property has stops the process at start, naming the key. `Objcets` under a
variable in `Variables:` is refused as `Objcets`, not silently ignored; so is a watch written the old way, with
`Objects` or `Interval` under `Watches:`, naming them: a watch no longer pulls, so move them to a `Variables:` entry
on the level whose devices should be asked. A breaker ratio outside 0..1, or a deadline shorter
than one attempt, is refused the same way — see [the config file](../reference/config-file.md).

## Next steps

- [Add resilience](resilience.md)
- [Test SNMP code](test-snmp-code.md)
- [Diagnostics](../reference/diagnostics.md)
