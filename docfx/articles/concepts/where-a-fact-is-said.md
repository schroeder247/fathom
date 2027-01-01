# Where a fact is said

A manager asks five questions about a device, and the whole of Fathom's config is their answer:

- **How do I reach it?** An address, a version, a credential, a timeout.
- **What do I collect from it, and how often?** Objects, and a cadence.
- **Which of what is collected do I care about, and where does it go?** A view of the samples, and its sinks.
- **What must be true of it, whatever its row says?** A credential a class of device must use; a cadence a
  class of device must keep; a device that must not be polled at all.
- **Which devices does this operation touch?** One, some, all of them.

They are genuinely independent, and every network monitoring product that has lasted keeps them apart:
PRTG's tree and its sensors, Zabbix's host groups and its templates, Icinga's zones and its `apply` rules,
Azure Monitor's resource hierarchy, its data collection rules and its policy assignments. Fathom's config
has the same three layers under one root, and this page is about which layer a fact lives in, and why the
answer is never in doubt.

## The rule the protocol already states

SNMP settled this, and it settled it twice in one table. `SNMP-PROXY-MIB` carries two objects for choosing
where to forward a message: `snmpProxySingleTargetOut`, a scalar, *"only used when selection of a single
target is required"*, and `snmpProxyMultipleTargetOut`, a tag, *"only used when selection of multiple targets
is required"*. Same row, two objects, chosen by whether the answer must be singular. `SNMP-TARGET-MIB` does
the same across two columns of a target's row: credentials arrive through `snmpTargetAddrParams`, a single
name pointing at one parameter set; grouping arrives through `snmpTargetAddrTagList`, a list.

> **A fact whose answer must be singular gets exactly one source. A fact whose answer is a union gets as many
> sources as care to speak.**

In C# the type says which is which: a scalar property is single-sourced, a collection composes.

## The three layers

| Layer | Answers | Precedence |
| --- | --- | --- |
| `Environments` — the tree | how a device is reached: address space, credential, version, timeouts; and, in its `Variables`, what every device beneath is asked and how often | the nearest level wins; variables add up |
| `Watches` — the subscriptions | which samples a consumer sees, the sinks they feed, the rules on them | none: a watch polls nothing, so it has no word to compete with |
| `Policies` — enforcement | what must hold, whatever the row said | over the tree, root first, the nearest assignment last |

They are strictly ordered, and each answers a different question, so no two of them can produce two values
for one word. That is the whole of it: **the tree gives reach and says what to pull, a watch subscribes, a
policy enforces.** Nothing is in force everywhere by default: a definition is in force where a level names
it, and one no level names is said at start (warning 1038).

## The tree says where a device is, and how it is reached

