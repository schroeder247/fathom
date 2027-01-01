<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# The C# Design Philosophy, applied to Fathom

**Status:** the Fathom-specific half of the maintainer's general C# design philosophy
(a separate document, binding for every C# project and not part of this repository; its principles are cited
here by part and number, as "general III.5"). This file holds what only makes sense with
SNMP vocabulary: the one-function model, the project's vocabulary decisions, the worked examples and
measured studies the general principles cite as evidence, and the register of shapes this project
tried and removed. [`PHILOSOPHY.md`](../docs/PHILOSOPHY.md) (the five audits) and [`CONVENTIONS.md`](../docs/CONVENTIONS.md)
remain the binding project contracts; this file is the bridge from the general principles to them.

**Prime goal, here as everywhere: elegant composition.** Every Fathom decision below is judged first
by whether it composes through native shapes — the ladder of collections, the channel decorators,
the `(Name, Services)` builders, the options graph, the per-reader channel — with nothing invented
in between. When a Fathom-local idiom and a more elegant composition both work, the composition wins
and the idiom is deleted (C13).

**Rule for both files:** a project document may *add* to the general one, never contradict it. When
a Fathom decision turns out to be a general principle, it moves up; when a general rule needs an SNMP
example, the example lives here.

---

## 1. The one shape, in SNMP terms

```
Environment      contains Scopes
  Scope          contains Targets
    Target       contains VariableScopes
      VariableScope   holds an OID branch, a policy, and a channel
        Channel  the wire
```

Every node answers `ISnmpQueryable` (ask it for data) and `IFathomPollable` (tell it to watch).
Commands travel down (`Watch(plan)` hands the plan to children, each applying `plan with { … }`, the
deepest node wins); data travels up (a scope's `FathomMonitor` *is* its targets' monitors merged). The depth you call
at is the blast radius: `env.GetAsync(sysDescr)`, `env["DC-A"].GetAsync(sysDescr)`,
`env["DC-A"]["Core-1"].GetAsync(sysDescr)` — one verb, three depths, no targeting parameter. The
scheduler lives at every level (environment sweep, scope stagger, target micro-scheduler grouping
every due OID into **one PDU**, per-branch interval). The PDU verbs stay `Task`-returning beneath
that, because one PDU is one round trip and pretending otherwise would lie about the wire.

## 2. The one-function model: `value = f(target, oid, time)`

A useful test for any SDK: name the single function everything is a slice of. For Fathom it is
`value = f(target, oid, time)` — every public type is a slice or projection of that space, and it
earns its surface by being honest about which axes it spans. **Each axis keeps its own verb because
each axis has different geometry**: `Where` narrows a *set* (any predicate yields a valid set, so
LINQ's word applies and the result has the set's own shape); `Subtree` narrows a *tree* (the one
predicate with range semantics, and the only one the wire can evaluate); time narrows with the
stream's vocabulary (`At`, `Latest`, windows). Never let one axis borrow another's verb; never scan
when the receiver is sorted (it is a range).


The slice table:

| Slice | Axes it spans | Narrowing verbs it therefore carries |
| --- | --- | --- |
| `MibSubtree` | oid (schema only) | `Subtree` |
| `SnmpVariableSet` | oid, at one (target, instant) | `Subtree` |
| `SnmpVariableSetCollection` | target × oid, at now | `this[target]` / `One` and `Subtree` |
| `SnmpVariableSampleBatch` | target × oid × time | `For` (target), `Subtree` (oid), `At`/`Latest`/`Diff` (time) |
| `IFathomScope` | target (live) | `Where` / `[name]` / `Scopes[name]` / `Targets` |

The loop this closes: definitions describe the tree (`mib.Subtree`), the environment materialises it
(`env.GetSubtreeAsync()`), a `SnmpVariableSet` captures one target's slice, `Diff` compares along time,
and `Serve()` re-materialises a slice as an environment again (a proxy). No translation layer,
because every step addresses the same space.

## 3. Vocabulary decisions (recorded so they are not re-litigated)

- **RFC noun first, .NET role on top.** `Varbind`, `Pdu`, `GetNextRequest`, `Community`, `Usm`,
  `Vacm`, `Counter32`, `TimeTicks` keep their spec spelling, then PascalCase / `I` / `Async`.
- **`Snmp` names SNMP's concepts, `Fathom` names Fathom's** (the maintainer, 2026-11-29; CONVENTIONS §6). The server's
  types are `Fathom*` from the start (`IFathomAggregate`, `IFathomCompute`, `IFathomAlertChannel`), and the SDK's own
  product types were renamed in one change the same day — the tree (`IFathomNode`, `FathomScope`, `FathomEnvironment`),
  the plane and its schedule (`FathomDataPlane`, `FathomMonitor`, `FathomPollPlan`, `FathomWatch`), policies, sinks,
  logging, analysis, the store, telemetry and resilience, discovery and queries, and the verbs that compose them
  (`AddFathom`, `AddFathomSink`, `AddFathomStore`; `Add-FathomEnvironment`, `-Scope`, `-Watch`, `-Policy`, `-Sink`).
  The wire, the MIB, values and variables, tables, targets, agents, channels, notifications, USM and VACM stay `Snmp*`,
  and so, as facts read only through SNMP, do `ISnmpQueryable`, `SnmpIdentification` and `SnmpTopology`.
- **The value side is `SnmpVariable*`** (RFC 3416 §2.1): `SnmpVariableSet`, `SnmpVariableEntry`,
  `SnmpVariableSample`, `SnmpVariableSampleSeries`, `SnmpVariableSampleBatch`,
  `SnmpVariableSampleHistory`, `SnmpVariableSetCollection`, `SnmpVariableSampleDiff`. `MibNode`
  stays (with RFC macro kinds on `Kind`). `ObjectRef` → `SnmpObjectReference`; its conversion verbs
  keep the short word (`ToRef()`/`ToRefs()`).
- **A specific endpoint is a *target*, never a *device*, in the API** — `SnmpTarget`,
  `IFathomTargetNode`. Narrative docs may say "device" but must say *target* for the API concept;
  `DocumentedApiTests` rejects "device" inside a documentation code sample. The words *environment* and
  *fleet* were rejected; the docs word is **environment**.
- **`Watch` is the one word for a continuous read, in C# as in the shell and the file** (the maintainer, 2026-12-22: *"I thought
  we removed observe"*): a node's `Watch(plan)` (`IFathomPollable`) returns a running `FathomMonitor`, and
  `Watch(IfMib.IfTable)` at any level is the typed stream over it (§5.9an). PowerShell says `Watch-SnmpValue`, the CLI
  `fathom watch`, and the configuration's `Watches:` names views of the `FathomDataPlane`. *Watcher* is never a type.
  History: `Collect`/`Collector` (a one-shot verb for a thing that never stops) → `StreamAsync` → an
  `IConnectableObservable` with `Connect()` → `Watch`, rejected in §6.1 for `Watch`, then brought back by the rebuild
  against that row, and gone again.
- **`ISnmpChannel` is *the* client at the wire; `ISnmpAgent` is *the* server.** "Client" means the
  full-featured top thing, never the low-level part. `IMibProvider` → `SnmpMib` (the MIB, an immutable
  value; *the MIB provider* is a retired word). `ISnmpTargetScope` → `IFathomScope`; `ISnmpNotifier` → `ISnmpNotificationSender`;
  `ISnmpNotificationListener` → `ISnmpNotificationReceiver`; `SnmpBufferPolicy` → `FathomStreamPolicy`.
- **Sanctioned local idioms:** `As<T>()` / `As(converter)` on values and sets is the conversion
  verb; `SnmpVariableSetCollection.One` is the single-target unwrap.
- **Loaded words to not deepen:** *scope* (target set, subtree confinement, RFC 3412 `ScopedPdu`),
  *set* (the object dictionary, the SET verb, the store verb).
- **`Use-SnmpConfig` → `Import-FathomConfiguration`** (pairs with `Export-FathomConfiguration`; `Use` is the vague catch-all).
  `[IntervalTransformation]` exists because PowerShell makes `-Interval 30` thirty *ticks* and `'30'`
  thirty *days*.

## 4. The shell surface

PowerShell cmdlets use `VerbsCommon`/`VerbsData`/… constants so an unapproved verb **cannot compile**.
A receiver is the configuration's `Receivers:` section (`Set-FathomContext -Receivers`), and `Receive-SnmpTrap` is
its stream on the pipeline — each `SnmpNotification` written whole, since one is also the list of its varbinds — the
same loop `Watch-SnmpValue` runs over the plane; a script that wants the stream itself has
`(Get-FathomContext).Receivers.Create(name)`. Sending stays the SDK's verb, `[Fathom.SnmpNotifications]::Trap(…).SendAsync()`:
a manager receives, and a shell that sends a trap is a test. Parameter
conversions that PowerShell gets wrong by default (`-Interval 30` = 30 ticks, `'30'` = 30 days) get an
argument transformation attribute, not a doc note (`[IntervalTransformation]`, `[ConfigurationTransformation]`).
`Test-*` writes nothing to the error stream. The session's root is its context (§5.9i): the module holds no
state of its own, a read is minted by the context's channel factory, names resolve against the context's
MIB, and the configuration's keys are `Set-FathomContext`'s parameters — read from the generated contract, never
listed. Reads are pipe-native: `-Target` takes a name, an address, a target or a tree node, by value or by
property name, so the tree pipes into a read and the pipeline is the fan-out.


## 5. Worked examples the general document cites

### 5.1 The fan-out study (general Part II.4)

Asked *"where does this problem come from — shouldn't the BCL order this?"*, five candidates were
surveyed and four built to one interface and measured on one harness (100k items, `Wait(256)`, of
5,000):

| Candidate | Result |
| --- | --- |
| `SnmpFanOut<T>` as written | 68 lines / 0.2 B per item / 0 lost / paces / late-join OK |
| single ordered control+data dispatch loop | correct once fixed; 102 lines; 2× slower |
| Rx `ReplaySubject<T>(bufferSize)` | built line-for-line like ours; `OnNext` is `void` → **4,995 of 5,000 lost** |
| Ix `Memoize`/`Publish`/`Share` | **do not exist** for `IAsyncEnumerable<T>` (shipped ref assembly, every tag) |
| Dataflow `BroadcastBlock<T>` + bounded targets | `// No action required for Postponed or Declined`; `ConsumeMessage` admits only `_nextMessageId` → **4,993 of 5,000 lost, uncounted**; unbounded targets cost 53.7–2,646 B/item |

Verdict: contract (D) "live is live", mechanism (0) keep `SnmpFanOut`. What we own is ~35 lines of
genuine concurrency, now fully attributed (`Channel<T>` owns order, back-pressure, drop modes and
count; we own broadcast, atomic join, unconditional leave, merge completion). A second defect found
by the study: disposing an async iterator before its first `MoveNextAsync` does not run `finally`,
so an abandoned consumer stayed in the set and, under `Wait`, held the source for everyone. Locked
by `A_Wait_policy_paces_the_source_instead_of_growing_memory` and
`A_stalled_consumer_paces_the_producer_without_blocking_a_new_consumer`.

### 5.2 The hot-attach race → "live is live" (general Part V.6)

The real cause was not snapshot ordering: `SnmpFanOut` retained nothing, so an item published between
reading the consumer array and registering a new channel reached no channel. The first fix was a
bounded catch-up window plus one gate (exactly-once without sequence numbers). The decided contract
then deleted both: no shared history in the mesh, `Watch` is when *that* consumer's history starts,
the consumer's own bounded buffer is its history and its `BoundedCapacity` and full mode are its
depth and its wait-vs-drop behaviour, `Current` is free, multiple consumers stop being a special
case, and the first-tick issue becomes purely attach-then-start. The four hot-attach tests and the
8+8/200-batch stress test were rewritten to the new guarantee, not deleted.

### 5.3 The schedule is the contract (general Part V.5)

"Pollers are on schedules, right?" A slow reader must not stretch a 30 s poll into 90 s. `Wait` came
out of the sink vocabulary; every sink gets a bounded buffer with a counted drop (`DropOldest`/
`DropNewest`/`DropWrite` + `DroppedCount`). `Wait` stays for walks, which are pull-driven by
definition. The PowerShell `Start-SnmpWatcher` handle uses `DropOldest` so an undrained handle can
never pace the wire.

### 5.4 `ActionBlock` → `Channel<T>` in the core (general Part II.3)

(Recorded on `main`, where the core assembly was `Fathom.Snmp`; on the rebuild branch the same receive
loop is `src/Fathom.Core/UdpSnmpExchange.cs`.)

`UdpSnmpListener`'s inbound plane was a bounded `ActionBlock` and was once cited as Dataflow's
legitimate home. It is now a bounded `Channel<T>` with N reader tasks: one fewer dependency in
`Fathom.Snmp`, and `FullMode = Wait` *names* the back-pressure `BoundedCapacity` only implied — a
flood makes the receive loop wait and the OS drop at the socket, which is what UDP is for. Dataflow
keeps its place in the opt-in `Fathom.Snmp.Dataflow` toolkit; request/reply through a bounded block
deadlocked (`Abstractions.cs:270`, `SnmpChannel.cs:54`).

### 5.5 The census sweep (general Part IX.5)

47 sites built the same MIB provider, 44 passed it to `new SnmpVariableSet(...)`, 19 of 19 watchers
called `Start()`. One sweep: `MibProvider.Default`, `IMibProvider? = null`, and `Watch(...)` returning
the running watcher. Later, the provider became an ambient DI service reached through
`ISnmpObjectResolver` so no builder takes `WithMib(mib)` (kept as an explicit non-DI override), and
references stay unresolved until `Build` so names bind to the registered provider at run.

### 5.6 Configuration derived from the components (general Part IV.5)

The parity gap was quantified before the fix: ~118 fluent leaf settings vs 38 file keys, 87 with no
key, 8 of 18 objects reachable from a file, zero shared POCOs (three parallel POCO sets). Wave 7a made
**one** `SnmpContextOptions` graph that every composition verb writes and one root reads, with a
reflection parity test; wave 7b took parity to 0 pending and 109 keys; `shared-shape-2026-09.md`
then replaced the parity list itself with `[OptionsSection]` attributes, a generated root, an
exhaustive switch (CS8509) and analyzer `FA1001` (a public `Add*`/`With*`/`Require*` verb must write
the graph unless exempt *by signature*). Review of the same wave caught a passphrase revealed into a
public leaf (fixed with `ProtectedSecret`, which hashes a keyed HMAC so set dedup still fires) and
users shadowing between code and file (one merged `IUsmUserStore`).

### 5.7 Invariants from the collection type (general Part III.3)

`SnmpTarget` has written-out value equality over its properties (synthesized equality mis-compared the
`_name ?? Describe(EndPoint)` fallback), so targets are `.Select(BuildTarget).Distinct()` — a target
declared in code and in a file is one target and one channel. Two rows sharing a `Name` but differing
in endpoint or credential are two targets and `env["core-1"]` is the scope of both. `groups:` and
`security: users:` build with `ToDictionary`; `agents:` and `channels: named:` *are* dictionaries in
the file, so declaring a name twice continues configuring that row. `polls:` rows sharing a name are
one plan and stay a list.

### 5.8 The trap path and the hot path (general Parts V and VII)

A trap carries its real target (endpoint → target resolver, exact then address; an unknown sender
stays visibly unknown) and `ReceivedAt` stamped once at decode from an injected `TimeProvider`; the
environment is the single lift point. Measured allocations after the hot-path pass: GET×3 through
three decorators 1088 → 848 B; v3 encode 1752 → 200 B (one tail-first pass); v3 decode 896 → 752 B.
`SnmpRequest` carries `Oids` for reads and lazy `Bindings` for SET.

### 5.9 A sleep is not a wait (general Part IX.3)

`An_offset_holds_a_target_back_and_then_it_polls` failed half the time under full-suite load. The
cause: `Schedule` registers a cadence synchronously but constructs its `PeriodicTimer` on the thread
pool; advancing `FakeTimeProvider` inside that window moved time past a timer that did not exist. The
fix was the missing observable, `SnmpTargetScheduler.Ticking`, not a delay. `ClockProbeTests` pins the
fake clock's behaviour because two guesses about it were both wrong. (The scheduler is gone — §5.9a — and
the same discipline survives it: `FathomPoll` creates its first timer synchronously in its constructor, and
`FathomMonitor.Readers` is the observable a test waits on before advancing the clock.)

### 5.9a There is no scheduler (general C0, III.5)

The rebuild first realised "the scheduler lives at every level" as a seam: `ISnmpScheduler`, one
`SnmpTargetScheduler` registered in DI, every branch handing it a plan. The tour sample (2026-09-06)
put two targets on it at one interval and it filed one target's answers under the other's, and the
offsets a scope hands its targets collapsed onto the first registrant's. Both were bugs in that class,
but the class itself was the finding: a process-wide object every node registers with is the
"manager, coordinator, or engine — at all" the target architecture forbids, and the architecture's own
words are that a poller is a **node capability, the same way merging is**. So the seam is gone.
`IFathomPollable.Watch` is the whole contract: the environment's interval is the plan's default and its
stagger the width its scopes divide; a scope slots its targets into that width; the target groups its
branches' due objects at one cadence into one poll on its one channel (one PDU per tick, by composition);
a branch refines the plan and, observed alone, polls itself. The poll (`FathomPoll`, internal) is a
`PeriodicTimer` after the offset, one read per tick that never overlaps (a slow target stretches the loop
and the missed tick is taken when the read ends), `.Current` written by the poll, and a `DropOldest` buffer
per reader attached when that reader starts — a reader's history begins where it does. `PollingTests` and
`FaucetTests.A_targets_branches_sharing_a_cadence_share_one_read` lock it. Two watchers of the same
objects, as often, share the poll (§5.9an amends the faucet rule, under which each had its own).

