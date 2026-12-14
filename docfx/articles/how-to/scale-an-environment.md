<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Scale an environment

Tens of thousands of targets are one environment, polled on one cadence, and the numbers below are what
the SDK measures for that on one machine. What scales is decided by the shape of the configuration, so this
page is about shape first and knobs second.

## Prerequisites

- [Configure from a file](../tutorial/08-configure-from-a-file.md) and [Run as a service](run-as-a-service.md).
- The scale harness, `ScaleTests` in `tests/Fathom.Snmp.Core.Tests`: `FATHOM_SCALE=20000 FATHOM_SCALE_MODE=discover` runs it at size.

## 1. Name the environment as a service, not as rows

A row per target is fine to a few thousand. Beyond that the framework's configuration binder is the cost:
every provider answers a section's children by scanning every key it holds, so binding twenty thousand rows
is quadratic, and it happens again on every reload.

| Stage at 20,000 targets | Rows in the configuration | Discovered service |
| --- | --- | --- |
| Bind the configuration | 15.1 s | 6 ms |
| Resolve discovery | 15 ms | 173 ms |
| Compose the tree | 1.2 s | 1.3 s |
| Start | 0.5 s | 0.6 s |
| Every target answered | 8.0 s (5 s interval, 3 s stagger) | 8.1 s |
| Reconcile with one more target | 16.6 s | 1.4 s |
| Memory | 8 KB per target | 7 KB per target |

A scope that discovers its targets composes in about a second and reconciles in about a second, whatever
the source: the `Services:` section of configuration (one key per endpoint), a swept network, or a
provider the host adds.

# [C#](#tab/csharp)

<!-- snippet: scale-an-environment-discovered -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Watch("counters", counters => counters.WithObjects("sysUpTime", "ifHCInOctets"))
    .Environment("lab", lab => lab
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
  Watches:
    counters:
      Objects: [ sysUpTime, ifHCInOctets ]
  Environments:
    lab:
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

## 2. Size the substrate

`Fathom:Exchange` sizes the socket set every channel shares. The defaults suit one machine; the words that
matter at scale:

# [C#](#tab/csharp)

<!-- snippet: scale-an-environment-exchange -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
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

## Next steps

- [Run as a service](run-as-a-service.md)
- [Add resilience](resilience.md)