An [environment](../reference/config-file.md#environments) is an address space: a customer, a VRF, a site
behind its own management network. Two environments may both hold `10.0.0.1`; a device's identity is its
environment, its address and its credential. A [scope](../reference/config-file.md#scopes) is a site
inside one where the same reach applies — a region, a building, a wiring closet. Scopes may nest when reach nests (or
be written flat as `region/site`), with the nearest level winning; grouping by role, vendor or class of device belongs
to a tag or a policy, not to deeper nesting. A target sits in exactly one place, which is what makes "how do I reach
this device" have exactly one answer:

| Section | Cardinality & pattern | Purpose |
| --- | --- | --- |
| `Resilience:` | define once at root, assign by name (`Resilience: [name]`) on an environment, scope, target, or policy | named Polly pipelines (`Retry`, `Timeout`, `CircuitBreaker`, `RateLimiter`) |
| `Secrets:` | define once at root, reference anywhere with `secret://store/path` | external vaults and OS secret stores |
| `Targets:` | top-level shorthand folded into `Environments:default` | devices without declaring an explicit environment |
| `Security:`, `Mibs:`, `Exchange:`, `Logging:`, `Identify:`, `Telemetry:`, `Api:`, `Agents:`, `Receivers:` | process-wide sections | shared runtime settings, served agents, receivers, and HTTP surface |

# [C#](#tab/csharp)

<!-- snippet: where-a-fact-is-said-tree -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("acme", acme => acme
        .WithTimeout(TimeSpan.FromSeconds(5))
        .Scope("hq", hq => hq
            .WithCommunity("hq-ro")                    // everyone here answers to this ...
            .WithTimeout(TimeSpan.FromSeconds(2))      // ... in two seconds
            .Target("core-1", "10.40.1.1")
            .Target("core-2", "10.40.1.2", core2 => core2.WithChannel(channel => channel.WithTimeout(TimeSpan.FromMilliseconds(500))))));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: where-a-fact-is-said-tree -->
```yaml
Fathom:
  Environments:
    acme:
      Timeout: 00:00:05
      Scopes:
        hq:
          Community: hq-ro             # everyone here answers to this ...
          Timeout: 00:00:02            # ... in two seconds
          Targets:
            core-1: { Address: 10.40.1.1 }
            core-2: { Address: 10.40.1.2, Channel: { Timeout: 00:00:00.5 } }
```

---

The nearest level that speaks has the last word, so core-1 takes two seconds from `hq` and core-2 takes
half a second from its own row. This is CSS, and it is unambiguous only because there is one path from the
root to each target. What the tree never does is *select*: a scope holds the devices in it, it does not
describe them by rule. Selecting is what the other two layers do.

## A variable says what to collect; a watch, what to look at

A [variable](../reference/config-file.md#variables) is a data collection rule: objects and a cadence, said on
a level of the tree, pulled from every device beneath it. A [watch](../reference/config-file.md#watches) is a
subscription: declared once by name, it is a view of the samples the variables pull — narrowed by its
`Where`, feeding the sinks it names, carrying rules on the data — and it polls nothing.

# [C#](#tab/csharp)

<!-- snippet: where-a-fact-is-said-watches -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("acme", acme => acme
        .Variable("sysUpTime", system => system.WithObjects("sysName").WithInterval(TimeSpan.FromMinutes(5)))         // every target in acme pulls these
        .Scope("hq", hq => hq
            .Variable("ifHCInOctets", wan => wan.WithObjects("ifHCOutOctets").WithInterval(TimeSpan.FromSeconds(10))))) // hq's targets pull these too
    .Watch("core-ifs", ifs => ifs.Where("Object.Name == \"ifOperStatus\" && Scope == \"hq\""));  // a subscription: never polls
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: where-a-fact-is-said-watches -->
```yaml
Fathom:
  Environments:
    acme:
      Variables:
        - { Objects: [sysUpTime, sysName], Interval: 00:05:00 }            # every target in acme pulls these
      Scopes:
        hq:
          Variables:
            - { Objects: [ifHCInOctets, ifHCOutOctets], Interval: 00:00:10 }   # hq's targets pull these too
  Watches:
    core-ifs: { Where: 'Object.Name == "ifOperStatus" && Scope == "hq"' }   # a subscription: never polls
```

---

**Its cadence is the item's.** A variable that names an `Interval` is pulled at it from every device beneath
its level; the tree's `Interval` words are the default for a variable that names none — exactly as a device's
polling interval is the default for a sensor that has no word of its own. A watch has no cadence: it sees
the samples when they arrive.

## A policy says what must hold

A [policy](../reference/config-file.md#policies) is a condition and an effect: *if the device is this, then
this must hold*. Azure Policy's shape, in SNMP vocabulary. A **definition** is declared once at the root; an
**assignment** is a word at a node in the path — `Policies: [v3-for-core]` on an environment, a scope, a
target or a variable — and a definition assigned nowhere is in force nowhere, which the start says (warning
1038) so a typo in an assignment does not pass for a policy quietly off.

# [C#](#tab/csharp)

<!-- snippet: where-a-fact-is-said-policies -->
```csharp
FathomConfig config = new FathomConfig()
    .AddUser("ops", AuthProtocol.HmacSha256, "auth-pass-1234", PrivProtocol.Aes128, "priv-pass-1234")
    .Policy("v3-for-core", policy => policy.Where("Tag(\"role\") == \"core\"").Modify(set => set.WithUser("ops")))
    .Policy("cisco-detail", policy => policy.Where("Tag(\"vendor\") == \"cisco\"").Append(add => add.Variable("cpmCPUTotalTable")))
    .Policy("no-v1", policy => policy.Where("Version == \"V1\"").Deny())
    .Environment("acme", acme => acme
        .Assign("no-v1", "cisco-detail")                                     // a policy is in force only where it is assigned
        .Scope("hq", hq => hq
            .Assign("v3-for-core")
            .Target("lab-1", "10.40.9.1", lab1 => lab1.Exempt("no-v1"))));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: where-a-fact-is-said-policies -->
```yaml
Fathom:
  Security:
    Users:
      - { Name: ops, Auth: HmacSha256, AuthPassword: auth-pass-1234, Priv: Aes128, PrivPassword: priv-pass-1234 }
  Policies:
    v3-for-core:  { When: Tag("role") == "core",   Effect: Modify, Set: { User: ops } }
    cisco-detail: { When: Tag("vendor") == "cisco", Effect: Append, Add: { Variables: [ { Objects: [cpmCPUTotalTable] } ] } }
    no-v1:        { When: Version == "V1",          Effect: Deny }
  Environments:
    acme:
      Policies: [no-v1, cisco-detail]       # a policy is in force only where it is assigned
      Scopes:
        hq:
          Policies: [v3-for-core]
          Targets:
            lab-1: { Address: 10.40.9.1, Exempt: [no-v1] }
```

---

The condition is over the device — its name, its address (`In("10.0.0.0/8")`), its labels
(`Tag("role")`), its version. The effects are Azure's: **Modify** a word (credential, version, wire words,
cadence), **Append** labels or variables, **Deny** the device, **Audit** a match. A policy applies
over whatever the tree settled, root first, so the nearest assignment speaks
last; a node beneath an assignment may `Exempt` itself.

A policy may also react to what a device *reports*. `Observed` is a condition over a sample —
`Object.Name == "ifOperStatus.1" && Value == 2` — and a policy that states one is armed at the
devices its `When` selects and applied by the data plane: from the sample that matches, the device is polled
at the policy's cadence, with its variables, or not at all, until a later sample of the same object does not
match and `Holds` has passed. The device that reported it changes; its neighbours do not. This is the
Polly shape at the device rather than the wire: the fact is still stated once, at the root, and the plane
carries it to where it was seen.

## A device says what it is

Before anything is walked, a device describes itself (RFC 3418): `sysObjectID` names the product and
`sysORTable` lists the modules the agent implements. `root.IdentifyAsync()` asks every device once, composes
the tree again with the answer on each target, and from then on a condition reads it as a fact the device
stated rather than a label an operator typed:

# [C#](#tab/csharp)

<!-- snippet: where-a-fact-is-said-identity -->
```csharp
FathomConfig config = new FathomConfig()
    .Policy("lldp-detail", policy => policy.Where("Implements(\"LLDP-MIB\")").Append(add => add.Variable("lldpRemTable")))
    .Policy("cisco-memory", policy => policy.Where("Identity != null && Identity.Enterprise == 9").Append(add => add.Variable("ciscoMemoryPoolTable")))
    .Environment("acme", acme => acme.Assign("lldp-detail", "cisco-memory"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: where-a-fact-is-said-identity -->
```yaml
Fathom:
  Policies:
    lldp-detail:  { When: Implements("LLDP-MIB"),                       Effect: Append, Add: { Variables: [ { Objects: [lldpRemTable] } ] } }
    cisco-memory: { When: Identity != null && Identity.Enterprise == 9, Effect: Append, Add: { Variables: [ { Objects: [ciscoMemoryPoolTable] } ] } }
  Environments:
    acme: { Policies: [lldp-detail, cisco-memory] }
```

---

`Implements`, `Vendor` and `Model` are members of the target, so they sit in the same grammar as `Tag` and
`In`. Zabbix's "link a template by `sysObjectID`" is an ordinary `Append` here.

## Topology is a query

An environment is an address space; what devices report about each other is a view over typed tables
([MIBs as types](../reference/mibs-as-types.md)), called at whatever scope is the blast radius — `root` is
`fathom.Environments`, and `acme` is `root["acme"]`:

<!-- snippet: where-a-fact-is-said-topology -->
```csharp
IReadOnlyList<SnmpNeighbor> heard = await acme.Targets["core-1"].NeighborsAsync();   // who is on each port, and how they are reached
IReadOnlyList<SnmpLink> links = await acme.LinksAsync();                             // every device's neighbours, joined to the devices of the scope
int devices = await root.ExploreAsync(hops: 2);                                      // follow the cables: neighbours become targets
```

No node holds the topology and nothing manages it: `LinksAsync` is LLDP-MIB's remote table joined to the
chassis ids the scope's own devices claim, and `ExploreAsync` is `Discover: lldp://seed` fed by the same read, or `arp://seed` fed by the seed's ARP table.

## Variables add up

"What should this device be asked" is a set-valued question, so it follows the other half of the rule. A
level **adds** the variables it names to the ones the levels above name, an object named at more than one
level is still pulled once and takes the nearest level's cadence, and a union cannot express subtraction. An
object a device does not implement answers `noSuchObject` and costs one exchange.

## Selection is not assignment

`env.Targets["core-1"]`, `env.Scopes["dc-a"]` and `env.Where(t => t.Tag("role") == "core")` all produce a set of
targets to operate on. The depth you call at is the blast radius, and a narrowed view shares the very same
target nodes — it owns none of them, so disposing it disposes nothing, and narrowing never doubles a poll
rate. But none of these *state* anything. They choose what a read, a walk or an observation touches, and
then they are gone. A variable or a policy is the opposite: it states a fact where it is said and leaves.

## What follows from all of this

- A device's reach has one answer, so two connection profiles for one device is not a hard case; it is a
  second device (a second credential against one agent is a second conversation, the way `community@vlan`
  is on a real switch).
- Nesting carries reach and nothing else. Cadence by role, credentials by vendor, a device that must not be
  polled — each has a layer, and it is never the tree.
- Composability is unlimited exactly where it is safe. Any selection crosses any plan at any node, and the
  facts that could conflict have one source each.

Next: [Composition](composition.md) for how the config becomes the tree, and
[Config file](../reference/config-file.md) for every key.