### 5.9b The merge is a channel, and there is no Ix (general C0, II.4, IX.4 "never guess twice")

Ix's `AsyncEnumerableEx.Merge` has three overloads, and only the array one subscribes to every source at
the first `MoveNext`; the sequence-of-sequences overloads subscribe to the next source when the current one
ends — a concatenation. `FathomMonitor` and `FathomContainer.GatherAsync` both called a sequence-of-sequences
overload, so a merged live monitor carried only its first leaf and a scope's read walked its targets one
at a time; and the array overload, over live streams, could not be left early (its dispose awaits every
pending source). A probe test settled it, and the finding was the dependency: nobody had asked for Ix — an
agent had added it (2026-09-04, `75cd6ad`; `401f213`) on the Native Audit's authority. On 2026-09-07 the
TFM moved to net10, where `System.Linq.AsyncEnumerable` is in the box, and Ix went. The N-way merge is
`System.Threading.Channels`: `GatherAsync` is one bounded channel with one writer per child (a slow reader
paces the children; a reader that leaves cancels them), and a monitor's reader is one bounded `DropOldest`
channel attached to every leaf poll. `PollingTests.A_merged_monitor_attaches_to_every_leaf` locks the
property, with `FathomMonitor.Readers` as the observable. A poll's tick is one `try` around both the call
and the enumeration, which is what `Defer` + `Catch` had been standing in for.

### 5.9c Behaviour and structure are two contracts (general C0, III.5)

The rebuild made the tiers classes and the verbs the only interfaces. The cookbook found the cost: `Logged`
and `WithNames` took and returned `IFathomNode`, so a decorated environment kept its three verbs and lost its
scopes, its indexers and `Where` — a decorated root was less than the root. The maintainer's call (2026-09-07): keep
`IFathomNode` as the behaviour all the way down and bring the nouns back as structural contracts on top of it —
`IFathomScope`, `IFathomTargetNode`, `IFathomEnvironment` — so an aggregator navigates by abstraction, a test can
stand in a tree of its own, and a decorator of a tier implements that tier. One internal decoration
(`FathomDecoratedScope` and its target and environment faces) applies any node decoration to a scope and again
to every scope and target reached through it; `Logged` and `WithNames` gain tier overloads and nothing else
changes. The chain reaches the leaf: `ISnmpVariableScope` and `target.Variables[...]`, indexed by what a
branch covers, so a caller can navigate to one branch of one target and observe it alone. `ScopeTests.A_decorated_environment_keeps_its_tier_and_the_decoration_follows_navigation` pins it.

### 5.9d Deserialization happens once, at the channel (general C0, II.2)

MIB translation is serialization, and it belongs where the bytes arrive. The codec already made a datagram a
`Varbind` with an SMI-tagged `SnmpValue`; what the rebuild had lost was the other half — the channel yielded
bare positions and a boxed value, and the value set, the proxy, the store and the CLI each looked the object
up again. The maintainer (2026-09-07, from a pasted design): "we need this to work at the channel level — the smallest
level; the MIB work is done on reception to deserialize." So `SnmpVariableSample` is the deserialized record —
`Value` is `SnmpValue`, `Object` is named, `Definition` is the MIB node — and `WithMib(mib)` is a channel
decoration the factory applies innermost to every channel it mints (`MibChannel.cs`), so a logger logs names
and a subtree guard compares positions. No reflection binder: a strongly typed record binds through the
source-generated `IMibRowBound<TRow>`, which is trimmable and AOT-safe, and `SnmpValue.As<T>()` is the typed
read. `SnmpValue.From(value, syntax)` remains the serialization half, for a test double or a store.

### 5.9e The data plane is the integration point (general C0, III.5)

A pasted design (2026-09-07) asked for an `FathomDataPlane` class holding the environments, buffering the
firehose with Ix's or Rx's `Buffer(TimeSpan)`, and hosting ML.NET. The boundary is right — acquisition below,
processing above — and the maintainer made the rule plain: "env down is dumb, just get the data; everything done with
the data is from that class up." So the plane is a class, and what it holds is not the environments but the
*poll*: `FathomDataPlane` owns one observation (the configuration's `watch` section, registered by `AddFathom` as a
singleton, or any observation it is constructed over) and multiplexes it — it is the stream, `Current`, and
`Windows`. `FathomMonitor` stays below it as the poll's handle, because a target needs it to merge its branches'
polls; nothing is done with the data there. What the BCL lacked was the time window, and `Buffer(TimeSpan)` is
in neither the BCL nor this repo's dependencies: `SnmpVariableSampleStreams.Windows` is the minimal adapter
(§0a), keyed by the sample's own `At` rather than a timer — no clock to fake, the same answer live or replayed,
one window of lateness tolerated for merged sources; its cost, a quiet window delivered when the next one
starts, is written on it. `SnmpVariableSampleBatch` is the slice the philosophy table already promised.
`DataPlaneTests` pins the cut, the lateness rule, the fold and the diff;
`ConfigurationTests.A_watch_section_is_one_shared_monitor_for_every_consumer` pins the one shared poll. `Subscribe(Action<Batch>)` was declined with the conventions' own reason: it is the callback list the stream
replaced three times (§0a). The Dynamic LINQ string parser was declined for the same reason a third-party
dependency always is, and then **overridden by the maintainer, deliberately**: the plane is the integration hub, and a
string predicate from a cmdlet, an HTTP query string or an alert rule must be parsed once, there, not in every
presentation layer. `System.Linq.Dynamic.Core` is the one third-party package in the core, taken with its
reason in the csproj; `FathomDataPlane.Where(string)` compiles the text once, admits only the sample's own types
to the parser, turns a parse failure into an `ArgumentException` naming the text, and is marked
`RequiresDynamicCode`/`RequiresUnreferencedCode` so an AOT build is told to use the lambda overload.

### 5.9f Agents are a sink (general C0, III.5)

The maintainer, 2026-09-07: *"all data is the same shape, so we can poll and the agent is just a sink, and that is
the proxy; then pushing historical data to the sink allows anything else to pull data as a sim."* The analysis
had found `SnmpProxy` keyed by OID alone, pumping a
private copy of `Current`, and building an agent per request — the projection layer the table forbids. The
sink formulation deletes it: `IFathomSampleSink` is the push direction's one interface; `SnmpTwin` is a sink
that is also a channel; `SnmpAgent` answers from a twin; `Serve` on a twin, on a stream (one twin per target,
`SnmpServedTwins`) and on the plane; the store gains its read half (`ReadAsync(where)`, oldest first,
deserialized) and keeps `Environment`; `Paced(clock)` replays at the recorded gaps. `TwinTests` pins the
three feeds, including the closure: a twin as a target's channel inside an environment, the tree running over
history with no socket. What was declined stays declined: no `ServeProxyAsync(port)` reimplementing the
listener, no callback subscribers, no timer in the monitor.

### 5.9z The type is a build-time fact; the position is a corpus fact (RFC 2578 §7.1 vs §3.5)

`Oid<T>` had been sitting in `Snmp.cs` as what the compliance audit called "an unconstrained phantom with
zero consumers", and its own summary claimed it "implements everything `Oid` implements and forwards to
it". That was false — `Append`, `Concat`, `Suffix`, `StartsWith`, `Create`, `EncodedLength` and the
one-argument `TryParse` were all missing — so a typed OID was a downgrade wearing a type parameter. It is
true now, and pinned.

**What it is for.** A compiled MIB already knows an object's syntax, so a read of one needs no name lookup,
no cast and no runtime type check:

```csharp
Counter32 octets = await channel.GetAsync(IfMib.IfInOctets.Instance(3));
```

`SnmpTypedReads` is extensions rather than members, because every tier implements `ISnmpQueryable` and a
typed read is a convenience over the verb they all already have. It restates no strictness of its own:
`As<T>` routes the seven SMI types through `Read<T>` (§5.9x), so a checked read and a genuine conversion
both fall out of what the value layer already decided.

**`Instance()` is the compile-time answer to the first defect this review found.** RFC 2578 §7.1.12 gives a
scalar exactly one instance and RFC 3416 §4.2.1 makes a GET name an *instance*, not an object — which is why
`snmpget sysDescr` is answered `noSuchInstance` the world over, and why reading a scalar by name did the
same here. The MIB already knows the object is a scalar. So the zero is the SDK's to add, and
`SysDescr.Instance()` is the only form a caller can write. The mistake is no longer available.

**And an absent object is never a value.** An exception varbind is the agent saying there is nothing there;
read as a value it answers `0` or `""`, which no caller can tell from a real reading. The typed read refuses
it, and `TryGetAsync` is there for the ordinary case of polling an object a device may not implement.

