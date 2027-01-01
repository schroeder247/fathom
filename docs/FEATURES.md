# Fathom — what it does, and the evidence

The catalogue of the **rebuilt** SDK. Nothing here inherits from the earlier implementation except
`Fathom.Snmp.Asn` and `Fathom.Snmp.Wire`, which were carried across unchanged because they encode RFCs rather than a shape.

The evidence column points to tests, examples and observations. Each test project sets a minimum executed count with
`--minimum-expected-tests` in its `.csproj`.
Claims marked **debugged** were checked in a DAP session that stopped inside the library and read its
frames, not inferred from a passing assertion.

The organizing idea: **a tree of containers, every node answering the same two interfaces.** Commands
travel down, data travels up, and the things an SDK like this usually needs — a scheduler, a merger, a
resolver, a fan-out manager — fall out of that instead of being written. See
[ARCHITECTURE.md](ARCHITECTURE.md).

---

## The composite

| Capability | The field problem | Evidence |
|---|---|---|
| One interface at every tier — environment, scope, target, branch, channel | A caller descending a tree meets a new vocabulary at each level, and a decorator written for one level composes at no other | `CompositionTests` |
| Commands travel **down**, refined by each node (`plan.With(overrides)`) | Hierarchical policy usually needs a resolver holding a precedence table, which is a second model of the tree free to disagree with it | `CompositionTests`, **debugged**: the cascade read at frame level through both a hand-built and a config-built tree |
| Data travels **up** — a container's stream *is* the merge of its children's | Fan-out managers, batch coordinators and merge helpers exist to do what containment already does | `CompositionTests` |
| The depth you call at is the blast radius | Scoping a read or a poll to part of an environment normally needs an explicit selection mechanism | `CompositionTests` |
| Stagger is a **width** at the declaring level and an **offset** per child | One stagger value handed down unchanged gives every child the same offset and spreads nothing | `CompositionTests`, **debugged**: offsets 0/4/30/34s across twelve branch arrivals |
| Provenance stamped on the way up, each tier filling only its own field | A merged stream that cannot say which target reported 85% is not an answer | `CompositionTests`, `ConfigurationTests` |

## Polling

| Capability | The field problem | Evidence |
|---|---|---|
| **Autonomous** cadence — the timer runs on its own heartbeat, not the consumer's | A pure-pull chain makes the poller lazy: a slow reader silently becomes a missed poll instead of a dropped sample | `PollingTests` |
| A poller is a **node capability**, at any level | An environment needs a sweep, a rack needs a stagger, a target needs batching, a branch needs its own cadence | `IFathomPollable`, `FathomPoll`, `FaucetTests` — there is no scheduler outside the tree |
| The target is the micro-scheduler: its branches due at one cadence are one poll, one PDU | Three branches at one cadence otherwise cost three reads and three datagrams | `FaucetTests.A_targets_branches_sharing_a_cadence_share_one_read` |
| `.Current` is live state, maintained with or without a reader | State that only exists while someone is enumerating is not state | `PollingTests` |
| Each reader has its own `DropOldest` buffer, attached when it starts | The schedule must be authoritative; a slow reader must never pace it, nor another reader | `PollingTests`, `FathomMonitor.Readers` |
| One failing target does not end a cadence (`Defer` + `Catch`); reads never overlap | A source may throw *before* returning a sequence, and `Catch` alone never sees it; a slow target stretches the loop rather than piling requests | `PollingTests` |
| An unoffset poll creates its timer synchronously in `Watch`; `FathomMonitor.Readers` says when a reader is attached | A fake clock advanced before a timer or a reader exists silently loses the tick; both are observable rather than settled for | `ClockProbeTests`, `PollingTests` |

## The wire

