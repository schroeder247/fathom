# Add resilience

SNMP gives you one failure signal, silence, and at environment scale silence is expensive: a poll of ten thousand
devices where fifty are dark spends fifty timeouts of dead air every cycle. Resilience in Fathom is five
words a target carries — `Timeout`, `Retries`, `Breaker`, `Deadline`, `InFlight` (and `Rate`) — cascading from
the environment down and applied at the exchange, beneath every channel, by the framework's resilience
pipeline. Nothing is wrapped by hand.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `context`, `factory`, plus
`using System.Net;`.

- **Minimum:** an `SnmpTarget` and its `FathomTargetResilience` words — §1 needs no environment.
- **Fits into:** the words at the environment, a scope, and a target's `Channel`, in code
  or in a configuration (§2).

## 1. The words, on one target

<!-- snippet: resilience-words-on-one-target -->
```csharp
var target = new SnmpTarget
{
    Name = "core-1",
    EndPoint = IPEndPoint.Parse("10.0.0.1:161"),
    Timeout = TimeSpan.FromSeconds(2),                  // one attempt
    Retries = 1,                                        // RFC 3413 §3: the same bytes, the same request id, again
};
var words = new FathomTargetResilience(
    Breaker: new FathomBreaker(FailureRatio: 0.5, MinimumThroughput: 10, SamplingDuration: TimeSpan.FromSeconds(30), BreakDuration: TimeSpan.FromSeconds(30)),
    Deadline: TimeSpan.FromSeconds(5),                  // the whole exchange, retransmits included
    InFlight: 2,                                        // outstanding exchanges to this device at once
    Rate: 20);                                          // exchanges a second; the rest wait their turn

await using ISnmpChannel channel = factory.Create(target, resilience: words);
```

The timeout and retransmit count are SNMP's own (RFC 3413's `snmpTargetAddrTimeout` and `snmpTargetAddrRetryCount`), so
they sit on the target; the rest are Fathom's, so they travel beside it. The engine wraps the exchange in a pipeline
built from both (`FathomResilience.For`), one per target's words, shared by every channel to it, with the container's
logging and meter. A target with none of them gets the bare exchange.

## 2. The words cascade

At the environment they apply to every target beneath; a scope's word overrides for its targets; a target's
own `Channel` word wins:

# [C#](#tab/csharp)

<!-- snippet: resilience-cascade -->
```csharp
FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
    .WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1).WithDeadline(TimeSpan.FromSeconds(6))
    .WithBreaker(breaker => { breaker.FailureRatio = 0.5; breaker.BreakDuration = TimeSpan.FromSeconds(30); })
    .WithInFlight(2)
    .Scope("dc-a", scope => scope.WithRetries(2)
        .Target("core-1", "10.0.0.1")
        .Target("core-2", "10.0.0.2", target => target.WithChannel(channel => channel.WithRetries(0)))));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: resilience-cascade -->
```yaml
Fathom:
  Environments:
    lab:
      Timeout: 00:00:02
      Retries: 1
      Deadline: 00:00:06
      Breaker: { FailureRatio: 0.5, BreakDuration: 00:00:30 }
      InFlight: 2
      Scopes:
        dc-a:
          Retries: 2
          Targets:
            core-1: { Address: 10.0.0.1 }
            core-2: { Address: 10.0.0.2, Channel: { Retries: 0 } }
```

---

`FathomConfiguration.Declared(configuration)` shows what each target ended up with. The words are validated at
start: a ratio outside 0..1, or a deadline shorter than one attempt's timeout, stops the process from
starting rather than making one device silently mute.

## 3. Catch an open circuit

Every failure a caller sees is one thing, "this target is not answering": a timeout after every retransmit,
an open circuit, and a passed deadline all surface as `SnmpUnreachableException`. The state behind it is
readable at any time.

<!-- snippet: resilience-catch-an-open-circuit -->
```csharp
try
{
    await channel.GetVariablesAsync(["sysName"]);
}
catch (SnmpUnreachableException silent)
{
    Console.WriteLine(silent.Message);
}

if (channel is IFathomCircuit wire) Console.WriteLine(wire.Circuit);   // Closed, Open, HalfOpen, Isolated, or None
```

Output:

```text
'10.0.0.1:161' did not answer within 4s (2 attempts of 2s)
Open
```

`FathomTargetNode.Circuit` reads the same state for a target in the tree, and `FathomPollStatus.Broken` counts
how many targets beneath a plane or a context are being left alone right now.

## 4. Watch the wire

Event 1305 says each retransmit; `fathom.exchange.retransmits` counts them by target on the meter; Polly's
own `resilience.polly.*` instruments sit beside them for the breaker and the deadline. The breaker's turns are said
naming the target: 1311 at Warning when it opens, 1312 and 1313 at Information when it probes and closes. A node that
keeps failing says so once at Warning (1006 for a tick, 1002 for a read), then at Debug, and once more when it answers
again (1041, 1043), so a rack that goes dark costs a line per node rather than a line per node per tick. Polly's own
log lines for Fathom's pipelines are Debug and name the target (`fathom/core-1/retransmit`), so a host needs no
`Polly` log filter.

```text
dbug: Fathom.Wire.lab.dc-a.core-1[1305] '10.0.0.1:161' did not answer; retransmitting (1 of 2)
```

## Retransmit is not retry

A retransmit is RFC 3413's loop: the same datagram, the same request id, so an agent that already took the
question recognises the duplicate. It is implemented as the framework's retry with zero delay, and that is
the only retry the SDK does. A read that fails after its retransmits is not asked again on a later tick by
anything but the next tick.

## Too big is not unreachable

A read too large for one message is the request's fault, not the target's, and none of the words above
touch it. The client packs a GET into PDUs that fit — RFC 3417's 1472 bytes, or the engine's `msgMaxSize`
at v3 when that is smaller — and answers an agent's `tooBig` by asking again for half as much, remembering
the size for the rest of the read. What cannot be made smaller (one binding, or a SET, which is one
transaction) and will not fit a datagram is `SnmpMessageSizeException`: never retransmitted, never counted by
the breaker, because the same bytes would only be refused again.

## Next steps

- [Scale an environment](scale-an-environment.md)
- [Troubleshoot](troubleshoot.md)