**One design question left open rather than guessed at.** The generator deliberately resolves no OIDs — a
table's shape is local, so a vendor module compiles on its own, without the corpus and without its IMPORTS
(§5.9u). Emitting `Oid<T>` *constants* would need absolute OIDs and would cost that property. The honest
split is the one the RFCs already make: **§7.1 fixes an object's type in the module text, while §3.5 assigns
its position in a registration tree that any import may extend.** So the type belongs to the build and the
position belongs to the corpus, and the generated constant should carry the first and take the second. What
that looks like at a call site without becoming clumsy is not yet settled, and is not worth guessing.
*(Settled since: §5.9ab's handles carry the position wherever the build can place it through the corpus's
anchors, and §5.9u's addendum carries the same placement into the MIB as nodes.)*

### 5.9y A MIB is composition over a closed set of types (RFC 2578 §7.1)

The maintainer, 2026-09-09: *"the specific data types are defined in the RFC… MIBs are composition on this
correct?"* and *"that should be in our BCL and our MIB have access to it, enforced correctness from the
bottom up, if the MIB is incorrect we know why and have an error."*

Yes, and the RFC says it in one sentence (§7.1):

> The data structure must be one of the following: a base type, the BITS construct, or a textual
> convention… The base types are those defined in the ObjectSyntax CHOICE. **A textual convention is a
> newly-defined type defined as a sub-type of a base type.**

That is the whole architecture, stated by the specification:

- **The value types are closed and fixed in advance.** `ObjectSyntax` enumerates them: INTEGER/Integer32,
  OCTET STRING, OBJECT IDENTIFIER, IpAddress, Counter32, TimeTicks, Opaque, Counter64,
  Unsigned32/Gauge32 — nine names over eight wire tags, because §7.1.7 gives Unsigned32 and Gauge32 the
  same APPLICATION 2 and no receiver can tell them apart. So the wire half of this SDK **can** be a closed
  set of C# types, and `SmiType` + `ISmiValue<TSelf>` (§5.9x) are exactly that set.
- **A MIB never invents a type.** It *names* them with added meaning (TEXTUAL-CONVENTION), *constrains*
  them (ranges, SIZE, named numbers), and *arranges* them into a tree and into tables (§7.1.12's SEQUENCE
  and SEQUENCE OF, which the CHOICE deliberately excludes because they are structure, not value). A MIB is
  **composition over the closed set**, which is why the generator can turn a table into a record and an
  enumerated INTEGER into an `enum`: it is transcribing composition, not inventing it.
- **So the MIB half must resolve, not enumerate.** Naming is open by design — any vendor may coin a
  convention — but every convention reduces, and the reduction terminates in the closed set. That
  guarantee is what makes resolution total rather than best-effort.

**It was not being done at all.** `SmiImporter` asked `MibIndex.ParseSyntax` for a base type and stored
`null` when the SYNTAX clause named a convention. Measured against the sixty-six modules net-snmp ships:

| what an import did to the corpus | before | after |
| --- | --- | --- |
| objects that lost their base type | 456 | **0** (2 gained) |
| objects that lost their DISPLAY-HINT | 247 | **0** (12 gained) |
| objects that lost their UNITS | 164 | **0** (31 gained) |
| diagnostics raised | 0 | 1 |

The zero in that last row was the symptom, not the achievement. An import that destroys the type of 456
objects and reports nothing is worse than one that refuses. Now a convention that will not reduce names the
module, the object and the type it could not find, and says which module to import — the SDK's
`SmiDiagnostic` channel already existed as "compiler diagnostics for MIBs" and had simply never been told
about type failures. Against the real corpus exactly one fires, and it is true: `RFC1213-MIB`'s
`atNetAddress` is declared `NetworkAddress`, which lives in RFC1155-SMI, which that directory does not ship
as a parseable module.

Two mechanisms made the rest fall out rather than being written twice:

- **Blanking a string keeps its length.** Structure has to be read with strings blanked (an `END` inside a
  DESCRIPTION must not close a module), but DISPLAY-HINT and UNITS *are* strings. Replacing a string's
  contents with spaces instead of collapsing it to `""` makes the blanked copy and the original
  index-identical, so a clause can be located in one and read from the other. Both facts, one pass, no
  second parse.
- **The merge became a law instead of an ordering.** `SnmpMib.With` was `Concat` plus first-wins
  de-duplication, so a newcomer shadowed the incumbent *whole* and an importer that knew less replaced one
  that knew more. It is now per field: **the newcomer wins where it has something to say, and is silent
  elsewhere.** An update can correct any fact and cannot erase one by not mentioning it. Pinned as an
  invariant over the whole corpus, not as an example.

A note on how the tests were written, because it repeated §5.9v's lesson in miniature: the xunit analyzer
escalated to an error two turns earlier rejected `Assert.Single(xs.Where(...))` in the new file and demanded
`Assert.Single(xs, predicate)`. The standard enforced itself on the person writing to it.

### 5.9x The type states the syntax it is (general II.1, III.8)

The maintainer, 2026-09-09, on the fixes so far: *"All of this should have fallen out of architecture, this means
the solution should not be a patch but including an strongly typing all parts of the RFC and translating mib
types to native c# types. We need to enforce at compiler and code level."*

He is right, and the sharpest evidence is that **this was already designed and never built.**
The compliance audit (2026-09-06) specified `ISmiValue<TSelf>` and `SnmpValue.Read<T>()` in full, calls the
hole they close by name, and Wave 4.1 schedules it. The code shipped without it, the review found the hole
as a defect, and the first three fixes patched symptoms at the third rung of the ladder. The plan had the
second rung written down the whole time.

**What the interface is.** One contract over the seven SMI structs, inheriting the BCL's own: `IEquatable`,
`IComparable`, `IComparisonOperators`, `ISpanParsable`, `ISpanFormattable` — plus `static abstract SmiType
Syntax`, so a type *states which syntax it is*. `Read<T>()` is then `As<T>()` with the tag checked, and the
check costs nothing: `T.Syntax` is a static-abstract read on a value type, which the JIT folds to a literal
per instantiation.

**The mechanism worked immediately, and that is the point.** Declaring the interface produced a build error
before any test ran: `IpAddress` did not implement `ISpanFormattable`, a gap §7.1 had listed as open for
days. The compiler found it because something finally constrained on it. That is the difference between a
rule written down and a rule expressed.

Three holes closed, two of which the review had documented and one my own test found:

- `As<Counter32>()` on an OCTET STRING answered `Counter32(0)`. The seven now route through `Read<T>`, so a
  mistagged value is refused. The BCL targets stay unchecked deliberately: **for an SMI struct `T` names a
  syntax, so asking for one the value is not is a category error; for `string` or `long` it names a
  representation, and converting is what the caller asked for.**
- `SnmpValue.From` had a `_ =>` arm that made every syntax it had not been taught fall out as an OCTET
  STRING of the value's *text* — an `IPAddress` went out as eight ASCII bytes under tag `0x04`. Every named
  syntax now has an arm and the last arm throws.
- Writing the test for the second found the third: `As<string>()` on an INTEGER returned `""`, because the
  string conversion decoded the *payload bytes* rather than rendering the value. Empty is indistinguishable
  from a device that answered nothing.

**The honest limit, recorded so nobody re-opens it.** A C# `enum` cannot be made exhaustive by the compiler.
It is open by construction — every `byte` is a legal `SmiType` — so a catch-all is unavoidable and CS8524
says so. `_ => throw` then satisfies exhaustiveness, which means adding a member would compile. The strongest
available enforcement is therefore two-part and both parts are in: **no arm may guess** (the catch-all
throws), and `Every_smi_syntax_has_a_way_onto_the_wire` walks `Enum.GetValues<SmiType>()`, so a member added
without an arm fails a test. Where the constraint *can* carry the rule — the interface — it does, and the
compiler enforces it. Where it cannot, the reason is written at the site rather than the limitation being
quietly accepted.

### 5.9w Authentication says who, never which (RFC 3412 §7.2 step 12b; RFC 3413 §3.1)

The v3 half of §5.9v, and the worst thing the review found. `V3Codec.Decode` has always answered two
questions about a reply — `out bool authenticated` and `out bool decrypted`. The channel captured the first
and discarded the second with a `_`. So a request sent **authPriv**, because the user carries a privacy
passphrase, could be answered **authNoPriv in the clear**, correctly signed, and the value handed to the
caller as though it had been encrypted. Nothing in the API or the log said otherwise. An operator who
configures AES-128 had no way to learn the data crossed the network readable.

The asymmetry is what makes it an oversight rather than a decision: the signal existed, and one of the two
was used.

The same call site checked none of the facts RFC 3412 §7.2 step 12b names as cached with an outstanding
request. A correctly signed reply that changed the request-id, the authoritative engine, the security level
or the context was accepted, each confirmed by a peer built to lie (`V3HostilePeerTests`, five failing tests
before the fix and an honest-peer control that passed throughout). The engine-id case is the nastiest: the
foreign engine's clock was then adopted into the cache entry for the real one.

Two things were needed to keep the fix honest. The checks sit **after** the Report handling, because a
Report is entitled to differ — an `unknownEngineIDs` Report necessarily names another engine, and a
time-sync Report is authNoPriv by design even for a privacy user (RFC 3414 §3.2). And the correlation
distinction had to be written down: **the msgID pairs the datagrams, the request-id pairs the operations.**
Correlating on msgID alone, which the transport already did, is not RFC 3413 §3.1 (2)'s check.

Proven against a reference implementation, not only against a fake: the lab's authPriv read of a real
net-snmp agent passes with all four checks live, so a conformant agent satisfies them and the fix costs
real traffic nothing.

### 5.9v The peer is not assumed to be honest (general I.2, IX; RFC 3416 §4.2.1)

The maintainer, 2026-09-09, on being shown the review: *"How are we still finding this kind of stuff if we had been
testing and using the debugger?"*

The answer was in the suite, and it is worth writing down because it is a method failure rather than an
effort one. **Every fake agent in the suite answered correctly.** Ten test files drove a cooperating peer;
exactly one made anything misbehave, and that one flips a MAC bit inside the crypto tests. So the question
"what does the manager do with a reply that is well-formed and *wrong*" had never been asked, and a green
suite of 640 tests said nothing about it.

The one place the suite tests against an outside authority — `UsmCryptoTests`, running RFC 3414 Appendix
A.3's own vectors — is the one area a six-way review found no defect at all. Where the tests restate our
intent, they pass because the code does what we intended. **A test written against the same assumption as
the code cannot find a wrong assumption.**

`HostilePeerTests` is the missing layer for the v1/v2c channel, and it found three defects on the first run:

- **A reply with no variable bindings never ended a walk.** The three endings — an exception value, an OID
  outside the subtree, an OID that did not increase — are all read off a binding, so a reply carrying none
  tested none of them and `while (true)` re-sent the identical request at full speed for ever. RFC 3416
  §4.2.3 permits a short reply down to zero bindings, so this is a conformant answer, not only a broken one.
  Measured before the fix: 372,625 requests in two seconds from one `WalkAsync` call, aimed by the manager
  at its own device. The walk now ends on a round trip that moved the cursor nowhere, which is the honest
  statement of the rule; the v3 channel had the guard all along.
- **The response was never checked against the request.** `PduExtensions.RequireAnswers` existed, was
  documented as "both channels need it", and was called from the v3 channel only — the version that already
  authenticates. Under v1/v2c nothing authenticates, so a substituted binding was accepted and returned as
  the value of an object nobody had asked for. The archived pre-rebuild channel did call it: a regression
  the rebuild introduced and no test could see.
- **Every v1 walk against a real agent threw.** RFC 1157 §4.1.3 ends a v1 walk with `noSuchName(2)`, which
  the channel raised as an error. Only that status, and only at v1: a v2c `noSuchName` and any other status
  still raise, and both are pinned.

One test in the existing suite had to change, and the reason is the finding in miniature.
`ChannelTests.A_read_streams_rather_than_materialising` asked for **one** object and had its agent answer
with **five hundred** — a peer that cannot exist under RFC 3416 §4.2.1. It passed for as long as nothing
checked. It now asks for five hundred and is answered five hundred, which tests the same streaming property
against a peer that could be real. **A test may not depend on a peer that cannot exist.**

Stepped as well as asserted, because the ask was to use the debugger too. The debugging harness gained a hostile
scenario, and its startup delay is what makes these paths reachable at all: breakpoints on the fourth and
fifth endings bind before the run starts. At the empty-reply break, `ended` is `false` — no binding existed
for the three original endings to test — and `cursor.Equals(began)` is `true`, so the new guard is provably
the only thing ending that walk. The same session confirmed the correspondence check sitting on the *honest*
path too, with a real socket and a real agent: asked `1.3.6.1.2.1.1.5.0`, answered the same, passed through.
A check that refused everything would satisfy every hostile test and be useless, which is why both
directions are pinned.

### 5.9u The MIB module is the type declaration (general II.1, §2a; CONVENTIONS §0a)

The maintainer, 2026-09-08: *"make sure you fully realize the mibs and oids into c# objects. I think this is possible
because asn1 just describes classes and data."*

That is the whole argument, and it was already true — the SDK just was not acting on it. `Fathom.Mib.Generator`
emitted row records from a hand-maintained `*.mibgen.tsv`: one tab-separated line per object, restating the
name, the OID, the kind, the syntax and the enumeration that the MIB module states three feet away. **A second
model of a thing beside the thing** (§2a), and the tell was that the whole feature had exactly one descriptor
in the repository, eight lines long, in a test project. Nobody would write one for a vendor MIB, so nobody
ever got typed access to one.

The SDK already had a real SMI parser reading real modules at run time. So the generator now compiles
`SmiParser.cs` into itself by source link and reads the `.mib` directly. One parser at compile time and at run
time; the module is the declaration; a MIB and its types cannot disagree, because there is only one statement
of them. The compiled module serves both halves — types, and the names of what arrives — and `Mibs:` is for the
modules nobody compiled (the addendum below; this said "the same file serves both halves" until 2026-11-29).

Three things made it cheap, and one cost is real:

- **Nothing needs a resolved OID.** A conceptual table's shape is entirely local: the row names the table as
  its anchor, each column names the row, and the arc is in the `::= { ifEntry 1 }` clause. So a vendor module
  compiles on its own — no corpus, no imports resolved, no second pass.
- **An SMI enumeration is a C# `enum` written in another language.** `SmiParser.NamedNumbers` reads
  `INTEGER { up(1), down(2) }` and skips `SIZE (0..255)` and `(1..65535)`, because a descriptor starts lower
  case (RFC 2578 §3.1) and a bound names nothing. The `enums` column of the descriptor was that fact,
  transcribed by hand.
- **The proof is that nothing else changed.** The fixture became a real RFC 1213 excerpt — SMIv1, `ACCESS`
  rather than `MAX-ACCESS`, `Counter` and `Gauge` without their widths — and the generated types came out
  identical, so every existing table test passed untouched. `TypedMibTests` then closes the loop the other
  way: the compiled `IfOperStatus` is compared against the enumeration read out of the file on disk.
- **The cost, and where it is enforced:** `[GeneratedRegex]` cannot compile under `netstandard2.0`, so
  sharing the parser meant targeting the generator at `net10.0`. `dotnet build` loads it; a .NET Framework
  IDE host would not, which is why `netstandard2.0` is the portable choice for a *shipped* analyzer. That is
  acceptable while the generator is `IsPackable=false` and consumed by `ProjectReference` — so rather than
  leave "revisit before packing" as prose (general III.8 ranks prose last), the project makes it
  **build-fail**: `RefusesToShipANonPortableAnalyzer` errors the moment anyone packs it off `netstandard2.0`,
  and names Wave 2.7 in the message. Targeting the real framework also turned the full analyzer set on this
  project for the first time, which found three latent defects immediately — a dead `ParseEnumMembers` that
  the emitter had silently reimplemented worse beside it, a dead `IsReferenceType`, and two redundant usings.
  A fourth was found by testing rather than reading: the hand-written basename scan justified itself with
  "RS1035 forbids `System.IO.Path` in an analyzer", which is simply false. Building against `File`,
  `Environment` and `Path` in turn showed RS1035 banning the first two and not the third, so the hand-roll
  was deleted for `Path.GetFileNameWithoutExtension`. **A comment asserting what the framework forbids is a
  claim, and a claim is testable.**
  *(Superseded 2026-12-22, when the maintainer approved shipping the generator: it targets `netstandard2.0` and is packed
  inside `Fathom.Snmp.Core` under `analyzers/dotnet/cs`, as System.Text.Json's is inside its library, and the guard is
  gone with its reason. `[GeneratedRegex]` stays the one statement of each pattern: the runtime builds emit from it, and
  the generator's `SmiParser.Patterns.cs` reads it by reflection. The generated C# is byte for byte what it was.
  NuGet leaves a dependency's analyzers out by default, so every package above Core says `PrivateAssets="none"`.)*
  *(And the same day, the maintainer: "take mibs and automatically translate them". The `.mib` file in a project is the
  declaration, as a `.proto` or a `.razor` file is: Core's `buildTransitive` targets give the compiler every one, and each
  module is `Fathom.Mibs.<Module>`, the name the runtime compiler gives it. That settles the "undeclared public types" debt
  below for modules: general XIII's hook is the file. `[MibModule]` and `[assembly: MibModules]` choose a name, a namespace
  or a subset. A module the namespace already holds from a reference is not made again, since a vendor's folder carries
  IF-MIB for its imports. `EnableDefaultMibItems=false`, named as the SDK's own switches are, turns the glob off.)*
- **"One parser" is a test, not an intention.** A copy of `SmiParser` inside the generator would compile,
  pass everything, and quietly restore the second model — drifting only once someone fixed a parse bug in one
  of the two. So `One_smi_parser_serves_both_compile_time_and_run_time` pins that the type is declared
  exactly once under `src/` and that the generator reaches it by source link. Verified against a planted
  duplicate, because a conformance test that cannot fail is decoration.

What was **not** done, deliberately: the parser still lets `INDEX` and `AUGMENTS` clauses go past, and
`MibNode` still has no `Enumerations`. Both are real MIB facts and both are additions with no consumer today,
which is how a register fills up with things nobody asked for.

And one debt this change **deepened**, recorded rather than hidden. Wave 2.7 already lists "undeclared public
types" against this generator: general XIII says the author declares the hook and the generator fills it, and
this one emits a `record` the consumer never declared. Emitting an `enum` per enumerated column is a second
undeclared type per column, so the row is worse than it was, and the plan now says so. Two other register
entries moved because of this change: `TypeOf`'s duplicate syntax table was kept because "netstandard2.0
cannot reference Core", which is no longer true — the remaining blocker is that `SmiType` is declared inside
`Fathom.Wire/Snmp.cs` and has to be extracted before the table can be linked.

A note on how these were found, because it is the reusable part. Three comments in the first draft asserted
what the framework forbids or requires, and each was a *claim*, not a fact: that RS1035 bans `System.IO.Path`
(false — it bans `File`, `Directory`, `Environment` and `Path.GetTempPath`, and nothing else in `Path`); that
reporting a parse diagnostic would fail the build (false — but declaring the descriptor does trip RS2008
without release tracking, which is the real reason and is Wave 2.7's); and that the generator's syntax table
could not be shared. Each was settled by writing the banned call and reading the compiler's answer. **A
comment about what the toolchain allows is testable in about ninety seconds, and two of the three were
wrong.**

**Addendum, 2026-11-29: the compiled module serves both halves.** Asked why a hand-built channel takes the MIB
with `WithMib(mib)` rather than from a compiled `[MibModule]`, the honest answer was that the build typed a vendor
module and threw away the rest of what it knew: the emitter placed every object absolutely (§5.9ab), built
handles from it, and kept none of it as nodes, so the same `.mib` had to be on disk at run time for a walk, a
trap or `"acmeFanSpeed.2.5"` to read as anything but digits. The maintainer, then: *"I initially started this
wanting something as simple and as elegant as typed http client factory… the shape should be as elegant as the
BCL and c# idioms allow."*

Two facts settle the shape. **On the wire the OID is the name** — RFC 3416's `VarBind` is `name ObjectName`, an
OBJECT IDENTIFIER — so a typed read needs no MIB at all: the handle matches by OID and carries the type, which is
`GetFromJsonAsync<T>` exactly, with the handle as the `JsonTypeInfo<T>`. What the MIB adds is the descriptor and
what the BER tag does not carry (that `2` is `failing`, that `4200` is rpm), and only data with no class at the
call site needs it. **And the BCL's own answer for generated metadata used by untyped data is to register it
explicitly** — System.Text.Json under AOT inserts the generated context into `TypeInfoResolverChain`; protobuf
builds a `TypeRegistry` from generated descriptors. So:

- **The module is the collection of its nodes.** `MibModuleReference` (what `sysORTable` names) is an
  `IReadOnlyCollection<MibNode>`, built on first enumeration — a typed read never builds one. `AcmeFanMib.Module`
  folds into any MIB through the existing `SnmpMib.With` and its per-field law: `SnmpMib.Default.With(AcmeFanMib.Module)`,
  `channel.WithMib(…)`, `services.AddSnmpMib(mib => mib.With(AcmeFanMib.Module))`. No new verb, no `.mib` at run
  time; a shipped module folded into the corpus changes nothing (the law's "a module the node already names" case).
- **One reader, pinned.** The emitter writes each node from the corpus row's cells through `MibIndexCells`, the
  reader `MibIndex` itself uses, linked into both builds of the emitter as `SmiParser` is.
  `A_compiled_module_and_its_runtime_import_are_one_model` holds a compiled module to the same file imported at
  run time, and `A_shipped_module_is_the_corpus_it_was_compiled_from` holds the seven shipped modules to the
  corpus, field by field. DESCRIPTION is the one fact not carried: documentation names and renders nothing, and
  it is what would spend a large `[MibModules]` directory's string heap.
- **The first test found a defect.** `Placed` wrote every macro it did not emit a handle for as `node`, so a
  vendor's NOTIFICATION-TYPE compiled as a plain node where the importer said `Notification`. Every macro keeps
  its word now; an OBJECT-IDENTITY root still groups the scalars beneath it, so no generated class changed.

**Refused: registering compiled modules automatically.** A generated `[ModuleInitializer]` in the application's
compilation, writing into a process-wide list a context would fold, was proposed, agreed, and withdrawn before
it was built. It has no BCL precedent (no generated context registers itself), CA2255 forbids it in a library so
a library's modules would be silently missed, and a test project's fixtures would leak into every context it
built. Explicit composition is one line, and it is the line a System.Text.Json user already writes — and a module's
generated client (§5.9ah) writes it for its own channel, so a consumer of the client writes none.

**Kept refused, and the line made one, 2026-12-22.** The maintainer: *"there's a single provider for translations right?"* An
initializer was built again and withdrawn for the third reason above, seen in this repository's own suite: seven tests changed
answer because a fixture's module had joined `SnmpMib.Default`. What a program writes is now one line however many modules it has:
the generator emits `CompiledMibs.All`, its own modules and those its references declare with `[assembly: MibCompiled]`, which is
what the second reason lacked. The first translator gap was elsewhere: a keyed channel did not name with the container's MIB, and
a watch of a table handle asked for it as an instance when no MIB knew the module. A handle now says it is a branch
(`SnmpObjectReference.IsBranch`), so a typed watch needs no MIB, as a typed read does not.

### 5.9t The module adapts to the SDK, never the other way (general VI.2; DOCS-PLAN §2)

The maintainer, 2026-09-08: *"The SDK and module are seperate, powershell is one consumer… do not rewrite fathom to
fit powershell it should be the other way if anything."*

Research into the PowerShell 7 source found the seam was wrong, and wrong in the module. `WriteAll` drained
the SDK's `IAsyncEnumerable` into a `List<T>` before writing the first object, so
`Invoke-SnmpWalk core-1 ifTable | Select-Object -First 1` walked the whole table and threw away all but one
row. **`FEATURES.md` names that exact failure as the reason for one of the four pillars** — a materialised
list at the bottom means a ten-thousand-row walk materialises before the caller sees row one — so the SDK
had fixed it at the channel and the module had put it back at the shell.

The mechanism is worth knowing because it decides the shape. PowerShell ends an upstream command by
**throwing**: `Select-Object -First` raises `StopUpstreamCommandsException` from inside `WriteObject`, and it
unwinds back through the call that wrote the row. That only reaches a walk that is *still running*, and it
only works because the pipeline is a synchronous recursive call stack on one thread. So the module awaits
each step and writes it on the pipeline thread, and catches nothing broader than `SnmpException`.

Four more of the host's own ergonomics followed, all in the module: `StopProcessing` turns Ctrl+C into the
SDK's cancellation token; a walk reports progress, so a slow device looks slow rather than hung; a device
that will not answer is a **non-terminating** error carrying the category that says why, because one dead
device must not end a run over a hundred others; and `Fathom.format.ps1xml` gives the SDK's types their
views, without which one sample printed its whole MIB definition over four lines — which is why every
documentation page had to say `Format-Table`.

Nothing in `Fathom.Core` changed for any of it. The two SDK changes in the same pass were its own defects,
found by the same research and fixed on their own terms: a twin sorted on every enumeration and answered
GETNEXT by reading every key, and the configuration had no rendered schema.

### 5.9s The binder was tested as the cascade, and lost on cost (general XIV.2, II.1, IV.5)

The maintainer, 2026-09-08: *"can't we make this work using native bcl classes and interfaces? Inheriting and
polymorphism generics etc?"* … then, of the candidate: *"Test it."*

**Generics do not answer it, and the reason is worth stating.** A static abstract interface member gives the
compiler a contract it can demand, but the *body* still names every property; N properties need N decisions
unless something enumerates them, and enumeration is reflection (forbidden by the AOT gate) or a generator.
Generics move the list somewhere tidier. They never delete it.

**The BCL does delete it, and not by merging.** The framework never merges two sparse records; it binds onto
one instance, repeatedly, in order. `CascadeCandidateTests` pins the two properties that rest on:

- **Silence costs nothing.** Binding a section that does not mention a key leaves the value alone, so a level
  that says nothing assigns nothing, structurally rather than by a `??`.
- **A scalar takes the nearest source; a collection takes every source.** The binder overwrites scalars and
  *appends* to collections, on get-only `IList<T>` properties at that.

That second one is the finding worth keeping whatever happens to the cascade: **the configuration binder's
own semantics are the cardinality law of §5.9r**, which this SDK derived independently from `SNMP-PROXY-MIB`
and `SNMP-TARGET-MIB`. Two unrelated designs reached the same rule, which is about as much confirmation as a
design rule gets.

**And it lost, decisively, on cost.** A provider answers a section's children by scanning every key it holds,
so the candidate is quadratic in the configuration for exactly the reason binding the configuration is quadratic:
**23.5x** the hand-written cascade at two thousand targets, 238µs against 10µs per target, and a reload pays
it again. Recorded in the general document's Part XI so nobody re-tries it without new information, and
`The_candidate_is_quadratic_in_the_configuration_and_that_is_why_it_lost` **fails if a faster binder ever makes it
viable** — a losing candidate that tells you when to look again.

**What stands, therefore.** §II.1's `with` + `??` at the node remains the mechanism, because its existence is
what makes a resolver unnecessary. §IV.5's "every list rots" still indicts the hand-maintained word list, and
the archive is the evidence: it wrote the same v3 inference three times in three files. So the resolution is
neither candidate but the seam between them — **keep the expression, generate the list** — which leaves the
public surface, the value equality the reuse key depends on, and the nanosecond cost exactly as they are.

### 5.9r Cardinality decides the container (general III.4)

The maintainer, 2026-09-08: *"I want elegance to fall out of our code model… the perfect mating of snmp environment
and code shape so intuitiveness is just inherent, usability is almost infinitely composable."*

The mating is already written down, in SNMP's own MIBs. `SNMP-PROXY-MIB` offers a scalar
(`snmpProxySingleTargetOut`) for a request and a tag (`snmpProxyMultipleTargetOut`) for a notification, in
one row, chosen by whether the answer must be singular. `SNMP-TARGET-MIB` puts credentials behind a single
pointer and grouping behind a tag list. VACM gives a security name exactly one group, and the one table
where several setting-bearing rows may match needed a four-step tie-break ladder in its DESCRIPTION clause.

The rule, therefore: **a fact whose answer must be singular gets one source; a fact whose answer is a union
gets as many as care to speak.** It is checkable from the type, so nothing has to be remembered.

Applied, it found one place the SDK broke its own law. `Variables` is the only set-valued thing in the
configuration and was the only thing resolved by replacement — the nearest level that declared any won, whole.
It unions now (`FathomEnvironmentComposition.Branches`), a prefix named at several levels staying one branch
that takes the nearest level's words. The consequence is the point: content stops needing a position in the
tree, because a union does not care where its parts came from, and a device may be a switch and PoE-capable
and an edge device at once with no conflict to resolve. That retires the last thing nesting was carrying.

### 5.9q The configuration has two axes, and only one of them is a tree (general III.4, VIII.1)

The maintainer, 2026-09-08, reading the rebuilt fluent example: *"For some reason this seems less intuitive"*, then
*"I thought we specifically added the name interfaces back for this positioning. There should not be scopes
inside of scopes"*, then *"policies have always been a part of this project"*.

He was right, and the diagnosis was in the source: `SnmpContextOptions` carried an internal
`TargetPolicies` list that nothing wrote and nothing read, and `OptionsSection` still cited `policies:` as
its example of an ordered section. The rebuild had carried over the placeholder and neither half of the
machinery, so the only way left to give a class of device a shared fact was to nest it under a scope that
said so — and nesting, which is *grouping*, had quietly become *positioning*. That is what made the configuration
read as unintuitive: it forced an environment to be re-nested whenever the question changed.

The fix is not a bigger tree. **A tree has exactly one hierarchy, so any fact that does not line up with the
nesting has nowhere to live in it.** `policies:` is the second axis: `Match` selects by subnet, name prefix,
name or predicate — by what a target *is*, not by what happens to contain it — and `Set` states the
connection facts. It applies over the target the tree already settled, which makes it an override, and that
is the point: one line corrects an environment without editing a row or knowing where the row sits.

Two consequences worth keeping. Selection and assignment are different verbs: `IFathomScope.Where` narrows a
view for an operation, a policy states a fact, and conflating them was the reason the runtime looked
complete while the configuration was not. And a policy states connection facts only, never a cadence — how often
a target polls is a statement about a plan travelling down to it, which is exactly what the tree is for.
`PolicyTests` pins the selection, the precedence, the credential, the refusals, the round trip and the wire.

**Revisited 2026-12-14: a scope may hold scopes, and its key is its path.** The ban on nesting was there because
nesting had been standing in for *grouping*. With policies and tags carrying the cross-cutting facts, nesting is left
with only *positioning* (a hall, a rack), which is a tree's own job, and the maintainer asked for depth without
the YAML growing deeper. So the validator no longer refuses a scope inside a scope, and a key under `Scopes` may be
a path (`dc-a/rack-4`), arranged into the tree at composition. One path names one scope; writing it twice is the
refusal now. `ConfigurationTests.A_path_key_composes_the_same_tree_as_the_nesting` holds it.

### 5.9g Logging policy is a word at a level (general VIII.1, VII.2, III.4)

The maintainer, 2026-09-07: "logging and error handling are paramount… determine logging policies as part of the
plan… as simple as saying if this target is this data and returned is this, let's log; for channels log
UDP, SNMP, RFC varbinds; as granular as we want; environment-wide or a single channel; more specific takes
precedence; the policy should stack." And then his own push-back: operational and engine logging belong in
the tree's configuration; logging on *data* belongs at the data plane. The research
found the SDK had 22 events, one composed decoration at the target
leaf, nine components with no logger, and eight silent swallows led by the poll's tick — and that the
framework already had the whole policy grammar: category prefix, level, provider, longest prefix wins.

So: every node logs under `Fathom.{Kind}.{path}`, the path being the tree's own (this settles Wave 4.7's
open question in favour of operator-facing categories, recorded here); the configuration's `Logging` block at any
level becomes `LoggerFilterRule`s through one `IConfigureOptions<LoggerFilterOptions>` the composition
registers, live-reloaded with the options; the poll logs its failed tick (1006) and its start (1007); the
v1/v2c channel logs the PDU out and in and, at Trace, every varbind (1100–1108, now the wire's block); the
exchange logs every datagram it drops and why (13xx); and rules on data (`FathomLogRule`, event 1010) are the
plane's — `plane.Log(logger, rules)` or `watch.Rules` in the configuration, compiled at composition so a typo
stops the deployment with the path to it — applied once per sample by the plane as one reader of itself.
Declined: a rules engine (each rule is a `Where` and one event), rules in the tree (a sample below the plane
is not yet stamped with its scope), a timer in the monitor. Deferred, recorded: redaction in the pipeline
(`EnableRedaction`; the structural `ProtectedSecret` guard holds today), `BeginScope` per exchange, and the
`Meter`/`ActivitySource` pair (Wave 2.4). `LoggingPolicyTests` pins the categories, the rules, the fired
event with its provenance, the failed tick, and the validation.

### 5.9h One configuration, four forms, one root (general C7, III.4, XII.2)

The maintainer, 2026-09-07: "everything fluently defined in the SDK, all the way down; this pairs with YAML/JSON
because it is all one and the same; eventually a PowerShell hashtable; reintroduce `SnmpContext` at the top as
the absolute root." And then the sharper form: "everything should just cast to dict — dict is the native
version PowerShell utilizes." So the pivot is the dictionary tree, which is what every form already is:
`SnmpDocument` writes the options graph fluently (each word is the property it names; a lambda sets the rest);
`FathomConfiguration.ToDictionary` exports it through a source-generated `JsonSerializerContext` (AOT-safe,
enums by name, nothing empty), `Bind(IDictionary)` flattens a dictionary into the framework's own
`Section:Key` map and binds it through the same generated binder and validator a file goes through, and
`ToJson` is the dictionary written down. `SnmpContext.From(configuration)` — options, section or dictionary —
realises it in a container of its own, validated first. `DocumentTests` pins the equivalence of the fluent
chain, the YAML, the JSON and the hashtable, the round trip, and the context; the PowerShell test pins
`Set-SnmpContext` from a hashtable. Declined: a bespoke serializer (the JSON context is the framework's),
JSON as the pivot (a hashtable is not JSON; a dictionary is what both are). `SnmpContext` was refused
earlier as a *rename of the environment* and accepted here as the *root above it*: the environment is the top
of the tree, the context is the top of everything the configuration says.

### 5.9i The context is the configuration; the shell's parameters are the configuration's keys (general C7, III.3, VI.3)

The maintainer, 2026-09-07: "snmpcontext command takes a -properties hatch for hashtable, otherwise all of this should
be available via IDynamic properties and autocompleter … this whole module should be pipenative"; and,
mid-build, "maybe the context IS the IConfig?" It is. `SnmpContext : IConfiguration` by delegation to the
section it was realised from — audit 1 at the root, as `FathomEnvironment : FathomScope` is audit 1 at the tree —
and three things fall out unwritten: a context is a layer a new configuration builds on
(`ConfigurationBuilder.AddConfiguration(context)`, the framework's merge), `GetReloadToken()` is the reload
seam, and `context["Watch:Interval"]` reads the configuration as any configuration is read. In the shell:
`Set-SnmpContext` is `IDynamicParameters` with one `RuntimeDefinedParameter` per property of the generated
JSON contract (`SnmpDocumentJson`), typed as the key is (an interval through the transform, a section as a
hashtable, a list of sections as hashtables); `-Properties` is the hatch, typed `IConfiguration` with a
transform that flattens a hashtable and passes a context through, so `Get-SnmpContext | Set-SnmpContext
-Interval 30s` is the current configuration with one word changed. A fresh runspace's context is the empty
configuration realised; each runspace has its own; a read's channel, MIB and logging come from it, so the module
has no static state (compliance finding #17 closed by composition). The binder is strict
(`ErrorOnUnknownConfiguration`), so a misspelled key fails at `Set-SnmpContext` naming it. `CmdletTests` pins
the keys-equal-the-contract claim, the four-forms equality against the parameters, the layering, the
transform, completion of keys, targets and names, the tree piping into a read, the import as a configuration
word, the manifest diff, and runspace isolation. Declined: a generated static parameter list (the
generator cannot see across compilations), reflection over the options type, per-leaf parameters, mutually
exclusive sets for the hatch and the keys, a separate `-InputObject`, a `-Session` layer.

### 5.9j The configuration is a provider, and the tree follows it (general C0, III.3, V.6)

The maintainer, 2026-09-07, after 5.9i: "make it a dictionary and everything falls out of that", the context stays
`IConfiguration`, and "maybe our interfaces and types just inherit the subscription so nothing needs to be
manually configured — it just gets done on composition." Checked in `dotnet/runtime` first: the root's
indexer setter raises nothing; a provider's `OnReload` is what `IOptionsMonitor` hears. So the one class
written is a provider — `SnmpDocumentSource`, the third sibling of the JSON and YAML providers, whose truth is
the live dictionary tree — and the context's `Set` is the archive's transactional commit over it: write,
bind strictly, restore on refusal, announce. Everything that already read `IOptionsMonitor` followed with no
change. The tree follows through one subscription at the root (the framework raises one token per root), and
composition is reconciliation: the same `Assemble` walk, handed what stands, keeps every target whose key —
path, slice through the generated contract, inherited variables, users — comes up again; the environment's
monitor is a live merge keyed by the routes `Watch` would take, so unchanged polls run on, new ones start,
gone ones stop, and a reader enumerating the plane is never restarted. Events 1008/1009. `ReloadTests` and
`CmdletTests` pin it; the Configured sample's layer 12 shows the same environment object re-composed.
Declined: a mutable reconcile on every node (no per-section token exists; the tree's immutability is what
`Where` and the decorators rely on), `IConfiguration` on nodes (the indexer clashes), per-property equality.

### 5.9k The host is the context (general C0, II.1, III.3, IV.5)

The maintainer, 2026-09-07: "There has to be a more integrated and native way that ties all of this together with
DI etc. Find the most elegant route." The route was already in the framework: `ConfigurationManager` is the
live, mutable configuration root a host builder exposes; `HostApplicationBuilder` is the composition root —
configuration, options, logging, lifetime; `BindConfiguration` is the library-author binding, intercepted by
the generator; `KeyedService.AnyKey` is "named things by name"; `IHostedService` is "runs with the host". So
`SnmpContext : IHost, IConfigurationManager` over exactly those, built empty and with the console lifetime
replaced (a context in a shell must not answer Ctrl+C — found by checking `HostBuilder.PopulateServiceCollection`
rather than assuming). An application never needs the context: `builder.Services.AddFathom()` binds the
host's own `Fathom` section, and the host is the context. What the configuration declares runs with the host
(`SnmpHostedDocument`); channels, agents, receivers and target nodes resolve by their configuration names as
keyed services; every node holds the live section it was composed from (`IFathomNode.Configuration`), so a
node's words are read the way any configuration is read. `HostingTests` pins each claim; the Configured
sample is a host. Declined: inheriting the sealed manager; named options per node; a generic node
interface.

### 5.9l Resilience at the exchange, discovered targets, and the extensions used to the fullest (general C0, II.1, VIII.2)

The maintainer, 2026-09-08: "yes use extensions.resilience. Use ServiceDiscovery to possibly use dns or maybe even
directory targets. fully research again that we are using these extensions to their fullest. Also look at
dynamic linq library." The research found a real bug
before it found a feature: `Target.Retries` was dead on both paths — the exchange throws
`SnmpUnreachableException`, the v3 loop caught `TimeoutException`, and v2c had no loop. Polly's retry *is* RFC
3413 §3's loop when it sits at the exchange (the same bytes, the same request id, again), so
`ResilientSnmpExchange` wraps each channel's exchange with the target's words — `Retries`, and the new
`Breaker` and `Deadline`, cascading like `Interval` — and the hand loops dissolve. Discovery makes a scope's
targets a resolved name (`Discover: { Service: snmp://switches }`) through the framework's providers, followed
by the source's own change token into the same reconcile. Metrics come from the host's `IMeterFactory`. The
audit of what was already referenced turned up the annotations never validated, the clock never registered,
and a service locator, all fixed. Dynamic LINQ's config is pinned and `Select(string)` joins `Where(string)`.
Declined: named options for the configuration's named things (their names are not known at build), a mutable
corpus (its own pass). `ResilienceTests`, `DiscoveryTests`, `MetricsTests`, `MibCorpusTests` pin it.

### 5.9m Telemetry at every layer: the data is the stream, the state is readable, the exporters get their own shapes (general C0, VIII.1)

The maintainer, 2026-09-08: "telemetry should be available at each layer and the top layers should be able to be
aware of the state of lower layers at anytime right? for instance context should have a place for us to view
telemetry." Yes — and the shape that falls out is not a fourth stream. What the SDK *observes* is already
`IAsyncEnumerable` all the way up. What it *knows about itself* is state, and state composes the way the
tree composes: `FathomPoll.Status` is a poll's own counters; `FathomMonitor.Status` folds its children as
`Current` does; `FathomDataPlane.Status` and `SnmpContext.Status` are that fold at their depth. Nothing
subscribes to get it. The exporters then read the same state in the BCL's own shapes: observable gauges
over it (`fathom.targets`, `snmp.client.active_requests`), counters and a histogram for the per-tick events, and
an `ActivitySource` whose spans nest as the tree nests (a tick, the operations beneath it). A Fathom-shaped
`IAsyncEnumerable<Measurement>` was declined: no exporter reads it, and `MeterListener`/`ActivityListener`
already are the in-process stream of instruments when one is wanted. `StatusTests`, `TracingTests`,
`MetricsTests` pin it. The corpus joining the followed things (`SnmpMibSource`, `MibFollowTests`) closes the
one gap §5.9l left open.

Amended 2026-12-21, on the maintainer's word that telemetry is "part of every single building block", then "stick with
industry standard": **one source and one meter per package, named after it, emitting where an operation begins and ends**;
values, OIDs and builders stay silent. A duration includes its failures and says why in `error.type`, so there is no
counter beside it. Work with no caller (a poll, a sink, an identification pass, a reload) is the root of its own trace
(`FathomTelemetry.Detach`). A device is on spans, logs and the status always, and on a metric only when
`Telemetry:PerDevice` asks. An amount that rises and falls is an observable up-down counter, not a gauge.
A client operation is measured in the channel, not on the socket: the span is what the caller asked for, a request sent
again is an event on it, and its duration is the time spent waiting on the device, not on the reader.
A request served is measured around the agent, not in it, so every `ISnmpAgent` is measured alike and none knows it; a
listener or receiver that takes no `FathomMetrics` fails a test. A session is nobody's child: its span is a root the
operations link to, on an `Experimental.` source as .NET's connection spans are.

### 5.9n The socket is the address, and the rest of the BCL's networking used as it is meant to be (general C0, II.1)

The maintainer, 2026-09-08: "build it all according to our design docs and philosophy" and "research how these
things are really used and the best place for us to design it." The research changed two designs before they
were built. The multi-homed reply was going to be `ReceiveMessageFromAsync` and `PacketInformation`; Learn
and the runtime say .NET can read the address a datagram arrived on but cannot choose the address a reply
leaves from, so the BCL-shaped answer is a socket per address (`SnmpSocketSet`), following
`NetworkChange`, with every reply leaving by the socket its request came in on — and the receiver now
acknowledges informs by the same socket, which it never did. The CIDR sweep was going to be an
`IServiceEndpointProviderFactory`; the framework's query grammar drops everything after a slash, so
discovery sweeps a network itself with `IPNetwork`. What the research confirmed was placed where it
belongs: names resolve through the DNS endpoint provider before the tree composes and re-resolve on address
change; AES-CFB runs through `Aes.EncryptCfb` with the stream-mode argument that makes zero padding exact;
`Rate` and `InFlight` share one `PartitionedRateLimiter` per container so a limit is the device's; `Ping`
then one read is `Test-SnmpTarget`; the configuration's `Buffer` word is rules on the host's log buffer with the
failure as the flush; and the service is the generic host with `AddSystemd` and `AddWindowsService`, nothing
of Fathom's. `SocketSetTests`, `NetworkTests`, `BufferingTests`, `CmdletTests` pin it.

### 5.9o Scale is a shape, and the sockets are prepared once (general C0, V.3)

The maintainer, 2026-09-08: "I want to handle 10s of thousands of hosts" and "enterprise grade in the networking
stack ... fully research .net networking namespaces and classes on learn." The harness (`ScaleTests`) says
the polling scales and the configuration shape decides the rest: a discovered service composes twenty thousand
targets in a second and reconciles in one, and rows cost the framework's binder its quadratic child scan
(`how-to/scale-an-environment.md`, research note §7). The sockets, on every side, are now prepared in one place
(`SnmpSockets`): dual-mode IPv6 so the exchange speaks both families, a receive buffer sized for the burst,
the Windows reset control off, exclusive address use where the platform's own guidance asks for it. Each
came from a Learn page and is cited beside its line. The one thing the research refused was the catch-all
wildcard socket beside the per-address set, because Windows refuses that bind; the gap it leaves is
written down rather than papered over. `AddressFamilyTests`, `ScaleTests`.

### 5.9p Watched, not believed: the debugger, the lab, and the fluent configuration read back (general VIII.3, XII)

The maintainer, 2026-09-08: "fully debug the application and watch all possible variables ... test against podman
containers existing for zabbix and spin up whatever you need ... I want to see an example of using fluent
from top to bottom. test policies." The tree's cascade was watched under netcoredbg at every seam and
matched the configuration word for word; the wire was watched
datagram by datagram, and a pause that outlived a timeout showed the retransmit carrying the same id, which
is the RFC. The lab -- six real net-snmp agents, a legacy one started for MD5/DES and SHA-256/AES, a real
Zabbix 7.4 -- found what a served twin cannot: three faults in the template the importer refuses, and two
retransmit loops that never ran. Each is a test now (`tests/Fathom.Integration.Tests`, `SocketSetTests`,
`TemplateTests`). The fluent configuration is Cookbook recipe 25 and `FluentTests`: one expression writes the
whole graph, and every policy is read back from the target, the node, the branch, the profile, the host's
filter rules and the plane -- and the same graph, through a dictionary and back, is the same graph.

### 5.9aa The context is the access point, an environment is an address space, and a fact has three layers (general C0, II.1, III.3, XII)

The maintainer, 2026-09-10/11: "the chain and yaml … things seem detached. It's supposed to resemble going down a
builder path"; "policies to me are enforceable things regardless of user selection … like a Polly policy but
for devices"; "context is that top, there can be many environments with many scopes"; "I'm at a scope and I
think oh this policy should be applied here." Five Microsoft builders were read (`IHttpClientBuilder`,
`MapGroup`, `HostApplicationBuilder`, Kestrel's `Listen`, `OptionsBuilder<T>`) and one Microsoft DLL
(`System.Management.Automation`: `AddParameter` binds to the last `AddCommand`), then seven monitoring
products and Azure Monitor's own model. What they agree on: the root is properties per concern, a chain
beneath a property is a path whose verbs bind to the last noun, and a fact lives in one of three layers —
**the tree** (reach: an address space, its credential and timeouts, nearest wins), **the watch** (the ask:
a data collection rule, its own cadence winning), **the policy** (enforcement: a condition and an effect,
*defined* at the root and *assigned* in the path, the nearest assignment last). The root became
`SnmpContextOptions` with `Environments`, `Watches` and `Policies`; a selecting scope, the `Policies:`
match/set list and the eight-times-declared wire words went, replaced by `ISnmpWireWords`/`ISnmpReachWords`
and one `SnmpReach.Over`; a verb is its key prefixed `With`, because C# will not let a method share its
name with a property and `RouteHandlerBuilder` answers that the same way. A device's identity is its
environment, address and credential — never its timing words — so an MSP's two `10.0.0.1`s are two devices
and one box under two names is one. Rejected on the way: a bare `Interval(...)` verb (CS1955 against the
property), a handle-returning `Target(name, address)` overload (it silently ended a chain of siblings), and
a policy condition over samples in the first pass — done in the second: `Observed` is a predicate over a
sample, the policy is *armed* at the devices `When` selects and applied by `FathomDataPlane.Enforce`, a tap in
the shape of `Log`; a match re-routes that one device (the route key carries what is in force, so the live
merge restarts one leaf), `Holds` is the hysteresis, and a `Deny` is lifted by time because a denied device
is never polled. What it may state is what the plane can apply live — cadence, watches, denial, audit — and
a reach word in one is refused where it is written.

### 5.9ab MIBs are types, a device describes itself, topology is a query (general I.1a, III.1, III.2, VI.1)

The maintainer, 2026-09-11: "my vision was to always have mibs be c# types, classes and objects … the policy of
implements … select from the environment and be dynamic like using [returned MIB data] to discover other
targets … that unified object is the basis of what we could redirect and serve via proxy … let's also check
connected neighbors? Where are we." Three facts of SNMP itself answered it, none of them a new mechanism:
SMI's unit is the **module** (RFC 2578 §3), so `[MibModule("IF-MIB")]` types a whole module and the
generator reads the same corpus index the runtime embeds — a scalar, a column and a table become handles
that carry OID, CLR type and definition together (`MibScalar<T>`, `MibColumn<TRow,T>`, `MibTable<TRow>`),
a row and a group of scalars become records that bind from a walk and write back as varbinds, so the record
that was read *is* the twin that serves; a device **describes itself** (RFC 3418 `sysObjectID`,
`sysORTable`), so `IdentifyAsync` reads it once and `Implements("LLDP-MIB")` is a member of the target in the
grammar `Tag` and `In` already use; devices **describe their neighbours** (LLDP-MIB), so links are a
LINQ join over typed rows at the scope you ask, and `Discover: lldp://seed` is one more scheme behind the
`Discover` key, fed by `ExploreAsync`. What the pass refused: a topology node or service (III.1 — it is a
query), per-table declarations (the module is the unit), and reading identity at composition (the tree
composes from what it knows; identity arrives by the same reconcile a configuration change takes). One defect it
found: the default branch was `1.3` (iso.org), which silently excluded `iso.std` — where LLDP-MIB lives.
Then the question "does every query send the identifying requests?" — no, and the answer is a configuration
word: `Identify: { Every, Hops }` says when (at start, on a period, that many hops); a query never sends
them and a policy reads the target. And "a plan is a template": the Zabbix export became a projection of a
scope of the tree (hosts, groups, one template per watch set, triggers from the same expression trees the
plane compiles, value maps from the MIB's named numbers, units from UNITS), with an importer as its inverse
and the round trip as the test — the `ExpressionVisitor`-shaped `ZabbixTriggers` is the one new reader of a
tree the plane already kept.

### 5.9ac The plane is the shipping point; the configuration says where (general IV.5, IV.6, V.1, V.6)

The maintainer, 2026-09-11: "the data plane is the integration point for shipping data … if I wanted a sink I would
create it there … ml.net … how does Microsoft do things like this … the api should be configured from the
plan … do we provide the windowing or just give live values and say you take it from here?" Both, and the
line is exact: the SDK does what only it can — a counter is a rate because the MIB says it is a counter and
the wire says when it wrapped (`Rates`), a quantity has the module's unit (`Measurements`), a window is cut
by the sample's own clock (`Summaries`) — and from there the stream is `IAsyncEnumerable<T>`, which is what
Microsoft's own consumers take: ML.NET's `LoadFromEnumerable`, Channels, Dataflow. Sinks follow the logging
provider's shape (IV.6): a kind registered in code (`AddFathomSink<TSink>()`, the type states its `Kind`),
named and configured in the configuration (`Sinks:`), fed by the hosted configuration from the plane at start; the
store and the ML.NET spike detector are kinds, not plane members. The REST surface is a projection of the
control plane — the configuration, the tree, identify, explore — with one door onto the data plane (server-sent
events), mounted where the configuration's `Api` says (`MapFathom()`, the `MapHealthChecks` shape). Refused: a
facade type over "the control plane" — `SnmpContext` already is one, an `IHost` and an
`IConfigurationManager` — and a batch-sink contract beside the sample one: a sink that wants windows reads
`Windows`.

### 5.9ad The shell is a builder and the environment is a drive (general VI.3, III.1)

The maintainer, 2026-09-11: "create a drive then navigate based on lldp neighbors with tab completion or arp
cache … the powershell module should be a builder itself … query an api for targets and dynamically build
them." A `NavigationCmdletProvider` over the tree is the one thing PowerShell has that no other surface
does: every level a folder, `GetChildNames` is tab completion, and nothing is read until listed. The maintainer
then caught the flaw in the first cut — "the path would be env/scope/device/neighbors/device/…, a strange
recursive path" — and it is one: a path is containment and a neighbour is not contained in the device
that hears it, so walking into a neighbour gave one device infinitely many paths. The filesystem's own
answer is the symlink: a neighbour is a leaf with a `Path` to the device's one place in the tree, and the
pivot is `Set-Location (Get-Item …).Path` — or the pipeline, which is PowerShell's graph:
`Get-SnmpNeighbor core-1 | Get-SnmpNeighbor` is two hops and needs no path at all. The builder is the configuration
itself: each `Add-Snmp*` verb writes one key of `SnmpContextOptions` and hands it on, `Add-SnmpTarget` binds
by property name with the aliases APIs use, and `Set-SnmpContext -Properties` takes the built object — one
shape, a fourth spelling. Verbs are Microsoft's: `New`/`Add`/`Set`/`Get`/`Find`/`Watch`/`Export`/`Import`.

### 5.9ae The LDAP package was built, then removed (settles 5.9af too)

The maintainer, 2026-12-21: *"lets drop ldap"*, *"remove it everywhere"*. `Fathom.Snmp.Ldap` read the environment, the
USM users and VACM out of a directory. Few keep their network inventory in one, and the package cost a dependency that
is neither trimmable nor AOT-compilable, a schema and a lab of its own. Do not bring it back without the maintainer
asking. What it established and still holds: another place a configuration comes from is an `IConfigurationSource`,
never a new entry point (IV.5).

### 5.9af Where a USM identity comes from (general III.1)

USM authenticates by proving possession of a key against *this* engine (RFC 3414 §3.2): no password crosses the wire,
so an outside identity store can *supply* credentials, never verify them. An agent's USM engine takes its identities
from whatever `IUsmUserStore` the host registered. A store should hold RFC 3414 §2.6's Ku rather than a passphrase, so
a leak yields something that talks SNMP and not words a person reused elsewhere (`UsmCrypto.Ku`,
`ConvertTo-SnmpUsmKey`, `AuthKey`/`PrivKey`).

### 5.9ag One level of sites, and the path is the indexer (general III.4, VIII.1; settles the open question in 5.9q)

The maintainer, 2026-11-10, choosing between keeping nesting and removing scopes: *"what makes the most sense in the
domain"*, then *"go"*. Network management tools draw the same line — Zabbix host groups and tags, LibreNMS
locations and device groups, PRTG and SolarWinds sites with tags beside them: **where a device lives** is one
answer per device, which a tree holds; **what a device is** (role, vendor, PoE, a maintenance window) has many
answers at once, which a tree cannot hold because a device cannot sit in two branches. So the tree is
environment → site → target, and nothing deeper: a scope inside a scope is refused by the graph validator,
with its path, and anything finer than a site is a tag or a policy. 5.9q had already moved every
cross-cutting fact to the second axis and branches had become a union, so nesting carried nothing left.

The path became the indexer, as the target architecture always wrote it:
`context.Environments["lab"]["dc-a"]["core-1"]`. The root is indexed by environment, an environment by site, a
site by target; `Targets["core-1"]` reaches a target wherever it sits. `Environment(name)`,
`TryGetEnvironment` and `Environments.Environments` were deleted. Through `IFathomScope` every scope is still
the set of its targets and that interface's indexer still finds one by name — the contract every scope keeps.

`PathTests` and
`ConfigurationTests.A_scope_inside_a_scope_is_refused_where_the_configuration_says_it` pin it.
### 5.9ah A module is a client: the typed client factory's shape (general C0, II.1, III.1, VI.1)

The maintainer, 2026-11-29, after §5.9u's addendum: *"it looks like we have gone through several iterations over
time and they all end up looking the same. I am thinking when I am writing code with http typed clients and
factories it looks different"* — and, before it, *"I initially started this wanting something as simple and as
elegant as typed http client factory."*

The diagnosis was the shape of every iteration, not its content. Each pass added to the **descriptor** — handles
(§5.9z), rows and groups, snapshots, keys (§5.9ab), nodes (§5.9u) — and every pass kept the same call shape: a verb
on a channel with a descriptor passed in (`channel.GetAsync(AcmeFanMib.AcmeFanTable)`), a channel picked by a
string key, and the schema registered on a line of its own. Read against Microsoft Learn's own examples, the HTTP
shapes have three pieces and Fathom had two: the transport (`HttpClient` ≈ the channel) and the descriptor
(`JsonTypeInfo<T>` ≈ the handle), but no **client type** — the object a consumer injects and calls. gRPC is the exact
precedent: a `.proto` service compiles to a static `Greeter` with a nested `Greeter.GreeterClient`, registered with
`AddGrpcClient<T>(o => o.Address = …)`; a MIB module is SNMP's service description, so it compiles the same way.

- **`AcmeFanMib.Client`, generated beside the handles.** The module's objects as methods — `GetAcmeFanChassisAsync()`,
  `GetAcmeFanTableAsync()`, `GetAcmeFanEntryAsync(int tray, int slot)` with the INDEX as typed parameters (the row
  asked for as `GetUserTodosAsync(userId)` asks), `GetSnapshotAsync()` — each one line over the typed reads every
  channel already has. Nothing new under the methods.
- **A client is a channel.** `MibClient` is a `SnmpChannelDecorator`, so one abstraction per role holds
  (`ISnmpChannel` is *the* client; a module specialises it), every verb and typed read stays on it, and the question
  *"how would this work with things that are unknown?"* answers itself: what no module defines is read on the same
  client, named as far as the MIB knows — the untyped call on the same object, as `GetStringAsync` is on a typed
  HttpClient's, beside a named channel for the device nobody compiled anything for (`AddHttpClient("name")`'s place).
- **The schema rides with the client.** The client folds its module into the MIB its channel names with — the
  nearest one in the decorator chain, the corpus when there is none — once per MIB and module
  (`ConditionalWeakTable`), and leaves a channel whose MIB already knows the module as it is. So
  `new AcmeFanMib.Client(channel)` names what arrives with no line beside it, and keeps every name the channel had.
- **The tree mints its clients, as Azure's hierarchy does.** `environments.Targets["fan-1"].GetClient<AcmeFanMib.Client>()`
  is `BlobContainerClient.GetBlobClient(name)`: the child over the parent's pipeline — here the target's own channel,
  settled by the tree — and borrowing it (a lent channel's dispose closes nothing), so a client never closes the wire
  the tree polls over. A device is declared once, in the tree.
- **Injected by a device's name.** The first build registered the client by type, `AddHttpClient<T>`'s shape, under a
  profile named for the module. Read against the sources, that was the wrong one of Microsoft's two: its keyed-DI page
  now advises keyed `HttpClient`s over typed clients, and SNMP is the case it describes — many devices implement one
  module, so a type names no device. `AddSnmpClient<TClient>()` makes `[FromKeyedServices("fan-1")] AcmeFanMib.Client`
  the client of whatever `fan-1` names — a target in the tree, or a channel profile — teaches the container's MIB the
  module once (ASP.NET Core's marker-service idiom), and refuses a name that is both. `AddSnmpClient<TClient>("bench", …)`
  declares a device outside the tree, returning its `ISnmpChannelBuilder` for `AddDecorator`, with
  `factory.Create<TClient>("bench")` as `GrpcClientFactory.CreateClient<T>(name)`'s place.
- *(Reversed 2026-12-22, the maintainer: "take better designs and add to it, not delete something because Azure didn't have
  it".)* `scope.GetClients<TClient>()`, `factory.Create<TClient>(name)` and a client by its bare type while one device is
  declared with it are back, each over what already stood. A second generated type per module still is not: the scope's
  typed verbs answer per device already. The entries below and in §5.9al are the reasoning they were dropped on.
- **No client of a scope, deliberately.** A generated `ScopeClient` — the module's methods answering once per target —
  was proposed for "the same architecture all the way up" and dropped against the precedents: no Azure container
  client performs a blob's operation on every blob, Graph's collection builders return collections, and `HttpClient`
  code over many endpoints is a loop. A scope is already its targets (`IReadOnlyList<IFathomTargetNode>`), so its clients
  are LINQ — `dallas.ToDictionary(t => t.Name, t => t.GetClient<AcmeFanMib.Client>())` — and the scope's own batched
  read, one answer per target, is the typed read it always had (`dallas.GetAsync(AcmeFanMib.AcmeFanTable)`), the
  container-level operation in Azure's terms. A second generated type per module would have said what the collection
  and LINQ already say.
- **An untyped read names with what it runs on.** `GetTableAsync("acmeFanTable")`, `GetVariablesAsync([…])` and `GetSubtreeAsync`
  took a MIB that defaulted to the standard corpus, so on a client they could not resolve the client's own module, and
  every caller would have passed the MIB the source already had — the Census audit's defect. They now default to what
  the source names with: a tier's own MIB, or the nearest one down a channel's decorators.
- **No reflection.** `IMibClient<TSelf>` carries `static abstract Definition` and `static abstract Create(channel)`, so the
  container and the factory mint a client by its type alone; the module class stays `static` because the client is
  nested, as `Greeter.GreeterClient` is.

One rule moved to admit it: the run-time compiler's audit refused all of `System.Threading`, and a client takes a
`CancellationToken` and answers a `ValueTask<T>`. Those two inert types are admitted by name and nothing else there is;
a member whose signature hands back a `Task` names `Task`, so `ValueTask.AsTask` is still refused —
`The_audit_admits_a_clients_token_and_value_task_and_nothing_else_of_threading` pins both directions.

### 5.9ai A failure is an answer (general C0, III.5; settles the Flow finding of 7.3)

The maintainer, 2026-12-01, given three shapes for the Flow audit's open finding -- a failure as a sample in the stream,
outcomes beside the samples (a second stream of tick outcomes, and a read across targets that throws one
`AggregateException` at its end, as `Task.WhenAll` does), or the read across targets alone -- chose **a failure as a
sample**.

What it settles: a read across targets ended on the first target's failure -- the merge completed the reader's channel
with that child's fault -- so every sibling's answer after it was lost, and five callers hand-rolled the fan-out to keep
them; and a poll tick that failed wrote nothing, so no reader could tell a device that failed from one that was silent.
Both broke the rule §6.1's `PropagateCompletion` row states: a faulted source ends that source only.

- **The shape.** `SnmpVariableSample.Failure`: one sample for each object the read or the tick asked, its `Value`
  `SnmpValue.Null` as a request's varbind is, stamped like any answer, timed by the clock of the target that failed;
  `SnmpVariableSample.FromFailure` as `Task.FromException`. Named *failure*, because RFC 3416's exceptions
  (`noSuchObject`, `noSuchInstance`, `endOfMibView`) are values an agent sends, which `SnmpValue.IsException` already
  names. A read of one target is request and reply (CONVENTIONS §5) and throws, and so does a fold of one target's
  answer (`SnmpSingleTarget.Ensure`): a failure's NULL is never bound as a value.
- **Readers judge it by what they can see.** A text predicate, or a lambda a query reads, that reads `Value` or `Text`
  is about values, and a failure never matches it -- a NULL reads as 0, so `Value.ToInt64() < 100` held for every dark
  target; one about where a sample came from, its object or its failure judges it as it judges a value
  (`FathomPredicates.Compile`, which `FathomQuery` shares). A set made from a read that failed says why
  (`SnmpVariableSet.Failure`); a typed read of every target leaves a failed one out, as absence is said there; the
  store, the log sink and a twin keep what devices said; analysis never measured a NULL; the plane's policy tap skips a
  failure, which says nothing of the value a policy judges; the CLI prints what answered and names the dark on stderr,
  1; the API's view carries the failure; identifying, exploring and finding links read the tree at once, where each looped
  over its targets to get past a dark one (§7.3).
- **Declined.** Outcomes beside the samples: two streams to join for one question, and a failure thrown at the end of a
  read says nothing of when it happened. A failure kind inside `SnmpValue`: that type is SNMP's, not Fathom's.

Pinned by `A_read_across_targets_answers_for_every_target_and_says_which_could_not_be_read`, by
`A_tick_that_fails_says_so_for_each_object_it_asked_and_the_cadence_goes_on`, and by
`A_text_predicate_judges_a_failure_by_what_it_can_see`, beside the readers' own facts in `FailureAsDataTests`.

### 5.9aj Variables pull, watches subscribe, nothing is in force everywhere (general I.1a, III.1, IV.5; amends 5.9a, 5.9r, 5.9aa)

The maintainer, 2026-12-18, judging the configuration from a network administrator's seat ("the YAML is not
understandable: what are watches, sinks and policies tied to?"), asked for the root cause to be fixed in the SDK model so
the file, the fluent chain and the shell fall out of it, and chose (decision card) the split his own reading of the
history gave: **a variable is what to pull, bound down the tree to the channel; a watch is a subscription to the
environment's data, an `IAsyncEnumerable` over the plane; a policy is enforcement.**

What it settles: since 5.9aa a watch both polled (`Objects`, `Interval`) and was assigned (`Watches: [name]`), beside
variables that also refined polls (5.9a, 5.9r), so two words pulled and neither said where; an unassigned watch or
policy was in force everywhere, a watch's `Where` widened its assignment instead of narrowing it, and a sink was fed
every sample. Twenty-one stress shapes found each of those reading as the opposite of their intent.

- **Pull.** `SnmpVariableOptions { Name, Objects, Interval, Stagger, ... }` on an environment, a scope or a target is the
  only thing that polls. `FathomPull.Of`/`Settle` give a target its pulls: they add up going down, and the nearest
  level naming an object re-paces it. The plane is `root.Watch(FathomPollPlan.Declared)`; no variable, no plane.
  A branch carries words (cadence, enforcement), not a fence: a read of an object no variable covers is still asked.
- **Subscribe.** `FathomWatchOptions { Where, Sinks, Rules }`; `FathomDataPlane.Watch(name)` is a watch's stream and
  `Subscribe(watches)` keeps them across a reload. A sink is fed by the watches that name it.
- **Nothing everywhere.** A policy is in force where a level assigns it. A policy no level assigns and a sink no watch
  feeds are said at start (event 1038, `FathomLog.Unused`), not refused: a central library of definitions the levels pick from
  is legitimate, and a refusal would make every library entry a deployment error.
- **The shell follows.** `-Variables` on the level cmdlets; `Watch-SnmpValue -Watch` and
  `fathom watch --watch` read a watch.
- **Declined.** Folding variables into watches (one word for two jobs, the overlap this removes); `In:` lists on
  definitions (the maintainer kept bindings on the scope, 2026-12-18); refusing unused definitions (above).

Pinned by `WatchTests` (`A_variable_is_pulled_beneath_the_level_that_says_it_and_only_there`, `Variables_add_up_going_down`,
`A_nearer_variable_repaces_the_same_object`, `Nothing_pulled_is_no_plane`, `A_watch_is_a_named_view_of_the_plane_and_polls_nothing`,
`A_sink_no_watch_feeds_is_said`), `PolicyTests.A_policy_assigned_nowhere_is_in_force_nowhere_and_said` and
`TargetReadTests.A_read_no_branch_covers_is_still_asked`.

### 5.9ak One context, written a noun at a time (general III.3, VI.3; reverses 5.9i's parameters, 5.9j's drive)

The maintainer, 2026-12-18: drop the `Fathom:` drive, no raw .NET in the PowerShell docs, "everything from the single
context", and "unsure about the properties hatch". The design review (Fathom PowerShell: one context, redesigned)
found the hatch and the dynamic key parameters of 5.9i to be an untyped side door: a hashtable of the whole tree
bypassed the nouns' own checks (an existing name, a list given whole, a secret never piped back), and a key per
top-level section edited a whole section where an operator edits one environment, one target, one watch. Now that
every section an operator edits has a noun (Get/Add/Set/Remove for environments, scopes, targets, users, watches,
policies and sinks, plus `Set-SnmpIdentify`), the module takes them out: `Set-FathomContext` makes a context the
session's (`-Path`, or a context piped in, as `New-FathomContext` makes one) and writes nothing; `-Properties`, `-Json`,
the dynamic keys and `Import-FathomConfiguration` are gone, and a section with no noun is written by its key path
through the context itself (`$ctx['Logging:Level'] = 'Debug'`, the indexer 5.9i already gave it). The `Fathom:` drive
(5.9j's tree as a provider) duplicated `Get-SnmpTarget`, `Get-SnmpNeighbor`, `Get-SnmpArpEntry` and
`Get-SnmpIdentity`, so it goes too. What 5.9i found stays: the context is the configuration, writes are validated
transactions, and everything bound to it follows. Following live was made whole on the way: the configuration's
logging words now re-make the host's filter and buffer rules when the context changes (`FathomOptionsFollowing<T>`,
the framework's own `IOptionsChangeTokenSource<T>`), where before they were read once at start. Declined: keeping
`-Properties` for hashtables "as a file-equivalent" (a file is the file-equivalent; `Get-FathomConfiguration
-AsHashtable` stays a view), and a provider kept beside the nouns.

### 5.9al Every device is a target; SNMP stands without the tree (general II.1, III.1; amends 5.9ah)

The maintainer, 2026-12-21, approving the layered-SDK proposal: a factory of cheap typed clients over one engine, the
`IHttpClientFactory` shape, with the tree a service on top. Two things follow. `AddSnmp()` is the client half on its
own: the engine, the factory, the MIB and the graph, with every target the graph declares a keyed `ISnmpChannel` and,
after `AddClient<T>()`, a keyed module client. Each is one view per name for the container's life that follows the live
graph on every call and owns nothing, so a client holds a channel and is not disposable (amending 5.9ah's
"a client disposes the channel it owns" for injected clients). Completed the same day for every client: `MibClient`
is no longer a channel decorator but a view, an `ISnmpQueryable` over its `Channel`, never disposable, as a gRPC client
holds its `CallInvoker`; whoever made the channel disposes it, the hand-built case included, and
`factory.Create<TClient>(name)` is gone because it handed out a channel nobody owned.
`AddFathom()` is `AddSnmp()` plus the tree, and a keyed view finds a name in the tree first so the tree's breaker is the
injected one's. And the channel profile (`Channels:`, `AddSnmpChannel`) is gone: it was a second way to say "a device",
with its own words, its own validation and its own refusal when a name was both. A device outside every environment
is a top-level target (`Targets:`, `AddSnmpTarget`), the shorthand for the `default` environment's, folded there when
the graph is bound so every reader of environments finds it; a decorator for one device rides on its builder, keyed by
its name. No migration (everything is alpha).

### 5.9am One verb set, at every level (general C0, II.1, III.1; amends 5.9ah, 5.9al)

The maintainer, 2026-12-22: *"My intent is to take mibs and automatically translate them we have c# which is typed. Mibs are
just class definitions. We implement the snmp rfcs in channels codecs etc. then we target them, it should almost be fractal
because the channel, targets scope environments should have the same methods."* And on writes: *"Intended behavior at each
level is targeting each level for operations ... why just work on a single device when you can specify multiple. So yes the
set should target what's beneath it."*

- **The verbs are the PDUs; the argument is the MIB object.** `GetAsync` answers whatever the handle is — a scalar, a cell,
  a group, a row, a table, a module — replacing `GetValueAsync`, `RowAsync`, the typed `TableAsync` and `SnapshotAsync<T>`,
  four names for one GET told apart by a type the argument already carries. `SetAsync` is its inverse. What names are left
  say what a string cannot: `GetVariablesAsync(names)`, `GetSubtreeAsync(branch)`, `GetTableAsync(name)`.
- **`ISnmpWritable` beside `ISnmpQueryable`**, on every level. The write was a channel's alone since 2026-12-04, with the
  reason that a write to a whole scope must be spelled out; it is spelled out by the level it is called on.
- **A write of many is never quietly partial.** Every device is tried; `FathomSetException` names the ones that failed and
  the ones that were written. A read's rule — leave out who did not answer (§7.3) — would say a device was written.
  Two devices of one name are refused before anything is sent, since the answer is by name.
- **A guard holds beneath where it is set**, the channel a target lends to a module client included: the decoration travels
  with the node (`FathomDecoratedScope`) and with its wire.
- **Rejected:** a client class per level, as SignalR's `Hub<T>`, since a scope's answer differs only by being per device;
  and dropping a verb from a level because another vendor's SDK has none there. Other SDKs are read for what to add.

### 5.9an Watching is subscribing to a poll, at every level (general C0, II.1; amends 5.9a, 5.9ah)

The maintainer, 2026-12-22: *"my original idea for watches was as an asyncienumerable sitting on top of what we have? So we
can essentially subscribe to a poll at each level?"*; on who says how often, *"I thought our Iconfig was the only way to set it
up from the top level?"*; and on the rest, *"if someone wants to use individual parts they can."*

- **`Watch(object)` is on every `ISnmpQueryable`**, an `IAsyncEnumerable` typed by the MIB handle: `SnmpValueSample<T>` for a
  scalar or a cell, `SnmpRowSample<TRow>` for a table. The enumeration is the subscription: leaving the loop leaves the poll.
- **Who says how often decides the overload.** A configured tree has `Variables:`, so its watch names only the object and
  joins the poll they declare; a cadence in the call would be a second place to say one fact, and is refused. A part used
  by itself has nobody else to say it, so the call does. Asking for what nothing polls is an error that spells the line to add.
- **One poll per source, objects, cadence and clock.** The source holds its polls (`ConditionalWeakTable`), each counted by its
  monitors. The faucet rule gave every watcher its own poll, which made the device pay for how many were looking.
- **The primitive stays.** `IFathomPollable.Watch(FathomPollPlan)` is the open part everything above is built from, the plane
  included: a caller who holds a plan has said how often, and gets that poll on any node.
- **A typed watch yields what devices said.** A device that fails has no row to give; watched by name, its failure is a sample.

### 5.9ao A notification is a class too (general II.1; amends 5.9u)

The maintainer: *"mibs are just class definitions."* A `NOTIFICATION-TYPE` was the one macro that said what it holds and
compiled to nothing: all 142 of the corpus's were nodes, and a reader indexed `Varbinds[0]`.

- **A handle and a record, as a table is.** `IfMib.LinkDown` is a `MibNotification<T>`; the record's properties are the `OBJECTS`
  clause, planned once in `MibNotificationRecord<T>` as rows and groups are in theirs. No channel or client method: a
  notification is not asked for, it arrives.
- **`OfType` and `As` read it.** The receiver stays the one stream (§4); `OfType` is the BCL's verb for keeping one kind of
  what a sequence holds. `SnmpNotificationSample<T>` keeps the notification beside the value: who sent it is not in the MIB.
- **Matched by OID, never by position.** RFC 2578 §8.1 orders the clause; agents add and reorder.
- **The row is worked out when the payload holds the INDEX**, as `linkDown` does, and is otherwise `Index`, which a send without
  it names.
- **The OID form stays**, for what no MIB in the project defines.

### 5.9ap A burst is not a slow reader (general Part V.5; amends 5.3)

Beta round 3 found the history of one 200-port switch missing 60% of its samples, and alerts that never fired: every
reader held 1,024 samples, and one `ifTable` tick is 4,200. §5.3 stands -- the schedule is the contract, no reader makes
a poll wait -- and its buffer was sized for a trickle, while polls arrive a table at a time.

- **1,048,576, for every reader.** One number, not a kind of reader the caller must know to ask for: `store.WriteAsync(plane)`
  and a plain `await foreach` are as entitled to the tick as a declared sink. The channel grows with what waits in it, so
  a reader that keeps up pays nothing, and a stopped one is bounded at 250 MB. `Unbounded` was refused: a sink whose
  database is down would take the process.
- **`WithBuffer(n)`, a capacity and not a `FathomStreamPolicy`.** `Wait` has no meaning where nobody waits. `GET /plane`
  says 1,024: a client that stops reading is not the server's memory. A sink says `Buffer:`.
- **Finishing is not cancelling.** A sink or the rules, stopped by a reload or by the host, are handed what had arrived
  before their stream ends; the host's shutdown timeout is the bound, and cancellation what follows it.

### 5.9aq One word: config (general II.4; amends 5.9i, 5.9ak)

The maintainer, 2026-12-23: "I think we just name it config everywhere or context everywhere?" It was both, and
"configuration" besides: `Set-FathomContext` took the file `Get-FathomConfiguration` printed and `--config` named.

- **Config, not context.** RFC 3411 §3.3.1 owns "context": a collection of management information an engine serves, and a field
  in every scoped PDU. A `-Context` on `Get-SnmpValue` reads as that field to anyone who knows SNMPv3. The word now means only
  that; the older entries here keep the name they were written with, and `FathomContext` in them is today's `FathomHost`.
- **In C#, two types, because they are two things.** `FathomConfig` is the options graph; `FathomHost` is the running thing made
  from it, and it is an `IHost`. In PowerShell one noun covers both, as `Get-FathomConfig` returns the live one and its `Options`
  the words: `Get-FathomContext` and `Get-FathomConfiguration` were one question with two names.
- **`IConfiguration` is the framework's word** and stays where the framework's interface is meant: `Fathom.Snmp.Configuration`
  (the providers), a parameter that takes one, and prose about a host's own configuration.
- **One default folder**, `FathomConfigFile.UserFolder`: the CLI and the module had one each, which nobody would find.
- **No alias.** Alpha: the old names are gone, and the change log has the table.

### 5.9ar A command is named for what it does (general II.4; amends 5.9aq)

The maintainer, 2026-12-23, asked that "our commands make sense for domain and workflow", and took the eight changes proposed.
A pair that differs by an `s` and does opposite things (`trap`, `traps`) is one command with two verbs. A command is named for
what comes out: `template`, not `export`; `record`, beside `serve`, which plays it. A cmdlet's noun is a noun:
`IdentitySchedule` and `Assignment`, not `Identify` and `InForce`; the SDK's types and the `Identify:` section keep their names. And
`Set-` changes what it is given: `Set-SnmpIdentify` replaced its section whole, so it was the one `Set-` that forgot.
`Removed(...)` answers three of the old command line names with the new one: a sentence, not an alias.

### 5.9as The operating system's stores are kinds too, and the only ones Fathom writes (general II.2, VII)

The maintainer, 2026-12-25: "Do system keychains and dpapi. Ensure you have the proper commands and each one of those is
checked for security adverserialoy". A vault has a tool that writes it; the operating system's stores have none that puts a
secret where a reference finds it, so here Fathom writes as well as reads, through one public type, `FathomSecretVault`, that the
command line and the module stand on.

- **Three kinds and not one `system` kind.** They keep a secret from different people, and a config should say which it relies on.
- **No command shows a secret or takes one as a word.** A word too many is refused without being repeated, and so is a string
  given to `-Secret`, which the shell's own error would print.
- **DPAPI: the name is the entropy, and for the machine the file is the protection.** Any user can decrypt or make a
  `LocalMachine` value, so its file must be the administrators', closed to everybody, and it is refused otherwise.
- **Keychain: delete, then add.** An update would fill an item another program made first and left open to itself.
- **One place each, named.** An unknown setting is refused, since a misspelt `Scope` would keep the secret somewhere else in
  silence; the default keychain is used and never the search list.
- **What was refused:** a `--value` option, a `get` that prints, a fallback to a file when there is no keyring, and an option to
  open a keychain item to every program.

### 5.9at A sample knows the row it was polled with (2026-12-25)

A rule saw one sample, so it could not leave out a port somebody shut, and an alert said `ifOperStatus.5`.

- **`sample.Column(name)`, not a second poll and not a join in the rule engine.** What the variable polls together is what a sample can
  ask, in a rule, a filter and a lambda alike; nothing is read that the config does not name.
- **A poll reaches its readers whole.** The device sends columns in its own order, so a sample given out as it arrived could not say what
  came after it. `Latest` keeps samples without their poll, or a row long gone would hold a whole poll in memory.
- **A column nobody polled is null, and the documented form is `!= "down"`.** Left out by mistake, it lets an alert through instead of hiding it.
- **In Zabbix a device's silence is `zabbix[host,snmp,available]` in a template of its own**: a host may have an item once and links one
  template a variable.

### 5.9au Plain SNMP commands, and a table asked for is a table (general II.4; amends 5.9t)

The maintainer, 2026-12-25: "Not sure we need port specific commands. I think we just have snmp commands. And commands that ask
for a table should give a table unless specified otherwise"; and of `fathom find`: "No this isn't a tool for that it's and snmp tool."

- **No command for one job on one MIB.** `ports`, `find`, their cmdlets, `InterfacesAsync` and `LocateAsync` are gone. What they
  read is still read, by the ordinary commands: the interface, bridge and ARP tables are tables. The same day, of what else goes
  beyond SNMP: "Get rid of the shortcuts." So `neighbors`, `links`, their cmdlets and `Get-SnmpArpEntry` went too. The neighbour
  reads stay in C#, because `lldp://` discovery stands on them.
  Later that day: "adding targets from lldp and arp are fine". So `Discover: arp://core-1` is one more scheme of the config (built
  2027-01-01), with no command of its own. It must name its `Networks`, as `lldp://` must.
- **The object decides the shape.** A table's name, its row's name and either's OID give rows from every command that reads;
  `--list` and `-AsList` ask for the objects one by one. The shape is not the format: `--output` says how the rows are written.
- **What `ports` joined, the MIB joins.** A table takes the columns of the tables that AUGMENT it, so names from `ifXTable` stand
  beside states from `ifTable` without a line of code that knows either.
- **5.9t holds for a subtree.** A walk still streams, and `Select-Object -First` still stops it at the device; a table's rows need
  every column, so they come when its walk is done, and `-AsList` streams.

### 5.10 Closed-loop throttling (general Part V.3)

The design: telemetry flows up *through the node that limits*, so a target's own reported health
(`snmpSilentDrops`) can narrow concurrency before it falls over, and changing a target's tier selects
a *different partition* — nothing mutable, nothing hand-rolled. On `main` this existed as
`SnmpConcurrencyAdvisor` over a per-endpoint `PartitionedRateLimiter`. On the rebuild branch neither
exists yet: the only limiter is one process-wide `ConcurrencyLimiter` in `UdpSnmpExchange`, and a
scheduled read that waits in its queue stretches the cadence V.5 forbids. The compliance
audit records the rebuild: per-target partitions with `QueueLimit = 0` for scheduled reads (a refused
permit is a skipped, counted tick), queueing only for pull-driven walks. The same note settles the
inbound side — the listener's bound is its `Channel<T>` with a named full mode and a counted drop,
not a limiter; the package enters inbound only as a rate on unauthenticated USM Report emission and,
if measurement earns it, a per-principal `ThrottledAgent` decorator.

## 6. The register, with Fathom's names

The general document's Part XI is this table with the names generalised. This is the history as it
happened.

### 6.1 Rejected shapes

Each entry was built, measured or reviewed in this repository, and removed.

| Rejected | Why | Replaced by |
| --- | --- | --- |
| `OnChange`/`OnCollect` callbacks; hand-rolled `IObservable` multicast; Subject-backed `IConnectableObservable` with `Connect()` | three bespoke pub/subs; ceremony; not composable | `Watcher : IAsyncEnumerable<T>` running from construction, per-reader bounded channel; `ToObservable()` view |
| a type implementing both `IAsyncEnumerable<T>` and `IObservable<T>` | CS0121 ambiguity on every LINQ call | one public interface; Rx as a view or an internal engine |
| bespoke rule engine (`When`/`OnTrap`/`Deltas`/`OnlyChanges`/`Throttle`) | every rule was an operator LINQ/Rx already ships | `Where`/`Select`/`Take`, `DistinctUntilChanged`/`GroupBy`/`Throttle` |
| a bespoke async LINQ operator set | a copy of `System.Linq.Async` | the BCL's |
| `OpenStream()`, `ResultStream` wrapper, `IMibSet`-as-transport | wrappers around the thing that should implement the interface | the receiver implements the interface |
| request/reply through a bounded Dataflow block | deadlocked | direct `await` through the handler chain |
| Dataflow `BroadcastBlock<T>` as fan-out | bounded targets that postpone lose messages (source-verified) | per-reader bounded channels |
| Rx `ReplaySubject<T>` as fan-out engine | cannot back-pressure (`OnNext` is `void`) | same |
| shared catch-up window + gate inside the fan-out | existed only for a shared history; a race and 242 lines of owned concurrency | "live is live"; history is the consumer's buffer |
| `SemaphoreSlim` as a throttle | cannot be shrunk safely; Polly v8 removed its bulkhead for the same reason | `System.Threading.RateLimiting` |
| `async void` control loops | unobservable faults | `BackgroundService` |
| `Task.Delay` loop as a cadence | drift; not testable | `PeriodicTimer` + `TimeProvider` |
| `DateTime.UtcNow` inline | untestable | injected `TimeProvider` |
| `HashSet` + `throw` / `seen` list / `Contains` before `Add` | a rule a future edit forgets | the collection type carries the invariant |
| `KeepFor(TimeSpan)` retention knob | a selection expressed as a strategy; unsayable cases | `Discard<T>(now => r => …)` predicate |
| per-shape builder overloads (`Poll(string[])`, `Poll(Node[])`) | N overloads per builder | one currency type with implicit conversions |
| a builder taking the provider as a parameter (`WithMib(mib)` everywhere) | 47 call sites built the same provider (census) | ambient DI service reached through a resolver seam; explicit override kept |
| `Collect`/`Collector`, `StreamAsync`, `Observe`/`Monitor` for the continuous producer | one-shot verb for a continuous thing; interface no longer returned; BCL collision | `Watch` |
| `AsProxies()` that bound sockets | `As*` promised a lazy view | `Serve` |
| null-returning indexers beside throwing ones | one type answered absence two ways | indexer throws, `TryGet*` sibling |
| `Use-Config` cmdlet | vague catch-all verb | `Import-Config` (pairs with `Export`) |
| a string literal cmdlet verb | rule moved into someone's memory | `VerbsCommon.Get` constant — a wrong verb cannot compile |
| lists of sections / keys / exemptions beside the components | every list rots | options types with a section attribute; keys and composition generated; analyzer for verbs |
| `[ProviderAlias]`-style or assembly-scanned provider discovery | cannot select by config; breaks single-file/AOT | keyed provider factory + registration records + named options |
| exposing Dataflow types on a public sink contract | forces a NuGet dependency on every third party | `WriteAsync(item, ct)` interface; raw-block escape hatch in its own package |
| constructor-time linking of the mesh | ctor does work, `this` escapes, DI cycles, untestable | construction declares, an `IHostedService` links at start |
| `[Obsolete]` bridges pre-1.0 | shims accumulate | clean rewrite |
| a fixed sleep before a clock advance in a test | asserts thread-pool speed | wait on the condition; add the missing observable |
| a second theory after the first was wrong | guessing | a probe test that pins the primitive |
| `catch (Exception)` that swallows | silent failure | `catch … when` + log + `throw;` |
| string interpolation in log calls | evaluated even when disabled; not structured | `[LoggerMessage]` templates |
| `PropagateCompletion` on sink links | propagates *faults* too, and a faulted block loses its buffered messages — inverts "a faulted source ends that source only" | per-sink block, no propagation, unlink on fault budget |
| predicate `LinkTo` where targets do not partition the input | Microsoft's own warning: a message no target accepts deadlocks the block | partition, or add a discard target |
| `DataflowBlock.Encapsulate` handed to a third party | its docs hand the completion bridging back to you | fine internally; never an obligation on a plug-in |
| `IObservable.ToAsyncEnumerable()` as the pull side; `Observable.Merge` for bubbling | unbounded `ConcurrentQueue`; one inner `OnError` tears down every source | pull is the substrate; a bounded `Channel<T>` per read merges the children; one `try` per tick |
| a per-call flag (`GetAsync(…, publish: true)`) | fails the Census audit and adds a parameter to every interface method | the seam knows; a nullable writer |
| a static telemetry registry | anti-pattern in DI-aware libraries; a filed production leak; tests forced serial | `IMeterFactory`, creation-as-registration |
| the OpenTelemetry SDK inside a library; sampling inside a library | the app owns exporters and sampling | `DiagnosticSource` APIs only |
| `[LogProperties]` on an abstract type | throws at log time on the failure path | concrete types; a reflection test pins it |
| a `Type`-based metrics tag set | allocates a class per measurement on a zero-copy path | a struct tag set |
| a health check for a monitored thing's reachability, or for the container's memory | inverts the product; removes capacity under pressure | health = the library's own dependencies |
| a general utility (`Cache`, `SplitTo`, `Ingest`) inside a domain connector | no domain in the signature; the base's job done worse; a second fault contract | the base SDK, or a docs page |
| a marker interface, or an interface with a constant, to carry a key | FDG "AVOID marker interfaces"; no consumer | an attribute read by a generator |
| a skipped test, or a test that swallows an environment exception | "a green tick that means 'I did nothing'" | a conditional fact that skips with reason and remedy |
| a cosmetic sweep as a warm-up task (`Array.Empty<T>()` → `[]` across 66 files) | looks like progress, carries exactly one trap | leave it; do the finding with a reason |
| `Aspire.AddServiceDefaults()` or `IStartupFilter` in a non-web library | their value is orchestration; a web dependency | `IHostedLifecycleService` |
| a generated `[ModuleInitializer]` registering compiled MIB modules into a process-wide list | no BCL precedent; CA2255 in libraries, so a library's modules go missing; test fixtures leak into every context | the module is the collection of its nodes, composed explicitly with `SnmpMib.With` (§5.9u) |

---


## 7. Where Fathom stands against the general document (2026-11-29)

Verified on `main` after wave 5 (2026-11-29): 1,800-odd facts across fourteen test projects, every one of them run on
Linux, Windows and macOS by CI and five times over each night by the Repeat workflow. The layout is unchanged from the
September audit -- `Fathom.Asn` → `Fathom.Wire` → `Fathom.Core`, with `Store`, `Templates`, `Analysis`,
`AspNetCore`, `Mib.Runtime`, the shell surfaces and the two generators around it; the shape it builds is
[`ARCHITECTURE.md`](../docs/ARCHITECTURE.md). The five audits of [`PHILOSOPHY.md`](../docs/PHILOSOPHY.md) were run against that code in
parallel, each by a reader not anchored on the others; §7.3 is their register. The September section this replaces
recorded a branch (`rebuild/composite-architecture` at `52507b8`, 311 facts) that is long since `main`.

### 7.1 Where the code stands against the ergonomics catalogue (general Part XII)

| Catalogue item | Fathom today | Verdict |
| --- | --- | --- |
| `record` / `readonly record struct` for every value | SMI types are `readonly record struct`s; `Oid` a `readonly struct` with written-out equality | conforms |
| `ISpanFormattable` + `ISpanParsable<TSelf>` | every SMI value, `Oid`, `Oid<T>`, `Varbind`, `SnmpInetAddress`; `IComparisonOperators` on each that has an order (`Varbind` has none: its order was its OID's, which disagreed with its equality, so it sorts by `v.Oid`) | conforms |
| `IUtf8SpanFormattable` / `IUtf8SpanParsable<TSelf>` | on `ISmiValue<TSelf>` itself and every SMI value, `Oid`, `Oid<T>`, `Varbind` (and formatting on `SnmpValue`); the UTF-8 parse is the UTF-16 parser behind a transcode (`Utf8Text`), so the two accept the same text; the CLI's JSON writer formats straight into UTF-8 | **closed in wave 5** -- the maintainer chose to implement over the earlier "until something needs it" |
| `TimeProvider` everywhere | every clock read in library code goes through one (`TimeProvider.System` where none is injected); `SnmpNotifications.ProcessUptime` is anchored once and counted on the monotonic clock | **closed in wave 5**, held by a conformance row |
| `System.Threading.Lock` for every lock field | every `lock` takes a `Lock` beside what it guards; two locked the list they guarded (the environments' observations, the data plane's readers), which compiles to `Monitor` and reads like any other lock | **closed in the 2026-12 review**, held by a conformance row that reads every shipped assembly's IL |
| `PeriodicTimer` for cadence; `RateLimiter` for admission | the identify cadence was the last `Task.Delay` loop | **closed in wave 5** |
| `FrozenDictionary` for build-once tables; `ArrayPool` on the wire | as before -- and *not* where order is the concept: a variable set enumerates in tree order, a row in the agent's column order (`OrderedDictionary`) | conforms (two misuses fixed in wave 5) |
| `SearchValues<T>` for every scan | the MIB parsers' head scans; `RenderOctets` (`Utf8.IsValid` + `SearchValues`, replacing a `try`/`catch` and a per-character loop) | **closed in wave 5** |
| `PriorityQueue<T,P>` for next-due | none; every poll is its own `PeriodicTimer` | conforms -- there is no next-due (§5.9a) |
| `Task.WhenEach` | none needed: no fan-in loop over `WhenAny` exists (the two `WhenAny` calls are two-task races) | **reviewed, nothing to change** |
| `GetAlternateLookup<ReadOnlySpan<char>>` | the MIB name index | conforms |
| `UInt128` for `Counter64` arithmetic | none needed: a Counter64 delta is unchecked `ulong` subtraction, which *is* the mod-2⁶⁴ difference | **reviewed, nothing to change** |
| `Socket.ReceiveFromAsync(Memory<byte>, SocketFlags, SocketAddress, ct)` | the exchange's receive loop reuses one `SocketAddress`, sized back to capacity before each receive, and makes an endpoint only for a reply it claims or a log line it writes; the endpoint's family is the address's, because macOS reports an IPv4 peer to a dual-mode socket bound to IPv4 in IPv4 form. The socket set keeps the `EndPoint` overload: every datagram's endpoint is handed on to the agent, which replies to it | **closed in wave 5** |
| `[LoggerMessage]` everywhere; `[OptionsValidator]` | as before; one bound is still restated by hand (`SnmpOptionsValidation` repeats `Hops`' `[Range]`, §7.3) | conforms, one open item |
| `ActivitySource` / `Meter` | `FathomTracing`, `FathomMetrics` | conforms |
| `JsonSerializerContext` for exports | Core's JSON is source-generated; `Templates` writes YAML and opts out of AOT with its reason in the project | conforms |
| `params ReadOnlySpan<T>` on variadic builders | `FathomQuery.Get`, both `Instance(...)`s; `FathomMonitor.Merge` keeps `T[]` because it captures | **closed in wave 5** |
| `[CollectionBuilder]` on SDK collections | every collection a caller builds from its elements: `Oid`, `SnmpMib`, `FathomScopeCollection`, `SnmpVariableScopeCollection`, `SnmpNotificationSenderCollection` | **closed in wave 5**, held by a conformance row |
| no `List<T>` on the public surface | none, in any of the three layers | conforms, held by a conformance row |
| no events, no `*Manager`/`*Helper` types | none | conforms |
| interface-first rather than the Azure model factory | kept: Fathom authors its own contracts, and the decorator seam needs the interface (general III.7) | **kept, recorded** |
| `TryAdd*` for defaults, `TryAddEnumerable` for hooks | every default is `TryAdd*` or registered once behind an explicit guard; `AddFathomStore` now `TryAdd`s the store, as EF's factory beside it does | **reviewed in wave 5** |
| `BindConfiguration(path)` | the options graph is bound by one root, reloaded through registered change tokens | conforms |

### 7.2 Design-conformance tests Fathom owns (general Part IX.7)

Build errors: `FA1001`, `FA1002`, and the exhaustive switch over the generated `FathomConfigurationSection` (CS8509),
plus the `.editorconfig`'s IX.7 set at error under `AnalysisLevel latest-all`. Facts, in `DesignConformanceTests`
(Core and Wire), over the three layers a reader's program compiles against:

- **Names and shapes:** no forbidden suffix; `I`/`T` prefixes; no public type declared in two `Fathom` namespaces; no
  events; async-enumerable cancellation, token-last, `Async` names; unique event ids and the generated catalogue.
- **Composition:** every `Add*` verb builds a validated container and registers the graph validator.
- **Wave 5:** every clock read goes through a `TimeProvider`; every text value speaks both encodings (enums keep
  `System.Enum`'s UTF-16 pair); every collection a caller builds takes a collection expression; every keyed indexer has
  a lookup that does not throw (a nullable return, `TryGet*`, or a `Find`); every open class is one its own assembly
  derives from; no public member takes or returns a mutable collection; no static state but frozen snapshots swapped
  under a `Lock` and the counter of a `ConditionalWeakTable`; every layer is trimmable.
- **2026-12 review:** every lock is a `System.Threading.Lock`, read from each method's IL, where a lock on anything
  else names `Monitor`.

The docs carry their own: every C# fence is a compiled region (`SnippetTests`), every PowerShell example runs against
the lab (`DocumentationExampleTests`), the mirrored pages and the cookbook are checked against their sources.

### 7.3 The five audits, 2026-11-29

Each audit returned up to fifteen findings, verified at the site. **Fixed in wave 5** -- each with a test that failed
first:

- *Native:* a v3 inform went out once whatever `Retries` said (the factory now gives its channel the target's
  resilience, as every v3 channel has); request ids came from `Random.Shared` although RFC 3413 wants them hard to guess
  (now `RandomNumberGenerator`); `UsmCrypto` left unzeroed copies of AES and DES keys (now `SetKey(span)`); `V3Codec`
  walked the envelope a second time to find the MAC, with a length that could go negative (the tail-first writer knows
  the offset, and the decode's field is a slice `Overlaps` locates);
  the identify cadence was a `Task.Delay` loop.
- *Flow:* a replay through the plane lost every sample its reader had not caught up to (a single-source tree is now read
  at the reader's pace); the host stopped its sinks without awaiting them, so the store's last batch raced the
  container's disposal; one throwing rule ended every rule silently, its fault surfaced in the plane's disposal before
  the polls stopped, and every reload leaked a reader entry (rules are judged one by one, 1030; a failed reader is
  logged, 1031; disposal always stops the polls; a disposed reading is forgotten).
- *Collection:* a variable set enumerated in hash order (now tree order, with a binary-searched `Subtree`); a row's
  columns came back in hash order (now the agent's); a duplicate scope name was accepted and then never found (now
  refused where it is added).

**Open, additive or internal** -- the next wave's work, none needing a decision:
the plane's instance `Serve`/`Windows` duplicates (removing a public member is breaking, so with the 1.0 freeze).
*Done, each checked against the code on 2026-12-11:* the three hand-written iterators that were BCL operators are those
operators (a channel's answers read through its MIB are `Select`, `Measurements` is `Select` and `OfType`, a target's
answers in order are `SelectMany`); `get --next` over a scope goes past a dark target and exits with the
partial code, as `get` does (a failure in the stream, `SnmpVariableSample.FromFailure`); `FathomPollPlan` compares as a
record promises, its objects element by element (the text signature stays the form the keys and the logs name a poll
by); `SnmpVariableSetCollection.Subtree`, each target's set narrowed as one set narrows; `ISnmpListener.Target`, the
target a manager reaches a listener by (`listener.Target with { Community = … }`, never a target rebuilt from its
endpoint), on `UdpSnmpListener` in its own right; the Tour and the Cookbook name every OID by its typed object; `WaitAsync(timeout, TimeProvider)` in the exchange, with the
clock rule a build error (RS0030, `BannedSymbols.txt`); `HmacData` and `GetHashAndReset(Span)` into stack buffers, the
outgoing MAC written into its own field, as the BCL's `HashData(source, destination)` overloads write; `[OptionsValidator]`
for `Hops` (`SnmpOptionsValidators`); the reason `System.Formats.Asn1` was declined, written at `BerReader`;
`ToListAsync` (the two hand loops left report progress as they collect, which it cannot); `MibSubtree` as a view;
`SnmpValue.OctetString(string)`; a defaulted codec on a hand-built listener and receiver; a `--config` default from
`FATHOM_CONFIG`; the snippets on the typed modules. *Decided, the reason written at the code:* the receiver's buffer is
lossless by default and bounded on request (`SnmpNotificationReceiver`); the SSE endpoint stays framed by hand rather
than by `TypedResults.ServerSentEvents` (`FathomEndpoints`). *Decided, not done, and why:* no `SnmpMib.this[Oid]` or
`TryGetValue(Oid)`, because `Find(Oid)` answers the longest defined prefix (an instance is data, not schema) and an
indexer promises a key's exact lookup (Vocabulary); no `GetAsync<T>(name)`, because a typed key (`Oid<T>`,
`MibScalar<T>`) already carries its type, and a name with a type every caller states is what the Census audit removes;
no default bind address on a hand-built listener or receiver, because where an agent answers or a receiver listens is
the caller's exposure to choose, said and not defaulted; a tree that mixes a finite source with live polls reads both
through the live readers' latest-wins buffer, because keeping the source lossless beside them takes an N-way merge of a
lossless lane and a lossy one, which neither the BCL nor its async LINQ provides and the conventions neither hand-roll
nor take from Rx (§0a): a source read alone is read at its reader's pace, and a mixed reader that falls behind is
counted and told (1032, 1033).

*Census, found pairing every configuration with its YAML (2026-11-30)* -- words a file says that no verb does, so the C#
face sets a property where it should say a word: a target's `Name` apart from `Target(name, …)`; the `Exchange`,
`Mibs` and `Api` sections' own keys inside `WithExchange`/`WithMibs`/`WithApi`; `Discover`'s `Version` and `Channel`;
an agent's `EngineIdFile` and `Enterprise`; a receiver's `EngineId`, `EngineIdFile` and `Enterprise`; a security user's
`AuthKey` and `PrivKey`; a channel profile's `Name`. `Where(Func<SnmpTarget, bool>)` on a watch or policy keeps a
delegate its XML doc says is the `Where`/`When` key, so the graph cannot write it; `Add-SnmpTarget` cannot say a
target's `Channel` `Timeout`/`Retries`; and there is no `AddFathom(FathomConfiguration)`, so a configuration built in
code reaches a container through a hand-written copy (cookbook recipe 25's `Copy`).

*One configuration, every assembly (CONVENTIONS §2b, 2026-11-30)* -- where the code does not yet read the one section:
the store's connection is code (an
EF Core provider is), though a host names it through `ConnectionStrings:`; the JSON schema the graph generates covers the
core's sections, not a part's claimed one; and a face that loads no tier refuses a section only that tier claims.
*Done:* the YAML reader, internal and linked into seven projects, is the `Fathom.Configuration` package, JSON-compliant;
every face reads a file one way, the host's (`FathomConfigurationFile`: the file, its environment's overlay, the
environment's variables and the credentials directory, followed); a part claims its own section (`[FathomSection]`,
`AddFathomSection`), and the store's words are `Fathom:Store`. *Next, a native capability not yet used:* the options
validation source generator (`[OptionsValidator]`) in place of `ValidateDataAnnotations`' reflection, and the store's
connection by `ConnectionStrings:` name.

*Distribution names (2026-11-30)* -- "fathom" is already another project's name where Fathom would be published:
Debian and Ubuntu's `fathom` (a chess tablebase probe, at a higher version than Fathom's, so `apt` would replace one
with the other), Homebrew's `fathom` cask and winget's `Fathom.Fathom` (Fathom Video), the AUR's `fathom-git` (Fathom
Lite, which installs `/usr/bin/fathom`) and an unrelated nuget.org `fathom`. Everything Fathom publishes or installs is
named for "Fathom SNMP" instead, every name checked free on that date: the projects, assemblies and NuGet IDs
`Fathom.Snmp.*` (the CLI's tool `Fathom.Snmp.Cli`); the PowerShell module `Fathom.Snmp`; the OS packages, the Homebrew
formula, the Scoop manifest and the AUR package `fathom-snmp` (`-powershell`, `-sdk`, `-bin`); winget's
`FathomSnmp.Fathom`; the image `ghcr.io/schroeder247/fathom-snmp`; and the folders it owns on a machine (`fathom-snmp`,
`Fathom SNMP` where Windows and macOS name folders for the product), so no uninstall can take another Fathom's. The
command stays `fathom`, as ripgrep's is `rg`; the C# namespaces, type names and log categories stay `Fathom`, as
`Polly.Core`'s namespace is `Polly` -- no consumer's code changes. CONVENTIONS §6 says so.

**Open, needing the maintainer** -- breaking, or reversing a recorded word:

| Audit | Finding | Proposed |
| --- | --- | --- |
| Vocabulary | "device" survives in identifiers (`SnmpDeviceIdentity`, `DeviceClasses`, a `Device` parameter set) and 343 doc lines, against CONVENTIONS §6 | `SnmpSystemIdentity`, `TargetClasses`, `Target` |
| Vocabulary | `Find-SnmpDevice` changes the context; `Find` must not | `Find-SnmpTarget`, side-effect free, or a verb that says what it changes |
| Vocabulary | `IDictionary<string,T>.Add(name)` returns the existing row; the BCL's `Add` throws | `GetOrAdd` |
| Vocabulary | three `Try*` methods throw (`ZabbixTriggers.TryTranslate`, `BerReader.TryReadHeader`, `SnmpVariableSet.TryGet<T>`) | `bool` + `out`, or the plain verb |
| Vocabulary | `Observe` reused for registering an engine, mutating a policy (`Observed`), and a cold stream without `Async` | `Register`, `Evaluate`, `ObserveRowsAsync` |
| Vocabulary | `ToVarbinds()` is deferred; `ISnmpListener` is also `IDisposable`; `FathomCircuit` names states | `Varbind[]`; `IAsyncDisposable` only; `SnmpCircuitState` |
| Vocabulary, Census | `Fathom.Snmp.Wire`'s types (the assembly was `Fathom.Wire` until 2026-11-30) live in the namespace `Fathom.Snmp`, so 123 of 129 test files need a second `using` | move them into `Fathom`, or name the namespace for the assembly |
| Vocabulary | verbs as nouns (`Set-SnmpIdentify`, `SnmpIdentifyOptions`, `FathomDiscoverOptions`, `SnmpServe`) -- the `Identify:`/`Discover:` keys are §5.9ab's | the noun forms, keys by decision |
| Vocabulary | factory names (`ISnmpAgentHostFactory` makes listeners; the sender factory lacks `Create(name)`); §3's diff/series names; the snapshot has three names across surfaces | per finding |
| Flow | two push interfaces (`IFathomSampleSink` per sample, `IFathomSink` per stream) where §5.9f settled on one | the stream form |
| Flow | `FathomDiscovery.OnChange(Action)`; `FathomQuery.WithCancellation` hides the BCL operator | `IChangeToken`; drop or rename |
| Native | the v1/v2c inform's own retransmit loop (the v3 one now rides the exchange's) | one loop, at the exchange, for both |
| Native | `IFathomSecretProtector` is the data-protection shape without being it; `DirectoryUsmUserStore` polls the folder; `Oid.TryParse` accepts `1.3. +6` | `IDataProtector`; an `IChangeToken`; `NumberStyles.None` |
| Collection | parallel spans in `SplitIndex`/`JoinIndex`; a batch's `Latest` loses its verbs; two per-target result shapes; watches and VACM views as lists; `Current` re-evaluated; `SendAsync`'s tuple list | `MibIndexPart`; the batch; one shape; dictionaries and sets; the collection; a dictionary |
| Census | traps written and read as raw OIDs (9 of 9 sends, 6 of 6 receives) | resolve names on send, deserialize on receipt (§5.9d) |
| Census | MIB import resolves against nothing by default; exporters are handed the MIB and configuration their argument already holds | default to `SnmpMib.Default`; read them from the argument |

**Decided by the maintainer, 2026-12-04** (production-readiness review):

- *A MIB cache trusts what its owner and the machine's administrators wrote.* Each scope's `signing.pub` lives in the
  cache it verifies; a key another user could have written signs nothing (`MibAssemblyStore.Distrusted`: owner and ACL
  on Windows, the mode bits elsewhere), and the compiler writes the machine's key administrators-only. No trust anchor
  outside the cache before 1.0.
- *`SnmpErrorStatus` is an enum* (breaking, alpha): `SnmpErrorException.ErrorStatus` and `Pdu.Status` carry names, and
  the RFC 3584 translation is the enum's own extension members.
- *The direct `Microsoft.Extensions.*` runtime packages move together*: one version across every shipped closure.
- *An InetAddress is its octets* (breaking, alpha): `SnmpInetAddress`, equal and ordered as the INDEX is, with the
  address, zone and name as views, because an `IPAddress` collapsed every zoned or named row onto one key.
- *The module keeps the session's shared assembly context*: its dependencies load beside every other module's, a
  conflict is refused at import naming the module that loaded the older copy (`ModuleDependencies`), and type
  literals (`[Fathom.Snmp.SnmpTarget]`) keep working. Isolation in a load context of its own is revisited if users
  meet conflicts.
- *Optional value defaults become overloads before the 1.0 freeze*, in one pass with the API baseline
  (PublicApiAnalyzers' PublicAPI.Shipped.txt per package), not piecemeal while the surface still moves (null sentinels
  stay); until then the CHANGELOG's breaking-changes section is the record.
- *AgentX is a package of its own* (2026-12-04, reversing the same day's "no AgentX"): Fathom composes what it serves in
  process, and still speaks RFC 2741 both ways — as the master snmpd's subagents register with, when Fathom replaces
  snmpd, and as a subagent of an snmpd that stays. `Fathom.Snmp.AgentX`, not Core, since an agent that composes in
  process should not carry a second protocol; its codec is internal, and it enters an agent through
  `ISnmpAgentExtension` beneath the agent's access control.
- *A receiver is a cmdlet*: `Receive-SnmpTrap` reads the context's receiver onto the pipeline (`-First`, `-Timeout`),
  where §4 said notifications had none and the traps step read a cursor by hand.

**Settled since:** the Flow finding that a wide read ends on the first target's failure, so five callers hand-roll the
fan-out -- a failure is an answer, in the stream, since 2026-12-01 (§5.9ai). The five were the root's `IdentifyAsync`,
`ExploreAsync`'s two loops (the held devices' chassis, the seeds' neighbours), `LinksAsync`, and the module's read of
several targets, each a loop over targets with a `catch` around one target's read. The first four now make the scope's
own reads: each GET or walk is sent once, across the targets at once, and its answers are grouped by the environment and
target the tree stamps on them, so one name in two environments is two devices. A second read asks only the targets that
answered the first. The module's loop stays, and says why at the site: its targets are the pipeline's, not a scope's, on
channels minted with the invocation's own words; `-Next` and `-MaxRepetitions` read with GETNEXT and GETBULK, which no
scope answers; `-ThrottleLimit` bounds it; and each device reports its own progress. Of the CLI's loops over a scope's
targets, `walk --page-size` now walks a scope of its own over the channels it mints. `get --next` stays a loop, since
GETNEXT is a channel's verb and not a scope's.

**A flake still open:** one macOS CI run of `48b452f` saw the documentation lab silent for fifteen seconds in
`Get-SnmpNeighbor`'s eighth example, while five nightly Repeat runs of the same commit on macOS passed; the Repeat
workflow is what will say whether it recurs.

Each finding marked open becomes green the way the rows in §7.2 did: by a change that deletes code or a type, never by
a suppression. A suppression is another hand-maintained list (general III.8).