| Capability | The field problem | Evidence |
|---|---|---|
| `IAsyncEnumerable` all the way to the metal | Returning `Task<IReadOnlyList<Varbind>>` at the bottom means a ten-thousand-row walk materialises before the caller sees row one | `ChannelTests` |
| One socket set, many conversations, demultiplexed by request id **and source address** | A thousand targets otherwise cost a thousand sockets; the id alone lets a late reply satisfy the wrong waiter — a correct value attributed to the wrong target | `UdpExchangeTests` (64 concurrent) |
| The in-flight bound refuses as `SnmpOverloadedException` | Eleven filters read `is TimeoutException or SnmpException` to mean "not answering"; `RateLimiterRejectedException` is neither and escapes all of them | `UdpExchangeTests` |
| The correlation table never leaks | A slot held after its exchange ended is invisible for a week and then an outage | `UdpExchangeTests` |
| Ephemeral binds never ask for `SO_REUSEPORT` | The kernel will hand out a port another sharing socket holds, and the two then split one conversation — the archived SDK's real data-integrity bug | `UdpSnmpExchange` |
| A walk ends three ways: exception value, left the subtree, failed to advance | A non-increasing OID loops for ever, and a broken agent does that | `ChannelTests` |
| The agent judges a SET whole before applying any of it: `notWritable` where the MIB says read-only or the object is not held, `wrongType` where the type differs, one bad varbind refuses the PDU with its index (RFC 3416 §4.2.5) | A served capture that accepted any write to anything was a simulator that lied about the device it stood for | `AgentTests.A_set_of_a_read_only_object_is_refused_as_notWritable`, `A_set_of_the_wrong_type_is_refused_as_wrongType`, `A_set_is_all_or_nothing` |
| A USM user with privacy but no authentication is refused at bind, naming the user and its path in the config | RFC 3414 has no such level; the refusal used to surface as a null-argument exception from deep inside | `BoundsTests.A_user_with_privacy_but_no_authentication_is_refused_where_it_is` |
| Every device cmdlet reports a target that does not answer as the same error record: `SnmpFailed`, `ConnectionError`, the target | A read raised a raw exception while a table raised a record; one catch should handle both | `CmdletTests.A_dark_target_is_the_same_error_record_from_every_verb` |
| Policies: the config's second axis — `When` selects by predicate (`Name.StartsWith("core-")`, `Tag("role") == "core"`, `In("10.0.0.0/16")`), `Set` the connection facts, applied over the settled target wherever the tree put it | A tree has one hierarchy, and "everything on this network answers this community" cuts across whatever scopes exist; without it, nesting becomes the only way to share a fact | `PolicyTests` (20 cases: selection, precedence, the credential, the refusals, the round trip, the wire) |
| A policy overrides the target's row, and the last policy to state a fact states it | It is how one line corrects an environment: a row whose community turned out wrong is fixed without editing it or knowing where it sits | `PolicyTests.Modify_overrides_what_the_row_said_and_leaves_the_unsaid_alone`, `The_nearest_assignment_has_the_last_word` |
| A cmdlet emits a stream as a stream, so `Invoke-SnmpWalk … \| Select-Object -First 1` stops the walk at the device | PowerShell ends an upstream command by throwing from `WriteObject`, which can only reach a walk that is still running; draining to a list first made `-First` a lie | `CmdletTests.A_downstream_First_stops_the_walk_at_the_wire` |
| Ctrl+C stops a walk, a walk reports progress, and a device that will not answer is a non-terminating error with the category that says why | One dead device must not end a run over a hundred others, and the shell has its own vocabulary for all three | `CmdletTests`, `SnmpCmdletBase.StopProcessing` |
| A MIB is browsed by module (`Get-SnmpMibNode -Module IF-MIB`), which is the axis the OID tree cannot answer | A module's objects are scattered across the tree rather than gathered under one arc, and the tree's upper levels carry no information at all | `CmdletTests.A_mib_is_browsed_by_module`, `An_unknown_module_is_an_error_record_naming_it` |
| The module ships views for the SDK's own types | Without them one sample prints its whole MIB definition over four lines, which is why every page had to say `Format-Table` | `Fathom.format.ps1xml` |
| A twin enumerates in OID order without sorting, and answers GETNEXT by binary search rather than by reading every key | A collection interface promises cheap enumeration, and serving a walk of n objects cost n² | `TwinTests.What_a_twin_holds_comes_back_in_oid_order_however_it_arrived`, `Serving_a_walk_of_a_large_twin_does_not_read_every_object_at_every_step` |
| The config's JSON schema is rendered from the options types, so an editor completes and validates the file before it is ever run | The keys already cannot drift from the graph; this moves finding out from the first run to the keystroke | `ConfigurationSchemaTests` |
| The configuration binder was tested as a replacement for the hand-written cascade and lost at 23.5x, with the losing test failing if a faster binder ever makes it viable | A candidate that looks more elegant is tested, not argued, and a rejected one has to say when to look again | `CascadeCandidateTests` (4 cases) |
| The binder's own semantics are the cardinality law: a scalar overwrites, a collection appends | Two unrelated designs reached the same rule, which is as much confirmation as a design rule gets | `CascadeCandidateTests.A_scalar_takes_the_nearest_source_and_a_collection_takes_every_source` |
| Every way a device is addressed meets every way one is selected: by number, by name resolved first, by IPv6, swept out of a network, resolved from a service, held by a scope, matched by a policy | The modes are easy alone and wrong at the crossings, which is where the order they happen in starts to matter | `TargetingTests` (9 cases) |
| A name is resolved *before* the policies run, so a network matches a target addressed by name on the address the name turned out to have | Two features that each work can still disagree about which happens first | `TargetingTests.A_target_addressed_by_name_is_matched_by_the_network_its_name_resolved_to` |
| A predicate that needs an address does not select a target that has none yet, and does not bring the composition down | Found by `TargetingTests`: the tree composes from what is known at the time, and listing a config's targets resolves nothing at all | `TargetingTests.A_predicate_that_needs_an_address_does_not_select_a_target_that_is_still_a_name` |
| A swept network yields its hosts, so a `/30` is two targets and not four | The network and broadcast addresses are no one's, and a sweep that asked them would be asking the wire a question with no answer | `TargetingTests.A_swept_network_becomes_targets_and_a_narrower_policy_selects_among_them` |
| A policy and the root's branches reach a target nobody wrote a row for: swept out of a network, shaped by a policy over it, watching the branches the root named | It is the case the second axis exists for — there was no row to carry either fact | `DiscoveryTests.A_discovered_target_is_shaped_by_the_policies_and_watches_the_branches`, `LabTests.A_policy_and_the_root_branches_reach_every_swept_agent` |
| A policy written, changed or removed on a running config reshapes what it selects and the polls carry on | A credential corrected at 3am must not mean restarting the process | `ReloadTests.A_policy_added_to_a_running_configuration_shapes_the_targets_it_selects`, `A_policy_changed_and_then_removed_reshapes_and_restores` |
| A changed policy composes every target afresh, and that costs what a reconcile costs: 16.7s against 16.5s at twenty thousand rows | A policy speaks about every target, so the price of the second axis is stated and measured rather than assumed | `ReloadTests.A_changed_policy_composes_every_target_afresh`, `ScaleTests` |
| A policy that names a USM user promotes the target and reads a real v3 agent over USM | One line of config has to carry the version, the localized keys and the read, or it carries nothing | `PolicyTests.A_policy_that_names_a_user_reads_a_real_v3_agent` |
| A policy at the prompt supplies the credential the read uses | A section that needs a hand-written parameter is a section someone will forget | `CmdletTests.A_policy_at_the_prompt_supplies_the_credential_the_read_uses` |
| A variable named at a level reaches a target already polling, added to what it pulls | The union has to hold under reload or it is only true at startup | `ReloadTests.A_branch_added_to_the_configuration_reaches_a_running_target` |
| A code condition (`policy.Where(Func<SnmpTarget, bool>)`) takes its place in the config's one ordered policy list | Two mechanisms would mean two orders and no answer to "which policy spoke last" | `PolicyTests.A_code_condition_composes_through_the_container` |
| A walk is GETBULK on v2c and v3, GETNEXT on v1 (RFC 3416 §4.2.3; `SnmpChannel.BulkRepetitions` = 25) | Sixty rows are three round trips, not sixty-one; the wire is the cost | `BulkWalkTests.A_walk_costs_as_many_round_trips_as_the_version_allows` |

## Names

| Capability | The field problem | Evidence |
|---|---|---|
| `sysDescr`, `IF-MIB::ifInOctets`, `ifInOctets.3`, or a dotted OID | Operators think in names; refusing the instance suffix makes every caller do OID arithmetic | `MibTests` |
| Resolution happens **once**, where the tree is built | Resolving on use puts a parse and an allocation on every varbind of every poll | `MibTests`, `ConfigurationTests` |
| Reverse lookup is longest-prefix: `…2.2.1.10.3` reads as `ifInOctets.3` | An instance is data, not schema — nothing defines it, and a merged stream of digits is illegible | `MibTests` |
| Coverage measured in **arcs**, never characters | A string prefix says `1.3.6.1.2.1.1` covers `1.3.6.1.2.1.11` — the system branch silently swallowing the interfaces branch | `ObjectReferenceCoverageTests` |
| Over 7,000 standard nodes embedded, plus optional runtime `.mib` parsing and compilation (`Fathom.Snmp.Mib.Runtime`) | Fast startup for standard MIBs with vendor MIB support when configured | `MibTests`, `SmiImportTests` |
| A vendor module is a set union (`mib.With(...)`) | Registries and load orders are state to get wrong | `MibTests`, `ConfigurationTests` |
| Sorted array + `FrozenDictionary`, not a trie | One ordering answers exact lookup, longest-prefix and subtree | **debugged**: `ifInOctets.3` = 1 probe; worst observed = 23, bounded by the branch, not the embedded corpus |

## Config & DI

