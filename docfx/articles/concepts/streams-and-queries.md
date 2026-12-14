<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Streams and queries

Everything Fathom reads is a stream, and every stream is `IAsyncEnumerable<SnmpVariableSample>`. A GET is a
short one; a walk is a longer one; a poll is one that does not end. This page explains why one shape serves
all three, what "hot" means, where back-pressure lives, and where the SDK's operators stop and the BCL's begin.

## Where it sits in the ladder

```mermaid
flowchart LR
    Q["ISnmpQueryable: GetAsync · WalkAsync"] -->|a stream that ends| S["IAsyncEnumerable of SnmpVariableSample"]
    P["IFathomPollable: Observe"] -->|a stream that does not| S
    S -->|ReadAsync · SnapshotAsync · TableAsync| V["SnmpVariableSet · SnmpTable"]
    S -->|Windows · Paced| B["SnmpVariableSampleBatch"]
    S -->|await foreach · BCL async LINQ| Y["your code"]
    S -->|FathomSinks.WriteAsync| K["IFathomSampleSink: SnmpTwin · FathomLogTap"]
```

## Two interfaces, one element

`ISnmpQueryable` has two verbs, `GetAsync(objects)` and `WalkAsync(root)`, and both return a stream that
ends when the device has answered. `IFathomPollable` has one, `Observe(plan)`, and returns an `FathomMonitor`,
a stream that ends when you dispose it. Every tier of the tree implements both, and so does a channel for the
first, so the code that consumes a read and the code that consumes a poll is the same `await foreach`.

The element is always `SnmpVariableSample`: an object, a value, a time, and the stamps the tree adds. A
sample from a GET and a sample from the hundredth tick are the same type with the same fields, which is why
a rule, a sink or a window written for one works for the other.

## Pull and push are equals

`IAsyncEnumerable<T>` is pull: the consumer asks, the producer answers. A poll is push: the device is asked
on a cadence whether or not anyone is listening. `FathomMonitor` joins the two with a bounded
`System.Threading.Channels` channel per reader: the poll writes, the enumerator reads, and a slow reader does
not slow the poll. Fathom uses no Rx and no Ix; the BCL's async LINQ (`System.Linq.AsyncEnumerable`) is the
query language, so `Where`, `Select`, `GroupBy`, `Take` and `ToListAsync` work on any of these streams without
an adapter.

## What is not a stream keeps its natural shape

A snapshot is a set, not a sequence: `ReadAsync` and `SnapshotAsync` fold a stream into `SnmpVariableSet` on
a channel or a target, and into `SnmpVariableSetCollection` — one set per target, by name — on a scope;
`TableAsync` folds one target's walk into `SnmpTable`. A window of time is `SnmpVariableSampleBatch`: `Start`, `Width`, `End`, the samples, `Targets`,
`Latest`, and `For(target)` to get one target's set out of it. Use the stream when you react to each sample;
use the set when you compare, diff or serve a moment.

## Hot, and attaching cannot race the first tick

A monitor is hot. `Observe` starts the poll; `Current` fills on the first tick whether anyone enumerates or
not; a reader who attaches later gets the next sample, not a replay. This is deliberate: the environment's state is
`Current`, the stream is what changed, and a reader that needs both reads `Current` first and then attaches,
in that order, with nothing lost in between because the poll is one writer and the buffer is per reader.

`FathomDataPlane.Over(samples)` wraps a cold stream (a recording, a test fixture) in the same shape, so code
written against the plane runs on a replay.

## Back-pressure lives in the buffer, declared once

Each reader of a monitor has a bounded buffer of 1024 samples, `DropOldest` when full: a reader that stops
reading loses the oldest samples, never the poll's cadence and never another reader's samples. A notification
receiver declares its policy the same way with `FathomStreamPolicy` (`Unbounded`, `Wait(capacity)`,
`DropOldest(capacity)`, `DropNewest(capacity)`), written in the configuration as the receiver's `Buffer` and `WhenFull` words.
A drop is silent by design; a stream never fails because a reader is slow, and `Current` still holds the latest sample per object.

For a reader that wants the cadence smoothed rather than the samples dropped, `Paced()` re-times a stream to
its samples' `At` stamps, which turns a replay into a live-looking feed.

## What Fathom owns, and where you take over

Fathom's operators are the ones that need SNMP knowledge:

| Operator | On | Does |
| --- | --- | --- |
| `Windows(width)` | any stream | batches by time into `SnmpVariableSampleBatch` |
| `Paced()` | any stream | replays at the samples' own timing |
| `Where(text)`, `Select(text)` | `FathomDataPlane` | Dynamic LINQ over the sample, for rules written as configuration |
| `Log(logger, rules)` | `FathomDataPlane` | applies `FathomLogRule` predicates and logs the matches once |
| `Serve()` | `FathomDataPlane` | one `SnmpTwin` per target, each an agent that follows the stream |
| `WriteAsync(samples)` | `IFathomSampleSink` | drains a stream into a twin, a tap, or your sink |

Everything else is the BCL's. A rate over a counter is `Windows` plus a `Select` over consecutive batches; a
threshold is `Where`; a per-target fan-out is `GroupBy(sample => sample.Target)`. None of these needs a Fathom
type, which is the point of one element type and one stream shape.

## Next

- [How watching works](watching.md): where the samples come from.
- [Dataflow](../how-to/dataflow.md): a stream into TPL Dataflow blocks.
