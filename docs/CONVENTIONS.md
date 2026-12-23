# Fathom conventions (for contributors)

> Sibling document: [PHILOSOPHY.md](PHILOSOPHY.md) — the five design audits (Collection, Native, Census, Vocabulary, Flow) that review whether a design is *right*; this file governs how code is *written*.

**Prime goal: elegant composition.**
These are the patterns every new part of the SDK must follow. They exist so the whole surface composes
the same way — through the C# type system and DI, not bespoke frameworks. If you are adding a feature,
match these; if a feature can't be expressed this way, raise it before inventing a new shape.

## 0a. Investigate the language and framework first — hand-rolling is the last resort

Before writing any mechanism, **find what .NET already provides** and use it. Most of what a feature needs
already exists in the BCL or a first-party package, and the built-in is better tested, more composable, and
already understood by every C# developer. Examples we should reach for by default:

- Streams → **`IAsyncEnumerable<T>`** (the language's async stream) queried with the BCL's own async LINQ
  (`System.Linq.AsyncEnumerable`, in the box on .NET 10), merged and buffered over
  **`System.Threading.Channels`**; a consumer that wants push brings its own Rx bridge — *not* a bespoke callback list, a hand-rolled multicast, a Subject hub or a dual-interface
  type. (We learned this three times: `OnChange`/`OnCollect` callbacks, then a hand-rolled `IObservable`
  multicast, then a Subject-backed `IConnectableObservable` watcher with a `Connect()` ceremony — all replaced
  by `FathomMonitor : IAsyncEnumerable<SnmpVariableSample>`, running from `Watch`, every reader on its own
  bounded channel. Reactions are ordinary `Where`/`Select`/`GroupBy`/`Take` — and a consumer that wants Rx's
  `DistinctUntilChanged`/`Throttle` bridges to it itself.)
- Intervals → **`PeriodicTimer`**; time → **`TimeProvider`**; background work → **`BackgroundService`**;
  producer/consumer → **`System.Threading.Channels`**; async streams → **`IAsyncEnumerable<T>`**;
  read-mostly maps → **`FrozenDictionary`**; keyed services → **keyed DI**.

Only hand-roll when you have **investigated and documented** that no built-in fits — and then keep it a
*minimal adapter over the built-in interface*, not a private framework. (The one adapter in the stream plane
is `FathomMonitor`'s merge: each reader holds one bounded `Channel<T>` and every poll beneath writes into it,
because a `ChannelReader` distributes items, so a second reader needs its own channel. Fathom carries neither
`System.Reactive` nor `System.Interactive.Async` (dropped 2026-09-07 when the TFM moved to net10 and the
BCL's async LINQ arrived in the box). Take a first-party dependency when it replaces bespoke code wholesale;
drop it when the BCL catches up.)

**Worked example — the fan-out, and what "investigated and documented" has to mean**
(the collection-type rule in §3a is the other worked example).
Asked *"where does this problem come from — shouldn't the BCL order this?"*, the answer was not an opinion.
Five candidates were surveyed, four of them **built to one interface and measured on one harness**:

| Candidate | Why it did not win |
| --- | --- |
| `System.Threading.Channels` alone | a `ChannelReader<T>` reads each item **out of** the channel — one reader per item, so broadcast needs a channel per reader |
| Dataflow `BroadcastBlock<T>` + bounded targets | read the `dotnet/runtime` source, not the summary: a postponing target is *"No action required"*, and `ConsumeMessage` admits only `_nextMessageId`, so a bounded target's message is overwritten. **4,993 of 5,000 items lost**, uncounted; unbounded targets are lossless and unbounded, at 53.7–2,646 bytes/item |
| Ix `Memoize`/`Publish`/`Share` | **they do not exist for `IAsyncEnumerable<T>`** (verified in the shipped `System.Interactive.Async` 7.0.1 ref assembly and across every tag) — and `Publish` has no replay, `Share` distributes, `Memoize` is unbounded or fixed-reader-count |
| Rx `ReplaySubject<T>(bufferSize)` | **is** the canonical implementation of these semantics — and is built exactly as ours is (one gate, one bounded `Queue<T>`, one copy-on-write list). But `IObserver<T>.OnNext` returns `void`, so it cannot back-pressure: **4,995 of 5,000 lost** |
| a single ordered control+data path | correct once fixed, and adds a definite point in the stream for control operations — but **102 lines against 68, and 2× slower** |

Three rules fall out of that, and they are the point of §0a:

1. **Read the implementation, not the summary.** Every candidate here was refuted or confirmed by its source,
   and in two cases the documentation pointed the other way (`BroadcastBlock`'s *"ensures that the current
   element is broadcast to any linked targets"* means *offered to*, not *received by*).
2. **Name the guarantees and say which primitive owns each.** `Channel<T>` owns order, back-pressure, the drop
   modes and the drop count; the ~35 lines we own are broadcast, the catch-up window, the atomic join and the
   merge's completion — because nothing in .NET carries those for a pull stream.
3. **Lock the deciding properties with tests, not prose.** The design has since moved: a monitor's reader
   holds up to 1,048,576 samples (`WithBuffer` says otherwise) and drops the oldest, so a slow reader never paces the poll, and lossless pacing is
   left to a receiver's declared `FathomStreamPolicy`. The properties that decide it now are
   pinned by `It_polls_with_no_reader_attached`, `Current_is_maintained_by_the_poll_not_by_a_reader`,
   `Disposing_the_monitor_completes_its_readers` and `A_policy_that_reports_itself_lossless_does_not_drop`,
   so a rewrite that loses one fails the suite instead of a review.

And the boundary the same study drew, which is the general form of "hand-rolling is the last resort" for this
SDK: **Fathom fans in, and broadcasts only what a consumer cannot re-acquire — one poll cycle, one merge, one
socket. Everything above the stream is the consumer's.** TPL Dataflow keeps its place on the other side of that
line: a consumer's own mesh over the stream, where composing a mesh is the point (Fathom ships no Dataflow
package) — never request/reply, where a bounded block deadlocked, and never broadcast.

**No Fathom assembly carries a Dataflow dependency, and the last one leaving is worth recording as a worked
example of this rule.** `UdpSnmpListener`'s inbound plane was a bounded `ActionBlock` and was cited here as
Dataflow's legitimate home. It is now a bounded `Channel<T>` with N reader tasks, because that is what §0a
actually points at: `System.Threading.Channels` IS the BCL's producer/consumer, in the box. The block was not
wrong — it was a package doing what the platform already does, and the swap is a strict gain twice over. One
fewer dependency in the core, and `FullMode = BoundedChannelFullMode.Wait` *names* the backpressure that
`BoundedCapacity` only implied: a flood makes the receive loop wait and the OS drop at the socket, which is
what UDP is for. **The rule this illustrates: "a built-in fits" is worth re-asking when the code changes, not
only when it is first written.**

### 0a-bis. Prefer the *language's own semantics* as the mechanism, not just BCL types

The base language provides more enforcement machinery than we will ever need to hand-roll. Before adding a
"manager", "runner", or "rule engine", ask whether a **language construct already is that mechanism**:

- **Accessors as policy points** — a rule that must hold on every read/write belongs in the property/indexer
  itself (a masked view's indexer applies the mask; a typed set's indexer applies SMI validation), so the rule
  *cannot be bypassed*. Boundary (FDG): accessors enforce **cheap invariants** — validation, masking,
  projection — never I/O or syscalls. A getter that reads files or the kernel is a method (`Get…()`), not a
  property; that misuse is how a load-bearing contract hides in a getter.
- **Conversions as adapters** — implicit conversion for lossless value-likes (`MibNode → SnmpObjectReference`), never
  for collections or lossy shifts.
- **Iterators as pipelines** — `yield`/`await foreach` compose lazy stages; don't build a pipeline framework.
- **Pattern matching as dispatch** — switch expressions over tag/type replace if-chains and visitor plumbing.
- **Operators & generic math** — `IComparisonOperators<,,>`/`IEqualityOperators<,,>` and `record` equality
  replace hand-written operator boilerplate.
- **`with`/records for evolution, `CollectionBuilder` for literals, LINQ's query pattern for queryability.**

Make the policy *be* the type's access semantics — the compiler then enforces what a runtime check merely
requests.

## 0. Design around the protocol, express it in the most native C# possible

The **first** question for any feature is *how does the SNMP protocol actually work, and what is its most
effective use?* — batch objects into one GET PDU, GETBULK for tables with `tooBig` back-off, retransmit by
request-id, one shared UDP substrate, poll only what's due. The API is then the **most ergonomic C#
expression of that** — the best native language constructs (interfaces + decorators, `IAsyncEnumerable`,
`IReadOnlyDictionary`, `PeriodicTimer`/`TimeProvider`/`BackgroundService`, DI), never an abstraction that
fights the wire. Efficiency on the transport and ergonomics for the caller are the same goal, not a trade-off.

## Handlers vs. events — what sits where

- **Handlers live on the channel and bubble up from the base**, exactly like HTTP: the transport is the
  primary handler at the bottom (does the I/O), and each exchange passes *down* through the handler chain and
  the response bubbles *back up* — so a handler sees the call **out and in**. Handlers are therefore a
  **channel** concern; provide them on the channel (decorators today; a full out/in pipeline is the same seam).
- **Events come after, above the channel.** The monitor (`node.Watch(plan)` → `FathomMonitor`, and the
  configuration's `Variables:` as the `FathomDataPlane`, its `Watches:` named views of it) sits on top and turns the results the handlers let
  through into a **stream of samples** that merges up the tree; a consumer reads it with `await foreach` and
  the BCL's async LINQ (`Where`/`GroupBy`) and `Windows`, bridging to Rx itself if it wants push. An event can't
  precede an exchange — the handler chain runs first, the sample is derived from its outcome.
- **The adaptive loop:** because a handler sits in the data path, it can react to what flows through by
  registering a new subscription, poll-group, or policy — feeding back from the base up into the `Variables:`
  config. That is the mesh adapting to what it observes (see the architecture diagram).

## 1. Compose with decorators over interfaces — not pipeline frameworks

A cross-cutting behavior on a client is a **decorator** over the interface, exposed as a **fluent extension**
— and for behaviors that must see every operation uniformly (out **and** in), a decorator over
`ISnmpExchange` beneath the channels is the same seam with one `ExchangeAsync` instead of five typed methods.
Use a channel decorator when the behavior is about one verb or shapes the typed surface (`AsReadOnly`,
`WithinSubtree`); use an exchange decorator when it treats all operations as one message flow
(`ResilientSnmpExchange`: retransmit, circuit breaker, deadline). Channel decorators registered with
`AddSnmpChannelDecorator` compose **first-registered-outermost** — the real
`HttpMessageHandlerBuilder.CreateHandlerPipeline` order — so registration reads top-down along the request's
path.

```csharp
public sealed class ReadOnlySnmpChannel(ISnmpChannel inner) : SnmpChannelDecorator(inner)
{
    public override IAsyncEnumerable<SnmpVariableSample> SetAsync(…) => throw new SnmpRefusedException(…);   // SET throws
}
public static ISnmpChannel AsReadOnly(this ISnmpChannel c) => new ReadOnlySnmpChannel(c);

// caller: channel.AsReadOnly().WithinSubtree("1.3.6.1.2.1")
```

**Every level has every verb, and a level's verb reaches everything beneath it** (the maintainer, 2026-12-22: *"it should
almost be fractal because the channel, targets, scopes, environments should have the same methods"*; *"the set should target
what's beneath it"*). A channel, a module client, a branch, a target, a scope and an environment are all `ISnmpQueryable`
and `ISnmpWritable`: one `GetAsync(mibObject)`, one `SetAsync(mibObject, value)`, the same guards. One device answers a
value; several answer one per device, by name. A new verb or guard ships at every level or not at all, and
`EveryLevelTests` calls it from each. A read of many leaves out a device that failed; a write of many throws
`FathomSetException`, because a device left out of a write's answer would read as one that was written.

A channel decorator derives from **`SnmpChannelDecorator`** — `DelegatingHandler`'s shape for this
interface — which holds and guards the inner channel, forwards `Target`, and forwards every verb, so a
decorator declares only the behaviour it changes. `ISnmpChannel` stays an **interface**: the base sits
beside it the way `BackgroundService` sits beside `IHostedService`, and `SnmpChannel`, `V3SnmpChannel` and
`SnmpTwin` implement it with no inner channel to forward to. New constraints/behaviors (rate-limit,
failover, tap, cache) are new decorators + one extension method. See `SnmpChannelDecorators.cs`.

The **agent** side follows the same rule: cross-cutting server behavior is an `ISnmpAgent` decorator, not a
new framework. View-based access control (RFC 3415) is `VacmAgent`, configured fluently with `Vacm` and
applied through DI with `AddSnmpAgent(...).AddVacm(...)` (the `IHttpClientBuilder` pattern — decorators attach to *this* agent's `ISnmpAgentBuilder`, never to whatever registration happens to be last) — it confines reads to the view and refuses out-of-view writes around any
inner agent (`Vacm.cs`). A new server concern (rate-limit, audit tap, USM identity mapping) is likewise a new
`ISnmpAgent` decorator + one `Add{Feature}`/`Require*` extension on `ISnmpAgentBuilder`.

### One object-reference currency for every builder: `SnmpObjectReference`

Every builder that names "which objects/subtrees does this apply to" — `FathomPollPlan`, `Vacm.AddView`/`Exclude`,
`WithinSubtree`, and any future one — takes the **same currency type**, `SnmpObjectReference` (a plan's
`Objects` list, `params SnmpObjectReference[]` elsewhere). This is
the BCL's convertible-value-type pattern (`StringValues`, `EventId`, `PathString`): `SnmpObjectReference` converts
**implicitly** from `Oid` and `string`, and — from the MIB layer — from a `MibNode` (operator defined *on*
`MibNode`, the type that owns the shape) and from a MIB selection via `ToRefs()` (arrays aren't covariant,
so `MibNode[]` needs the bridge). Do **not** add per-shape overloads (`Poll(string[])`, `Poll(MibNode[])`, …); add
an implicit conversion to `SnmpObjectReference` instead, in the assembly that owns the shape.

A name isn't self-resolving — it needs the MIB — so, exactly as `Oid : IParsable<Oid>` parses against an
`IFormatProvider`, an `SnmpObjectReference` resolves against a caller-supplied resolver: `SnmpObjectReference.Resolve(Func<string,Oid>)`.
Each builder passes the resolver that carries **its** intent, so one reference resolves differently by context:
a plan's objects resolve against the MIB of the branch that polls them (`SnmpMib.Resolve`), a view uses a
subtree resolver (`system` → the `1.3.6.1.2.1.1` subtree). A literal `Oid` is always used as-is. The MIB layer
wires the resolver in (the variable branch, for a plan; for views, `AddVacm` on an agent's builder resolves through the container's MIB,
and a standalone `Vacm` takes `ResolveSubtreesWith(...)`); the base default parses dotted OIDs. Result:

```csharp
await using FathomMonitor monitor = env.Watch(new FathomPollPlan(
    ["sysUpTime.0", mib["ifInOctets"], .. mib.Where(n => n.Name.StartsWith("if")).ToRefs()], TimeSpan.FromSeconds(30)));
services.AddSnmpAgent("sim", _ => agent).AddVacm(v => v.AddView("ops", mib.Where(n => n.Name.StartsWith("system")).ToRefs()));
```

### Selection is LINQ; strategy is a policy type

When configuration answers **"which items does this apply to?"**, express it as **LINQ** — a lambda, an
`Expression<Func<T,bool>>`, or a Dynamic LINQ string. When it answers **"what does the engine do?"**, express it
as a **closed policy type** the engine can implement. Getting this backwards is the repo's most repeated
mistake: it produced the deleted rule-engine, and then a `KeepFor(TimeSpan)` retention knob that had to be
rewritten as a predicate. (The predicate is gone again: the store's retention today is
`FathomStoreOptions.Retention`, a `TimeSpan`, which is exactly the gap described next.)

The tell is whether a caller could ever want a selection the enum didn't anticipate. Retention is a selection
("keep linkDown for a day and everything else for thirty" is unsayable as a `TimeSpan`), so it is a predicate.
A view is a selection, so alongside subtrees it takes `AddView(name, oid => …)` and — from the MIB layer —
a selection's `ToRefs()` (`AddView(name, mib.Where(node => node.Access == SmiAccess.ReadWrite).ToRefs())`). Buffering is *not* a selection: "drop the
oldest" is a strategy `Channel<T>` implements, so `FathomStreamPolicy` stays a closed record.

Which of the three LINQ tiers depends on what the library does with the rule, and nothing else:

| The library… | Shape | Example |
| --- | --- | --- |
| runs it in-process | `Func<T,bool>` | `AddView(name, oid => …)` |
| inspects or translates it (SQL, a wire query) | `Expression<Func<T,bool>>` | `FathomSampleStore.ReadAsync(r => …)` → `WHERE`; `FathomQuery.Where(s => …)` prunes the walk |
| receives it at runtime, from config or an operator | Dynamic LINQ `string` | `FathomWatchOptions.Where("…")`, `FathomQuery.Where("…")` |

Parse a Dynamic LINQ string **at composition**, so a typo fails where it was written rather than inside the
first request that needed it — the `ValidateOnStart` discipline. And do not add a `string` overload where
`string` already means something else in that verb family (a view's `string` is a subtree, so views have no
Dynamic LINQ form).

## 2. Everything is DI-composable, and named by the standard conventions

- Registration is `Add{Feature}(...)` extension methods on `IServiceCollection` (`AddFathom`,
  `AddSnmpAgent`, `AddSnmpNotificationSender`, `AddSnmpChannelDecorator`, `AddFathomSink<TSink>`, `AddFathomSecretStore`, `AddSnmpMib`,
  `AddFathomStore`, `AddFathomAnalysis`), living in the **library's own root
  namespace** (`Fathom`) — MS Learn's library-author guidance explicitly says **do not**
  use the `Microsoft.Extensions.DependencyInjection` namespace for non-Microsoft packages (this rule
  previously said the opposite; corrected 2026-08-21). Consumers already import the root namespace for the
  library's types, so the extensions are discoverable with no extra `using`.
- Composition is expressed with a **`Func<T,T>` configure delegate**: per-registration shaping on
  `AddSnmpTarget(name, address).AddDecorator(c => c.AsReadOnly().WithinSubtree(...))` (the `ConfigureHttpClient` analog),
  and environment-wide defaults on `AddSnmpChannelDecorator(...)` (the `ConfigureHttpClientDefaults` +
  `AddHttpMessageHandler` analog).
- Resolve dependencies **at composition**, never `GetService` per operation.
- **Top-down config has two halves, and both apply to every target the environment composes**: the *handler*
  half (`AddSnmpChannelDecorator` — what wraps the channel) and the *policy* half (the configuration's
  `Policies:`, `FathomPolicyOptions` — what shapes the target). They must cover the same ground, or "declared once" is false for whichever path skips
  one; a policy is therefore required to be **idempotent**, since a target can meet the rules more than once
  (`HttpClientFactoryOptions.HttpClientActions` carries the same requirement).
- The **factory** is the minting seam (`ISnmpChannelFactory`, `ISnmpNotificationSenderFactory`, `ISnmpAgentHostFactory`,
  `ISnmpNotificationReceiverFactory`) — the `IHttpClientFactory` shape, SNMP-native (no HTTP vocabulary):
  one `Create(string name)` verb, reading registration state written by an `Add*` extension. Every
  multi-instance surface is named this way — several agents, several trap ports, several client profiles, in
  **one** container. Keyed DI is the veneer, not the mechanism: `HttpClientKeyedLifetime.CreateKeyedClient`
  just calls `factory.CreateClient(name)`, and ours resolve the same instance either way.
- **The container is disposed asynchronously, and ownership follows what is handed over** (added 2026-11-29).
  A container holding the graph is disposed with `await using`: the framework's own `ServiceEndpointResolver`,
  which `AddFathom` composes, implements `IAsyncDisposable` alone, so `ServiceProvider.Dispose` refuses the graph
  whatever Fathom's own types implement (`HostingTests` pins that fact; a host and `FathomContext` already
  dispose asynchronously). A type still says what its release is: a synchronous release is `IDisposable`
  (`FathomDiscovery`, `SnmpMibSource`), an awaited one `IAsyncDisposable`. Whoever is handed a disposable owns it —
  a decorator its inner channel (`DelegatingHandler`'s rule), a target node its channel — and the BCL's
  `leaveOpen` is the one way out: a node the composition builds leaves its channel to the root, which closes it
  when reconciliation drops the node and when the root goes, so a container scope that resolved the node by
  name, and disposes what it resolved, cannot close a wire the tree still polls over (`TargetNodeTests`).
- Handlers are **DI types/decorators** registered by the builder and resolved per item
  (channel decorators via `AddDecorator(...)` on `ISnmpTargetBuilder` or `AddSnmpChannelDecorator(...)`, agent
  middleware via `AddDecorator(...)` on `ISnmpAgentBuilder`) — the net-snmp helper-chain idea, in C#.
- **The MIB is an ambient DI service — resolve object names through it, never hand a builder a MIB.**
  `SnmpMib` is registered once (`AddSnmpMib`, and by `AddFathom`, which `AddSnmpAgent` calls). Every
  builder/service that names objects resolves through it — a plan's `"sysName"` resolves against the polling
  branch's MIB, VACM binds `AddView("ops", "system")` through the container's MIB, all with **no** `WithMib(mib)`.
  Corollary: keep references **unresolved until run** (an `FathomPollPlan` holds `SnmpObjectReference`s until a
  branch polls it) so names bind to the registered MIB at execution, not at configuration when no MIB is in
  scope yet. `WithMib(mib)` remains as an explicit per-channel override for non-DI use.
- **Credential/identity sources are pluggable stores behind an interface, defined fluently and swapped through
  DI** — never hard-code where secrets come from. The agent's SNMPv3/USM users are an `IUsmUserStore`: defined
  inline and fluently (`UsmUsers.Inline(u => u.AddUser("admin", x => x.WithAuth(...).WithPriv(...)))`),
  or sourced from a kernel keyring / systemd credential / directory as alternative `IUsmUserStore`
  implementations (a caching/refreshing store is a decorator over it). USM stays a provisioned pre-shared-key
  model; OS-account/PAM *login* auth belongs to a transport security model (SSHTM/TLSTM), not USM.

## 2a. Configuration is derived from the components, never maintained beside them

**The rule.** A configurable component declares its options through **one shape** — an options type carrying
`[OptionsSection("watches", …)]` — and everything else is generated from, or checked against, that. There is no list of sections,
no list of keys, and no list of exemptions anywhere in the repository, because every one of those lists is a
thing a contributor has to remember, and a thing a contributor has to remember eventually rots.

**What a component author writes.** One type, one attribute (a hypothetical section — there is no archive):

```csharp
/// <summary>Where samples are written when the process restarts.</summary>
[OptionsSection("archive", FathomOptionsCardinality.Many, Order = 120)]
public sealed class SnmpArchiveOptions
{
    /// <summary>The archive's name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Where it writes.</summary>
    public string Path { get; set; } = string.Empty;
}
```

From it, `FathomConfigurationSection.Archive` is generated (with its key and order in
`FathomConfigurationSections`), and the build fails with `FA1002` until `FathomConfiguration` has an `Archive`
property — so `archive:` is a key a file can say and a verb can write.

**Three things follow; the first and third are build errors rather than tests.**

1. **A section that exists has a key.** The root's section properties are written by hand — the configuration
   binding generator cannot see another generator's output — and `FA1002` refuses the build when an
   `[OptionsSection]` type has no property, so declaring an options type still forces its key. There is no
   property to forget.
2. **A section that exists is composed.** The composition root (`FathomEnvironmentComposition.cs`) walks
   `FathomConfigurationSections.InOrder` and switches over the generated `FathomConfigurationSection` with no
   default, one named arm per section — including "nothing here" as a named method. It is a switch
   *statement*, which `CS8509` does not check: `Identify`, `Sinks` and `Api` have no arm today, so for now
   this one is a review item.
3. **A composition verb writes the graph** (`FA1001`). A public static `Add*`/`With*`/`Require*` extension on
   `IServiceCollection` or an `ISnmp*Builder` must write `FathomConfiguration`, directly or through
   something in the same assembly that does. A verb whose every argument is code is exempt **by its
   signature** — it takes no arguments, it is generic, or it takes a delegate — and never by being named in
   a list. If a verb legitimately takes code that must still be recorded (a prepared Polly pipeline), the
   graph carries it in an `internal` slot, the way a policy delegate already is.

**The public/internal rule that makes it work.** A member the *file* can carry is public; a payload only
*code* can hand over — a built `SnmpTarget`, a policy delegate, a pipeline — is internal. So the public
leaves of the graph are exactly the configuration keys.

**Corollary: do not add a key by hand.** Adding a section property to `FathomConfiguration` with no
`[OptionsSection]` type behind it, or restating a section's key as a string anywhere, is the drift this rule
exists to delete. The sanctioned exceptions are the root's process-wide settings `exchange:` and `logging:`
(`SnmpExchangeOptions`, `FathomLoggingOptions`), which carry no attribute and are already keys by virtue of
being on the root.

## 2b. One configuration, every assembly — the server included (2026-11-30)

**The rule.** Every Fathom assembly that is configured reads the one `Fathom` section of the host's `IConfiguration`:
the SDK and its tiers (Store, Analysis, AspNetCore), the CLI, the PowerShell module, and the server. So the same
keys work from every source `Microsoft.Extensions.Configuration` layers — a YAML or JSON file, INI, environment variables
(`Fathom__Environments__lab__Timeout`), the command line, key-per-file secrets, a dictionary, code — and one
`fathom.yaml` can configure a whole node, SDK and server, in one file.

- **Precedence is the framework's.** The last source to hold a key wins that key; a later source with fewer list items
  removes none. Fathom adds exactly one axis of its own: the tree's cascade, the nearest level that speaks a word
  winning it (environment → scope → target row), with policies over both. A face never invents a third.
- **A setting is a key; only code is code.** An assembly's settings are a section of the one graph (§2a), never a
  section of its own beside `Fathom`, a constructor-only options type, or a file it opens itself. What only code can
  hand over — an EF Core provider, a delegate, a decorator — stays code; a value — a batch size, a retention, an
  address, the name of a connection string — is a key.
- **A library Fathom hosts keeps its own keys.** `Orleans:`, `ConnectionStrings:`, `Logging:` are those libraries'
  conventions and stay where the library reads them; Fathom names them (`ConnectionName: fathom`) and never copies them.
- **One way to read a file, a host's.** `FathomConfigurationFile` (`Fathom.Snmp.Configuration`) is the stack every face reads
  a configuration file with, and `AddFathomConfiguration` adds it to any builder: the file in any format, its environment's overlay (`fathom.Production.yaml`), the environment's `Fathom__…` variables, and the credentials directory `CREDENTIALS_DIRECTORY` names — the generic host's order, farthest to closest, each by the framework's own provider, and
  every file followed (reload on). `fathom --config`, `Set-FathomContext -Path` and `New-FathomContext -Path`
  read through it; a host has its own builder and adds it there. A face never composes sources of its own.
- **Every format is a provider; YAML is JSON-compliant; XML is not supported.** JSON, INI, environment variables, the
  command line and key-per-file are .NET's own providers. YAML, which .NET has no reader for, is `Fathom.Snmp.Configuration`: the
  framework's file and stream seams over YamlDotNet, the parser Microsoft's own YAML-reading packages use, resolving
  plain scalars by the YAML 1.2 core schema so any JSON document read as YAML gives the map the JSON provider gives
  (`YamlConfigurationTests` holds the two to it). Every face reads YAML through it. XML is refused by design: its
  reader turns the attribute that marks a one-item list into a `Name` key the strict binder rejects, and it brings
  `System.Security.Cryptography.Xml`.

**A part beyond the core claims its section — the way .NET configures a library it hosts.** Its options type says which
section it is, `[FathomSection("Store")]`, as the core's say theirs with `[OptionsSection]` (§2a), and the part claims it
where it is added: `services.AddFathomSection<FathomStoreOptions>((section, options) => section.Bind(options, …))`. The
options pattern does the rest — bound from the same `Fathom` section the core binds (a host's, a context's, a file's),
followed as it reloads, validated with `ValidateOnStart` — and the core binds every section but the claimed ones, so
strictness holds on both sides. The owner binds its own type in the delegate because binding is generated at the call
that names the type. A section no part of the process claims is refused naming it, as a typo is. `SectionClaimTests` and
the store's `StoreSectionTests` hold it.

## 3. Use idiomatic .NET primitives — undo anything hand-rolled

| Need | Use | Not |
| --- | --- | --- |
| Interval / timer | `PeriodicTimer` (with `TimeProvider`) | a `while + Task.Delay` loop |
| Long-running work | `BackgroundService` / `IHostedService` | a bare `Task.Run` loop |
| Injectable clock | `TimeProvider` | `DateTime.UtcNow` / `Stopwatch` inline |
| Producer/consumer | `System.Threading.Channels` | a hand-rolled queue + signal |
| Streaming results | `IAsyncEnumerable<T>` + the BCL's async LINQ (`System.Linq.AsyncEnumerable`); merge = `Channel<T>` | callbacks / event floods / a bespoke operator set / Ix or Rx in the library |
| Read-mostly data | copy-on-write **frozen** snapshot (`FrozenDictionary`) | a lock on every read |

`FathomMonitor` (`IAsyncEnumerable<SnmpVariableSample>` over per-reader bounded channels, fed by
`FathomPoll` = `PeriodicTimer` + `TimeProvider`) and `SnmpMib` (an immutable value over a `FrozenDictionary`) are
the reference implementations.

**Argument guards: the form follows the position, and both forms are correct.** A guard in *statement*
position is `ArgumentNullException.ThrowIfNull(x)` / `ArgumentOutOfRangeException.ThrowIf*` — 395 and 14
sites, and the default. A guard in *expression* position is `_x = x ?? throw new ArgumentNullException(nameof(x))`
— 68 sites, and it is not laziness: `ThrowIfNull` returns `void`, so an expression-bodied field assignment
cannot use it without becoming two statements and losing the assignment's own shape. The split is real;
what was missing was anyone writing it down, so a reviewer kept re-finding it (`FathomStoreSink.cs` uses both
forms on adjacent lines, which is what makes it look accidental). Never "fix" one into the other.

## 3a. Invariants fall out of the collection type, never from a hand-rolled check

**If an invariant can be a property of the type you store things in, it must be.** A `HashSet` + `throw`, a
`seen` list, a `Contains` guard before an `Add` — each is a rule stated in a place a reader has to find, and
one a future edit can forget. The same rule expressed as a *type* cannot be forgotten, cannot be bypassed,
and needs no test of its own.

Three shapes cover almost everything:

| The invariant | The collection | Why it holds |
| --- | --- | --- |
| "the same thing declared twice is one thing" | a **set** of records where identity IS the value | `Distinct()` collapses them, and the equality is the definition of "the same thing" |
| "a name means exactly one thing" | a **dictionary** keyed by that name | the BCL refuses the duplicate where the key is added, and a second write under one key is *continuation*, not a duplicate |
| "the value must be one of a fixed set" | an **enumeration constant** | a value outside the set does not compile |

The third is the sharpest, and the shell is where it shows: `[Cmdlet(VerbsCommon.Get, "SnmpValue")]` names
the verb through `VerbsCommon`, so an unapproved PowerShell verb is a **compile error** — no analyzer, no
review checklist, no runtime warning at import time. A string literal there would have moved the whole rule
into someone's memory.

The worked examples in this repo are the configuration graph (CONVENTIONS' own dogfood):

- **A target is its conversation.** Each settled row is added to a `HashSet` of `SnmpIdentity` records
  (address space, endpoint, version, credential, name), so the same target declared on two rows, or in code
  and in a file, is one target and one channel, idempotently, with no check to write and nothing to fail.
  Two rows sharing a `Name` but differing in endpoint or credential are two different targets, and
  `env["core-1"]` answers with the first of them, because a name there is a *label*.
- **A name that is a key is a dictionary.** `security: users:` builds with `ToDictionary`, so a
  duplicate throws where the key is added (the wrap only puts the section in front of the BCL's message).
  `agents:`, `channels:` and `watches:` go further and *are* dictionaries in the file, so declaring one name twice
  continues configuring that row — the `AddHttpClient` rule — and a duplicate is not a thing that can be
  written.
- **Rows that fold stay a list.** An environment's `targets:` rows naming one target *are* one target (the
  set above), so `targets:` is a list in the file because its rows combine rather than collide. "Dictionary"
  is the answer when the name addresses one row, not whenever a row happens to have a name.

The corollary is where to look when this is violated: a `throw new InvalidOperationException("… is already
registered")` is only correct when it reports a genuine **conflict** (one name pointed at two different
things, which `AddSnmpAgent` refuses by design). If it is reporting a *duplicate*, the
collection is wrong.

## 4. The two providers

- The **DI `ServiceProvider`** holds *behavioral* parts (codec, transport, factories, handlers, agents).
- The **MIB** (`SnmpMib`) holds *data* parts (every `MibNode`/OID) — one DI service that **is** the provider
  of OID parts. Do **not** register individual OIDs in DI. Import at the **module** grain
  (`AddMibDirectory`, `AddMibModule`, a `[MibModule]` type).
- There is no separate "translate cache" — name↔OID resolution *is* the `SnmpMib`. A per-device
  **value** cache (samples) is a different, dynamic thing (a channel decorator), never the provider.

## 5. Request/reply vs streaming (the load-bearing rule)

- **Request/reply** (`GET`/`GETNEXT`/`GETBULK`/`SET`) is a direct `await`, one PDU per device at the leaf; a level above fans it out. Retransmit,
  per-attempt timeout and v3 engine discovery are **substrate/terminal** concerns, never middleware.
  Never route a reply as a message through a bounded Dataflow block — it deadlocks. The transport is a
  correlation circuit (TCS keyed by request-id).
- **A stream** (traps, walks, polling) is an `IAsyncEnumerable<T>`; a query over it is the BCL's async LINQ;
  push is the consumer's own bridge. `node.Watch(plan)` is a running `FathomMonitor`, the configuration's
  `Variables:` are the `FathomDataPlane` (its `Watches:` views of it), and the notification receiver (`ISnmpNotificationReceiver`) *is* an
  `IAsyncEnumerable<SnmpNotification>` — there is no ambient `Samples` stream. Every reader has its own bounded
  `System.Threading.Channels` channel: a monitor's reader holds up to 1,048,576 samples, `DropOldest`; a receiver's is
  shaped by a declared `FathomStreamPolicy` (`Wait`, `DropOldest`, `DropNewest`, and it reports what it
  discarded as `DroppedCount`). Bridge a stream into a hand-built graph with `await foreach`, or drain it into
  a sink with `FathomSinks.WriteAsync`.
- **A failure in a stream is data.** A read across targets and a poll's tick answer a target that could not be read
  with one `SnmpVariableSample` per object asked, whose `Failure` says why, and go on with the rest.
  A reader that wants values filters with `Failure is null` -- a text predicate that reads
  the value already does -- and a request to one target is request/reply, and throws.

## 6. Naming

**Governing rule: honor the RFC name for anything the RFCs name, then apply C# conventions on top.**
A protocol concept keeps its spec term (`Varbind`, `Pdu`, `GetNextRequest`, `Community`, `Usm`, `Vacm`,
`Counter32`, `TimeTicks`) — never a re-invented synonym — and that term is then PascalCased, `I`-prefixed,
`Async`-suffixed, and qualified the way any C# identifier is. RFC first, C# on top; the two never conflict.

- **Where the RFCs name nothing, the Microsoft word wins — and it is looked up, not recalled**
  (added 2026-09-10). The governing rule above says what to call a protocol concept; this says what to call
  everything else. If .NET, a Microsoft NuGet package, or Microsoft's own documentation already has a term
  for the thing, use that term, and reach for an invented one only when the RFC's is genuinely better.
  Searching Microsoft Learn is part of naming, exactly as it is part of choosing an API.
  *Evidence:* `SnmpNetworkEndpoints.Hosts` called the ends of a swept range `from`/`to`. There is no BCL type
  that enumerates a network — `System.Net.IPNetwork` is membership-only (`Contains`), and Microsoft's own
  answer to the same problem is a hand-rolled Learn sample — but Microsoft *does* name the parts, in Bicep's
  `parseCidr`: `firstUsable`, `lastUsable`, `broadcast`. Those are now the names, and the /31 and /32 case
  reads as the exception to *usable* that RFC 3021 makes it, rather than as an unexplained adjustment to a
  `to`.
- **`Snmp` names what SNMP defines; `Fathom` names the rest** (added 2026-11-29). The prefix that qualifies a type
  says whose concept it is. A thing that exists because SNMP defines it — a target (RFC 3413), a value, a varbind, a
  table, a trap or inform, an agent, a channel to one, USM and VACM, the MIB — is `Snmp*`. A concept that is Fathom's
  own and would mean the same over any protocol — the composite tree, the data plane, monitors and polls as a
  schedule, policies, sinks, rules, problems, alerts, compute, the cluster, the configuration and its context — is
  `Fathom*`, as `FathomContext` and `FathomConfiguration` already are. Still qualified either way (never a bare
  `Aggregate` or `Node`), and the RFC or Microsoft word inside the qualifier as the two rules above say. A Fathom
  concept is never called a *notification*: in SNMP that word is a trap or an inform (RFC 3416). The SDK's
  own product types were renamed to it on 2026-11-29.
- SNMP vocabulary, never HTTP: *agent*/*manager*, *varbind*, *PDU*, *community*/*USM*, *context*, *VACM*.
- **A specific SNMP endpoint is a *target*, never a *device* — in the API.** Use `SnmpTarget`,
  `IFathomTargetNode`, `.Target(...)`: no "device" in an identifier, a namespace, or the XML doc comment on an
  API member, because it is a networking-vendor word whose meaning we do not own.
  **Narrative documentation is exempt, deliberately** (amended 2026-08-24). The rule previously said "the API
  or docs", and writing the DocFX site made the cost of that clear: an SNMP administrator says *device*, and
  prose that calls a switch a "target" throughout reads as internal jargon to the person the page is for.
  The rule's purpose — that the API not invent an ambiguous term — is fully served by the API half. The line
  is concept, not word: an article may say "read a device", but must say **target** whenever it means the API
  concept, so "a device policy" or "add a device to the environment" stay wrong. Nothing enforces the API
  half mechanically today; it is a review item.
- **Handlers vs. observers are distinct words:** *handler* = the channel out/in pipeline
  (`SnmpChannelDecorator`); whoever reads a monitor's or the plane's stream is a *consumer* (`await foreach`)
  or, over a consumer's own Rx bridge, an *observer/subscriber* (`Subscribe`) — never a "handler."
- Qualify type names (`SnmpMessage`, `MibNode`) — never bare generic names (`Message`, `Node`, `Variable`)
  per the Framework Design Guidelines. (`Variable` → `Varbind` is done, parameters included.)
- Acronyms are PascalCased as words, BCL-style (`MibNode` not `MIBNode`, like `XmlNode`/`JsonSerializer`).
- **What ships is `Fathom.Snmp`; what you write is `Fathom`** (2026-11-30). A project, its assembly and its NuGet ID are
  one name, `Fathom.Snmp.<Part>` (`Fathom.Snmp.Core`, `Fathom.Snmp.Wire`, the tool `Fathom.Snmp.Cli`), and so are the
  PowerShell module (`Fathom.Snmp`) and every name an OS or a package manager sees (`fathom-snmp`, `FathomSnmp.Fathom`,
  `Fathom SNMP`): "fathom" alone is other projects' name there. The namespace a consumer
  writes is `Fathom` for every SDK assembly, as `Polly.Core`'s is `Polly`, and DI extensions live in it too (never
  `Microsoft.Extensions.DependencyInjection` — reserved for Microsoft packages, per MS Learn). The command is `fathom`.
- **Method-verb families follow BCL semantics, checked against what the BCL actually promises:**
  - `As*` = a **lazy, cheap view** — nothing happens until consumed (`AsReadOnly`, `SnmpValue.AsBytes`; BCL:
    `AsSpan`, `AsEnumerable`, `AsParallel`). Never name an eager or side-effectful operation `As*`.
  - `To*` = **materialize now**, and the noun is the type returned (`ToNameDictionary`, `ToSnmpObjectReference`; BCL: `ToList`, `ToDictionary`).
  - **Domain verbs start ongoing work** (`Serve`, `Watch`, `Start`) — anything that binds a
    socket, spawns a pump, or begins a loop gets a verb that says so, never a conversion prefix.
  - **A continuous producer is named for the verb that starts it and the noun it produces, not a one-shot
    gather verb.** A node's `Watch(plan)` (`IFathomPollable`) returns a running `FathomMonitor :
    IAsyncEnumerable<SnmpVariableSample>` — it was once `Collect`/`Collector`, which was wrong (*collect* is terminal —
    "collect a batch once" is what `GetAsync` already does — but the thing keeps polling forever), then
    briefly `StreamAsync`/`ISnmpResultStream`, then an `IConnectableObservable` of batches, then
    `Observe`, which the vocabulary rejected and the rebuild brought back, and is `Watch` now, everywhere.
    The final shape is the **conventional** one: the element that flows is a `SnmpVariableSample`, the shape of
    "a thing that arrives over time" is the language's async stream, and `Watch` returns it running.
    **`Watch` is the one word for a continuous read, at every level**: `site.Watch(IfMib.IfTable)` joins the poll the
    configuration's `Variables:` declare, `channel.Watch(IfMib.IfTable, every)` says the cadence itself because nothing else
    does, and watchers of the same objects share one poll. The shell and the file say it too: PowerShell's `Watch-SnmpValue` (`Watch` is an approved verb, "continually inspects or monitors a
    resource for changes"), the CLI's `fathom watch`, and the configuration's `Watches:` section, named views of the
    `FathomDataPlane` its `Variables:` pull; *watching* is the practice, and *watcher* is never a type. `IOptionsMonitor<T>` is the
    BCL's, untouched. **Reach for the BCL name before minting your own** — a filter is `Where`, a per-key feed is
    `GroupBy`, over the BCL's async LINQ; a change feed (`DistinctUntilChanged`) or a cooldown (`Throttle`) is
    Rx's, over the consumer's own bridge; the deleted `Deltas`/`OnlyChanges`/`When`/`OnTrap` were all bespoke
    names for operators Rx already ships, and the deleted `AsyncQueryExtensions` was a bespoke copy of async LINQ.
  - **A DI builder is a `(Name, Services)` pair, and every verb keys off the name.** This is
    `IHttpClientBuilder` verbatim — it carries `Name` as well as `Services`, and each verb writes named state
    (`builder.Services.Configure<HttpClientFactoryOptions>(builder.Name, …)`). This rule previously said the
    interface carries *only* the continuation point, citing the same source; that was wrong about the source,
    and it made per-name configuration impossible, which is why `AddSnmpAgent` could register exactly one
    agent (corrected 2026-08-24). The state itself stays **container-held and DI-inspectable**, not captured
    in builder closures, so every verb is an extension and a third-party builder gets the whole vocabulary
    free — that half of the old rule was right and still holds. There are no unnamed overloads: every builder
    verb takes the name.
  - **A named thing that owns an OS resource is a keyed singleton; a cheap façade is minted per call.** A
    channel is a façade over the shared transport, so `ISnmpChannelFactory.Create` builds a fresh one; a
    listener or notification receiver owns a bound UDP socket, so `ISnmpAgentHostFactory` / `ISnmpNotificationReceiverFactory` read
    keyed singletons the **container** caches and disposes — never a hand-rolled dictionary plus cleanup
    (§0a). `DefaultHttpClientFactory` makes exactly this split between its pooled handlers and its minted
    clients. Reusing a name for a *different* thing throws where it was written; reusing it for the same
    thing accumulates configuration, per `AddHttpClient`.
  - **The builder verb grammar follows the platform's actual species split** (verified against the real
    sources): a **DI builder** (`ISnmpAgentBuilder`, `ISnmpTargetBuilder`, the `IHttpClientBuilder` shape)
    speaks `Add{Feature}` /
    `Require{Constraint}` — never `With*`; an **instance decorator** keeps `With*`/`As*` (`channel
    .WithinSubtree(...)`, `channel.AsReadOnly()`, `agent.WithVacm(vacm)`); a **declarative config object** (`Vacm`,
    `UsmUserBuilder`) speaks `Add{Thing}` (the `AddPolicy` model: `AddCommunity`/`AddUser`/`AddView`) with
    real verbs (`Grant`, `Exclude`) staying verbs; an **artifact builder's knobs** are `With{Knob}`
    (`SnmpNotificationBuilder.WithCommunity/WithVersion/WithUptime`).
    Freeze-capable config pairs `VerifyMutable` with a public `MakeReadOnly()`/`IsReadOnly` (the
    `JsonSerializerOptions` pairing) so misconfiguration fails at start, not at the first request.
  - **An indexer throws; a `TryGet*` returns `false`. One rule, no exceptions of our own.** Every public
    indexer in the SDK raises `KeyNotFoundException` for a key it does not hold, and every one has a
    `TryGet*` sibling — the BCL's own split (`Dictionary<K,V>`'s indexer vs `TryGetValue`), and PHILOSOPHY
    Audit 4's *"indexers throw with `TryGet` alongside"*. This is written down because it drifted: seven
    string-keyed indexers threw while three returned `null`, and one type answered the same absence two
    different ways depending on the key you used — `SnmpVariableSet[Oid]` threw while
    `SnmpVariableSet[string]` returned `null`, with `TryGetValue` already sitting between them. A
    null-returning indexer also silently costs the settable form its type: it forces the value type to be
    nullable for a reason the *write* side does not have. Where removing a null return leaves a caller
    without a way to ask, add the sibling. The **one** permitted exception is an indexer implementing a BCL
    interface whose own contract says otherwise: `IConfiguration.this[string]` returns `null`, and
    `FathomContext` (an `IConfigurationManager`) honours that rather than the rule above.
  - **Sanctioned Fathom-local idioms** (recorded decisions, not drift): `As<T>()` on
    *values, entries and tables* is the established value-conversion verb (`SnmpValue.As<T>`, `entry.As<T>`,
    `table.As<TRow>()`); `SnmpVariableSetCollection.One` is the single-target unwrap (it reads as "the one
    target's set", where LINQ's `Single()` would read as "the one element" — the same value, the domain's
    name for it); the *type* carries the full word (`SnmpObjectReference`, and a single node's
    `MibNode.ToSnmpObjectReference()`) while the selection's conversion keeps the short one (`ToRefs()`), so a `params SnmpObjectReference[]` call site still reads as one
    line, and `ref` is a C# keyword every reader knows.
  - **A walk streams, `GetSubtreeAsync` materializes** — at every layer, the `File.ReadLines`/`ReadAllLines`
    split. `WalkAsync` always returns a flow (`IAsyncEnumerable<SnmpVariableSample>`: the raw channel's,
    named on a MIB channel) because that is what snmpwalk itself does; `GetSubtreeAsync` always returns the
    finished state (`ValueTask<SnmpVariableSet>` on a channel, `ValueTask<SnmpVariableSetCollection>` on a scope —
    the scope's merged walk grouped by the target stamp). Never give one of
    these verbs the other shape: `MibChannel.WalkAsync` once materialized while its own `ISnmpChannel`
    face streamed — two shapes for one verb on one object.
  - **Narrowing verbs own axes** (the one-function model, PHILOSOPHY.md): `Where` narrows a set and
    returns the set's own shape (`IFathomScope.Where`); `Subtree` narrows the OID tree and returns the
    tree-shaped thing (`MibSubtree`, `SnmpVariableSet`, `SnmpVariableSampleBatch`); time narrows through the
    stream's vocabulary (`Windows`, `Latest`, LINQ). Never let one axis borrow another's verb: a `Where` cannot
    return a subtree (an arbitrary filter has no root and no contiguity), and a `Subtree` must never
    scan when the receiver is sorted (it is a range).
  - **Watch the loaded words.** "Scope" already means target-set (`IFathomScope`), subtree confinement
    (`WithinSubtree`), and the RFC 3412 `ScopedPdu`; "set" means the object dictionary
    (`SnmpVariableSet`), the SNMP SET verb (`SetAsync`), and the configuration verb (`FathomContext.Set(...)`). All are individually
    correct (RFC terms and entrenched types stay), but do not deepen either collision with a new name.
  - Fluent sugar lives on the **natural receiver** (`plane.Serve()`, `table.As<TRow>()`), with the row
    type's own static `Bind` (`IMibRowBound<TRow>`) as the front door — both faces delegate to one
    implementation: `table.As<TRow>()` is `TRow.Bind` over each row.

## 7. Testing conventions

Tests follow the same standards as the code:

- **Class name** = `{TypeUnderTest}Tests` (`MibTests`, `ChannelDecoratorTests`).
- **Method name** = a readable `Scenario_expected` sentence in snake_case
  (`A_failed_tick_does_not_stop_the_poll`) — the behavior, not `Test1`.
- **Arrange / Act / Assert** structure; one behavior per test.
- **Test doubles are named by role or behavior**, not `Mock1`: `Wire`, `Agent`, `Counting`
  (a spy), `Silent`/`Refusing`/`ReplayingExchange` (stubs). Same vocabulary rules apply — a specific endpoint is a
  **target**, never a *device*.
- The four-layer discipline: static-invariant unit tests, an **in-process agent↔client** harness for
  integration (`SnmpAgent` + `UdpSnmpListener` on loopback), and **net-snmp interop** where the
  wire matters. Keep the whole suite green in every commit.
