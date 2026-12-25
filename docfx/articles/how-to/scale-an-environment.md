# Scale an environment

Tens of thousands of targets are one environment, polled on one cadence, and the numbers below are what
the SDK measures for that on one machine. What scales is decided by the shape of the config, so this
page is about shape first and knobs second.

## Prerequisites

- [Configure from a file](../tutorial/06-configure-from-a-file.md) and [Run as a service](run-as-a-service.md).
- The scale harness, `ScaleTests` in `tests/Fathom.Snmp.Core.Tests`: `FATHOM_SCALE=20000 FATHOM_SCALE_MODE=discover` runs it at size.

## 1. Name the environment as a service, not as rows

A row per target is fine to a few thousand. Beyond that the framework's configuration binder is the cost:
every provider answers a section's children by scanning every key it holds, so binding twenty thousand rows
is quadratic, and it happens again on every reload.

| Stage at 20,000 targets | Rows in the config | Discovered service |
| --- | --- | --- |
| Bind the config | 15.1 s | 6 ms |
| Resolve discovery | 15 ms | 173 ms |
| Compose the tree | 1.2 s | 1.3 s |
| Start | 0.5 s | 0.6 s |
| Every target answered | 8.0 s (5 s interval, 3 s stagger) | 8.1 s |
| Reconcile with one more target | 16.6 s | 1.4 s |
| Memory | 8 KB per target | 7 KB per target |

A scope that discovers its targets composes in about a second and reconciles in about a second, whatever
the source: the `Services:` section of config (one key per endpoint), a swept network, or a
provider the host adds.

# [C#](#tab/csharp)

<!-- snippet: scale-an-environment-discovered -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab
        .Variable("sysUpTime", counters => counters.WithObjects("ifHCInOctets"))
        .WithInterval(TimeSpan.FromMinutes(1))
        .WithStagger(TimeSpan.FromSeconds(30))              // spread the first ticks across half the interval
        .WithTimeout(TimeSpan.FromSeconds(2))
        .WithRetries(1)
        .WithInFlight(2)                                    // per target: an agent is asked two things at once, never twenty
        .Scope("switches", switches => switches
            .Discover("snmp://switches", service => service.WithCommunity("public")))   // Services:switches:snmp: [...] in configuration
        .Scope("campus", campus => campus
            .Discover("10.20.0.0/16", sweep => sweep.WithCommunity("public"))));        // a sweep: a target per host address
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: scale-an-environment-discovered -->
```yaml
Fathom:
  Environments:
    lab:
      Variables:
        - { Objects: [ sysUpTime, ifHCInOctets ] }
      Interval: 00:01:00
      Stagger: 00:00:30                  # spread the first ticks across half the interval
      Timeout: 00:00:02
      Retries: 1
      InFlight: 2                        # per target: an agent is asked two things at once, never twenty
      Scopes:
        switches:
          Discover:
            Service: snmp://switches     # Services:switches:snmp: [...] in configuration
            Community: public
        campus:
          Discover:
            Service: 10.20.0.0/16        # a sweep: a target per host address
            Community: public
```

---

> [!IMPORTANT]
> The `campus` scope scans its network: a /16 is 65,534 targets, and every interval asks them all, the empty ones too. Where
> most addresses are empty, find the devices once (`fathom config add`) and list them. See
> [What scans a network](../reference/network-requirements.md#what-scans-a-network).

## 2. Size the substrate

`Fathom:Exchange` sizes the socket set every channel shares. The defaults suit one machine; the words that
matter at scale:

# [C#](#tab/csharp)

<!-- snippet: scale-an-environment-exchange -->
```csharp
FathomConfig config = new FathomConfig()
    .WithExchange(exchange =>
    {
        exchange.Sockets = 4;                       // receive loops; more spread a burst of replies across cores
        exchange.ReceiveBuffer = 8 * 1024 * 1024;   // bytes per socket; the kernel caps it at its maximum (rmem_max on Linux)
        exchange.InFlight = 16_384;                 // exchanges outstanding across the whole process; a memory ceiling
    });
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: scale-an-environment-exchange -->
```yaml
Fathom:
  Exchange:
    Sockets: 4                       # receive loops; more spread a burst of replies across cores
    ReceiveBuffer: 8388608           # bytes per socket; the kernel caps it at its maximum (rmem_max on Linux)
    InFlight: 16384                  # exchanges outstanding across the whole process; a memory ceiling
```

---

Watch `fathom.host.udp.undelivered` on the meter: it is the kernel's own count of datagrams it received and
could not deliver, and a rising number means the receive buffer is too small for the burst the stagger
produces. Widen `Stagger` or `ReceiveBuffer`.

## 3. Pace the devices, not the process

`InFlight` and `Rate` are the device's words and are shared by every channel to it, so a cmdlet run beside
the service does not double what an agent is asked. `Timeout` and `Retries` decide how long a silent device
holds an in-flight permit; `Breaker` leaves one that stopped answering alone for the break. On a large environment
set `Breaker` at the environment so a rack that goes dark costs one probe per break rather than a timeout per
tick.

## 4. What the numbers do not include

The harness answers every target from one in-process agent on loopback. Real devices answer in
milliseconds to seconds, so the in-flight bound, not the substrate, is what the interval has to fit: at two
seconds per silent device and a process-wide bound of sixteen thousand, an environment where ten thousand devices
are dark spends the whole interval waiting on them. That is what `Breaker` is for.

## 5. Plan the capacity

Work through four numbers before the device count grows. The example is 20,000 devices polled every 60 seconds.

**Requests per second.** Each variable is one request per device per interval, more when a table needs several
GETBULK round trips. Two variables on 20,000 devices every 60 s is about 670 requests a second on average. `Stagger`
is what makes it an average: without it every device is asked in the same instant, and the burst of replies is what
overflows a receive buffer. Set `Stagger` to a large part of the interval.

**In flight.** A device that answers holds a slot for milliseconds. A silent one holds it for
`Timeout × (Retries + 1)`: with a 2 s timeout and one retry, 4 s. If 5% of 20,000 devices are dark, that is 1,000
slots held for 4 s of every tick. `Exchange:InFlight` defaults to 1,024 per processor, and `Queue` (1,024) is how many
more may wait before a call is refused with `SnmpOverloadedException`. Size `InFlight` above the dark devices you
expect, and set `Breaker` so a device that stays silent is left alone for the break instead of costing a timeout
every tick.

**The kernel's receive buffer.** `Exchange:ReceiveBuffer` asks for 4 MiB per socket and the kernel caps what it
grants. On Linux raise the cap first (`net.core.rmem_max`) or the larger value is silently trimmed. Watch
`fathom.host.udp.undelivered`: if it rises, replies are being dropped before Fathom sees them. File descriptors are
not a constraint: every channel shares one small socket set (`Exchange:Sockets`, 2 by default), so 20,000 devices do
not mean 20,000 sockets.

**Memory and storage.** The tree costs about 7 to 8 KB per target, so 20,000 targets are roughly 160 MB before any
samples are buffered. With a store, rows per day are `devices × instances per device × 86,400 / interval`: 20,000
devices × 50 instances every 60 s is 1.44 billion rows a day. Decide a `Retention` and an interval per variable with
that product in hand; fast intervals belong on the few objects that need them.

The measurements on this page come from one in-process agent on loopback, as the previous section says. Treat the
arithmetic as the plan and your own first week of `fathom.poll.duration` and `snmp.client.active_requests` as the
truth.

## Next steps

- [Run as a service](run-as-a-service.md)
- [Add resilience](resilience.md)
