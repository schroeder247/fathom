<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Unreleased

## Added

- **`Chunk(size, interval)` on a stream of samples**: the BCL's `Chunk` with a time limit. A chunk goes when it holds
  `size` samples, and what a quiet stream holds goes when `interval` passes on the given clock, so a writer never sits
  on its last few; when the stream ends, faults or is cancelled, the chunk it holds goes first and the fault or the
  cancellation after it. It was the store's private batching loop, and the store now writes through it
  (docs/SERVER-DESIGN.md §14, phase 0a).
- **One environment for every contributor.** The repository's `compose.yaml` defines a `workspace` container (the
  pinned .NET SDK, PowerShell 7.6, net-snmp's tools) that the new dev container opens in VS Code, JetBrains,
  Codespaces or the `devcontainer` CLI, and, under the profile `lab`, the real systems the lab tests against:
  net-snmp agents, a Zabbix 7.4 stack, and Prometheus's snmp_exporter built by its own generator. Docker or
  Podman; the facts run in the workspace on the lab's network, so they behave the same on every engine and OS.
- **Test tiers, written down.** Fast and loopback tests gate every push on Linux, Windows and macOS; the lab runs
  nightly, on demand, and before every release (`release.yml` now waits for it). CONTRIBUTING says which tier a
  test belongs in.
- **The agent contract.** The facts about how the SDK treats an agent run against in-process twins in every gate
  and against net-snmp in the lab, so a twin that drifts from the real agent fails nightly.
- **Golden files for the exporters.** The Prometheus module and the Zabbix template are pinned in
  `tests/Fathom.Templates.Tests/Golden`; the lab hands the same files to the real tools.
- **The shipped files are tested.** `tools/smoke.ps1` unpacks a release on each OS and reads a device through the CLI
  and the module; CI runs it on Linux, Windows and macOS, and collects coverage on Linux.

- **MIBs that import from each other compile.** A MIB's imports are found among the files beside it (or the
  configuration's), followed transitively and hashed into its manifest, so editing an imported file recompiles it; a
  column typed by another file's convention becomes that convention's enum. A module of conventions only compiles to
  nothing instead of failing a directory import.
- **`fathom mib`.** `import`, `list`, `verify` and `remove` look after the caches from the command line, and a
  configuration's MIB text compiles when a command opens it; `key` and `build` make a signed assembly to ship.
- **Trusted keys.** `Mibs:TrustedKeys` lets an `Mibs:Assemblies` entry be signed by a key of your own (CI, a vendor):
  it loads without the MIB text or a compiler, its hash and version still checked.
- **Types follow the configuration.** `MibTypesSource` composes the types again when the `Mibs` section or its MIB
  text changes, and swaps them in (events 2016, 2017).
- **net-snmp's directories, on request.** `Mibs:NetSnmpDirectories` reads `MIBDIRS` or net-snmp's standard folders.
- **Descriptions in the built-in corpus.** 884 nodes from permissively licensed modules (IETF modules carrying the
  IETF Trust BSD grant, and net-snmp's own) now carry their DESCRIPTION, so `fathom describe` and `Get-SnmpMibNode`
  say what an object is. The text is vendored in `tools/mib-descriptions` with its provenance, a test checks each
  file's licence and regenerates the column, and `THIRD-PARTY-NOTICES.md` ships in every package and archive. No
  name, OID or enumeration in the corpus changed.
- **A compiled module names what arrives.** A `[MibModule]` class's `Module` is the collection of the nodes the build
  placed, so `SnmpMib.Default.With(AcmeFanMib.Module)` — on a hand-built channel's `WithMib`, or in
  `AddSnmpMib(mib => mib.With(...))` — names a walk, a trap or `"acmeFanSpeed.2.5"` with no `.mib` file at run time.
  A vendor's NOTIFICATION-TYPE, OBJECT-GROUP and the like now compile with their own kind rather than as plain nodes.
  Cached run-time compiles are rebuilt once (emitter version 5, which also writes the module client below).
- **A module is a client.** Every compiled module also compiles to `AcmeFanMib.Client`, as a gRPC service compiles to
  its client: the module's objects as methods (`GetAcmeFanTableAsync()`, `GetAcmeFanEntryAsync(tray, slot)`,
  `GetSnapshotAsync()`), what arrives named by the module with no MIB registered beside it, and every channel verb
  still on it for what the module does not know. A target in the tree mints it over its own channel
  (`environments.Targets["fan-1"].GetClient<AcmeFanMib.Client>()`, as Azure's `GetBlobClient` does), and
  `services.AddSnmpClient<AcmeFanMib.Client>()` injects it by the device's name (`[FromKeyedServices("fan-1")]`), the
  container's MIB taught the module; `AddSnmpClient<T>("bench", ...)` declares a device outside the tree, with
  `AddDecorator` on the returned builder and `factory.Create<T>("bench")`. A name that is both a profile and a target
  is refused. A scope's clients are LINQ over its targets (`dallas.ToDictionary(t => t.Name, t => t.GetClient<T>())`).
  The run-time compiler's audit admits the client's `CancellationToken` and `ValueTask<T>`, and nothing else from
  `System.Threading`.
- **A keyed channel names a device in the tree too.** `[FromKeyedServices("core-1")] ISnmpChannel` resolves a channel
  profile or, now, a target in the tree, whose own channel is lent; the keyed channel and a keyed module client share
  one answer, and a name that is both a profile and a target is refused.
- **Untyped reads name with what they run on.** `TableAsync(name)`, `ReadAsync(names)` and `SnapshotAsync` given no MIB
  use the source's own — a tier's, or the nearest a channel's decorators name with (a module client's includes its
  module) — rather than the standard corpus, so a name the source knows resolves without passing its MIB again.

