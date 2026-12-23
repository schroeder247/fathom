# How watching works

Watching is subscribing to a poll. In a configured tree the `Variables` say what is polled and how often, and
`site.Watch(IfMib.IfTable)` joins that poll at any level. Beneath it, a node holds a plan, reads on a
cadence, and every reader sees the samples. This page explains what happens at each tick, how a plan
cascades through the tiers, what a monitor keeps, and how the data plane makes one poll serve everybody.

## Where this sits

```mermaid
flowchart LR
    PL["FathomPollPlan (Objects, Interval)"] -->|Watch| E["FathomEnvironment"]
    E -->|Slot: one plan per child| S["FathomScope"]
    S -->|Refine: the branch's objects| V["SnmpVariableScope"]
    S -->|one FathomPoll per shape| T["FathomTargetNode"]
    T -->|GetAsync each tick| C["ISnmpChannel"]
    T -->|Merge| M["FathomMonitor"]
    M -->|one shared monitor| P["FathomDataPlane"]
```

## Two ways to watch

| You have | You write | How often |
| --- | --- | --- |
| a node the configuration composed: an environment, a scope, a target, a branch | `site.Watch(IfMib.IfTable)` | what its `Variables` say |
| a part used by itself: a channel, a module client, a tree composed by hand | `channel.Watch(IfMib.IfTable, TimeSpan.FromSeconds(30))` | what the call says |

A scalar or a cell yields `SnmpValueSample<T>`, a table `SnmpRowSample<TRow>`, a name or an OID `SnmpVariableSample`,
each stamped with where it came from. Leaving the loop leaves the poll.

Watching what no variable polls is an `InvalidOperationException` that names the variable to add, and so is giving
an interval to a configured node, because its variables already say it. A device that fails to answer yields
nothing to a typed watch; watched by name, its failure is a sample with `Failure` set.

However many watch the same objects of one device as often, the device is asked once: the first starts the poll
and the last to leave ends it.

## The plan

`FathomPollPlan(Objects, Interval)` says what and how often. Its other words have defaults:

| Word | Default | Meaning |
| --- | --- | --- |
| `Stagger` | 0 | how far apart the children of a scope start, so an environment does not fire in one burst |
| `Offset` | 0 | how long after `Watch` the first tick fires |

`plan.With(overrides)` applies an `FathomPollOverrides` (interval, stagger; each optional).
Every node has `PollOverrides`, written by `Interval` and `Stagger` in the configuration (`Timeout` and `Retries` are the wire's words and reach the channel, not the plan), and the
plan cascades: the environment's overrides first, then the scope's, then the target's, then the variable
scope's. The nearest word wins, and a node that says nothing passes the plan through.

## What `Watch` does at each tier

`IFathomPollable.Watch(plan)` returns an `FathomMonitor` and starts the poll; disposing the last monitor over it stops it.

- **A scope** applies its overrides, gives each child a slot (its `Offset` advanced by its share of `Stagger`: the index over the
  count, so the children spread evenly across the window and a restart lands on the same spread), calls `Watch` on each child, and merges the monitors it gets back into one stamped with the
  scope's name.
- **A target node** is where the wire is. Its children are variable scopes; each `Refine`s the plan to the
  objects under its `Branch` and applies its own overrides. Refined plans with the same shape (interval,
  stagger, offset) are batched into one `FathomPoll` on the target's channel, so a target with five variable
  scopes at one interval sends one GET per tick, and the objects are distinct.
- **A variable scope** watched directly narrows the plan to its branch and watches the target's channel
  with it.

Names are resolved at the scope that has a corpus, so a plan written as names reaches the wire as OIDs.

## The tick

One `FathomPoll` is one `PeriodicTimer` and one source. At each tick it calls `GetAsync(plan.Objects)` on the
channel, writes each sample into `Latest` keyed by object, and offers it to every attached reader. A tick
that throws is one bad tick: it is logged as event 1006 with the tick number, counted in `Status`, and the
cadence asks again next tick. A poll never stops because a device stopped answering; the breaker beneath the
channel is what stops the datagrams.

`Offset` delays the first tick and anchors the cadence to it, so two plans with the same interval and
different offsets never tick together. `Stagger` is the scope's way of assigning offsets across its children.

Every tick is a trace of its own, a span named `fathom.poll` tagged with the node and the tick, and the tick's duration
lands in the `fathom.poll.duration` histogram whether it answered or failed; [Diagnostics](../reference/diagnostics.md) lists the rest.

## What a monitor keeps

`FathomMonitor` is `IAsyncEnumerable<SnmpVariableSample>`, and a little more:

| Member | Answers |
| --- | --- |
| `await foreach` | every sample from now on; each reader has its own buffer of 1,048,576, oldest dropped when full |
| `WithBuffer(n)` | the same stream, its reader holding at most `n` samples |
| `Current` | the latest sample per object across every leaf, true even with no reader attached |
| `Status` | the fold of every leaf's `FathomPollStatus`: polls, answering, broken, ticks, failures, the last tick, the last failure |
| `Readers` | how many enumerators are attached |
| `Leaves` | how many polls are beneath it |
| `StampedBy(node, tier)` | a monitor whose samples carry this node's name at its tier |
| `Merge(children)` | one monitor over many; the tree uses it at every scope |

A monitor is **hot**: the poll runs whether or not anyone enumerates, `Current` fills at the first tick, and
a reader who attaches later starts from the next sample. There is no history in a monitor; a window over the
stream (`Windows(width)`) or a sink (`FathomSinks.WriteAsync`) is where history goes.

## The sample's stamps

Each sample leaves the channel as `(Object, Value, At)` with its `Definition`. On the way up, `StampedBy`
adds `Target`, `Scope` and `Environment`, so a sample read at the top knows which device it came from and
through which scope. That is what `SnmpVariableSampleBatch.For(target)` groups by and what a rule's
`Target` refers to.

## The plane: one poll, many readers

An environment has one thing worth polling and many consumers who want it. `FathomDataPlane` is one monitor shared:
constructed over a pollable and a plan (`new FathomDataPlane(environment, plan)`), or over any stream
(`FathomDataPlane.Over(samples)`) for a replay. In a container, the configuration's variables declare it — the plane is
`root.Watch(FathomPollPlan.Declared)`, every target pulling what the levels above it say — and
`FathomContext.Plane` hands it out; `IFathomPollable.Watch(plan)` on any node still
starts a poll of its own beside it, for a plan the configuration does not declare.

The plane adds the operators an environment needs and nothing else: `Where(predicate)` and `Select(selector)`
take Dynamic LINQ text (`Object.Name == "ifOperStatus.1" && Value == 2`), `Windows(width)` batches
by time, `Log(logger, rules)` applies `FathomLogRule` predicates once for everybody, and `Serve()` turns the
plane into one twin per target. The `Watches:` section names views of it: `plane.Watch("name")` is the
samples one watch's `Where` admits, the sinks it names are fed from that view, and its `Rules` are these rules,
written as text. A watch polls nothing; reading one does not add a poll.

## Lifetime

A poll starts at `Watch` and stops when the last monitor over it is disposed. In a container the plane watches when the
host starts (`FathomHostedConfiguration`) and stops when it stops. A reload that adds a target adds a leaf to the
running monitor; one that removes a target retires its poll; readers stay attached throughout. The health
check `fathom` reads the environment: unhealthy when the configuration is invalid, degraded while some targets have
not answered yet, healthy when every target has.

## Next

- [Streams and queries](streams-and-queries.md): what to do with the samples.
- [Scale an environment](../how-to/scale-an-environment.md): stagger, rate and in-flight across thousands of targets.
