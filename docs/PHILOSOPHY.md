<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<a id="philosophy"></a>
# The Fathom Philosophy — five audits that keep the design honest

The maintainer's general C# design philosophy (a separate document, not in this repository) is the root
for all C# work (the general form of everything here), and [`PHILOSOPHY-APPLIED.md`](PHILOSOPHY-APPLIED.md) is its Fathom half. CONVENTIONS.md is the binding contract for *how* code is
written. **The prime goal of every audit below is elegant composition** — parts that compose through the shapes
.NET already provides, with nothing invented between them. This document is the review discipline for *whether the design is right* — five audits, each with a principle, a mechanical
test, and the fix pattern. Run them on every feature before it merges; run them on the whole
codebase when it drifts. Every one of these was learned by finding real violations; the examples
are ours.

---

## 1. The Collection Audit — everything is the collection it conceptually is

**Principle.** A type that conceptually *is* a set of things implements the native collection
interface for that shape, indexes by its natural key, and **narrowing preserves type and verbs**:
a subset of a scope is a scope, a window of a series is a series, a slice of an OID is an OID.
The whole ladder composes with LINQ because every rung is enumerable.

**The test.** For each public type ask: *what is this, conceptually?* If the answer contains
"a set of", "a list of", "a mapping from" — does it implement `IReadOnlyList/Collection/Dictionary`
or `IAsyncEnumerable`? Does `thing[naturalKey]` work? Does every narrowing operation return the
same type? Grep check: `public sealed (class|record) \w+\b(?!.*:.*IRead|.*IAsync|.*IEnumerable)` —
every hit must justify itself.

**Fix pattern.** Implement the interface by delegation (never inherit `List`/`Dictionary` — their
members aren't virtual and drag a mutation surface); add the natural-key indexer (throwing, with a
`TryGet` soft path); add `Slice` for range support where order matters.

**Ours:** `env` was not enumerable and had no `env["name"]` — the one tier that failed was the one
the user's criterion named. `Oid : IReadOnlyList<uint>`, `Pdu : IReadOnlyList<Varbind>`,
`FathomMonitor : IAsyncEnumerable<SnmpVariableSample>` are the standard.

---

## 2. The Native Audit — the language already wrote it

**Principle.** Investigate the language and framework first; hand-rolling is the last resort, and a
hand-roll that survives review must be a *minimal adapter* with the rejection of the built-in
**documented at the site** (why `PeriodicTimer`/`Channels`/`Polly`/`RateLimiting`/Rx did or did not
fit). Language mechanisms — records, delegates, pattern matching, ranges, collection expressions,
static abstracts, `await foreach` — are the first tool, not the fallback.

**The test.** For every loop, timer, cache, retry, pub/sub, or state machine: name the BCL/ecosystem
type that does this. If you can't, you haven't looked. If you rejected it, is the reason written
next to the code? Grep check: `new Thread|Task.Run.*while|Monitor.Enter|lock.*poll` and any
class whose doc comment contains "custom" or "simple" implementation of a known concept.

**Fix pattern.** Replace with the built-in, or keep the adapter and write the rejection comment.

**Ours:** rate-limiting a reaction is Rx's `.Throttle(window)`/`.Sample(window)` over the consumer's own bridge
from the monitor — the bespoke `SnmpActions.Throttle` was deleted once System.Reactive became the streaming
substrate, and stayed deleted when Rx left the library.
Async LINQ is the BCL's own `System.Linq.AsyncEnumerable`, in the box on .NET 10; the N-way merge it lacks is `System.Threading.Channels`. Fathom ships no operator of its own and carries neither Ix nor Rx.

---

## 3. The Census Audit — if every caller must say it, the API should know it

**Principle.** Ceremony is measured, not felt. Grep the call sites: an argument passed identically
at every site, a method called by 100% of callers immediately after another, a constructor line
repeated across files — each is the API demanding what it should default. Defaults carry the common
case (`JsonSerializerOptions.Default` pattern); the parameter stays for the uncommon one.

**The test.** For each public method: grep its call sites. Count identical-argument rates and
always-followed-by patterns. Anything ≥ ~80% identical is a finding; 100% is a defect.

**Fix pattern.** Ambient default (`SnmpMib.Default`), optional parameter (`SnmpMib? mib = null`),
fluent return (`Observe(plan)` returns the running monitor), or a collapsed overload for the dominant case
(`new FathomPollPlan(objects, interval)`, everything else defaulted).

**Ours:** 47 sites built the same provider, 44 passed it to `new SnmpVariableSet(...)`, 19/19 watchers
called `Start()` — one sweep removed all three.

---

## 4. The Vocabulary Audit — verbs mean what the BCL says they mean

**Principle.** RFC first, C# on top — and the C# layer's verb families carry semantics the BCL has
already promised: `As*` is a **lazy view** (`AsSpan`, `AsParallel`); `To*` **materializes now**
(`ToList`); **domain verbs start ongoing work** (`Serve`, `Observe`, `Start`); `TryX` never
throws; indexers throw with `TryGet` alongside. One Fathom-local idiom is sanctioned: `As<T>()` /
`As(converter)` on values and sets is the established *conversion* verb — internal consistency
governs there. Sugar lives on the natural receiver; a serializer facade may name the same operation
in serializer vocabulary — **both faces delegate to one implementation** (the dual-face rule), never
two implementations.

