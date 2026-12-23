# Scale, buffer and back-pressure

Every stream in Fathom is an `IAsyncEnumerable<T>` fed through a `System.Threading.Channels` channel, and
every channel is declared once: how many items it holds and what happens when it is full. This page is those
declarations, from the socket up, and what the substrate does when the environment is large.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `context`, plus
`using System.Net;` and `using System.Threading.Channels;`.

- **Minimum:** one receiver with an `FathomStreamPolicy`.
- **Fits into:** the configuration's `Receivers:` and the words `InFlight` and `Rate` at any level — see
  [Scale an environment](scale-an-environment.md) for the numbers.

## 1. Choose a stream policy

<!-- snippet: scale-and-buffering-stream-policy -->
```csharp
await using var receiver = new UdpSnmpNotificationReceiver(
    new IPEndPoint(IPAddress.Any, 162),
    policy: FathomStreamPolicy.DropOldest(10_000));
```

| Policy | When the buffer is full |
| --- | --- |
| `FathomStreamPolicy.Unbounded` | it grows; memory is the bound, so only for a reader you trust to keep up |
| `FathomStreamPolicy.Wait(n)` | informs are still acknowledged; up to 1,024 more wait behind the buffer, then the socket loop waits, the kernel buffer absorbs, and the kernel drops |
| `FathomStreamPolicy.DropOldest(n)` | the oldest waiting notification is discarded for the newest |
| `FathomStreamPolicy.DropNewest(n)` | the arriving notification is discarded; what is waiting is kept |

A receiver given no policy is `Wait(1024)`: it loses nothing in the process, and a full buffer leaves the kernel to
drop, so a flood of forged traps cannot grow its memory. Choose a drop policy when the newest traps matter more than
the oldest. `IsLossy` says whether a policy can drop. In the configuration the same words are `Buffer:` and `WhenFull:`
under a receiver — see [Send and receive traps and informs](traps-and-informs.md#2-declare-the-receiver-in-the-configuration).

## 2. Count the loss

A lossy policy is honest about it: `receiver.DroppedCount` is how many notifications the policy discarded
since the socket opened, exact under every drop mode, and each one is logged as event 1505 with its source
and trap OID. An inform is acknowledged before it is buffered, so a dropped inform was still acknowledged.

<!-- snippet: scale-and-buffering-count-the-loss -->
```csharp
Console.WriteLine($"{receiver.DroppedCount} dropped");
```

The data plane's readers keep the same rule. Each reader holds its own buffer of up to 1,048,576 samples, and a full one
gives its oldest up to the newest, so a reader that falls behind costs itself samples and never makes a poll wait. The
buffer takes memory only for what waits in it, about 240 bytes a sample: nothing for a reader that keeps up, 250 MB for
one that has stopped. A 200-port switch's `ifTable` is about 4,200 samples in one tick.

`plane.WithBuffer(n)` is the same stream with another size: fewer for a live view, more for a reader that must outlast a
longer stall. A sink says it in the configuration, as `Sinks: { history: { Kind: store, Buffer: 4000000 } }`. A bigger
buffer carries a sink over a burst or a pause; one that is always slower than the polls still loses samples in the end.
When the host stops, or its configuration changes, each sink is given what was waiting for it before it ends, within the
host's shutdown timeout.

`plane.DroppedCount` is how many its readers have lost; the hosted plane reports it on the meter as
`fathom.plane.dropped`, and a reader says when it fell behind (event 1032) and, once it has caught up, how many it
lost (event 1033).

## 3. Bound the wire

A target's `InFlight` is how many exchanges may be outstanding to it at once; `Rate` is how many a second
may start. Both cascade from the environment, so one word at the environment paces every device, and a scope's word
paces a site. An exchange beyond the limit waits its turn; one that would wait past the target's `Deadline`
is refused with `SnmpOverloadedException`, which names the limit.

# [C#](#tab/csharp)

<!-- snippet: scale-and-buffering-bound-the-wire -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .WithInFlight(2)
        .WithRate(20)
        .WithDeadline(TimeSpan.FromSeconds(10)));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: scale-and-buffering-bound-the-wire -->
```yaml
Fathom:
  Environments:
    lab:
      InFlight: 2
      Rate: 20
      Deadline: 00:00:10
```

---

The limiter is the framework's `PartitionedRateLimiter`, one partition per target, so a slow device holds
only its own place in the queue.

## 4. Size the substrate

`SnmpSockets` shapes every socket the SDK opens: dual-mode IPv6 so one socket speaks both families, a 4 MB
receive buffer so a burst of replies is absorbed before the kernel drops any, and on Windows the reset
behaviour that would otherwise close a socket when one device answers with ICMP unreachable. A manager's
exchange holds one socket per local address and follows the host's address changes, so a new interface is
used without a restart.

`fathom.host.udp.undelivered` on the meter is the kernel's own count of datagrams it could not deliver: if
it climbs during a poll, the receive buffer is too small for the burst, or the readers are too slow.

## 5. Bound the listener

An agent's `SnmpListenerOptions` is the same declaration on the receiving side: `Queue` datagrams waiting,
`Concurrency` handlers, `ReceiveBuffer` bytes in the kernel — see
[Serve an agent](serve-an-agent.md#5-tune-the-listener).

## 6. Buffer the log, not the samples

At scale the wire's Debug and Trace lines are the largest stream in the process. `Logging.Buffer` in the
configuration holds them in the host's log buffer and releases them only when a poll fails, so the journal
carries the datagrams that led to a failure and none of the ones that went fine — see
[Run as a service](run-as-a-service.md#2-the-configuration).

## Next steps

- [Scale an environment](scale-an-environment.md)
- [Add resilience](resilience.md)
- [Keep a durable store](durability.md)
