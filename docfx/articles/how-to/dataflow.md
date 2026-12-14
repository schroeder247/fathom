<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Build a pipeline over the plane

Fathom ships no pipeline framework. Every stream is an `IAsyncEnumerable<T>`, every stage is the BCL's async
LINQ, and a topology of your own is `System.Threading.Channels` or TPL Dataflow with the plane at its head.
This page is how the SDK's streams meet those.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `context` with a `Watches:`
section so `context.Plane` exists, plus `using System.Threading.Channels;` and, for §4,
`using System.Threading.Tasks.Dataflow;` (TPL Dataflow ships with .NET; no package).

- **Minimum:** one `FathomDataPlane` and async LINQ.
- **Fits into:** every consumer of the plane in a process, which all share one poll — see
  [How watching works](../concepts/watching.md).

## 1. The plane is the head

<!-- snippet: dataflow-head -->
```csharp
FathomDataPlane plane = context.Plane!;

await foreach (SnmpVariableSample sample in plane
    .Where(sample => sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal))
    .Take(2))
    Console.WriteLine($"{sample.Target} {sample}");
```

Output:

```text
core-2 ifInOctets.1 = 18162
core-1 ifInOctets.1 = 18161
```

Every reader of the plane gets the whole stream from the moment it attaches, and the devices see one poll
however many readers there are: `plane.Leaves` is the polls, `plane.Readers` the readers.

## 2. Windows and detectors

`Windows(width)` groups the stream into time windows, each an `SnmpVariableSampleBatch` with its targets and
a per-target set; a detector is a `Select`:

<!-- snippet: dataflow-windows -->
```csharp
await foreach (SnmpVariableSampleBatch window in plane.Windows(TimeSpan.FromSeconds(1)).Take(1))
    Console.WriteLine($"{window}: {string.Join("; ", window.Targets.Select(t => $"{t} " + string.Join(", ", window.For(t).Entries)))}");

Func<SnmpVariableSample, double> score = sample => sample.Value.As<uint>() / 20000.0;
await foreach (var alert in plane.Select(sample => (sample, score: score(sample))).Where(scored => scored.score > 0.9).Take(1))
    Console.WriteLine($"anomaly {alert.score:0.00}: {alert.sample.Scope}/{alert.sample.Target} {alert.sample}");
```

Output:

```text
[18:08:21.000, 18:08:22.000) 12 sample(s) from 3 target(s): core-1 ifOperStatus.1 = 1, ifInOctets.1 = 18161; core-2 ifOperStatus.1 = 1, ifInOctets.1 = 18162; edge-1 ifOperStatus.1 = 2, ifInOctets.1 = 18163
anomaly 0.91: dc-b/edge-1 ifInOctets.1 = 18163
```

An ML.NET `PredictionEngine.Predict` slots into `score` unchanged.

To write the stream in bulk rather than analyse it, `Chunk(size, interval)` cuts it by count or by time, whichever
comes first: a chunk goes when it holds `size` samples, and what a quiet stream holds goes when `interval` passes, so a
writer never sits on its last few. It cuts by the clock the writer runs on, where `Windows` cuts by the samples' own,
and what it holds when the stream ends or is cancelled goes first. The store writes its history this way.

## 3. A filter from text

A presentation layer — a cmdlet's `-Filter`, an HTTP query string, an alert rule — hands the plane text,
and `Where(string)` compiles it with the framework's dynamic LINQ:

<!-- snippet: dataflow-filter-from-text -->
```csharp
await foreach (SnmpVariableSample sample in plane.Where("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 18161").Take(1))
    Console.WriteLine($"{sample.Target} {sample}");
```

A watch's `Rules:` in the configuration are the same predicates, applied by the hosted plane and logged at the rule's
level (event 1010) — see the [Cookbook](../cookbook.md), recipe 24.

## 4. Fan out into a graph you own

A `Channel<T>` is a queue between the plane and a consumer that must not slow it; a TPL Dataflow block is a
stage with its own concurrency. Either takes the plane as an `await foreach`:

<!-- snippet: dataflow-fan-out -->
```csharp
var toSink = new ActionBlock<SnmpVariableSample>(
    async sample => await sink.WriteAsync(sample),
    new ExecutionDataflowBlockOptions { BoundedCapacity = 10_000, MaxDegreeOfParallelism = 4 });

await foreach (SnmpVariableSample sample in plane)
    await toSink.SendAsync(sample);                      // waits when the block is full: back-pressure
toSink.Complete();
await toSink.Completion;
```

`sink` is any `IFathomSampleSink` — a twin, or your own — and `FathomSinks.WriteAsync(sink, plane)` is this
loop in one call when no block is needed.

## 5. Serve what came out

A stream you transformed is still samples, and samples serve: `SnmpServe.Serve` on any
`IAsyncEnumerable<SnmpVariableSample>` is one twin per target — see
[Serve an agent](serve-an-agent.md#6-serve-every-polled-target-as-a-twin).

## Next steps

- [How watching works](../concepts/watching.md)
- [Keep a durable store](durability.md)
- [Serve an agent](serve-an-agent.md)