**The test.** Grep `public.*\bAs[A-Z]` — each must be lazy and cheap. Grep `public.*\bTo[A-Z]` —
each must materialize. Anything binding sockets, spawning tasks, or starting loops must carry a
domain verb. Check every new name against the nearest BCL/Rx/EF precedent — *actually look it up*.

**Ours:** `AsProxies()` bound sockets and pumped a stream — renamed `Serve`. `Oid` implemented
`IEquatable` without `==`/`!=` until a test refused to compile.

---

## 5. The Flow Audit — the thing IS the stream; no wrapper types; composition over abstraction

**Principle.** Rx subscribes to the subject itself; EF composes on `IQueryable`; `IAsyncEnumerable`'s
contract makes each enumeration a fresh consumption. So: no `OpenX()` ceremony — the source
implements the streaming interface; **operators are extension methods on the interface**, never
methods on a wrapper class; sinks accept the interface so every upstream policy composes for free.
And prefer **composition over new abstractions**: a proxy is variable set + host + feed, not a new server
interface — one abstraction per role (`ISnmpAgent` is *the* server; `ISnmpChannel` is *the* client;
`SnmpVariableSet` is *the* concrete object). New capability = new composition of existing roles, plus a
pluggable seam (the feed, the converter, the policy) — not a new hierarchy.

**The test.** For each wrapper class: could it be extensions on an interface? For each `OpenX`/
`CreateX` returning a stream-like: could the receiver implement the interface itself? For each new
interface: which existing role does it duplicate?

**Ours:** `OpenStream()`, `SnmpResultStream`, the bespoke rule engine (`When`/`OnTrap`/`Deltas`/
`Throttle`), the hand-rolled multicast, and then the Subject-backed `IConnectableObservable` with its
`Connect()` ceremony all deleted — the stream is `FathomMonitor : IAsyncEnumerable<SnmpVariableSample>`
(the language's async stream over per-reader bounded channels), and every "rule" *dissolved* into
ordinary async LINQ (`Where`/`Select`/`Take`/`GroupBy`) — a consumer that wants Rx brings its own bridge. `IMibSet`-as-transport was deleted long before for the same reason.

---

## The unifying model the audits circle: one function, three axes

Everything the SDK touches is a slice of a single function — **`value = f(target, oid, time)`** —
and the MIB (`SnmpMib`) is the schema of the `oid` axis. The `oid` axis is one infinite tree
(a MIB module is a *sparse decoration* of it: claims pinned to some nodes); the `target` axis is a flat
set of endpoints; the `time` axis is a stream. Every public type is a slice or projection of that
space, and it earns its surface by being honest about which axes it spans:

| Slice | Axes it spans | Narrowing verbs it therefore carries |
| --- | --- | --- |
| `MibSubtree` | oid (schema only) | `Subtree` |
| `SnmpVariableSet` | oid, at one (target, instant) | `Subtree` |
| `SnmpVariableSetCollection` | target × oid, at now | `this[target]` / `One` and `Subtree` |
| `SnmpVariableSampleBatch` | target × oid × time | `For` (target), `Subtree` (oid), `At`/`Latest`/`Diff` (time) |
| `IFathomScope` | target (live) | `Where` / `[name]` / `Scopes[name]` / `Targets` |

**Each axis keeps its own verb, because each axis has different geometry.** `Where` narrows a *set*
— any predicate yields a valid set, so LINQ's word applies and the scope's `Where` returns a scope
the way `IQueryable.Where` returns `IQueryable`. `Subtree` narrows the *tree* — the one predicate
with range semantics (a contiguous slice of preorder, since OID order **is** depth-first preorder)
and the only predicate the wire itself can evaluate (walks, VACM views, and subtree confinement are
all prefix-based; an agent can walk a subtree, it cannot `Where`). A `Where` that returned a subtree
would lie: an arbitrary filter's result has no single root and no contiguity. Time narrows with the
stream's own vocabulary — async LINQ, `At`, `Latest`, `Windows`. LINQ still works on every slice,
because every slice IS its collection (Audit 1); the axis verbs exist for what LINQ cannot say —
shape preservation, range semantics, wire pushdown.

The loop this closes: definitions describe the tree (`mib.Subtree`), the environment materializes
it (`env.SnapshotAsync()`), a `SnmpVariableSet` captures one target's slice, `Diff` compares along time,
and `Serve()` re-materializes a slice as an environment again (a proxy). No step needs a
translation layer because every step addresses the same space.

## The meta-rule: dogfood is the proof, deletion is a win

A wave is finished when the API has been **written several different ways** (one-liner, imperative,
declarative, LINQ-flow) against real agents and none of them needed ceremony — friction found while
dogfooding is a finding, not a style preference. Pre-production means violations are fixed by
**clean rewrite, never shims or `[Obsolete]` bridges**, and a redesign that deletes code (the sugar
that dissolved, the wrapper that vanished) is evidence the structure is right, not lost work.