| Capability | The field problem | Evidence |
|---|---|---|
| **The file is the tree** — one recursive binder | A schema per tier means adding a level to a deployment is an SDK change | `ConfigurationTests` |
| Depth decides the tier; the file never says so | A `Tier` key is a second source of truth, free to disagree with the shape it describes | `ConfigurationTests` |
| Binds `IConfiguration`, not a file format | JSON, YAML, env vars, Key Vault — a community string moves to a secret store with no SDK change | `ConfigurationTests` |
| Branches come back in **OID** order, not the provider's | Config keys sort as text, where `ifTable` precedes `system` and `1.10` precedes `1.9` | `ConfigurationTests` |
| A walk's page size is a key: `MaxRepetitions` at an environment, a scope, a target, a channel block or a policy's `Set`, cascading like `Timeout`, nearest wins, validated ≥ 1 | GETBULK's max-repetitions was reachable from code alone, yet it is a fact about a device's path, said once for a site | `ConfigurationKeyTests.A_walks_page_size_is_a_key_and_the_nearest_level_wins` |
| An agent's write grants are keys: `WriteCommunity` (`[Secret]`, redacted like `Community`) and `WriteUsers`, net-snmp's `rwcommunity`/`rwuser`, and `WriteCommunities` (one per CIDR network), applied by `SnmpWriteGrants` over whatever the agent serves; never wider than the read restrictions — a network `Communities` lists writes only with its own `WriteCommunities` entry | Write access was a constructor argument; a config that declares an agent declares who may write it | `ConfigurationKeyTests.An_agents_write_community_is_a_key`, `An_agents_write_community_is_refused_from_a_network_restricted_to_another_community`, `A_networks_write_community_writes_from_that_network`, `An_agents_write_users_are_a_key` |
| An agent serves a saved variable set: `Agents:<name>:Serves` names a file `SnmpVariableSet.ToJson()` wrote (`FromJson` reads it); a missing file is refused at startup | A capture served as a simulator needed code; now a file says it, and code-supplied state still works | `ConfigurationKeyTests.An_agent_serves_the_saved_variable_set_its_configuration_names`, `A_variable_set_round_trips_through_its_json` |
| The effective config, with sources: `fathom.GetEffectiveConfig()` gives every key in force with the provider that won it (`file <path>`, `environment variables`, `set in place`, `code`, `default`), descending through the Fathom host's base layer into the root a file was built into; secrets by their `[Secret]` classification through the host's redactor | "Why is this value what it is" is the first question about a layered config, and `GetDebugView` sees one root, not the Fathom host's layers | `EffectiveConfigurationTests.Every_effective_key_names_the_source_that_supplied_it`, `No_secret_leaves_in_either_view` |
| One target's settled words with their origin: `fathom.GetEffectiveSettings(name)` — the reach words carry their origins through `SnmpReach.Over`, a policy records the words it set, a watch why it is in force — `Get-FathomConfig -Target`, `fathom config show --target` | The cascade decides; the operator needs to see which level decided, from the composition itself rather than a second reading | `EffectiveConfigurationTests.A_targets_settled_words_name_their_origin_in_the_cascade`, `ConfigCommandTests` |
| `fathom config validate`: exit 0 for a config that composes, 2 with the validator's words | A deployment pipeline checks a file before it ships it | `ConfigCommandTests.Validate_answers_two_with_the_validators_words_for_one_that_does_not` |
| One config, four forms: a fluent chain (`FathomConfigExtensions`), YAML, JSON and a PowerShell hashtable bind to one options graph and export to one dictionary | The config is one thing; an operator writes it in whatever they have open, and the SDK proves the forms equal | `FathomConfigTests.A_configuration_written_fluently_in_yaml_in_json_and_as_a_hashtable_is_one_configuration` |
| `FathomHost` is the absolute root: a config in any form, realised — environment, plane, named channels, receivers, agents — validated first, disposed as one | A shell session or a script wants one object that is "the whole config, running"; an application with a container uses `AddFathom` | `FathomConfigTests.A_host_realises_the_configuration_whichever_form_it_arrives_in`, `Set-FathomConfig` |
| `builder.AddFathom()` on a host's builder: the host's own `Fathom` section with a writable layer over it, and `FathomHost.Over(host)`, the Fathom host over that host, borrowed — it never starts, stops or disposes it | A server writes its config through one provider — the API's `PUT /config/{key}`, an attached shell, code — and the tree follows; closing a console over a server never stops it | `FathomHostOverHostTests.A_list_written_over_the_hosts_own_replaces_it_whole` |
| Logging policy is a word at a level: a `Logging` block at any level — environment, scope, target, branch, named channel — sets a level, a level per kind, a level per provider for everything beneath, as the framework's own filter rules on `Fathom.{Kind}.{path}` | "This scope's wire at Trace to the file" is a line in the config; the longest prefix wins, a provider beats all, like every other word | `LoggingPolicyTests.A_configurations_logging_blocks_become_filter_rules_on_the_nodes_categories` |
| Every node logs under its own path; the poll logs its failed tick with its id; the wire logs PDUs and, at Trace, every varbind; the socket logs every datagram it drops | A silent failure is a design defect; an operator filters by id and by where in the tree | `LoggingPolicyTests`, `docs/EVENT-IDS.md` |
| Rules on the data are the plane's: `watch.Rules` in the config or `plane.Log(logger, rules)`, each a predicate over a fully stamped sample, raised once when it becomes true of an object and cleared once when it is over | "If this target's port is down for five minutes, warn" is one line, compiled at composition, judged once per sample however many readers | `AlertTests.A_port_that_stays_down_is_one_alert_and_one_clear` |
| `sample.Column("ifAdminStatus")`: what another column of the same row said in the same poll, in a rule, a filter or code; an alert on a port names it by `ifName` and `ifAlias` | A port somebody shut is down on purpose, and nobody knows port 5 as `ifOperStatus.5` | `AlertTests` |
| An agent is a sink: `SnmpTwin` keeps the latest sample per object and answers as a device would (`GetAsync`, `WalkAsync`, `SetAsync`), fed by any stream through `IFathomSampleSink` | One type is the proxy (fed by the plane), the simulator (fed from history) and a target's channel inside an environment (the network replayed with no socket) | `TwinTests` |
| `plane.Serve()` / `samples.Serve()`: one twin per target on its own socket, fed for as long as the stream runs | Managers read twins; each device sees one poll; a replay served is the network as it was | `TwinTests.A_stream_served_binds_one_endpoint_per_target_and_answers_over_udp` |
| The store reads history back as the stream it was: `ReadAsync(where)` oldest first, deserialized, with provenance; `Paced(clock)` replays at the recorded gaps | Replay is another source the same operators run over; a day replays in a fake second | `StoreTests.History_reads_back_in_order_as_the_deserialized_stream_it_was`, `DataPlaneTests.A_replay_paced_by_its_own_clock_waits_the_recorded_gaps` |
| The integration point: `FathomDataPlane`, over what the levels' `Variables` pull; every consumer DI hands it to shares the one poll, and a watch is a named view of it (`plane.Watch(name)`) that polls nothing | The tree is read once and multiplexed to a cmdlet, a store, a detector and an exporter, each on its own bounded channel | `ConfigurationTests.A_watch_section_is_one_shared_monitor_for_every_consumer` |
| A predicate written as text filters the stream at the plane: `plane.Where("Target == \"core-1\" && Value.ToInt64() > 1000")` | The hub parses once for every presentation layer — a cmdlet parameter, a query string, an alert rule — instead of each parsing its own | `DataPlaneTests.A_predicate_written_as_text_filters_the_stream_at_the_plane` |
| Everything done with the data is from the plane up: it is the stream, `Current`, and `Windows(width)` → `SnmpVariableSampleBatch` by the samples' own clock; the root stamps `Environment` so the record is flat | Acquisition below the plane stays dumb and stateless; the state analytics needs lives in one place | `DataPlaneTests` |
| Deserialization happens once, at the channel: a sample leaves it named, SMI-typed and defined by the MIB | Everything above works with the record, never with bytes, bare positions or a second lookup; `sample.Value.As<T>()`, `sample.ToString()` through the display hint | `MibChannelExtensions.WithMib`, `SnmpVariableSample.Definition`, `ConfigurationTests`, `VariableSetTests` |
| All the way down: `target.Variables["ifInOctets.1"]` is the branch covering it, and watching it polls that branch alone | Navigating to the leaf triggers the smallest exchange the protocol has, through the same pipeline as a read of the whole environment | `ConfigurationTests.A_targets_branches_are_indexed_by_what_they_cover` |
| Structure is a contract beside behaviour: `IFathomScope`, `IFathomTargetNode`, `IFathomEnvironment` over `IFathomNode` | An aggregator navigates by abstraction; a decorator keeps the tier it wraps and follows navigation | `ScopeTests.A_decorated_environment_keeps_its_tier_and_the_decoration_follows_navigation` |
| The environment is a type of its own, and the root (`FathomEnvironments`) is the top of the tree | `GetRequiredService<FathomEnvironments>()` reads as what it is; a root that is "a scope named environment" has no place to hang what only the root owns | `FathomEnvironment`, `FathomEnvironments`, `ScopeTests` |
| Variables add up: every level adds what it pulls to the levels above, an object named twice is still pulled once at the nearest level's words | "What should this device be asked" is set-valued — a device is a switch *and* PoE-capable *and* an edge device — so no level should have to know what the others said | `ConfigurationTests.A_levels_branches_are_added_to_the_ones_above_and_a_repeated_prefix_is_still_one_branch`, `The_environments_own_branches_reach_every_target_beneath_it` |
| Nothing is in force everywhere: a variable pulls beneath the level that says it, a policy holds where it is assigned, a sink receives what the watches naming it let through; a definition nothing names is said at start (1038), not refused | An unassigned definition silently in force everywhere did the opposite of what a network administrator meant; a central library assigned by a directory is still legitimate, so it is a warning | `WatchTests.A_variable_is_pulled_beneath_the_level_that_says_it_and_only_there`, `PolicyTests.A_policy_assigned_nowhere_is_in_force_nowhere_and_said`, `WatchTests.A_sink_no_watch_feeds_is_said` |
| A target declaring no branches reads everything | A target with no children can never answer — a dead node produced silently by a file that looks complete | `ConfigurationTests` |
| `AddFathom` registers one socket set, one corpus, one clock, one tree — and no scheduler | Per-target substrates undo the substrate; a scheduler outside the tree undoes the tree | `ConfigurationTests` |
| The root owns what `Build` created | A channel never disposes the shared exchange, so without an owner `await using` leaks the sockets | `FathomConfig` (CA2000) |