- **Record a device, play it back.** `fathom snapshot` and `Export-SnmpSnapshot` record what a device answers in
  snmpsim's `.snmprec` format; `fathom serve`, `Import-SnmpSnapshot` and `SnmpRecording` read it back and answer as
  the device did, so a real device becomes a fixture. snmpsim's and LibreNMS's recordings read the same way.
- **Discovery knows a device by its chassis.** An LLDP exploration recognises a device it already holds by the
  chassis id it claims, whatever it is named or whichever address a neighbour advertises, and discovers a new device
  two seeds hear at two addresses once.
- **Discovered targets in the effective view.** `config show --target` and `Get-FathomConfiguration -Target` settle a
  target a sweep, a service or an exploration found, its words attributed to `discovery <service>`.

- **The docs' C# cannot drift from the code.** A page's C# fence headed `<!-- snippet: name -->` is checked word for
  word against the `#region` of a sample that builds (`SnippetTests`, `FATHOM_WRITE_SNIPPETS=1`), the Azure SDK's
  convention; the cookbook's recipes all are. The site's copies of `docs/COVERAGE.md` and `docs/RFC-CONFORMANCE.md`
  are rendered from them (`MirroredPageTests`) instead of kept by hand.
- **UTF-8 text on every wire value.** `ISmiValue<TSelf>` and every SMI value, `Oid`, `Oid<T>` and `Varbind` implement
  `IUtf8SpanFormattable` and `IUtf8SpanParsable<TSelf>` beside their UTF-16 pair (`SnmpValue` formats), so JSON, HTTP
  and the exporters write them without a string between. The UTF-8 parse is the UTF-16 parser behind a transcode, so
  the two accept exactly the same text. The CLI's `--output json` writes them this way.
- **Collection expressions.** `SnmpMib`, `SnmpScopeCollection`, `SnmpVariableScopeCollection` and
  `SnmpNotificationSenderCollection` take `[a, b]`, as `Oid` already did.
- **The Repeat workflow** runs the fast and loopback tiers five times on every OS each night and never retries a
  failure; its first runs found two macOS flakes, both fixed.
- **Eight more design-conformance facts:** every clock read goes through a `TimeProvider`; every text value speaks both
  encodings; every buildable collection takes a collection expression; every keyed indexer has a lookup that does not
  throw; every open class is one its assembly derives from; no public mutable collections; no static state but frozen
  snapshots and weak identity; every layer is trimmable. `docs/PHILOSOPHY-APPLIED.md` §7 is rewritten against today's
  code, with the register of the five audits run for wave 5.

## Fixed

