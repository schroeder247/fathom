# Feature catalogue

The catalogue itself lives beside the code, where the tests that prove each row live:
[`docs/FEATURES.md`](https://github.com/schroeder247/fathom/blob/main/docs/FEATURES.md).
Every row there names a real test, and the count of green tests is pinned per test project with
`--minimum-expected-tests`, so a deleted test is a deliberate edit rather than a silent shrink. This page is
the map of that catalogue: what each section covers and which page teaches it.

| Section of the catalogue | What it proves | Read |
| --- | --- | --- |
| The layers | one `SnmpEngine` per process owns the sockets, the engine ID, the v3 peers and each target's pipeline; channels and module clients are cheap views of it, and a client owns nothing; `AddSnmp().AddClient<T>()` injects a channel and a client per declared device, keyed by name, with no tree; `AddFathom()` lifts the same devices into the tree; each package references only those below it | [One engine, cheap clients, one graph](../concepts/layers.md), [Tutorial: build with the parts](../parts/index.md) |
| The composite | one interface at every tier; commands travel down and are refined by each node; data travels up as the merge of the children's streams; the depth you call at is the blast radius; stagger is a width at the declaring level and an offset per child; provenance stamped on the way up | [Composition](../concepts/composition.md), [The model](../concepts/model.md) |
| Polling | a node polls on its own heartbeat (`PeriodicTimer` on the container's `TimeProvider`); a slow read never overlaps itself; a failed tick says so to its readers, a failure for each object asked, and is asked again; a read across a scope answers a target that failed the same way and goes on; `Current` is true with no reader; readers attach and detach without restarting a poll; status folds up the tree | [How watching works](../concepts/watching.md) |
| The wire | one socket set demultiplexed by request id and source address; retransmit as the framework's retry (same bytes, same id); breaker, deadline, in-flight and rate per target, shared by every channel to it; dual-mode IPv6; prepared sockets; one socket per address for a listener; informs acknowledged | [Add resilience](../how-to/resilience.md), [Scale an environment](../how-to/scale-an-environment.md) |
| Names | the MIB corpus: names to OIDs and back, `Describe`, subtrees, modules; imports from directories and globs; the LibreNMS corpus imports whole; the corpus follows its directories | [The MIB and names](../concepts/mib-and-names.md) |
| The composite as a collection | a scope IS its targets (`env.Targets["core-1"]`, `env.Scopes["dc-a"]`); `Where` returns a scope that narrows again, pruning rather than flattening; a device's variables as an object (`Subtree`, `Diff`); `GetSubtreeAsync` on the interface at every rung; values typed by the MIB | [Composition](../concepts/composition.md), [The model](../concepts/model.md) |
| The MIB tier | `MibSubtree` as a collection; `Subtree` is not `Where`; `mib.Modules["IF-MIB"]`; real `.mib` parsing at runtime with anchors resolved against the corpus; `AddSnmpMib` / `AddMibDirectory` / `AddMibModule` composing in order | [The MIB and names](../concepts/mib-and-names.md), [MIBs as types](mibs-as-types.md) |
| Configuration and DI | one graph, four forms (verbs, a file, a hashtable, the host's configuration); strict binding; generated leaf validators; the tree follows its configuration, discovery, and the corpus through one reconcile; keyed services for channels, receivers, agents and the configuration; a host's own configuration written through the context over it (`builder.AddFathom()`, `FathomContext.Over`) | [The configuration file](config-file.md), [Composition](../concepts/composition.md) |
| Security and instrumentation | USM users, engine discovery, the bounded engine cache; communities per source network; VACM; redaction of what the taxonomy marks secret; the meter, the activity source, the health check, log buffering; the readable status at every layer | [Security](../concepts/security.md), [Diagnostics](diagnostics.md) |
| SNMPv3 | authNoPriv and authPriv over the same channel interface; a wrong passphrase refused; a report handled | [Use SNMPv3](../how-to/snmpv3.md) |
| Traps and informs | a receiver that is a stream; a sender that retransmits an inform until acknowledged; net-snmp's own tools against the receiver in the lab | [Send and receive traps and informs](../how-to/traps-and-informs.md) |
| Tables | a walk shaped into rows by the MIB; typed rows through `IMibRowBound<TRow>` | [Walk a subtree and read tables](../how-to/walk-and-tables.md) |
| Serving, and the loop it closes | a variable set served as an agent; a twin that follows a target; the plane served as one twin per target | [Serve an agent](../how-to/serve-an-agent.md) |
| AgentX (RFC 2741) | an agent as the master snmpd's subagents register with; an agent served into another master as a subagent; the AgentX MIB (RFC 2742) and sysORTable from the subagents' capabilities | [Extend an agent with AgentX](../how-to/agentx.md) |
| The tiers over the SDK | the CLI, the PowerShell module (`Set-FathomContext` and friends), the templates (Zabbix, Prometheus), the Service sample, the lab against real agents and a real Zabbix | [Quickstarts](../get-started/quickstart.md), [Verify in Zabbix](../how-to/verify-in-zabbix.md) |
| Encoding | BER, the SMI types, the v3 envelope: carried across unchanged, with `System.Formats.Asn1` as the differential oracle | [RFC conformance](rfc-conformance.md) |
| Not yet built | the honest list, with each item's reason | [Roadmap](https://github.com/schroeder247/fathom/wiki/Roadmap), on the wiki |

A claim marked **debugged** in the catalogue was checked in a debugger session that stopped inside the
library and read its frames, not inferred from a passing assertion.