## Security & instrumentation

| Capability | The field problem | Evidence |
|---|---|---|
| A community string cannot reach a log **by construction** | A redaction rule can be forgotten at one call site; a type cannot. `ProtectedSecret` renders `***` and plaintext lives behind `Reveal()` | `LoggingTests` |
| One logging decorator, applied at any depth | Instrumentation threaded through five node types is five places to drift | `LoggingTests` |
| Logging never drains the stream it counts | It would turn every read in the SDK into a materialising one, from a component nobody thinks of as being on the data path | `LoggingTests` (1 of 500 produced) |
| An abandoned read still reports how far it got | Reported from a `finally`, not from a clean end | `LoggingTests` |
| Source-generated `LoggerMessage` | No boxing, no runtime format parsing, `IsEnabled` ahead of the work | `LoggingTests` |

## The composite as a collection

| Capability | The field problem | Evidence |
|---|---|---|
| A scope IS its targets — enumerable, `env["core-1"]`, `env.Scopes["dc-a"]` | A caller can reach a target's values but not the target; PHILOSOPHY's Audit 1 caught this exact miss once before | `ScopeTests` |
| `Where` returns a scope, so every verb survives narrowing and it narrows again | Otherwise every operation on "some of the environment" is written twice | `ScopeTests` |
| Narrowing **prunes**, keeping stamps and intermediate policy, and shares the nodes | Flattening loses the scope stamp; rebuilding the nodes doubles a poll rate | `ScopeTests` |
| A device's variables as an object: index by name, `Subtree`, `Diff` | Comparing two instants is otherwise a loop every caller writes | `VariableSetTests` |
| `GetSubtreeAsync` on the *interface* — a channel, a branch, a target or a scope | A verb on one rung is a verb the neighbouring rungs lack | `VariableSetTests` |
| Values typed by the MIB, not guessed | `SnmpValue.From(500u, null)` yields the *text* "500", which reads back as zero | `VariableSetTests` |

## The MIB tier

| Capability | The field problem | Evidence |
|---|---|---|
| `MibSubtree` is a collection: enumerate, index, children, narrow | "Which objects here can I write?" should be a `Where`, not a traversal | `MibNavigationTests` |
| `Subtree` is not `Where` | An arbitrary predicate over a tree has no root and no contiguity; prefix is what the wire can evaluate | `MibNavigationTests` |
| `mib.Modules["IF-MIB"]` | "What does IF-MIB actually define" has to be answerable | `MibNavigationTests` |
| Real `.mib` parsing at runtime; anchors resolve against the corpus | An operator with a vendor switch cannot be told to pre-compile an index | `SmiImportTests` |
| `AddSnmpMib` / `AddMibDirectory` / `AddMibModule`, composing in order | A MIB handed to each builder is a MIB each builder can get wrong | `MibRegistrationTests` |

## Configuration and DI

| Capability | The field problem | Evidence |
|---|---|---|
| **Zero** hand-written config keys | Every list of keys is a thing a contributor must remember, and rots (§2a) | `OptionsGraphTests` |
| A section that exists **has** a key (`FA1002`) and **is** composed (`CS8509`) | Both are compiler errors, not tests | fired on `channels:` during development |
| One graph, two faces: a verb and a file write the same rows | A projection between two shapes is a thing to forget | `OptionsGraphTests` |
| Validation names the path: `Fathom:Scopes:dc-a:Scopes:rack-3:Targets` | A typo should stop a deployment, not mute one device at 3am | `OptionsGraphTests` |
| Trim- and AOT-safe binding and validation | `IsAotCompatible` makes reflection a build error; annotations are read by generated validators, never by reflection | builds clean; `AnnotatedBoundsTests`; `tools/aot-smoke` publishes every AOT-compatible package and runs a refused bound |
| A name declared twice continues configuring that row | The `AddHttpClient` rule, enforced by the dictionary | `OptionsGraphTests` |
| `AsReadOnly`, `WithinSubtree`, composing | A write from a read-only channel is a change nobody authorised | `ChannelDecoratorTests` |
| Confinement **refuses**, never filters | A short answer is indistinguishable from a device with nothing to say | `ChannelDecoratorTests` |
| Several of everything in one container, minted per call | The `IHttpClientFactory` line between pooled handlers and minted clients | `ChannelDecoratorTests` |

## SNMPv3

| Capability | The field problem | Evidence |
|---|---|---|
| Engine discovery, once per (endpoint, user), then reused | Discovery is a round trip; doing it per request doubles every exchange | `V3ChannelTests` |
| Authentication and privacy end to end | v3 is what a modern environment actually requires | `V3ChannelTests`, RFC 3414 vectors in `UsmCryptoTests` |
| A time-sync Report is adopted and the request retried, once | An agent that reboots must not lock a manager out; a second refusal is one that will never agree | `V3ChannelTests` |
| Nothing an unauthenticated envelope says is believed — except the Reports an engine can only send unsigned | Adopting an unsigned clock lets one spoofed datagram plant a boots value and lock the manager out for good | `V3SnmpChannel` |
| Users named once in `security:`, referenced by targets | Several devices sharing an operator account should share one row, not repeat a passphrase per device | `V3ChannelTests` |
| The envelope is chosen from the target, once | Nothing above the factory should branch on version | `V3ChannelTests` |