- **Identifying, exploring and finding links read the tree at once.** Each looped over the targets itself, with every
  read in its own `catch`, because a read across a scope used to end on its first failure. `LinksAsync`, and
  `ExploreAsync`'s chassis and neighbour reads, went one device after another, so every dark device cost a timeout of its
  own. Now each is the scope's own read (PHILOSOPHY-APPLIED §5.9ai): one GET or walk across the devices at once, its
  answers grouped by the environment and target the tree stamps on them, and any second read only of the devices that
  answered the first. A dark device is logged or left out as before, and the dark devices' timeouts now run side by side,
  not one after another. `fathom walk --page-size` over a scope walks a scope of the channels it mints, so it names a
  dark target on stderr and prints the rest, as `walk` does, where before it stopped at the first.
- The diagnostics page's event tables were a hand copy and had drifted: they lacked 1030, 1031, 2010–2017 and
  `Fathom.Analysis`'s 1400, while `docs/EVENT-IDS.md` covered only `Fathom.Core` and `Fathom.Wire`. Both are rendered
  now from the `[LoggerMessage]` attributes of every assembly that declares one, and a test fails on either copy that
  drifts. Every warning and error is filed on one of the page's lists of failures (logged and thrown, logged and not
  thrown, quietly degraded), and a test fails on one left off.
- A reader of the data plane that fell behind lost samples without a trace. Each live reader holds 1,024 samples and
  a full buffer gives its oldest up to the newest, so a slow reader never makes a poll wait; but the buffer was made
  without the channel's item-dropped callback, the one place a discard is seen, so nothing counted what a slow sink --
  the history, the rules -- had lost, against the rule that every buffer's drop is counted (PHILOSOPHY-APPLIED §5.3).
  Every drop is counted now: `SnmpMonitor.DroppedCount` and `SnmpDataPlane.DroppedCount`, the observable counter
  `fathom.plane.dropped` on the hosted plane, and the reader says so on its own side -- event 1032 when it falls
  behind, 1033 with how many it lost once it has caught up, never a line per sample. A plane takes the logger for
  them (`new SnmpDataPlane(monitor, logger)`, `SnmpDataPlane.Watching(root, watches, logger)`); the hosted plane is
  given the `Fathom.Polls` category. Found by the server design's review (`docs/SERVER-DESIGN.md` §5).
- Composition's section dispatch was a switch statement, which C# does not check for a missing case, so the
  guarantee its comments described -- a new configuration section does not compile without an arm -- never held;
  `Identify`, `Sinks` and `Api` had none. It is a switch expression now, where CS8509 makes it hold.
