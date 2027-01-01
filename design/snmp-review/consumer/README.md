<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# SDK consumer checks

A program that changed its target from one agent to another still read the first agent.
That observation led to a review of target identity, host ownership and the public examples.
The checks below run outside the solution so the compiler sees only the SDK references a
consumer would have. They require no devices or credentials.

## Run from the checkout

Install the [SDK and runtimes](../../../docfx/articles/get-started/install.md#prerequisites).
From the repository root run

```bash
bash design/snmp-review/consumer/run.sh
```

The [runner](run.sh) builds three temporary console projects against the source tree.
All reference `Fathom.Snmp.Environment`. Only `Edge` also references
`Fathom.Snmp.Configuration` for YAML. Each program runs on .NET 10 and 11.
The runner exits unsuccessfully on a build error or a failed check and removes the temporary
projects when it exits.

| Program | What a consumer can observe | Checks per runtime |
|---|---|---:|
| [Lifecycle](Lifecycle.cs) | Shared startup and shutdown, failure propagation, release of owned services | 14 |
| [TargetContract](TargetContract.cs) | Stable endpoint and tag semantics, including a read from a different loopback agent | 9 |
| [Edge](Edge.cs) | Missing values, timeouts, sparse tables, cancellation, independent watch readers and a YAML-backed poll | 16 |

At [73b3743](https://github.com/schroeder247/fathom/commit/73b3743c1ad8a4c46b9cedd9b01da90245b212ad),
11 of 39 observations failed per runtime. The failures traced to six defects.
After [3a66ad5](https://github.com/schroeder247/fathom/commit/3a66ad58047d8b1f0395e5769a6a064d0148592a),
all **78 observations passed** across both runtimes in Linux Podman. The solution includes
the [target](../../../tests/Fathom.Snmp.Wire.Tests/SnmpTargetTests.cs),
[two-agent](../../../tests/Fathom.Snmp.Core.Tests/SnmpEngineTargetTests.cs) and
[lifecycle](../../../tests/Fathom.Snmp.Core.Tests/FathomHostLifecycleTests.cs)
regressions. Count standalone observations separately from solution test cases.

## Contracts established by the review

| Observed at the earlier revision | Current behavior |
|---|---|
| A copied target still sent requests to the old device. | Changing the configured endpoint clears the cached resolution. Changing retries keeps it. |
| Mutating a supplied or returned address changed target identity. | A target takes and returns copies of IP endpoints, including an IPv6 scope ID. |
| Switching the operands could change the result of tag equality. | Tag lookup, equality and hashing use ordinal comparisons. |
| An overlapping start could finish before the service was ready and miss its failure. | Callers share readiness and failure. A joining caller can cancel its own wait. |
| A second stop could complete while a service was stopping. | Concurrent stops share one shutdown. A stop requested during startup waits for it. |
| A failed stop could leave the service provider undisposed. | Disposal releases owned services even when shutdown fails. If both actions fail, the stop exception comes first. |

The [lifetime guide](../../../docfx/articles/concepts/lifetime-and-thread-safety.md)
explains how to apply these rules with an engine, a hosted application or a custom exchange.
The lifecycle checks signal when a service enters an operation and explicitly release it.
Deadlines bound the run. They do not decide when a service is ready.

## What the examples exercise

- The [README](../../../README.md#quickstart) resolves the lab file from a sibling project.
  The [install guide](../../../docfx/articles/get-started/install.md#check-it-works) names the
  Linux test dependencies and runs `dotnet test` from the checkout so it finds `global.json`.
- [Watch](../../../docfx/articles/tutorial/05-watch.md) explains the logging dependency.
  [File configuration](../../../docfx/articles/tutorial/06-configure-from-a-file.md) watches
  the YAML beside `Program.cs`. Editing that file moved the running example from port 17161
  to 17162. The [error guide](../../../docfx/articles/reference/errors.md) separates binding
  at construction from validation at startup.
- [Serve and proxy](../../../docfx/articles/tutorial/07-serve-and-proxy.md) disposes both
  factory-created channels. The [hosted quickstart](../../../docfx/articles/get-started/quickstart.md)
  loads the displayed JSON, resolves the target through the host and reads a value before stopping.

## Distinguishing partial results

The typed fleet read in `Edge` returns the successful name. To see why the other two targets
are missing, read the sample stream on the same scope.

```csharp
await foreach (var sample in scope.GetAsync(["sysName"]))
    Console.WriteLine($"{sample.Target} {sample.Failure?.GetType().Name ?? sample.Value.Type.ToString()}");
```

The three outcomes were `OctetString`, `NoSuchInstance` and `SnmpUnreachableException`.
Arrival order can vary. In the shell examples, check the CLI record's `type` or PowerShell's
`Raw.IsException`. A real string can have the same spelling as an exception's display text.