## Traps and informs

| Capability | The field problem | Evidence |
|---|---|---|
| The receiver **is** the stream; a query over it is LINQ | No Open, no Start, no rule engine | `NotificationTests` |
| A `NOTIFICATION-TYPE` is a class, sent and received | The MIB already says what a trap carries; an OID and a varbind position in the caller's code is the MIB copied by hand | `TypedNotificationTests` |
| A second reader is refused, not served | Splitting traps between two readers is a wrong answer that looks like a working one | `NotificationTests` |
| Stamped at the socket, not at the reader | A burst that waited in the buffer must keep the times it arrived at | `NotificationTests` (fake clock advanced an hour) |
| A malformed datagram does not stop the listener | Otherwise anyone who can reach the port can silence every trap in the environment | `NotificationTests` |
| A v1 trap arrives in the v2c shape | RFC 3584's header fields exist only at the wire; a consumer should see one model | `NotificationTests` |
| v3 traps and informs are received, under the sender's engine and the receiver's | A trap's keys are localized to its sender's engine ID, which the receiver learns only from the datagram; what USM refuses must be counted and said, never delivered | `V3NotificationReceiverTests`, Net-SNMP 5.9.5 `snmptrap`/`snmpinform -v3` |
| Named receivers, bound once | A second bind fails, or worse succeeds and splits the traps | `NotificationCompositionTests` |

## Tables

| Capability | The field problem | Evidence |
|---|---|---|
| A walk becomes rows keyed by index, columns by name | The wire has no rows; counting arcs and hoping the vendor matched the RFC is what callers do instead | `TableTests` |
| The index is an OID, not an int | An address table is keyed by an address; a compound INDEX is several values | `TableTests` |
| `GetTableAsync<TRow>()` — the row type names its own table | A call site that names the type has already named the table | `TableTests` |
| Row records generated from the MIB module itself, with real enums | ASN.1 already describes classes and data, so the module is the declaration: no descriptor beside it to rot, and `ifOperStatus` reads as `Up` rather than as `1` | `GeneratedRowTests`, `TypedMibTests` (the compiled enum and record against the module on disk) |
| What the agent did not report is `null`, what it reported as another type is `null` and listed in `Unreadable` | A sparse row is normal, and a `0` nobody measured is a wrong reading | `MissingValueTests`, `GeneratedRowTests` |
| Octets are `byte[]` unless the module says they are text | A binary column read as text cannot be written back | `MissingValueTests` |

## Serving, and the loop it closes

| Capability | The field problem | Evidence |
|---|---|---|
| `captured.Serve()` — a snapshot becomes a device | A simulator, a test rig and a proxy should be one verb, not three subsystems | `ServeTests` (capture → serve → read → walk → typed table, over real UDP) |
| The RFC's dialects are the agent's to know | `noSuchObject` at v2c vs `noSuchName` at v1; `endOfMibView`; `notWritable` rather than a silent create | `AgentTests` |
| A wrong community earns **silence** | An error confirms the port is an agent and turns a guess into a probe | `AgentTests`, `ServeTests` |
| Access control skips *inside* the walk (RFC 3415) | Masking afterwards ends every walk at the first excluded subtree | `AgentTests`, `VacmTests` |
| VACM is a decorator around any agent | A new server concern should cost a decorator and one verb | `VacmTests` |
| One conversation, many readers | A fragile switch should answer one poller however many managers watch | `TwinTests.A_twin_fed_by_the_plane_is_the_proxy_and_readers_do_not_reach_the_device` (20 reads, poll count unchanged) |
| Bounded workers and a bounded queue | Under a flood the OS should drop datagrams, not the process grow until it dies | `UdpSnmpListener` |

## The tiers over the SDK