- The cookbook page had drifted from its program (recipe 2's variable) and was missing recipe 25.
- The effective view rendered a target named with dots (an address, a host name) as a path split at every dot.
- Two MIB compiles at once with no signing key yet could each write one, leaving one's private key and the other's
  public key, after which every manifest was refused. A scope's key is now made under a named lock, one compile at a
  time across processes: the move-into-place first used for it replaces an existing file on Linux and macOS. A cache
  the race already damaged is repaired by its next compile.
- The `polling every Ns` event (1007) was logged just before the poll's timer existed; it is logged once it does.
- `SnmpProbe` crashed on a host without a `ping` utility (a slim container, a locked-down server) instead of falling
  back to the SNMP answer. Found by the lab's first run in a container.
- The two Zabbix lab facts raced to create the same template group on a fresh Zabbix; they now run one at a time.
- The PowerShell tests could stall a full-solution run for half an hour: they host pipelines synchronously on
  thread-pool threads, and the pool now gets a floor sized for that. Waits across the suite are by elapsed time
  (`tests/Shared/Eventually.cs`) rather than by counted polls or fixed sleeps.
- `SnmpNotifications.Trap(...)` did not compile in a program that opens with `using Fathom; using Fathom.Snmp;`, as
  every page tells it to: both namespaces declared a public `SnmpNotifications` (CS0104), so the samples and pages
  had to write `Fathom.SnmpNotifications`. Now there is one, and a conformance test fails on any public name
  declared in two Fathom namespaces.
- **A v3 inform was sent once, whatever `Retries` said.** The v3 sender's channel leaves retransmission to the
  resilience beneath it, and the notification factory gave it the bare transport. It now gets the target's pipeline.
- **A replay through the data plane lost samples.** A plane over one finite source (a store's history, a recording)
  was pumped into the live readers' latest-wins buffer, so a replay longer than 1,024 samples, read slower than it was
  produced, lost its middle without a word. A single-source tree is now read at the reader's pace.
- **Stopping the host did not wait for its sinks.** The store's last batch raced the container's disposal; the host
  now awaits its sinks within its shutdown budget.
- **One throwing rule stopped every rule.** Rules are judged one by one (event 1030); a reader of the plane that fails
  is logged (1031) instead of surfacing in the plane's disposal, which now always stops the polls; a disposed rule
  reading is forgotten, so reloads no longer accumulate them.
- **Request ids are drawn from `RandomNumberGenerator`**, not `Random.Shared`: RFC 3413 wants them hard to guess.
- **AES and DES keys are set from spans** (`SetKey`), leaving no unzeroed copy for the collector.
- **`V3Codec` no longer walks a message twice to find its MAC**; the second walker's length could go negative.
- **LDAP names decode `\XX` escapes as UTF-8**, so `op\C3\A9rateur` is `opérateur`, not `opÃ©rateur`; the directory
  refresh no longer overlaps a read still running.
- **A variable set enumerates in tree order** and a row in the agent's column order; both came back in hash order.
  `SnmpVariableSet.Subtree` is a binary-searched range.
- **A duplicate scope name is refused** by `SnmpScopeCollection` instead of hidden behind the first.
- **The default notification `sysUpTime` never runs backwards**: it is anchored to the process start once and counted
  on the monotonic clock.
- The exchange's receive loop reuses one `SocketAddress` and allocates nothing for a datagram it drops.
- **On macOS a read could time out because its reply went to another socket.** macOS gives an IPv6 socket an
  ephemeral port without checking IPv4 sockets, so the exchange's dual-mode socket could share a port with an IPv4
  socket bound to an address (an agent or twin served on a free port, in this process or another), and replies sent to
  that address went to the other socket. On macOS the exchange now lets the IPv4 allocator choose its port and binds
  it by name, which is refused while any IPv4 socket holds the port.
- The PowerShell tests could open a session with no providers, so no `/` drive: PowerShell caches an assembly's
  cmdlets before its providers, and a session built between the two got the cmdlets alone. The tests build the
  process's first session alone, as `pwsh` does.

## Breaking changes

- **A failure is an answer, in the stream** (PHILOSOPHY-APPLIED §5.9ai, decided 2026-12-01). A read across a scope -- an
  environment's, a site's, the root's `GetAsync`, `WalkAsync` and queries -- used to end on the first target's failure
  and lose every answer after it; a poll tick that failed said nothing to its readers. Now both answer a target that
  could not be read with one `SnmpVariableSample` per object asked, whose new `Failure` is the exception and whose
  `Value` is NULL, stamped like any answer, and go on with the rest. **A reader of a scope's read or of the plane now
  sees failures beside values**: one that wants values filters on `Failure is null`, and a text predicate that reads
  `Value` or `Text` already never matches a failure. A read of one target still throws, and so does a fold of one
  target's answer (`GetValueAsync`, `TableAsync`, a target's `SnapshotAsync`). The SDK's own readers: a scope's
  `SnapshotAsync` and `ReadAsync` give a failed target a set whose new `SnmpVariableSet.Failure` says why; a typed read
  of every target leaves it out; the store, the log sink and a twin keep what devices said; `fathom get` and `walk`
  over a scope print what answered, name each dark target on stderr and exit 1; in PowerShell a failure is an object in
  the pipeline that prints as what happened (`Where-Object Failure` keeps or drops it); the API's plane carries the
  failure (`SampleView.Failure`). A third-party `ISnmpSink` sees failures and decides what to keep.
- `ISmiValue<TSelf>` now includes `IUtf8SpanFormattable` and `IUtf8SpanParsable<TSelf>`; a value type implementing it
  outside the SDK adds the two (the SDK's `Utf8Text` shows the transcoding shape). `Oid<T>.Instance` and
  `MibColumn<TRow, T>.Instance` take `params ReadOnlySpan<uint>`: source-compatible, but a compiled caller rebuilds.
- `Fathom.Snmp.SnmpNotifications` is gone. Its two OIDs are `SnmpNotifications.SysUpTime0` and
  `SnmpNotifications.SnmpTrapOid0` in `Fathom`, with the same values.

# Fathom 0.1.0-alpha.6

The first public release built and published by the release workflow. MIBs now come back as the C# types they
compile to — in the SDK and in the shell — imported MIBs compile into signed, cached assemblies, and every slow
operation shows its progress.

## Added

- **Typed results in the shell.** `Get-SnmpTable` emits the compiled row records (`IfMib+IfEntry`: typed
  properties, enums); `-AsDictionary` returns the table keyed by its typed index (`$t[3].IfDescr`). Reading a
  scalar group (`Get-SnmpValue -Object system`) returns its record (`SnmpV2Mib+SystemGroup`). The new
  `Get-SnmpModule -Target -Module IF-MIB` returns the compiled module snapshot (`$m.IfTable[3].IfDescr`). A table
  with no compiled type comes back as the SDK's generic `SnmpRow`; `Invoke-SnmpWalk` stays the raw explorer.
- **Imported MIBs become real types.** `Import-SnmpMib -Scope CurrentUser|AllUsers` compiles the module with the
  same emitter the build uses (new package `Fathom.Mib.Runtime`, Roslyn in memory), writes
  `Fathom.Mibs.<MODULE>.dll` with a signed manifest to a per-user or machine-wide cache, and later runs load it
  without recompiling. Every load is verified: an ECDSA P-256 signature per scope, the DLL's hash and every MIB
  source's hash on disk; a tampered, re-signed or stale assembly is refused and recompiled. The generator treats
  MIB text as data (Roslyn literal formatting, identifier checks) and each compiled assembly's references are
  audited before signing. Assemblies load only from the configuration's own MIB files or `Mibs:Assemblies`, never
  a folder scan. New keys `Mibs:Assemblies` and `Mibs:Compile`.
- **Progress** (`Write-Progress`) for walks, tables, multi-target commands (n of m), module reads, imports (parse,
  generate, compile, load), identify, discovery, links, export, writes, and `Watch-SnmpValue`'s sample count; the
  SDK reports through `IProgress<SnmpReadProgress>`.
- **The MIB generator emits shape only:** rows, groups and snapshots are properties plus one line naming their
  handle; binding, keying and serving are written once in Core (`MibRecords.cs`). The full public corpus (7,465
  modules) compiles with 0 errors; generated code for the shipped modules is about 40% smaller.
- `Add-SnmpPolicy -Set` takes `MaxRepetitions` and `Breaker`; `samples/Lab/watch.yaml` for `fathom watch`.

## Fixed

- The getting-started pages run as written (the CLI watch example, the C# quickstart's output and setup); the
  docs were proofread end to end, and claims that contradicted the code were corrected.
- The release workflow builds the source generators before its format gate.
- `Sort-Object` sorts SNMP counters numerically (the value types implement `IComparable`).
- Three tests that raced a loaded machine no longer do.

## Breaking changes

- `TableAsync(MibTable)` returns `IReadOnlyDictionary<TKey, TRow>` for keyed tables (a scope: per target);
  generated table handles are `MibTable<TRow, TKey>` where the index can be a key.
- `Get-SnmpTable` emits compiled records (PascalCase properties, enums like `Up`, counters as `Counter32`); the
  fallback emits `SnmpRow`.
- `Get-SnmpValue` of a group name returns its record. `Import-SnmpMib` compiles and writes `Mibs:Assemblies`.
- `MibTable<TRow>.Columns` and `MibGroup<TGroup>.Objects` return the handles (`IReadOnlyList<MibObject>`).

## Still known

- The CLI loads compiled MIB assemblies the configuration names but does not compile them yet.
- Assemblies signed with another key (for example in CI) are refused; there is no list of trusted keys yet.
- A MIB is compiled on its own: names it imports from another imported file are not resolved.
- Changing the `Mibs` section of a running context does not reload types; `Import-SnmpMib` creates a new context.
- `"$oid"` joins an OID's arcs with spaces, as PowerShell does for every list; use `$oid.Text`.

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.6` in the file names.

# Fathom 0.1.0-alpha.5

Fixes the low-severity findings of the functional review ([docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md))
and the last logging gap, each with tests written first; new protocol verbs checked against Net-SNMP 5.9.5.

## Added

- **"The configuration" is the one name for the setup** the YAML file declares, everywhere: `FathomConfiguration`
  (was `FathomContextOptions`; `SnmpConfiguration`'s helpers are its static members), `New-` / `Import-` /
  `Export-FathomConfiguration` with `-Configuration`, `fathom --config`, HTTP `/configuration`. "Plan" means only
  `SnmpPollPlan`, what one watch polls.
- **The effective configuration, with where each value came from:** `Get-FathomConfiguration -Effective` and
  `fathom config show` list every key with its value and source (a file, environment variables, set in place,
  code); `-Target` / `--target` shows a target's settled settings with their origin in the tree (default,
  environment, scope, target row, policy). Secrets show as `***`. `fathom config validate` checks a file.
- **Settings that were code-only are configuration keys:** `MaxRepetitions` (the walk's page size) at every level;
  an agent's `WriteCommunity`, `WriteCommunities` (per network) and `WriteUsers`; and `Serves: <path>` for an
  agent that serves a saved variable set (`SnmpVariableSet.ToJson` / `FromJson`). C# lambda conditions and channel
  decorators stay in code by nature.
- **A redesigned CLI**, named for tasks like the PowerShell module rather than cloning Net-SNMP, on
  System.CommandLine: `get` (`--next`), `walk` (`--page-size`), `table`, `set` (typed by the MIB; asks first,
  `--yes`, `--what-if`), `probe`, `describe`, `resolve`, `export`, and with `--config`: `identify`,
  `neighbors`, `links`, `watch`. Long options (`--community`, `--snmp-version`, `--timeout 2s`, `--retries`,
  `--mibs`, `--output text|table|json|csv`), help with examples per command.
- **SNMPv3 from the CLI** with `--user`: from the configuration's Security section, or `--auth-protocol` /
  `--priv-protocol` with passphrases only from `FATHOM_AUTH_PASSPHRASE` / `FATHOM_PRIV_PASSPHRASE` or a hidden
  prompt — never on the command line.
- **GETNEXT and GETBULK:** `GetNextAsync` / `GetBulkAsync` on every channel, `Get-SnmpValue -Next` and
  `-NonRepeaters`/`-MaxRepetitions`, and the walk's page size (`SnmpTarget.MaxRepetitions`). A walk rooted at
  an instance (`sysName.0`) answers that instance.
- **`$oid.Text`**, the dotted form of an OID for scripts; an OID stays a list of arcs you can index.

## Fixed

- **One rendering rule:** every surface — `Get-SnmpValue`, walks, tables, Export-Csv and the CLI — shows a
  value by its MIB definition: DISPLAY-HINT (dates, MAC addresses), enumeration labels, OID values by name.
  Typed values still cast. A sample's JSON carries the rendered `Text`.
- `Get-SnmpTable` takes a table's OID and explains a scalar; `Set-SnmpValue` takes `''` and enumeration labels.
- Timeouts take `500ms`; a timeout message gives the total and the attempts.
- Imported MIBs keep their DESCRIPTION, shown by `Get-SnmpMibNode`.
- The `Fathom:` drive uses one path separator; `Get-Help` examples print as code, output and explanation.
- Validation: `Hops` 1–16, v3 passphrases of at least 8 characters, keys of the hash's length, and a file with
  no `Fathom:` root is refused.
- Notifications carry the process uptime; a payload sysUpTime.0 stays in the payload; a receiver whose address
  changes in place rebinds; disposing a waiting reader is safe.
- The store sink honours `BatchSize` and flushes every `FlushInterval` (10 s).
- Zabbix exports a template per watch with the macros its hosts use (v3 hosts can poll); Prometheus modules
  are named by the template or the device, never the address.
- Discovery does not add a neighbour the tree already holds; an `lldp://` seed that names nothing is a warning.
- The agent logs every request its USM refuses (event 1603), without secrets.
- Identifying a target addressed by host name no longer fails when logging is on: a target's derived
  `ResolvedEndPoint` is not a log property (it threw from inside the logger before the name was resolved).

## Breaking changes

- **The rename:** `FathomContextOptions` → `FathomConfiguration`, `SnmpConfiguration` folded into it,
  `*-FathomDocument` → `*-FathomConfiguration`, `-Document` → `-Configuration`, `--document`/`--plan` →
  `--config`, `/document` → `/configuration`, `ISnmpNode.Document` → `.Configuration`.
- **The CLI:** Net-SNMP-style spellings are gone (`-c`, `-v`, `-t`, `-u`, `-l`, `-a/-A`, `-x/-X`, `-e`,
  `-Cn/-Cr`, `-p/--plan`, `-f`, `-T`, `-m`, `getnext`, `bulkget`, `translate`, set type letters); each now
  answers with its replacement. `--plan` is `--config`.

- CLI and module output render values by the MIB (labels and hints) where they showed raw numbers and hex.
- Short v3 passphrases, wrongly sized keys, and configuration files without a `Fathom:` root are refused.
- A Zabbix scope export is a template per watch.

## Still known


- `"$oid"` joins an OID's arcs with spaces (PowerShell joins every list); use `$oid.Text`.
- The compiled-in MIB corpus has no descriptions; imported modules do.
- Discovery recognises an existing neighbour by name or address, not yet by chassis ID.

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.5` in the file names.

# Fathom 0.1.0-alpha.4

Fixes the medium-severity findings of the functional review ([docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md))
and the gap alpha.3 left, each with tests written first; interoperation checked against Net-SNMP 5.9.5.

## Fixed

- **SNMPv3 traps and informs are received (M1).** A receiver authenticates and decrypts with the document's
  Security users: traps under the sender's engine ID (keys localized per engine, replay window per sender),
  informs with the receiver as the authoritative engine and a signed acknowledgement. Refusals are counted and
  logged (event 1506). Found on the way: v3 responses now echo the request's contextEngineID, which Net-SNMP
  requires.
- **v3 users write only when granted** (`writeUsers`, like Net-SNMP's `rwuser`); VACM still decides when present.
- **Logs are visible, and redacted (M3).** PowerShell writes the context's log records to its warning,
  information, debug and verbose streams (rules, audits, the log sink, identify); the CLI writes them to
  stderr. The context enables Microsoft.Extensions.Compliance redaction, so a `[Secret]` value never appears.
- **Large GETs are split (M4)** into PDUs that fit (1472 bytes, or the v3 agent's msgMaxSize) and read as
  one; a request no datagram can carry is a designed error, never a raw socket exception.
- **A v3 manager recovers when an agent restarts without keeping snmpEngineBoots (M5)**, re-discovering once
  and logging a warning (event 1110).
- **A target row takes Timeout, Retries and the other wire words (M6).**
- **The real reason a context cannot start is shown (M7)**, and `Mibs.Directories` globs work.
- **A bad save to a followed document keeps the last good document live (M8)**, with
  `FathomContext.DocumentError` and a warning naming the key (events 1027/1028).
- **Importing a MIB the standard corpus already holds no longer degrades it (M9)**: Net-SNMP's whole mibs
  directory now changes 0 of 7,034 nodes; a file that does not parse is an error naming the file and line.
- **Export-FathomDocument redacts the Agents section (M10).**
- **Secrets are redacted everywhere a person looks (M12):** `Options` views, `ConvertTo-Json`, the indexer
  and `ToDictionary()`, by the registered redactor; a received v1 trap's community too.
- **HTTP (M13):** routes that touch devices or write the document require authorization by default
  (`Api.AuthorizationPolicy`, or `Api.AllowAnonymous` for a lab); unknown names answer 400/404, never 500.

## Breaking changes

- SNMPv3 users of Fathom's agent no longer write until named in `writeUsers`.
- `MapFathom` refuses to mount the device and write routes without authorization services, unless
  `Api.AllowAnonymous` is set.
- A followed document whose file is deleted keeps its last good targets (with a warning) instead of dropping them.

## Still known

- The agent side of the v3 engine counts refusals in `Stats` but does not log them.
- `$ctx.GetSection(...).Value` returns the raw configuration, secrets included; documents built at the prompt
  hold their secrets in clear (they are yours to export).
- The low-severity findings in the review remain (rendering consistency, GETNEXT/GETBULK cmdlets, CLI `set`
  and v3 options, and others).

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.4` in the file names.

# Fathom 0.1.0-alpha.3

Fixes the six high-severity defects the functional review of alpha.2 found
([docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md)), each with tests written first, and checked
against Net-SNMP 5.9.5 where the defect was about interoperation.

## Fixed

- **H1 — the agent: reading and writing are granted separately.** `SnmpAgent` and `Serve` take a
  `writeCommunity`; without one, no community can write (v2c answers authorizationError, v1 noSuchName).
  `community: null` still lets anyone read, and never write.
- **H2 — the agent serves a v3 user only at its provisioned level** (a lower-level request gets
  authorizationError, never data in clear) **and reports a wrong digest** (usmStatsWrongDigests) instead of
  staying silent, so Net-SNMP shows "Authentication failure" rather than a timeout.
- **H3 — two names on one address are two targets**, in one scope or across scopes; none is dropped.
- **H4 — `Set-FathomContext -<Section>` replaces the section** it writes; list items of two different
  entries can no longer mix (no user can inherit another user's keys).
- **H5 — every notification a lossy receiver drops is counted and logged** (event 1505), in every
  `WhenFull` mode; **M2 —** under `Wait`, informs are acknowledged as they arrive even while the buffer is full.
- **H6 — the CLI resolves host names** through the same channel factory as the module. With it (M11):
  `neighbors <target>` prints the target's neighbours, an unknown name exits 2 as documented, `identify`
  exits 1 when a device did not answer, `fathom --version` prints the version, and `--help` after a verb
  prints help.

## Breaking changes

- An agent served with only a community no longer accepts SET. Grant writes with `writeCommunity:` (or a VACM
  write view); the documentation lab does so explicitly.
- A v3 request below a user's provisioned level is refused.
- CLI exit codes for unknown names changed from 1 to 2, as the docs always said.

## Still known

- Without a VACM, any SNMPv3 user of Fathom's agent may write, at any level it is served at.
- SNMPv3 traps and informs are not received; rules, audits and the log sink print nothing in PowerShell or the
  CLI; large GETs are not split; secrets show in clear in `Options` views and `ConvertTo-Json`; the HTTP
  endpoints have no authentication. These and the other medium and low findings are in the review.

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.3` in the file names.

# Fathom 0.1.0-alpha.2

- **Get-Help is the full help.** Every cmdlet's synopsis, description, parameters, inputs, outputs and
  examples, and `Get-Help about_Fathom`, ship with the module, compiled from the cmdlet pages with platyPS.
  A test fails if the shipped help and the pages disagree.
- Install steps for a release are in the README and the Install page.

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.2` in the file names.

## Known issues found by the functional review

The full list, tested against Net-SNMP 5.9.5, is in [docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md).
The ones to know before using this alpha:

- **Security, Fathom's own agent:** a community given to `SnmpAgent` can also write; an authPriv user is
  answered over authNoPriv. Do not serve an agent on a network others can reach.
- **Received traps can be lost silently** with a lossy buffer (`DroppedCount` stays 0); SNMPv3 traps and
  informs are not received at all.
- **A document can drop a target silently** when a later scope reuses an earlier target's address, and
  `Set-FathomContext -<Section>` merges list items instead of replacing the section.
- **The CLI does not resolve host names**; use addresses.
- Rules, audits and the log sink print nothing in PowerShell or the CLI.
- Secrets (communities, v3 passphrases and keys) show in clear in `Options` views and `ConvertTo-Json`.

# Fathom 0.1.0-alpha.1

The first alpha. Open source under the [Mozilla Public License 2.0](LICENSE); provided as is, without
warranty — use it at your own risk, and try it against a lab before a production device.

## Install

- **PowerShell module** (PowerShell 7.6+): unzip `Fathom-0.1.0-alpha.1.zip` into a folder on
  `$env:PSModulePath`, then `Import-Module -Name Fathom`.
- **CLI**: unpack `fathom-0.1.0-alpha.1-<platform>` and run `fathom`; self-contained, no .NET needed.
- **SDK**: the `nuget/*.nupkg` packages, from a local feed.
- Check downloads against `SHA256SUMS.txt`.

## Known issues

- SNMPv3 AuthKey and PrivKey print in clear text in views (exported files redact them).
- Get-SnmpNeighbor and Get-SnmpArpEntry ignore -Community, -Timeout, -Version and -User beside a name.
- Piping a single target node into a read reads nothing, without an error.
- Import-SnmpMib accepts a file that does not parse, lists a file twice if imported twice, and reports a
  missing path with an unhelpful message; Get-SnmpMibNode -Subtree with an unknown name returns every node.
- A bare number in Add-SnmpPolicy -Set is days; Set-SnmpIdentify -Hops is not range-checked.
- Set-SnmpValue takes an enumeration's number, not its label.
- Discovery assumes port 161 and does not recognise a neighbour already in the tree.
- The CLI has no --version.