| Capability | The field problem | Evidence |
|---|---|---|
| A template derived from a walk, not from a vendor PDF | A hand-written template drifts from the environment; a derived one cannot | `TemplateTests` |
| A table exports as a **discovery rule** | A template with rows baked in stops being true the moment a port is added | `TemplateTests` |
| Counters export with `CHANGE_PER_SECOND` | A counter Zabbix does not know is a counter graphs as a line climbing for ever | `TemplateTests` |
| The rules the alert page teaches export as Zabbix triggers and import back: a name's beginning, a label, a counter's `Rate`, a `Column` of the same table, `IsUnreachable` | One rule stated once; what a trigger cannot say is refused by the rule's key with the reason | `ProjectionTests`, `TriggerTranslationTests` |
| Prometheus lookups label a series by name, not index | `ifInOctets{ifDescr="eth0"}` should come out of the module, not a relabelling rule | `PrometheusLookupTests` |
| History **mapped**, not blobbed | "What was this object on this device last Tuesday" should be an index seek | `StoreTests` |
| Every SMI type round-trips | A Counter32 stored as text is no longer a counter | `StoreTests` (8 theory cases) |
| Instants stored as UTC ticks | SQLite cannot compare or `ORDER BY` a `DateTimeOffset` at all | `StoreTests` |
| A cancelled stream still writes what it took | A shutdown that dropped its buffer loses the last minute on every restart | `StoreTests` |
| No retention rule means nothing is deleted | History lost to a default is not recoverable | `StoreTests` |
| Every cmdlet's verb approved **at compile time**; the manifest names exactly what compiled | An unapproved verb should not build, rather than warn at import; an export list that drifts is one nobody reviewed | `CmdletTests.The_manifest_exports_exactly_the_compiled_cmdlets` |
| The session's root is its Fathom host: one `FathomHost` per runspace, the empty config realised from the start, `Set-FathomConfig` replacing it, a closed runspace releasing its own | Two hosted sessions, jobs or parallel runspaces must not see or dispose each other's root; the module holds no static state | `CmdletTests.A_fresh_session_has_a_config`, `Two_runspaces_have_their_own_configs` |
| The host **is** the config (`FathomHost : IConfiguration`): a layer a new config builds on, a reload token, keys read by path | `New-FathomConfig -Path` over a file is the framework's own layering, not a merge written here | `CmdletTests.The_config_is_live` |
| The config is a configuration provider (`FathomConfigSource`): the dictionary tree held live, projected into paths the way the JSON and YAML providers project theirs, announcing its own changes | A hashtable is a source like a file, not a one-shot flatten; the framework's storage is flat, so the walk is the provider's job | `FathomConfigTests.A_write_to_the_host_re_binds_its_options_and_raises_its_token` |
| The host is writable: `fathom.Set(key, value)` writes a value or a whole section, binds the config strictly as it would then stand, restores it if refused, announces if not | An edit is a transaction against the config; a refused one changes nothing and names the key | `FathomConfigTests.A_section_written_as_a_dictionary_replaces_that_section`, `A_refused_write_changes_nothing`, `A_host_built_from_a_file_is_writable` |
| Everything that holds an `IOptionsMonitor` follows a write at once: a target written in is minted next call | The framework's own token reaches every consumer bound to the root | `FathomConfigTests.A_write_reaches_what_follows_the_configuration` |
| The noun cmdlets and `$config['…']` write the current host **in place**: `$config['Logging:Level'] = 'Warning'` leaves `$config` the same object with a new config | Modify on the fly, in real time, without disposing the root | `CmdletTests.Keys_written_through_the_config_write_it_in_place` |
| The tree follows its config: one subscription at the root, and composition is reconciliation — a target whose place and words are unchanged is the same node, kept running; a changed one is composed again; a gone one is disposed | No re-projection to call, nothing below the root subscribes; the tree's own shape says what changed | `ReloadTests.A_target_added_to_the_configuration_polls_into_the_running_stream`, `A_change_to_one_target_leaves_the_others_as_they_were` |
| The environment's monitor is a live merge: a cadence written into the config re-paces the running poll, a new target polls into the stream a reader already holds, a removed one stops while the rest keep their poll | A reader on the data plane is never restarted by a change | `ReloadTests.A_cadence_written_into_the_configuration_re_paces_the_running_poll`, `A_target_removed_from_the_configuration_stops_and_the_rest_keep_their_poll` |
| A write to the host reaches its tree, and a target written in place reads through the tree at once | The shell's `Add-SnmpTarget` is the tree changing under the operator's hands | `ReloadTests.A_write_to_the_host_reaches_its_tree`, `CmdletTests.A_target_written_in_place_is_in_the_tree_at_once` |
| The application's host is the Fathom host: `AddFathom()` with no arguments binds the host's own `Fathom` section, strict, validated on start, followed as the host reloads | An application never needs a Fathom host of its own; its config is the config | `HostingTests.A_host_binds_the_configuration_from_its_own_configuration` |
| What the config declares runs with the host: the plane watches, agents bind, receivers open at `StartAsync` | Polling is autonomous — it begins with the host, never with the first consumer | `HostingTests.What_the_configuration_declares_starts_with_the_host` |
| A variable written into a running config polls from the write, not from the first consumer's look | Found from the prompt: a watch written in place (then the pull) on a started Fathom host, ten seconds, zero ticks | `HostingTests.A_variable_written_into_a_running_configuration_polls_from_then_on` |
| Named things are keyed services: `[FromKeyedServices("uplink")] ISnmpChannel`, `[FromKeyedServices("core-1")] IFathomTargetNode`, agents and receivers by name, the config as `IConfiguration` keyed `Fathom` | The container's own way of saying "the one called X", from the live config | `HostingTests.Named_things_are_keyed_services` |
| Every node holds its own section of the config, live (`IFathomNode.Configuration`) | A node's words are read the way any config is read, typed on demand | `HostingTests.A_node_holds_its_section_of_the_configuration` |
| `FathomHost : IHost, IConfigurationManager` over the framework's own composition root, built empty, the console lifetime replaced; `Sources` layer live | A Fathom host in a shell or a test must not hook the process's signals | `HostingTests.A_fathom_host_is_a_host_over_a_configuration_manager`, `A_host_starts_what_its_configuration_declares` |
| A `-Path` config is watched: save it, and the session's tree follows | The same reload the framework gives a host's appsettings | `CmdletTests.A_configuration_file_is_watched_and_the_tree_follows_a_save` |
| Resilience at the exchange: `Retries` is RFC 3413's retransmit as Polly's retry (same bytes, same request id), `Breaker` leaves a silent device alone for the break, `Deadline` bounds a whole exchange; all three cascade from the environment down | Retries was dead on both paths before; a dead device should not be hammered every tick | `ResilienceTests` |
| A scope may `Discover` its targets: a service name resolved through config's `Services:` section, or a bare hostname, followed as the source changes | Targets by name, from where names live, arriving and leaving under a reader that is never restarted | `DiscoveryTests` |
| A meter per package, from the host's `IMeterFactory`: each poll tick's duration, failures included by error type; retransmits by target | The numbers the code already computed, on the host's exporter, isolated per container | `MetricsTests.A_tick_is_one_duration_and_names_its_device_only_when_asked` |
| The graph's annotations validate on every path, and the whole graph validates at start | `[Range]`/`[Required]` were inert; a typo should stop a start | `ResilienceTests.A_breakers_words_are_checked_like_any_others` |
| `Mibs:Directories` accepts globs (`cisco/**`, `**/*-MIB`) | A corpus the size of LibreNMS's is chosen by pattern, not by listing | `MibCorpusTests.The_librenms_corpus_imports_and_the_common_names_resolve` |
| The LibreNMS corpus — 4,835 vendor modules — imports whole, with a diagnostic per module that did not | Real MIBs, at scale, on the same loader a config uses | `MibCorpusTests` |
| One health check, `fathom`, under the host's health service: composed, and every watched target answering | The host's probe, not another endpoint | `FathomHealthCheck`; Configured sample layer 13 |
| Status readable at every layer: `FathomPoll` → `FathomMonitor.Status` (folded like `Current`) → `FathomDataPlane.Status` → `FathomHost.Status`; polls, answering, ticks, failures, last tick, last duration, last failure | The state of the layers beneath, at any time, with nothing subscribed; the same numbers the meter exports | `StatusTests` |
| The lab suite: six real net-snmp agents, a legacy-protocol agent, a real Zabbix 7.4 and Prometheus's own snmp_exporter generator and exporter from the repository's `compose.yaml` (profile `lab`), nightly and before every release in the `Lab` workflow, skipping anywhere else; the agent facts as one `AgentContract`, also run against in-process twins in every gate | What a served twin cannot prove: a sweep finding exactly the six, v3 on SHA/AES, MD5/DES and SHA-256/AES, net-snmp's own inform acknowledged, a Zabbix template imported, linked, polled and compared value by value | `tests/Fathom.Snmp.Integration.Tests` (`AgentContract`, `LabTests`, `ZabbixLabTests`, `PrometheusLabTests`) |
| The fluent config, top to bottom: one expression writes the whole graph, the host composes it, every policy word is read back from what carries it | The fluent face and the file are one graph, proven through a dictionary and back | Cookbook recipe 25; `FluentTests` |
| An inform nobody acknowledges is retransmitted with the same id and reported `false`, never thrown | The v2c and v3 senders caught the wrong exception and never retransmitted; found under the debugger | `SocketSetTests.An_inform_nobody_acknowledges_is_retransmitted_and_then_reported_false` |
| A Zabbix template Zabbix 7.4 accepts: `version` a string, every `uuid` shaped as version 4, the discovery rule on `{#SNMPVALUE}` | Found against the real importer, three refusals in a row | `TemplateTests.Every_uuid_is_shaped_as_version_4`; `ZabbixLabTests` |
| The exchange's sockets are dual-mode IPv6: an IPv6 agent and an IPv4 agent are read through the same substrate | IPv6 targets work; one socket set for both families, the platform's recommended shape | `AddressFamilyTests.An_ipv6_agent_is_read_through_the_same_substrate_as_an_ipv4_one` |
| Every socket prepared once (`SnmpSockets`): a four-megabyte receive buffer (`Exchange:ReceiveBuffer`, `SnmpListenerOptions.ReceiveBuffer`), the Windows UDP reset control off, exclusive address use on Windows | A burst of twenty thousand replies does not overflow the kernel's default buffer; a dark target does not throw on the receive loop | `ScaleTests` (longest tick 2 s to 60 ms) |
| `[::]` binds every unicast address of both families, each on a socket of its own family | One word serves the whole host | `SnmpSocketSet` |
| Two rows with identical words are two nodes with one key, and still reconcile | A reconcile that threw on a duplicate left the tree stale | `AddressFamilyTests.Two_rows_that_say_the_same_thing_are_one_device_and_still_reconcile` |
| Discovery resolves every name at once, sixty-four in flight | An environment of names resolves in seconds | `FathomDiscovery.RefreshAsync` |
| `fathom.host.udp.undelivered`: the kernel's own count of UDP datagrams it could not deliver, both families | The number that says whether the buffers fit the burst | `FathomMetrics` |
| The scale harness: an environment of thousands composed, polled and reconciled, every stage timed; twenty thousand with `FATHOM_SCALE=20000` | What does not scale is a number, not a feeling | `ScaleTests` |
| One socket per address: a listener or receiver bound to the unspecified address serves from every unicast address the host has, follows address changes, and replies by the socket the request arrived on | On a multi-homed host the reply leaves from the address it was asked on, which is the only reply a manager accepts | `SocketSetTests.A_listener_on_the_unspecified_address_serves_from_the_loopback_address_too` |
| Informs are acknowledged (RFC 3416 §4.2.7) by the socket they arrived on | A sender's inform to Fathom's receiver reports success instead of retransmitting into silence | `SocketSetTests.An_inform_is_acknowledged_so_the_sender_knows_it_arrived` |
| AES-CFB through `Aes.EncryptCfb`/`DecryptCfb`, the final partial block by the stream-mode argument | No hand-rolled cipher loop; the RFC 3826 vectors unchanged | `UsmCryptoTests` |
| A host name in the config resolves through discovery before the tree composes, re-resolves on the record's period and on `NetworkChange`, and a name that moves recomposes its node | Named targets work, and follow DNS | `NetworkTests.A_host_name_in_the_configuration_resolves_through_discovery` |
| `Discover: { Service: 10.0.0.0/28 }` sweeps a network: a target per host address, IPv4, no wider than /16 | A subnet is a scope's word | `NetworkTests.A_scope_that_names_a_network_has_a_target_per_address` |
| `Discover: { Service: arp://core-1, Networks: [10.40.2.0/24] }` makes the machines in core-1's ARP table and IPv6 neighbour cache targets, one each, beside `lldp://core-1` | A router knows who is on its networks when nobody there speaks LLDP | `ArpDiscoveryTests` |
| An agent's `Communities: { cidr: community }` is a community per source network, longest prefix first | RFC 3415's com2sec, from the configuration, as a decorator | `NetworkTests.A_community_can_be_the_source_networks` |
| `Rate` (exchanges a second) beside `InFlight`; both share one `PartitionedRateLimiter` per container keyed by the target | A limit is the device's, whoever holds the channel | `NetworkTests.A_targets_rate_spaces_the_exchanges_to_it` |
| `Test-SnmpTarget` and `SnmpProbe.ProbeAsync`: a ping, then one read through the container's factory | The first two questions about a device, answered as the tree would ask them | `BufferingTests.A_probe_says_whether_the_agent_answers`; `CmdletTests.Test_SnmpTarget_says_whether_the_agent_answers` |
| `Logging: { Buffer: Debug }` holds a node's kinds in the host's global log buffer; a poll failure flushes it | The wire trace that led to a failure is emitted; a tick that went fine costs no log | `BufferingTests.A_buffered_kind_is_held_and_a_failure_lets_it_out` |
| The Service sample: the generic host with `AddSystemd`, `AddWindowsService`, `AddKeyPerFile`, a unit with `Type=notify` and `LoadCredential=` | Fathom as a service is the worker-service shape, nothing of Fathom's | `samples/Service`; `how-to/run-as-a-service.md` |
| One client span and one `snmp.client.operation.duration` per operation a channel is asked for, at v1, v2c and v3; `snmp.client.retransmits`; an engine nobody hosts reports too | A walk is one thing a caller asked for, however many requests it took, and a failed one is a duration with its `error.type` | `ClientTelemetryTests` |
| One server span and one `snmp.server.operation.duration` per request an agent answers, over UDP, TCP, TLS and DTLS; `snmp.server.rejected` with why; `snmp.notification.sent`, `.received` and `.dropped` with a span at each end | The serving side is measured as the asking side is, and a flood of refused messages is a number, not a silence | `ServerTelemetryTests` |
| A TCP, TLS or DTLS session is a trace of its own that its operations link to, with `snmp.session.active` and `snmp.session.setup.duration` | A session outlives the operation that opened it, so it is nobody's child | `ServerTelemetryTests.A_session_is_a_trace_of_its_own_that_its_operations_link_to` |
| `AgentX get`… spans on both sides of AgentX, with `fathom.agentx.dispatch.duration` | Which subagent a slow request waited on | `TelemetryTests.What_a_request_asks_of_a_subagent_is_a_span_on_each_side` |
| The reference page lists exactly the spans and instruments there are, and a loopback run emits every SNMP one | A dashboard written from the page works | `TelemetryCatalogueTests` |
| `fathom.plane.readers` as an up-down counter | The plane's readers, read at collection | `FathomEnvironmentMetrics.Readers` |
| `Chunk(size, interval)` on a stream of samples: the BCL's `Chunk` with a time limit -- a chunk goes when it is full or when the interval passes, and what it holds goes first when the stream ends or is cancelled | A writer never sits on its last few samples, and a service that stops still writes its last minute; the store writes through it | `ChunkTests.Cancelled_it_hands_over_what_it_holds_and_then_ends_as_cancelled` |
| A failure is an answer: a read across a scope, or a poll's tick, answers a target that could not be read with one `SnmpVariableSample` per object asked whose `Failure` says why, and goes on with the rest; a read of one target still throws | A dark device no longer ends a read of fifty, and a reader can tell a device that failed from one that was silent | `FailureAsDataTests.A_read_across_targets_answers_for_every_target_and_says_which_could_not_be_read` |
| A plane reader that falls behind loses its oldest samples, never a poll, and every one is counted: `DroppedCount` on the plane, `fathom.plane.dropped` on the meter, event 1032 when it falls behind and 1033 with the count once it has caught up | A slow sink costs itself samples and says how many | `ReaderDropTests.A_reader_that_falls_behind_is_left_the_newest_and_every_sample_it_lost_is_counted` |
| A plane reader holds a whole estate's tick: up to 1,048,576 samples unless `WithBuffer(n)` or a sink's `Buffer` says otherwise, and a stopping host gives each sink what was waiting | One table of a 200-port switch is 4,200 samples in one tick; at 1,024 the history lost most of them | `SinkTests.A_busy_sink_loses_nothing_of_a_large_devices_tick`; `SinkTests.Stopping_the_host_writes_what_was_waiting_for_the_sink` |
| A write over HTTP never sends a held community anywhere new: `403` unless the write says that community itself, whichever key would do it | SNMPv2c sends the community in clear text, so an address was a way to read what `GET /config` withholds | `EndpointTests.A_write_over_http_sends_no_held_community_anywhere_new` |
| The breaker's state readable per target: `IFathomCircuit` carried by the resilient exchange, both channels, every decorator and the logging wrapper; `FathomTargetNode.Circuit`; folded as `Broken` in the status | A layer above can see which targets are being left alone, and why a read was refused | `StatusTests.A_target_left_alone_by_its_breaker_is_counted_as_broken`; `ResilienceTests` |
| An `ActivitySource` and a meter per package, named after it: a trace per poll tick with a client span per operation beneath it, and a span for each identification, exploration, recomposition, discovery, config reload and MIB import | One trace is one tick and its retransmits, never the request that started the poll; the host's `AddSource("Fathom.Snmp.*")` is the whole setup | `TracingTests` |
| State the tree holds, observed: `fathom.targets`, `snmp.client.active_requests` | Read at collection | `FathomEnvironmentMetrics.Targets`, `ClientTelemetryTests.A_request_is_active_while_it_waits` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` makes `fathom` send each command's spans, metrics and log to a collector | The command line is the application, so it owns the exporter; the libraries reference none | `TelemetryExportTests` |
| A MIB compile is a span and a duration (`fathom.mib.compile`) | The slowest thing a start does, and the one most likely to fail on someone else's text | `MibAssemblyCompilerTests.A_compile_is_a_span_and_a_duration_named_for_the_package` |
| `Telemetry: { PerDevice: true }` tags the poll and client metrics with the device; off by default | A series per device is what a large estate's exporter cannot keep; spans, logs and the status name it anyway | `MetricsTests.A_tick_is_one_duration_and_names_its_device_only_when_asked` |
| The corpus follows its directories: `Mibs:Follow` (on), `Mibs:Settle`; a module written into a named directory is imported after the files settle and the tree composes over the new names | A vendor MIB dropped in reaches a running reader, through the same reconcile a config change takes | `MibFollowTests` |
| A target's `InFlight` word: the concurrency limiter at the exchange, inside the deadline, queued oldest first; cascades from the environment down | An agent that chokes on parallel PDUs is given them a few at a time | `BoundsTests.A_targets_in_flight_word_bounds_what_is_outstanding_and_queues_the_rest` |
| `Fathom:Exchange` sizes the substrate (`Sockets`, `InFlight`, `Queue`) from the config; a registration in code wins | The substrate's bounds are a deployment's words, not a constant | `BoundsTests.The_substrate_is_sized_by_the_configurations_exchange_words` |
| Generated leaf validators from the annotations (breaker, channel, discover, exchange), placed by the hand-written walk | A range is stated once, on the property; the failure still says where | `BoundsTests.A_bad_exchange_or_channel_word_is_refused_where_it_is` |
| The USM engine cache is bounded by time: a target not spoken to for an hour is forgotten | A churning environment does not accumulate engines forever | `BoundsTests.An_engine_not_spoken_to_for_the_retention_is_forgotten` |
| `AddFathom` registers the erasing redactor for `[Secret]`; event 1306 logs a target's wire words as tags through a tag provider, never its credentials | A host that enables redaction needs no mapping of its own | Configured sample; `ExchangeLog.Opened` |
| `FathomDataPlane.Select(string)` beside `Where(string)`, on a pinned Dynamic LINQ config | A query string or a rule asks for a shape; text constructs nothing and reaches no indexer | `FathomPredicates.Project` |
| Events 1008 and 1009 say what a change did — targets, polls started, stopped, kept — or that the tree could not follow it and stands as it was | A live tree that changes silently is one nobody can operate | `docs/EVENT-IDS.md` |
| `-Interval 30` is thirty seconds; `30s`, `5m`, `1h`, `00:00:30` all bind | PowerShell makes a bare number ticks and a bare string days | `CmdletTests.A_duration_with_its_unit_binds_anywhere_in_the_configuration` |
| A misspelled key is refused at `Set-FathomConfig`, naming it | The binder's default is to ignore what it does not know, which watches nothing silently | `CmdletTests.A_typo_in_the_configuration_is_refused_naming_the_key` |
| Reads are pipe-native: `-Target` takes a name in the host, an address, a target or a tree node, by value or by property name, so `(Get-FathomConfig).Environments \| Get-SnmpValue -Object sysName.0` reads the tree | The pipeline is the fan-out; the module adds none | `CmdletTests.The_tree_pipes_into_a_read`, `A_target_named_in_the_config_reads_through_the_config` |
| Tab completes the config's keys, the host's targets and the MIB's names, each with a tooltip | Completion doubles as documentation | `CmdletTests.The_shell_completes_keys_targets_and_names` |
| `Import-SnmpMib` is a word in the config (`Mibs.Modules`), realised again; files pipe in from `Get-ChildItem` | What the session resolves is what its config says, and `Get-FathomConfig` shows it | `CmdletTests.Import_SnmpMib_is_a_word_in_the_configuration` |
| `Set-SnmpValue` asks first (`ConfirmImpact.High`) | It changes a production device | `CmdletTests` (`-WhatIf`) |
| A read is minted by the Fathom host's channel factory over its one socket set, with its MIB and logging policy | A socket set per invocation runs a busy host out of ports; a read from the shell is the read the tree makes | `SnmpCmdletBase` |
| `fathom get/walk/table/set/trap/probe/describe/resolve/identify/watch/template/compare/record/serve/config/secret/mib/completion`, named for the task and mirroring the module's cmdlets, on System.CommandLine with help and examples per command | Self-explanatory beats familiar: a command and an option say what they do, and one vocabulary serves the shell and the terminal | `CliTests`, `RemovedSpellingTests` |
| `fathom set` asks on a terminal, `--yes` writes without asking, `--what-if` sends nothing; a script without `--yes` is told about it | It changes a production device, as `Set-SnmpValue`'s High impact says | `SetTests` |
| `fathom set` on a scope writes every device beneath it: each is asked about, tried, and answered for; a failure is a line, a count and exit 6 | A write targets what is beneath it, and a device left out must not read as written | `SetTests` |
| A v3 passphrase comes from `FATHOM_AUTH_PASSPHRASE`/`FATHOM_PRIV_PASSPHRASE` or a hidden prompt, never an argument | Shell history and the process list keep what is typed on a command line | `V3Tests`, `RemovedSpellingTests` |
| `--output text\|table\|json\|csv` on every command that answers | A terminal reads text, a program parses JSON, a spreadsheet takes CSV — the same records | `OutputTests` |
| Exit **1** for a device, **2** for a wrong command | A script must tell "the switch is down" from "I typed it wrong" | `CliTests` |
| A v3 *agent* — one listener answering both versions | USM is an envelope, not a second agent | `V3ServerTests` |
| Credentials from a file, a directory, systemd or the kernel keyring | Where secrets live is a deployment's choice, not the SDK's | `UsmUserStoreTests`, `SnmpGraphUsmUserStore` |

## Encoding (carried across unchanged)

| Capability | Evidence |
|---|---|
| Zero-copy BER over spans; a value is a slice of the datagram | `Fathom.Snmp.Asn.Tests` |
| OID root packing, base-128 arcs, length pre-computation | `BerCodecTests`, `OidRootPackingTests` |
| Message round trips, SMI types, DISPLAY-HINT, USM, v1→v2c trap translation | `Fathom.Snmp.Wire.Tests` |

---

## Not yet built

See the wiki's [Roadmap](https://github.com/schroeder247/fathom/wiki/Roadmap) and the docs'
[Limits and known issues](../docfx/articles/reference/limits-and-known-issues.md) for the current list of open items
(`usmUserTable` cloning/row creation/reading, serving the `vacm*` MIB tables, RFC 3584 community-to-context mapping,
DTLS 1.3 / RFC 9147, SSH Transport Model / RFC 5592, and distribution/signing). Closed-loop telemetry throttling was
deferred deliberately.

There is deliberately **no fan-out and no ambient `Samples` stream**. The archive had both because its
watcher was one hot stream many readers shared. Here, *Fan-out* is a row in the must-never-be-written table
and the SDK is a faucet: a second consumer calls `Watch` again and gets its own buffer over the one poll of those
objects (`FaucetTests`, `EveryLevelTests.Watchers_of_one_object_share_one_poll`).
