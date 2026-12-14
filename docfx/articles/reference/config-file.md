# The configuration file

Everything the fluent verbs compose in C# can come from a file, and a file can say everything a verb can,
because both write the same graph: `FathomConfiguration` (`Fathom`), bound by the framework's
configuration binder from any provider — JSON ships with the runtime, YAML is the `Fathom.Snmp.Configuration` package
(`AddYamlFile`, read as JSON is read: any JSON document is a valid `fathom.yaml`), environment variables, key-per-file
secrets and the command line come free. XML is not supported: its reader turns the attribute that marks a one-item
list into a `Name` key, which the binder refuses. This page is the complete schema: every key, its type, its default,
and what it means. The source is `src/Fathom.Snmp.Core/FathomConfiguration.cs`; a key not on this page is a
key the binder refuses (`ErrorOnUnknownConfiguration` is on, so a typo is a startup failure that names itself).

## One graph, two faces

<!-- snippet: config-file-two-faces -->
```csharp
// The host's own configuration is the configuration, under its Fathom section, followed as the host reloads it.
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFathom();

// Or a configuration given explicitly (its Fathom section is read); or one in code; or a hashtable from a shell.
await using FathomContext context = FathomContext.From(configuration);
```

`configuration` there is any `IConfiguration`, built as in [Configure from a file](../tutorial/08-configure-from-a-file.md).

Keys are case-insensitive. A duration is written with its unit (`500ms`, `5s`, `2m`, `1h`, `1d`, decimals allowed: `1.5s`) or as `TimeSpan` text (`00:00:05`, `1.00:00:00` for a day), from a file, an environment variable or any other source alike; a number with no unit is refused where it is read, naming the key, because the framework would take `5` as five days. Units are lower case, and zero is written `0` or `00:00:00` (`0s` is refused). The sections other packages claim (`Store`, `AgentX`) read durations the same way. A list is a sequence; a named thing
(environments, scopes, watches, policies, channels, receivers, agents) is a map whose key is the name, so a
name declared twice is one entry by construction. The validator walks the whole graph at start: a bad address, a breaker ratio outside 0..1,
a deadline shorter than one attempt's timeout, a sweep wider than /16, a `Discover` without a `Service` are
each a failure naming the key.

## The schema, for your editor

`docs/fathom.schema.json` describes this whole configuration, and it is **derived from the options types rather
than written**: a test renders it from the same classes the binder fills, so a key the code does not have
cannot appear in it and a key the code gains cannot be missing from it. Point an editor at it and the file
completes and validates as you type, instead of at startup.

```json
{ "$schema": "./fathom.schema.json", "Fathom": { "Environments": { "lab": { } } } }
```

Startup still refuses an unknown key (`ErrorOnUnknownConfiguration`); the schema only moves the moment you
find out from the first run to the keystroke.

## The root: `Fathom`

The root is the context — the access point. Beneath it, three sections answer three different questions
(`Environments` the tree, `Watches` the ask, `Policies` enforcement) and the rest belong to the process.
A file with no `Fathom:` at its root is refused, naming the file and what its root does hold — it is not read
as an empty context.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Exchange` | section | defaults | the socket set every channel shares, below |
| `Logging` | section | none | levels for everything the context does, below |
| `Security` | section | none | USM users, below |
| `Mibs` | section | the embedded corpus | where MIB modules come from, below |
| `Policies` | map | empty | named policies: a condition and an effect, in force where assigned |
| `Environments` | map | empty | named environments: each an address space, and the tree beneath it |
| `Channels` | map | empty | named channel profiles: ways to reach a device, minted on demand, not polled |
| `Receivers` | map | empty | where traps and informs arrive |
| `Agents` | map | empty | agents this process serves |
| `Watches` | map | empty | named watches: what is collected, and how often |
| `Identify` | section | none | when the tree asks its devices what they are, below |
| `Sinks` | map | empty | named sinks: where the data goes, below |
| `Api` | section | none | the context over HTTP, below |
| `Store` | section | none | how much history the store keeps; read by `AddFathomStore` ([below](#store)) |
| `AgentX` | section | none | an AgentX master and subagents; read by `AddSnmpAgentX` ([below](#agentx)) |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-top-level -->
```yaml
Fathom:
  Environments:
    lab:
      Interval: 00:00:30
      Timeout: 00:00:02
      Retries: 1
      Scopes:
        dc-a: { Targets: [ { Name: core-1, Address: 10.0.0.1 } ] }
  Watches:
    system: { Objects: [sysUpTime, sysName] }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-top-level -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .WithInterval(TimeSpan.FromSeconds(30))
        .WithTimeout(TimeSpan.FromSeconds(2))
        .WithRetries(1)
        .Scope("dc-a", dc => dc.Target("core-1", "10.0.0.1")))
    .Watch("system", system => system.WithObjects("sysUpTime", "sysName"));
```

---

## `Breaker`

Leaves a device that stopped answering alone for the break instead of asking it every tick. May be said at
an environment, a scope, a target's `Channel`, a profile's `Channel`, a `Discover`'s `Channel`, a policy's `Set`.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `FailureRatio` | 0..1 | 0.5 | the share of failed exchanges, over the window, that opens the circuit |
| `MinimumThroughput` | int ≥ 2 | 10 | how many exchanges the window must hold before the ratio counts: a device asked twice is not judged on two |
| `SamplingDuration` | duration | 30s | the window the ratio is measured over |
| `BreakDuration` | duration | 30s | how long the circuit stays open before one exchange is let through to probe; an answer closes it, another failure opens it again |

The ratio is judged over the exchanges inside the window, so the window must hold `MinimumThroughput` of them at the
device's cadence: at one poll a minute the 30-second default holds one, and the breaker never opens. Widen
`SamplingDuration` to fit (`MinimumThroughput: 3, SamplingDuration: 30m` for a device polled every five minutes). There is no
breaker at all unless a level states one: an empty `Breaker: {}` turns none on.

`FathomTargetNode.Circuit` and `FathomPollStatus.Broken` say when a target is being left alone.

## `Exchange`

The socket set every channel shares: one set per container, demultiplexed by request id — or one per
environment that declares its own. Sized once, when the sockets open; a registration in code
(`SnmpExchangeOptions`) wins over the configuration.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Bind` | address | any | the local address the sockets bind to; an environment's own `Exchange` names the interface that reaches its address space |
| `Sockets` | int 1..64 | 2 | receive loops; more spread a burst of replies across cores |
| `InFlight` | int | processors × 1024; `0` = unbounded | exchanges the process may have outstanding: a memory ceiling |
| `Queue` | int | 1024 | how many may wait for an in-flight slot before the bound refuses (`SnmpOverloadedException`) |
| `ReceiveBuffer` | bytes | 4 MiB | the receive buffer asked of the kernel per socket; the kernel caps it |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-exchange -->
```yaml
Fathom:
  Exchange: { Sockets: 4, InFlight: 16384, Queue: 4096, ReceiveBuffer: 8388608 }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-exchange -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithExchange(exchange =>
    {
        exchange.Sockets = 4;
        exchange.InFlight = 16384;
        exchange.Queue = 4096;
        exchange.ReceiveBuffer = 8388608;
    });
```

---

## `Logging`

May be said at the root (context-wide, category `Fathom.{Kind}`), an environment, a scope, a target, a
variable branch, a channel profile. Categories are `Fathom.{Kind}.{environment}.{scope}.{target}`; a word
here becomes filter rules on the host's logging for exactly those categories, and the longest prefix wins.

| Key | Type | Meaning |
| --- | --- | --- |
| `Level` | log level | every kind under this node, on every provider |
| `Kinds` | map kind → level | a level per kind: `Reads`, `Polls`, `Wire`, `Rules` |
| `Providers` | map alias → level | a level per provider alias (`Console`, `Debug`, `EventSource`, ...): where it goes |
| `Buffer` | log level | hold everything under this node at this level and below in the host's global log buffer until a poll beneath fails; needs the host's `AddGlobalBuffer` |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-logging -->
```yaml
Fathom:
  Logging:
    Level: Information
    Kinds: { Wire: Debug }
    Providers: { Console: Warning }
    Buffer: Debug
```

# [C#](#tab/csharp)

<!-- snippet: config-file-logging -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithLogging(logging => logging
        .WithLevel(LogLevel.Information)
        .WithKind(FathomLogKind.Wire, LogLevel.Debug)
        .WithProvider("Console", LogLevel.Warning)
        .WithBuffer(LogLevel.Debug));
```

---

## `Security`

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-security -->
```yaml
Fathom:
  Security:
    Users:
      - { Name: ops, Auth: HmacSha1, AuthPassword: ops-auth-passphrase, Priv: Aes128, PrivPassword: ops-priv-passphrase }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-security -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase");
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `Users` | list | the USM users this process authenticates as, and an agent it serves accepts; a target, a scope or a policy names one by its `Name` |
| `Users[].Name` | string | the USM user name a target's `User` refers to |
| `Users[].Auth` | net-snmp's `MD5` · `SHA` · `SHA-256` · `SHA-384` · `SHA-512`, or `HmacMd5` · `HmacSha1` · `HmacSha256` · `HmacSha384` · `HmacSha512`; `None` | the authentication protocol, in any case |
| `Users[].AuthPassword` | string, `[Secret]` | the authentication passphrase, at least 8 octets (RFC 3414 §11.2; a shorter one is refused, naming the row); a key-per-file secret or an environment variable is where it belongs |
| `Users[].Priv` | net-snmp's `DES` · `AES` · `AES-192` · `AES-256` · `AES-192C` · `AES-256C`, or `Des` · `Aes128` · `Aes192` · `Aes256` · `Aes192Reeder` · `Aes256Reeder`; `None` | the privacy protocol, in any case |
| `Users[].PrivPassword` | string, `[Secret]` | the privacy passphrase, at least 8 octets |
| `Users[].AuthKey` | hex, `[Secret]` | the authentication key instead of the passphrase (RFC 3414 §2.6's Ku, from `ConvertTo-SnmpUsmKey` or `UsmCrypto.Ku`); a store that holds this holds no passphrase. It is exactly the authentication hash's digest long — 16 octets (32 hex digits) for MD5, 20 for SHA, 32/48/64 for SHA-256/384/512 — and any other length is refused |
| `Users[].PrivKey` | hex, `[Secret]` | the privacy key instead of the passphrase |

Composed first (its section's `Order` is 10), so a target may name a user declared below it in the file.

## `Identify`

**When the tree asks its devices what they are.** Declared, the host identifies every device when it starts
— `sysObjectID`, `sysORTable` — follows every neighbour source (`Discover: lldp://…`, `ospf://…`, `bgp://…`, `isis://…`) this many hops out, and asks again on
`Every` when one is given. Those are the only times the identifying reads happen: a query never sends them,
and a policy's `Implements(...)` reads what the last pass recorded on the target.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-identify -->
```yaml
Fathom:
  Identify: { Every: 01:00:00, Hops: 2 }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-identify -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithIdentify(every: TimeSpan.FromHours(1), hops: 2);
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `Every` | duration | how often to ask again; once, at start, when unset |
| `Hops` | 1–16 | how many cables out an exploration follows from each seed; 1 by default. Outside the range the configuration is refused at start, naming `Fathom:Identify:Hops` |

In code, `root.IdentifyAsync()` and `root.ExploreAsync(hops)` do the same on demand.

## `Mibs`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Directories` | list | empty | directories of modules, or globs beneath one (`vendors/cisco/**`, `**/*-MIB`, `/usr/share/snmp/mibs/*.txt`): the part before the first wildcard is the directory, the rest is matched beneath it. A relative path is the process's working directory's |
| `Modules` | list | empty | individual module files |
| `Assemblies` | list | empty | compiled MIB assemblies to load as types, by path: an assembly beside its signed manifest, or a cache entry's directory. Loaded only when the manifest verifies under this machine's or this user's signing key, or a `TrustedKeys` key; `Import-SnmpMib` writes the assembly it compiled here |
| `TrustedKeys` | list | empty | public keys an `Assemblies` entry may be signed with besides the scopes' — PEM text or the path of a PEM or DER file — for assemblies built once and shipped (`fathom mib build`). Such an assembly needs no MIB text on the machine; a key that is not one is refused at start naming its key (`Fathom:Mibs:TrustedKeys:0`) |
| `NetSnmpDirectories` | bool | `false` | also read net-snmp's MIB directories: `MIBDIRS` when set (a leading `+` adds to the defaults), else `~/.snmp/mibs`, `/usr/local/share/snmp/mibs`, `/usr/share/snmp/mibs` — those that exist |
| `Compile` | bool | `true` | with a MIB compiler registered (the PowerShell module, the CLI, `AddSnmpMibCompiler()`), compile the text `Modules` and `Directories` name into the user's cache at start when an entry is missing or stale, so its modules are types as well as names; a host without a compiler loads what is already compiled and current |
| `Follow` | bool | `true` | a module written, changed or removed re-imports the corpus and the tree composes over the new names |
| `Settle` | duration | 2s | how long the files must be quiet before a change is taken |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-mibs -->
```yaml
Fathom:
  Mibs:
    Directories: [ /usr/share/snmp/mibs, vendors/**/*-MIB ]
    Modules: [ mibs/ACME-MIB.mib ]
    Assemblies: [ ~/.local/share/fathom-snmp/mibs/3f2a9c01d4e5b6a7/Fathom.Mibs.ACME-MIB.dll ]
    Settle: 00:00:05
```

# [C#](#tab/csharp)

<!-- snippet: config-file-mibs -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithMibs(mibs =>
    {
        mibs.Directories.Add("/usr/share/snmp/mibs");
        mibs.Directories.Add("vendors/**/*-MIB");
        mibs.Modules.Add("mibs/ACME-MIB.mib");
        mibs.Assemblies.Add("~/.local/share/fathom-snmp/mibs/3f2a9c01d4e5b6a7/Fathom.Mibs.ACME-MIB.dll");
        mibs.Settle = TimeSpan.FromSeconds(5);
    });
```

---

The embedded standard set is always beneath what a configuration adds. A module file, or a directory word's directory, that is not there is refused at start naming its key (`Fathom:Mibs:Modules:0`). A compiled assembly that is missing, stale or does not verify is not an error: it is logged (events 2011, 2012) and its module stays names only. The types the section makes are the context's `MibTypes` ([MIBs as types](mibs-as-types.md#compiled-at-run-time)); they follow the section: a changed `Mibs` section, or an edited MIB file under `Follow`, composes them again and swaps them in (event 2016), and a set that cannot be composed leaves the working one in place (event 2017).

## `Policies`

**Enforcement: if the device is this, then this must hold — over whatever its row said.** A policy is a
*definition*, declared once here by name, and an *assignment*: in force wherever a node names it
(`Policies: [name]` on an environment, a scope, a target or a branch), and everywhere when no node does.
Azure Policy's shape, in SNMP vocabulary.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-policies -->
```yaml
Fathom:
  Security:
    Users:
      - { Name: ops, Auth: HmacSha1, AuthPassword: ops-auth-passphrase, Priv: Aes128, PrivPassword: ops-priv-passphrase }
  Policies:
    v3-for-core:
      When: Tag("role") == "core"
      Effect: Modify
      Set: { User: ops }                  # a user Security declares
    cisco-detail:
      When: Tag("vendor") == "cisco"
      Effect: Append
      Add: { Watches: [cisco-cpu], Tags: { detail: full } }
    no-v1:
      When: Version == "V1"
      Effect: Deny
    seen:
      When: In("10.99.0.0/16")
      Effect: Audit
      Log: { Level: Warning, Message: a device in the quarantine range }
    port-down:                            # reacts to what the device reports
      Observed: Object.Name == "ifOperStatus.1" && Value.ToInt64() == 2
      Holds: 00:05:00
      Effect: Modify
      Set: { Interval: 00:00:10 }
  Environments:
    acme:
      Policies: [no-v1]                   # in force beneath the environment
      Scopes:
        hq:
          Policies: [v3-for-core]         # and beneath hq
          Targets:
            - { Name: lab-1, Address: 10.40.9.1, Exempt: [no-v1] }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-policies -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
    .Policy("v3-for-core", policy => policy
        .Where("Tag(\"role\") == \"core\"")
        .Modify(set => set.WithUser("ops")))                  // a user Security declares
    .Policy("cisco-detail", policy => policy
        .Where("Tag(\"vendor\") == \"cisco\"")
        .Append(add => add.WithWatches("cisco-cpu").WithTags("detail=full")))
    .Policy("no-v1", policy => policy
        .Where("Version == \"V1\"")
        .Deny())
    .Policy("seen", policy => policy
        .Where("In(\"10.99.0.0/16\")")
        .Audit("a device in the quarantine range", LogLevel.Warning))
    .Policy("port-down", policy => policy                 // reacts to what the device reports
        .Observing("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2")
        .WithHolds(TimeSpan.FromMinutes(5))
        .Modify(set => set.WithInterval(TimeSpan.FromSeconds(10))))
    .Environment("acme", acme => acme
        .Assign("no-v1")                                      // in force beneath the environment
        .Scope("hq", hq => hq
            .Assign("v3-for-core")                            // and beneath hq
            .Target("lab-1", "10.40.9.1", lab => lab.Exempt("no-v1"))));
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `When` | expression | which devices: a predicate over the target — `Tag("role") == "core"`, `Name.StartsWith("edge-")`, `In("10.0.0.0/8")`, `ResolvedEndPoint.Port == 161`, `Version == "V3"`. Every device when unset |
| `Observed` | expression | which samples put the policy in force: a predicate over a sample, in the plane's grammar — `Object.Name == "hrStorageUsed.1" && Value.ToInt64() > 90`. Unset, the policy applies when the tree composes; set, it applies at the device from the sample that matches |
| `Holds` | duration | how long an observed policy stays in force after its last matching sample — hysteresis, so a device flapping across a line is not re-paced every tick. Zero when unset; an observed `Deny` must state it |
| `Effect` | `Modify` · `Append` · `Deny` · `Audit` | what happens to a device the condition selects; `Modify` by default |
| `Set` | section | what `Modify` states, over whatever the tree settled; its keys below |
| `Add` | section | what `Append` adds to what the device already has; its keys below |
| `Log` | section | what `Audit` says when a device matches; its keys below |

What `Set` may state, each with the meaning it has on a target, enforced over the tree's word:

| Key | Type | Meaning |
| --- | --- | --- |
| `Community`, `Version`, `User` | as a target's | the credential the selected devices are spoken to with; a `User` must be one `Security` declares |
| `Timeout`, `Retries`, `MaxRepetitions`, `Deadline`, `InFlight`, `Rate`, `Breaker` | wire words | the selected devices' channel |
| `Interval` | duration | how often the selected devices poll, over every watch's own cadence: this is enforcement |
| `Stagger` | duration | how wide their first ticks spread |

What `Add` adds, and what `Log` says:

| Key | Type | Meaning |
| --- | --- | --- |
| `Add.Tags` | map | labels added to the device's own; a key the device already has takes the policy's value |
| `Add.Watches` | list of names | watches in force at the device: "a Cisco device must have `cisco-cpu`" |
| `Add.Variables` | list | branches the device watches, added to the ones the tree gave it |
| `Log.Level` | log level | the level the match is logged at; `Information` when unset |
| `Log.Message` | string | what to say; the policy's and the device's names ride along as properties |

**Order.** The tree settles a device first, nearest winning. The policies in force at it then apply, root
first: the ones assigned nowhere (by name), then each level's assignments from the environment down to the
row, so **the nearest assignment speaks last** and a scope's policy overrides the environment's. A policy's
`Interval` is enforced over the watch's own cadence, which nothing in the tree could reach. An `Exempt` on a
node removes a policy for that node and everything beneath, whatever assigned it above.

**Observed.** A policy with `Observed` is *armed* at the devices its `When` selects and applied by the data
plane, sample by sample: a sample that matches puts it in force at the device that reported it — that
device is routed again at the policy's cadence, with its watches, or off every route for a `Deny` — and a
later sample of the same object that does not match releases it once `Holds` has passed since the last
match. A denied device is not polled, so nothing polled can lift the denial; its `Holds` does. What the plane
can apply live is the cadence, a watch, a denial and an audit: a credential or a wire word is settled when
the device is composed, and an observed policy stating one is refused where it is written. Each activation
and release is an event (1017–1019) under `Fathom.Rules`.

A device addressed by a name nothing has resolved yet has no address, so `In(...)` and
`ResolvedEndPoint` do not select it. A condition that does not parse, a `User` no `Security` declares, an
effect without its payload, or an assignment of a name the configuration does not declare is a startup failure
naming the key.

A condition a file cannot spell is a lambda in code: `snmp.Policies.Add("x", p => p.Where(t => …).Modify(…))`
through `AddFathom`; `FathomContext.From(options)` refuses it by name, since it reads the graph as a configuration.

## `Environments`

**The tree: an address space, and how it is reached.** A customer, a VRF, a site behind its own management
network. Two environments may both hold `10.0.0.1`; a device's identity is its environment, its address and
its credential. Every word here cascades to the devices beneath, nearest wins.

| Key | Type | Meaning |
| --- | --- | --- |
| `Name` | string | what to call it; the map key when unset; stamped on every sample as `Environment` |
| `Community`, `Version`, `User` | as a target's | the credential every device beneath is spoken to with, unless a level nearer says otherwise |
| `Timeout`, `Retries`, `MaxRepetitions`, `Deadline`, `InFlight`, `Rate`, `Breaker` | wire words | cascade to every device's channel |
| `Interval`, `Stagger` | duration | the cadence a watch with none of its own falls back to, and how wide the first ticks spread. With no `Interval` at any level and none in the watch, a watch polls every minute; `Stagger` is 0 |
| `Exchange` | section | this environment's own socket set, `Bind` to the address that reaches its address space; unset, the context's one set |
| `Logging` | section | levels for everything beneath |
| `Variables` | list | branches every device beneath watches |
| `Scopes` | map | scopes beneath, below |
| `Targets` | list | devices at the top of the environment |
| `Discover` | section | devices from a service, below |
| `Policies`, `Watches`, `Exempt` | lists of names | assignments in force beneath this node |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-environments -->
```yaml
Fathom:
  Environments:
    acme:
      Exchange: { Bind: 10.200.1.5 }      # this address space is reached from this interface
      User: ops                            # v3 as ops, unless a scope says otherwise
      Timeout: 00:00:02
      Scopes:
        hq: { Community: hq-ro, Targets: [ { Name: core-1, Address: 10.40.1.1, Tags: { role: core } } ] }
    globex:
      Scopes:
        dc: { Targets: [ { Name: core-1, Address: 10.40.1.1 } ] }   # the same address, a different device
```

# [C#](#tab/csharp)

<!-- snippet: config-file-environments -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("acme", acme => acme
        .WithExchange(exchange => exchange.Bind = "10.200.1.5")   // this address space is reached from this interface
        .WithUser("ops")                                           // v3 as ops, unless a scope says otherwise
        .WithTimeout(TimeSpan.FromSeconds(2))
        .Scope("hq", hq => hq
            .WithCommunity("hq-ro")
            .Target("core-1", "10.40.1.1", core => core.WithTags("role=core"))))
    .Environment("globex", globex => globex
        .Scope("dc", dc => dc.Target("core-1", "10.40.1.1")));     // the same address, a different device
```

---

## `Scopes`

A **site**: the one place in an environment a target lives — a datacentre, a campus, a branch office —
and the reach every target in it shares. There is one level of sites: an environment holds sites and
targets, a site holds targets, and a scope inside a scope is refused at start, with the path to it. Where a
device lives is one answer per device, which a tree holds; anything finer or cross-cutting (a rack, a role, a
vendor) is a [tag](#targets) or a [policy](#policies), which select a target wherever it sits. A site never
changes the address space, and it never selects: what a class of device must have is a policy, what a class
of device collects is a [watch](#watches).

In code the path is the same: `context.Environments["lab"]["dc-a"]["core-1"]`, and `Targets["core-1"]`
reaches a target wherever it sits.

| Key | Type | Meaning |
| --- | --- | --- |
| `Name` | string | what to call it; the map key when unset |
| `Community`, `Version`, `User`, `Interval`, `Timeout`, `Retries`, `MaxRepetitions`, `Stagger`, `Deadline`, `InFlight`, `Rate`, `Breaker`, `Logging` | as an environment's | the scope's words, for everything beneath |
| `Variables` | list | branches every target beneath watches, added to what the levels above watch, below |
| `Targets` | list | the scope's targets |
| `Discover` | section | targets from a service, below |
| `Policies`, `Watches`, `Exempt` | lists of names | assignments in force beneath this node |
| `Scopes` | map | refused at start, naming the path to the nested scope: there is one level of sites, and a site holds targets |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-scopes -->
```yaml
Fathom:
  Environments:
    lab:
      Scopes:
        dc-a:
          Interval: 00:00:15
          Variables:
            - { OidPrefix: system }
            - { OidPrefix: ifTable, Interval: 00:01:00 }
          Targets:
            - { Name: core-1, Address: 10.0.0.1, Community: public }
            - { Address: 10.0.7.1, Tags: { rack: "7" } }      # a row with no name
            - { Address: 10.0.7.2, Tags: { rack: "7" } }
        campus:
          Discover: { Service: 10.20.0.0/16, Community: public }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-scopes -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .Scope("dc-a", dc =>
        {
            dc.WithInterval(TimeSpan.FromSeconds(15))
                .Variable("system")
                .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))
                .Target("core-1", "10.0.0.1", core => core.WithCommunity("public"));
            dc.Targets.Add(new SnmpTargetOptions { Address = "10.0.7.1", Tags = { ["rack"] = "7" } });   // a row with no name
            dc.Targets.Add(new SnmpTargetOptions { Address = "10.0.7.2", Tags = { ["rack"] = "7" } });
        })
        .Scope("campus", campus => campus
            .Discover("10.20.0.0/16", discover => discover.WithCommunity("public"))));
```

---

### `Variables`

A branch of the tree a target watches: what a plan is refined by at the finest level. Declarable on an
environment, a scope and a target. How the wire behaves is the target's conversation, one channel for every
branch on it, so a branch says how often and never how long.

| Key | Type | Meaning |
| --- | --- | --- |
| `OidPrefix` | name or OID | the subtree: `system`, `ifTable`, `1.3.6.1.2.1.2.2` |
| `Interval`, `Stagger` | duration | the branch's own cadence, for a watch with none of its own |
| `Logging` | section | its rules; its level is its target's |
| `Policies`, `Exempt` | lists of names | policies in force at this branch: a cadence enforced on it, or a denial of it |

**What a target is read for, not what it may be asked.** A target's branches bound every read of yours through
the tree — with `Variables: [ifTable]`, a read of `sysName` through the target answers nothing — and every poll.
They do not bound the SDK's own questions of a device: identify (`sysObjectID`, `sysORTable`), its LLDP
neighbours and a scope's links, its routing neighbours, and so every exploration read the device whole, through
the same channel, with the same words, limits and breaker. A configuration that watches only `ifTable` still
identifies its devices, selects them by `Implements(...)` and follows their cables and routing.

**Branches union.** A level adds what it watches to what the levels above watch. "Which objects does this
device have" is a set-valued question — a device is a switch *and* PoE-capable *and* an edge device, and it
has the objects of all three — so every level may answer it and none has to know what the others said. This
is the same rule the protocol follows: a fact whose answer must be singular gets one source, and a fact
whose answer is a union gets as many as care to speak.

A prefix named at more than one level is still **one** branch, and it takes the words of the nearest level
that named it, exactly as every other word cascades. So restating a prefix is how a level re-paces a branch:

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-variables -->
```yaml
Fathom:
  Environments:
    lab:
      Variables:
        - { OidPrefix: system }                          # everything in lab watches this
      Scopes:
        east:
          Variables:
            - { OidPrefix: ifTable, Interval: 00:01:00 }  # ... and everything in east watches this too
          Targets:
            - Name: core-2
              Address: 10.0.0.2
              Variables:
                - { OidPrefix: ifTable, Interval: 00:00:05 }   # one branch, re-paced, not a second
                - { OidPrefix: 1.3.6.1.4.1 }                   # and one more, added
```

# [C#](#tab/csharp)

<!-- snippet: config-file-variables -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .Variable("system")                                                        // everything in lab watches this
        .Scope("east", east => east
            .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))   // ... and everything in east watches this too
            .Target("core-2", "10.0.0.2", core => core
                .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromSeconds(5)))   // one branch, re-paced, not a second
                .Variable("1.3.6.1.4.1"))));                                       // and one more, added
```

---

core-2 watches three branches: `system`, `ifTable` every five seconds, and the enterprise subtree.

Restating is not removal. A union cannot express subtraction, and a branch a device does not implement
answers `noSuchObject` and costs one exchange.

### `Discover`

A scope whose targets come from a service instead of a list.

| Key | Type | Meaning |
| --- | --- | --- |
| `Service` | string | a name the framework's service discovery resolves: the `Services:` section of configuration (`Services:switches:snmp: [10.0.0.1, ...]`), a hostname, a network in CIDR notation (IPv4, no wider than /16: a target per host address), or a seed device's neighbours: over LLDP (`lldp://core-1`; `lldp://*` for every device already in the scope), or over a routing protocol (`ospf://core-1`, `bgp://core-1`, `isis://core-1`, each with `*` too) |
| `Networks` | list | the networks this source may discover into, in CIDR notation (`[10.0.0.0/8, 192.168.0.0/16]`); `[0.0.0.0/0, ::/0]` is every address there is — both, because membership is per family, so `0.0.0.0/0` alone leaves out a neighbour that advertises only an IPv6 management address. A discovered address in none of them does not become a target. **A neighbour source (`lldp://`, `ospf://`, `bgp://`, `isis://`) must name at least one** — every other source states its own extent (a sweep is a prefix, `Services:` is a list, a hostname is the addresses it answers), so this is the only one that has to say what it reaches, and a configuration that does not say is refused where it is written |
| `Community`, `User`, `Version` | as a target's | what every discovered target is spoken to with |
| `Tags` | map | what every discovered target is — `{ source: sweep, site: branch }` — so a swept range is selectable afterwards |
| `Channel` | section | the wire words for every discovered target |

Discovered targets arrive and leave under a reader that is never restarted: the source's change token
(a configuration reload; for a host name, the operating system's lookup again every five minutes and whenever the
host's addresses change) is the same reconcile a configuration change takes. A bare host name as the `Service` is a
target per address it answers. A name the `Services:` section lists is one target named by that name, looked up on
its own: one that has never resolved is left out and said (1012) without costing the rest of the list, and one whose
server stops answering keeps the address it had. Addresses are kept in a fixed order, IPv4 first, so a server that
rotates its records changes nothing.

**Neighbours.** `lldp://<seed>` names nothing until the tree explores: `root.ExploreAsync(hops)` identifies
every device, reads the seed's LLDP neighbours, and the management address each neighbour reports becomes a
discovered target spoken to with this block's words — then the tree composes again, and the next hop starts
from the devices that arrived. `Networks` is what keeps an exploration inside the address space it belongs to,
and a neighbour source without it is refused when the configuration binds — `Identify:Hops` says how far out an
exploration walks and never how wide, so the configuration states the width. A `Deny` policy over `In(...)` is a
different question: what a target may be asked, not what becomes one, since a denied device the tree holds is
still a device it holds. The `Channel` says which port the neighbours answer on when it is not 161. A neighbour the tree
already holds — a target with the system name LLDP reports, one at the address and port the neighbour would be
read at, or one that claims the chassis id LLDP reports it by (`lldpLocChassisId`, whatever it is named here and
whichever of its addresses the neighbour advertises) — is that target, not a second one; and a new device two seeds
hear at two of its addresses is discovered once, as one target per chassis. A seed that names no target in its environment explores nothing,
and says so (warning 1029, naming the seed and the targets the environment holds).

**Routing neighbours.** `ospf://<seed>`, `bgp://<seed>` and `isis://<seed>` explore the same way over what a
router's routing protocols say, each from its standard MIB: OSPF neighbours at `twoWay` or beyond (`ospfNbrTable`),
`established` BGP peers (`bgpPeerTable`), and IS-IS adjacencies that are `up` (`isisISAdjTable`). Each becomes a
target at the address the protocol reaches it at — an IS-IS adjacency at its IPv4 address when it has one, never a
link-local one; an OSPF neighbour on an unnumbered link at its router id, by custom a loopback address. A neighbour
that is not up names nothing yet: a BGP peer that never came up is an address somebody once typed. A router the tree
already holds is recognised by the router id it says is its own (`ospfRouterId`, `bgpIdentifier`, `isisSysID`),
whatever address the neighbour is reached at, and a router two seeds hear is discovered once, as one target per
router id. A router is claimed once one of its addresses is taken, so one heard first at an address outside the
`Networks` is still found where a later seed hears it inside. `Networks` matters most here: an eBGP peer is a router
in somebody else's company, and lands outside them (information 1034, naming the source and the addresses it left
out).

**Two sources, one device.** When two neighbour sources reach the same device — OSPF at a link address and BGP at
its loopback, or LLDP and OSPF — the source written first in the configuration holds it, and a later source leaves
it to that one once its copy is in the tree; the one pass before that, the device is held twice. An environment is
its own address space: what one environment holds or learned is no other's, so `ospf://*` in two environments is
two sources with two answers. BGP4-MIB carries IPv4 peers;
OSPFv3, BGP over IPv6 and EIGRP live in vendor or newer MIBs and are not followed.

## `Targets`

| Key | Type | Meaning |
| --- | --- | --- |
| `Address` | string, required | `host`, `host:port`, `[::1]:161`; a name is looked up by the operating system (its hosts file and DNS servers, as every program on the machine) before the tree composes, and again every five minutes and when the host's addresses change |
| `Name` | string | what to call it; the address when unset; how `environment.Targets["name"]` finds it |
| `Version` | `V1` · `V2c` · `V3` | `V2c` when unset, `V3` when a `User` is named; a `V3` target with no user is refused when its channel is built |
| `Community` | string, `[Secret]` | for v1/v2c; `public` when unset |
| `User` | string | a USM user's `Name` from `Security`, for v3 |
| `Timeout`, `Retries`, `MaxRepetitions`, `Deadline`, `InFlight`, `Rate`, `Breaker` | wire words | the target's own, as an environment's or a scope's are; nearest wins |
| `Channel` | section | the port, and the wire words as a section, below |
| `Variables` | list | branches this target watches, added to what the levels above it watch |
| `Tags` | map | what the device is — `{ role: core, site: dc-a, poe: "" }` — for a condition to select on |
| `Interval`, `Stagger` | duration | the target's cadence words, for a watch with none of its own |
| `Logging` | section | the target's levels |
| `Policies`, `Watches`, `Exempt` | lists of names | assignments in force at this device |

A target is its name and its conversation (address, version, credential), so the same row declared twice in
one environment is one target, polled once, at the first place it was declared. Two names on one address are
two targets — two views of one agent — and each is found by its own name. A row with no `Name` (and every
target `Discover` finds) is the device by its conversation alone: it joins a target already declared there
rather than polling it a second time.

### `Channel` (a target's, a profile's, a `Discover`'s)

On a target the row and its `Channel` are one level: a wire word is said in one of the two places
(`{ Address: 10.0.0.1, Timeout: 00:00:02 }` and `{ Address: 10.0.0.1, Channel: { Timeout: 00:00:02 } }` mean the
same), and a word said in both is refused at start, naming both keys.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Port` | 1..65535 | 161 | the agent's UDP port; an `Address` that carries its own port (`10.0.0.1:1161`) wins. Said only here, never at an environment or a scope |
| `Timeout` | duration | 5s | how long one attempt waits for its answer |
| `Retries` | 0..16 | 2 | how many times an unanswered request is sent again, the same bytes and request id, at once |
| `MaxRepetitions` | int ≥ 1 | 25 | a walk's page size: how many successors each GETBULK step asks for; halved for the rest of a walk when the agent answers `tooBig` |
| `Breaker` | section | off | as [above](#breaker): no breaker unless a level states one with at least one key |
| `Deadline` | duration | none | the longest the whole exchange may take, retries included; no shorter than a `Timeout` said at the same level |
| `InFlight` | int ≥ 1 | unbounded | how many requests to this device may be outstanding at once; more wait, oldest first |
| `Rate` | 0.001..1000000 | unbounded | requests a second to this device; more wait, oldest first |

The wire words are the same words wherever they are said (an environment, a scope, a target, a profile, a
`Discover`, a policy's `Set`), and the nearest level that says one wins; the defaults above apply where no level does.

## `Channels`

Named ways to reach a device, minted on demand by `ISnmpChannelFactory.Create(name)` and as keyed services
(`[FromKeyedServices("uplink")] ISnmpChannel`); not polled. A keyed channel may also name a target in the tree, which
lends its own channel; a name that is both a profile and a target is refused.

| Key | Type | Meaning |
| --- | --- | --- |
| `Address`, `Name`, `Version`, `Community`, `User`, `Channel`, `Logging` | as a target's | the profile's words |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-channels -->
```yaml
Fathom:
  Channels:
    lab-core-1: { Address: 127.0.0.1:18161, Community: public, Channel: { Timeout: 00:00:01 } }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-channels -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Channel("lab-core-1", profile => profile
        .WithAddress("127.0.0.1:18161")
        .WithCommunity("public")
        .WithChannel(channel => channel.WithTimeout(TimeSpan.FromSeconds(1))));
```

---

## `Receivers`

Where traps and informs arrive: a stream, not a node of the tree. Opened when the host starts; also a keyed
service (`ISnmpNotificationReceiver`). An inform is acknowledged from the socket it arrived on.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Bind` | string, required | | `host`, `host:port`, `[::]:162`; port 162 by default; an unspecified address is one socket per address the host has |
| `Buffer` | int | unbounded | how many notifications may wait for the reader |
| `WhenFull` | `Wait` · `DropOldest` · `DropNewest` · `DropWrite` | `Wait` | what to do when the buffer is full; waiting is lossless and still acknowledges informs; `DropNewest` and `DropWrite` both discard the arriving notification; every drop is counted and logged (event 1505) |
| `EngineId` | hex | minted for the process | this receiver's engine identity: the engine a v3 inform is addressed to, which its sender discovers. A v3 trap needs none, since its sender is the authoritative engine. Unset, and with no `EngineIdFile`, an identity is minted when the process starts: informs are still answered, and their senders discover it again after a restart. Set, its starts are counted (`snmpEngineBoots`, RFC 3414 §2.2) as an agent's are |
| `EngineIdFile` | path | none | where an engine identity is kept across restarts: alone, one minted there once with its count of starts; beside `EngineId`, that identity's count ([file formats](file-formats.md#engine-state)) |
| `Enterprise` | number | 99999 | the IANA Private Enterprise Number a minted identity is made under; 99999 is assigned to nobody, right for a lab and wrong for a product of your own |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-receivers -->
```yaml
Fathom:
  Receivers:
    traps:
      Bind: 0.0.0.0:162
      Buffer: 10000
      WhenFull: DropOldest
      EngineIdFile: /var/lib/fathom/traps.engine   # v3 informs: one identity across restarts
```

# [C#](#tab/csharp)

<!-- snippet: config-file-receivers -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Receiver("traps", traps =>
    {
        traps.WithBind("0.0.0.0:162").WithBuffer(10000, BoundedChannelFullMode.DropOldest);
        traps.EngineIdFile = "/var/lib/fathom/traps.engine";    // v3 informs: one identity across restarts
    });
```

---

## `Agents`

An agent this process serves. A configuration names it, says where it binds, who may read and write it, and —
with `Serves` — what it answers from: a variable set saved as JSON. Code can supply anything richer instead
(`AddSnmpAgent("sim", provider => new SnmpAgent(values))`); an agent is given one or the other, and one with
neither is refused when it binds, naming both ways.

| Key | Type | Meaning |
| --- | --- | --- |
| `Bind` | string, required | `host`, `host:port`, `[::]:161`; 161 by default; an unspecified address is one socket per address, and a reply leaves from the address it was asked on |
| `Community` | string, `[Secret]` | who may read it; anyone when unset |
| `WriteCommunity` | string, `[Secret]` | who may write it, and read it (net-snmp's `rwcommunity`); no community writes when unset, and the read `Community` never does. Like `Community`, it is the word for a request from no listed network: it never writes from a network `Communities` restricts |
| `WriteCommunities` | map CIDR → community, `[Secret]` | a write community per source network (`rwcommunity ops-rw 10.0.0.0/8`); a request from a network `Communities` or this map lists — the longest prefix across both — writes only with that network's entry here |
| `WriteUsers` | list of user names | the USM users whose SET it applies (net-snmp's `rwuser`); every other user it serves reads and is refused a write |
| `Serves` | path | what it answers from: a recording (`.snmprec`, as `fathom snapshot` and `Export-SnmpSnapshot` write one) or a variable set saved as JSON (below), by its extension; relative to the working directory; a path that is not there is refused at startup |
| `Concurrency` | 1..4096 | how many requests it handles at once; the machine's processor count when unset |
| `Communities` | map CIDR → community | a community per source network, longest prefix first; a request from a listed network must carry that network's community |
| `EngineId` | hex | this engine's identity, which a v3 client discovers and localises every credential against. It must be stable across restarts. Its starts are counted (`snmpEngineBoots`, RFC 3414 §2.2, which replay protection rests on): in `EngineIdFile` when that is given too, otherwise in `fathom-snmp/engines/<EngineId>.state` under the process's state directory — systemd's `STATE_DIRECTORY`, or the account's local application data. An agent that cannot keep the count is refused when it binds, naming `EngineIdFile`; one with USM users and neither key serves v1 and v2c only, and says so (event 1602) |
| `EngineIdFile` | path | where an engine identity is kept across restarts: alone, one minted there once with its count of starts, for an agent with no fixed one to give; beside `EngineId`, that identity's count |
| `Enterprise` | number | the IANA Private Enterprise Number an identity is minted under; the documentation's 99999 when unset |

**Serving v3.** The agent's USM engine verifies against whatever `IUsmUserStore` the host registered — the
configuration's own `Security:Users:`, a directory ([the estate from a directory](directory.md#identities)), a
keyring — so the identities a poller uses and the identities an agent accepts are one set. A host that
registered no store serves v1 and v2c and answers nothing in v3.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-agents -->
```yaml
Fathom:
  Agents:
    sim:
      Bind: 0.0.0.0:161
      Serves: captures/core-1.json
      Community: public
      WriteCommunity: private                # from networks Communities does not list
      Communities: { 10.0.0.0/8: ops, 0.0.0.0/0: public }
      WriteCommunities: { 10.0.0.0/8: ops-rw }  # 10/8 writes with ops-rw; 0/0 is read-only
```

# [C#](#tab/csharp)

<!-- snippet: config-file-agents -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Agent("sim", agent => agent
        .WithBind("0.0.0.0:161")
        .WithServes("captures/core-1.json")
        .WithCommunity("public")
        .WithWriteCommunity("private")                  // from networks Communities does not list
        .WithNetworkCommunity("10.0.0.0/8", "ops")
        .WithNetworkCommunity("0.0.0.0/0", "public")
        .WithNetworkWriteCommunity("10.0.0.0/8", "ops-rw"));   // 10/8 writes with ops-rw; 0/0 is read-only
```

---

**The saved variable set.** `set.ToJson()` writes a variable set — a capture from `SnapshotAsync`, a set built
by hand — and `SnmpVariableSet.FromJson(json)` reads it back; `Serves` reads it for you, or a recording, as
`SnmpVariableSet.Load(path)` reads either by its extension ([Files and formats](file-formats.md#recordings)). One entry
per variable: the OID, the MIB's name for it (for a reader; ignored when read), the SMI syntax, and the value
as invariant text — a number in digits (a `TimeTicks` in hundredths of a second), an address or OID dotted, an
`OctetString` as its text. Bytes that are not text (a MAC address, an `Opaque`) are written as `Hex` instead.

```json
{
  "Variables": [
    { "Oid": "1.3.6.1.2.1.1.3.0", "Name": "sysUpTime.0", "Type": "TimeTicks", "Value": "123456" },
    { "Oid": "1.3.6.1.2.1.1.5.0", "Name": "sysName.0", "Type": "OctetString", "Value": "core-1" },
    { "Oid": "1.3.6.1.2.1.2.2.1.6.1", "Name": "ifPhysAddress.1", "Type": "OctetString", "Hex": "001B21FF0007" }
  ]
}
```

## `Watches`

**The ask: what to collect, and how often — a data collection rule.** Declared once here by name, a watch is
in force wherever it is *assigned* (`Watches: [name]` on an environment, a scope or a target), wherever its
own `Where` selects, wherever a policy appends it, and everywhere when none of those is said. Every watch is
a leaf of the one `FathomDataPlane` the container hands out, so every consumer enumerates the same polls.

| Key | Type | Meaning |
| --- | --- | --- |
| `Objects` | list | what to poll, by name or OID |
| `Interval` | duration | the watch's own cadence, which wins over the tree's; unset, the nearest tree word (branch, target, scope, environment), and one minute where the tree says nothing. A policy's `Set: Interval` wins over both |
| `Stagger` | duration | how wide to spread its first ticks |
| `Where` | expression | which devices, wherever the tree put them — the grammar a policy's `When` is written in |
| `Rules` | list | log lines the watch writes when a sample matches, each with the three keys below |
| `Rules[].When` | expression | which samples, a predicate over a sample in the plane's grammar ([Expressions](expressions.md)) |
| `Rules[].Level` | log level | the level the match is logged at; `Information` when unset |
| `Rules[].Message` | string | what to say; the sample's target, object and value ride along as the log entry's properties |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-watches -->
```yaml
Fathom:
  Watches:
    system:
      Interval: 00:05:00
      Objects: [ sysUpTime, sysName ]                         # assigned nowhere: every device
    core-ifs:
      Interval: 00:00:30
      Objects: [ ifTable ]
      Where: Tag("role") == "core"                            # the devices it selects
      Rules:
        - { When: 'Object.Name == "ifOperStatus.1" && Value.ToInt64() == 2', Level: Warning, Message: "port 1 went down" }
    wan-slow:
      Interval: 00:15:00
      Objects: [ ifHCInOctets, ifHCOutOctets ]
  Environments:
    acme:
      Scopes:
        branch:
          Watches: [wan-slow]                                 # associated here
          Targets: [ { Name: branch-1, Address: 10.50.0.1 } ]
```

# [C#](#tab/csharp)

<!-- snippet: config-file-watches -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Watch("system", system => system
        .WithInterval(TimeSpan.FromMinutes(5))
        .WithObjects("sysUpTime", "sysName"))            // assigned nowhere: every device
    .Watch("core-ifs", ifs => ifs
        .WithInterval(TimeSpan.FromSeconds(30))
        .WithObjects("ifTable")
        .Where("Tag(\"role\") == \"core\"")              // the devices it selects
        .Rule("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2", LogLevel.Warning, "port 1 went down"))
    .Watch("wan-slow", wan => wan
        .WithInterval(TimeSpan.FromMinutes(15))
        .WithObjects("ifHCInOctets", "ifHCOutOctets"))
    .Environment("acme", acme => acme
        .Scope("branch", branch => branch
            .WithWatches("wan-slow")                     // associated here
            .Target("branch-1", "10.50.0.1")));
```

---

A policy's `Interval` is enforced over a watch's own; a watch named in an assignment must be one the
configuration declares.

## `Sinks`

**Where the data goes.** A sink kind is registered in code — the way a logging provider is — and named here,
the way `Logging: Providers` names one. From the host's start the data plane feeds every declared sink every
sample its `Where` admits, and the sink takes it from there: windows it, rates it, stores it, scores it.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-sinks -->
```yaml
Fathom:
  Sinks:
    audit:   { Kind: log,    Where: 'Object.Name == "ifOperStatus.1"', Settings: { Level: Warning } }
    history: { Kind: store,  Where: 'Object.Name.StartsWith("if")', Settings: { BatchSize: 500, FlushInterval: 30s } }
    odd:     { Kind: spikes, Settings: { Confidence: 99, History: 60, Rates: true } }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-sinks -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Sink("audit", audit => audit
        .WithKind("log")
        .Where("Object.Name == \"ifOperStatus.1\"")
        .WithSetting("Level", "Warning"))
    .Sink("history", history => history
        .WithKind("store")
        .Where("Object.Name.StartsWith(\"if\")")
        .WithSetting("BatchSize", "500")
        .WithSetting("FlushInterval", "30s"))
    .Sink("odd", odd => odd
        .WithKind("spikes")
        .WithSetting("Confidence", "99")
        .WithSetting("History", "60")
        .WithSetting("Rates", true));
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `Kind` | string, required | a registered kind: `log` (always), `store` (`AddFathomStore`), `spikes` (`AddFathomAnalysis`), or one the host registered with `AddFathomSink<TSink>()` |
| `Where` | expression | which samples, in the plane's grammar; every sample when unset |
| `Settings` | map | the kind's own words, below |

| Kind | Setting | Default | Meaning |
| --- | --- | --- | --- |
| `log` | `Level` | `Information` | the level each admitted sample is logged at |
| `store` | `BatchSize` | the `Store` section's (100) | samples per write, for this sink |
| `store` | `FlushInterval` | the `Store` section's (10s) | the longest a sample waits in a partial batch; units are read here (`30s`) |
| `spikes` | `Confidence` | 95 | the confidence, 0 to 100, above which a point is reported |
| `spikes` | `History` | 30 | how many points of each series the detector keeps as its idea of normal |
| `spikes` | `Rates` | `false` | judge a counter's rate of change instead of its raw value |
| `spikes` | `Level` | `Warning` | the level a spike is logged at |

A `store` setting that does not parse is refused naming it. A `log` or `spikes` setting that does not parse falls back
to its default without a word, so check the spelling. A kind nobody registered is a startup failure naming the key. A sink that fails is logged with its name and
the plane continues without it. A sink of your own is a class with a `Kind` and a constructor taking its
name and options (`IFathomSink`, `IFathomSinkKind`), registered with `AddFathomSink<TSink>()`.

## `Api`

**The context over HTTP, where the configuration says.** `app.MapFathom()` in an ASP.NET Core host mounts the control
plane and the data plane at `Path`.

| Key | Type | Meaning |
| --- | --- | --- |
| `Path` | string | where the routes are; `/snmp` by default |
| `Writable` | bool | whether `PUT /configuration/{key}` writes the configuration; off by default |
| `Plane` | bool | whether `GET /plane` streams the data plane and `GET /plane/status` reports it; on by default |
| `AuthorizationPolicy` | string | the ASP.NET Core authorization policy the routes that send SNMP or write require; the host's default policy when unset |
| `AllowAnonymous` | bool | serve those routes to anyone, without authorization (a loopback lab); off by default |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-api -->
```yaml
Fathom:
  Api:
    Path: /snmp
    Writable: true                         # PUT /configuration/{key} writes
    AuthorizationPolicy: snmp-operators    # a policy the host defines in code
```

# [C#](#tab/csharp)

<!-- snippet: config-file-api -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithApi(api =>
    {
        api.Path = "/snmp";
        api.Writable = true;                                     // PUT /configuration/{key} writes
        api.AuthorizationPolicy = "snmp-operators";              // a policy the host defines in code
    });
```

---

| Route | What it is |
| --- | --- |
| `GET /configuration`, `PUT /configuration/{key}` | the configuration, read; written when `Writable` and the host has a context: one `FathomContext.From` built, or a host composed with `builder.AddFathom()` |
| `GET /environments`, `GET /environments/{env}/targets`, `GET /targets`, `GET /targets/{name}` | the tree; never a credential |
| `GET /targets/{name}/get?objects=a,b`, `GET /targets/{name}/table/{table}` | a read through the tree; authorized; an unknown object is `400`, an unknown table `404`, as problem details naming it |
| `POST /identify`, `POST /explore?hops=n` | the root asks its devices what they are, follows the cables; authorized |
| `GET /plane?where=…`, `GET /plane/status` | the data plane as server-sent events, filtered in its own grammar |

The routes marked *authorized* (and `PUT /configuration`) require authorization unless `AllowAnonymous`, and a
host without `AddAuthorization` cannot mount them: `MapFathom()` refuses at startup. It returns the route
group, so `app.MapFathom().RequireAuthorization(...)` covers the rest: [Serve the context over HTTP](../how-to/serve-over-http.md).

## Sections other parts of Fathom read

The sections above are the core's. A part of Fathom beyond the core keeps its own words in a section of the same
`Fathom` configuration, which it claims when it is added, so one file says the estate and every part of the process.

A claimed section is as strict as the core's, and reads durations and protocol names as the core's do: a key its owner
does not have is refused naming it. A section no part of the process claims is refused too, as the typo it may be,
naming it, with one exception: a section one of Fathom's own packages claims (`Store`, `AgentX`) is read without being
checked by a process that has not added that package, so one file serves a service and the command line and the shell
beside it. Such a process says so once (warning 1037), and the host that adds the package checks the section when it
starts. A part's own options delegate
(`AddFathomStore(db, store => store.BatchSize = 1)`) runs over what the file said. A part of your own claims a section
the same way: mark its options type `[FathomSection("Name")]` and add it with
`services.AddFathomSection<TOptions>((section, options) => section.Bind(options))`.

The configuration object holds these sections too, as the file said them, so composing through the object never drops
one: a file read into it, a hashtable cast to it and a chain that wrote it keep `Store` and `AgentX` through
`ToDictionary`, a context made from it (which hands each section to its package) and an export. In C# a package writes its
section with its own verb, `WithStore` or `WithAgentX`, over what the object already said, each key as it differs from
the defaults. A part of your own does the same with two calls: `configuration.GetSection("Name", typeof(TOptions))` to
bind what is there (durations with their unit, as here) and `configuration.WithSection(options, contract)` to write it back
through its generated JSON contract. `WithSection("Name", section)` writes one from any configuration, a file's section or
a hashtable's. In the shell the sections are members of the object: `$configuration.Store` reads as a hashtable, and
`$configuration.Store = @{ BatchSize = 500 }` writes it whole ([Authoring in PowerShell](#authoring-in-powershell)).

### `Store`

Claimed by `AddFathomStore` (`Fathom.Snmp.Store`): how much history the store keeps, and how eagerly it writes. A `store`
sink's own `Settings` override `BatchSize` and `FlushInterval` for that sink.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `BatchSize` | int | 100 | how many samples are buffered before one write: a batch is one round trip instead of a hundred |
| `FlushInterval` | duration | 10s | the longest a sample waits in a partial batch, so a slow plane does not hold an hour of history in memory |
| `Retention` | duration | none: keep everything | how long a sample is kept; nothing is deleted unless this says, because history lost to a default is not recoverable |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-store -->
```yaml
Fathom:
  Store:
    BatchSize: 500
    FlushInterval: 00:00:15
    Retention: 30.00:00:00
```

# [C#](#tab/csharp)

<!-- snippet: config-file-store -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithStore(store =>
    {
        store.BatchSize = 500;
        store.FlushInterval = TimeSpan.FromSeconds(15);
        store.Retention = TimeSpan.FromDays(30);
    });
```

---

### `AgentX`

Claimed by `AddSnmpAgentX` (`Fathom.Snmp.AgentX`): this process as the AgentX master (RFC 2741) other processes'
subagents register with, the subagents it runs under another master, either, both or neither. The words are net-snmp's
where it has them ([AgentX](../how-to/agentx.md)).

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Master` | section | no master | this process as a master: one of its agents, extended by the subtrees subagents register |
| `Master.Agent` | name | the only agent declared | the agent under `Agents` whose tree subagents extend; its communities, write grants and VACM cover what they serve |
| `Master.Listen` | list | `unix:/var/agentx/master`; loopback TCP 705 on Windows | where subagents connect, in net-snmp's `agentXSocket` words: `unix:/path` (or the bare path), `tcp:localhost:705`, `tcp:[::1]:705` |
| `Master.Timeout` | duration, whole seconds 1..255 | 5s | how long a subagent has to answer when neither its session nor its registration says (`agentxDefaultTimeout`) |
| `Master.SocketPermissions` | octal | `0660` | the permissions a Unix socket is created with; AgentX authenticates no one, so who may open the socket may register subtrees (`agentXPerms`) |
| `Master.NotificationTargets` | list of names | none | channel profiles under `Channels`, each a manager the subagents' notifications are sent on to (`trap2sink`) |
| `Subagents` | map | none | the subagents this process runs, each serving an agent into a master, by name |
| `Subagents.<name>.Master` | string | `unix:/var/agentx/master` | the master to register with, in `agentXSocket` words |
| `Subagents.<name>.Subtrees` | list | required | the subtrees it registers, by name or OID (`upsMIB`, `1.3.6.1.4.1.99999`) |
| `Subagents.<name>.Priority` | 1..255 | 127 | between two registrations of one subtree, the master prefers the lower value (RFC 2741 §7.1.4.1) |
| `Subagents.<name>.Context` | string | the default context | the context its subtrees are registered in |
| `Subagents.<name>.Serves` | path | none | what it answers from: a recording (`.snmprec`) or a saved variable set ([file formats](file-formats.md#saved-variable-set)), by its extension; code supplies anything richer |
| `Subagents.<name>.Description` | string | none | how it describes itself to the master (`agentxSessionDescr`) |
| `Subagents.<name>.ObjectId` | name or OID | none | the object that identifies it to the master |
| `Subagents.<name>.Timeout` | duration, whole seconds | the master's | how long the master should wait for its answers |
| `Subagents.<name>.PingInterval` | duration | 15s | how often it asks the master whether it is still there (an AgentX Ping, RFC 2741 §7.1.11), so a master that went away is noticed and reconnected to; never when zero |
| `Subagents.<name>.MaxReconnectDelay` | duration | 1m | the longest wait between attempts to reach a master it lost; the wait starts at a second and doubles, with jitter, up to this |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-agentx -->
```yaml
Fathom:
  Agents:
    main: { Bind: 0.0.0.0:161, Serves: captures/main.json, Community: public }
  AgentX:
    Master: { Agent: main }               # Listen: unix:/var/agentx/master, as snmpd's
    Subagents:
      ups:
        Master: tcp:snmpd.example.net:705
        Serves: captures/ups.json
        Subtrees: [ upsMIB ]
```

# [C#](#tab/csharp)

<!-- snippet: config-file-agentx -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Agent("main", agent => agent.WithBind("0.0.0.0:161").WithServes("captures/main.json").WithCommunity("public"))
    .WithAgentX(agentx =>
    {
        agentx.Master = new SnmpAgentXMasterOptions { Agent = "main" };   // Listen: unix:/var/agentx/master, as snmpd's
        agentx.Subagents["ups"] = new SnmpAgentXSubagentOptions
        {
            Master = "tcp:snmpd.example.net:705",
            Serves = "captures/ups.json",
            Subtrees = { "upsMIB" },
        };
    });
```

---

## How a file is read

Every face reads a configuration file the same way, the way a host reads its `appsettings.json`: `fathom --config`,
`Set-FathomContext -Path`, `Import-FathomConfiguration -Path`, and a host that adds `AddFathomConfiguration(path)` to
its own builder (`Fathom.Snmp.Configuration`). Farthest to closest, each source winning the keys it holds:

1. The file: YAML (`.yaml`, `.yml`), JSON, INI, or a directory of one file per key; in PowerShell, a data file (`.psd1`) too.
2. Its environment's overlay beside it: `fathom.Production.yaml` for `fathom.yaml`, optional. The environment is named
   by `DOTNET_ENVIRONMENT`, and is `Production` when nothing says otherwise.
3. The environment's variables: `Fathom__Environments__lab__Timeout=00:00:05`.
4. The credentials directory `CREDENTIALS_DIRECTORY` names, one file per key, as systemd's `LoadCredential`, Docker and
   Kubernetes hand a process its secrets.

Every file is followed: a save reaches the tree without a restart, and a save that does not parse is not taken. The last
good configuration stays live, and the context says why.

The file is named on each face: `fathom --config <file>` (else the `FATHOM_CONFIG` variable, else `fathom.yaml`,
`fathom.yml` or `fathom.json` in the `fathom-snmp` folder of the account's application data), `Set-FathomContext -Path`,
and `AddFathomConfiguration(path)` in a host. An `.env` file is refused (it is not a configuration format), as is an
extension that names none.

### One key in every source

A key is its path under `Fathom`, and every source spells the same path its own way. A list's items are numbered from
0; a map's entries are named by their key.

| Source | `Environments` → `lab` → `Timeout` | `Security` → `Users` → item 0 → `AuthPassword` |
| --- | --- | --- |
| YAML | `Fathom:` / `Environments:` / `lab:` / `Timeout: 2s`, nested | `Fathom:` / `Security:` / `Users:` / `- AuthPassword: …` |
| JSON | `{ "Fathom": { "Environments": { "lab": { "Timeout": "2s" } } } }` | `{ "Fathom": { "Security": { "Users": [ { "AuthPassword": "…" } ] } } }` |
| INI | `[Fathom:Environments:lab]` then `Timeout=2s` | `[Fathom:Security:Users:0]` then `AuthPassword=…` |
| Environment variable | `Fathom__Environments__lab__Timeout=2s` | `Fathom__Security__Users__0__AuthPassword=…` |
| Key-per-file (a file in the directory) | a file named `Fathom__Environments__lab__Timeout` holding `2s` | a file named `Fathom__Security__Users__0__AuthPassword` holding the passphrase |
| PowerShell, in place | `Set-FathomContext -Properties @{ Environments = @{ lab = @{ Timeout = '2s' } } }` | the same hashtable shape, a list as an array |

So a secret is kept out of a file by leaving its key out and putting it in a file of its own, in the directory
`CREDENTIALS_DIRECTORY` names (systemd's `LoadCredential`, a Docker or Kubernetes secret mount), or in an environment
variable; the row in the file says everything else about the user. An item replaced from another source is replaced
key by key: `Fathom__Security__Users__0__AuthPassword` sets that one key of the first user and leaves the others as the
file says.

How the YAML is read: a key said twice in one mapping is refused; only `true`, `false`, `null`, `~` and an empty value
mean anything but text, so `on`, `yes` and `1:30` are text (and `1:30` is then read as a duration, an hour and a half);
an empty sequence (`Objects: []`) and an empty mapping (`Breaker: {}`) say nothing, so an empty `Breaker` turns no breaker
on. Quote a value that starts with a character YAML treats specially (`'*'`, `'@…'`, a predicate that starts with `!`).

### Authoring in PowerShell

PowerShell writes data as a hashtable, and the configuration is one: the same graph a file holds, without the file's
`Fathom:` root. `Set-FathomContext -Properties $config` makes it the session's context, a cmdlet's `-Configuration` takes
it, and `$config | Export-FathomConfiguration -Path ./fathom.yaml` writes it as the YAML a service reads (secrets as `***`
unless `-IncludeSecret`). It goes through the same binder and validator a file does, so a key the configuration does not
have is refused naming it.

| The configuration says | A hashtable writes |
| --- | --- |
| a section, or an entry of a map (`Environments`, `lab`, `Watches`) | `@{ Environments = @{ lab = @{ … } } }`; a name that is not one plain word is quoted: `'dc-a' = @{ … }` |
| a list of names | `Objects = @('sysName', 'sysUpTime')` |
| a list of rows (`Targets`, `Users`, `Variables`) | `Targets = @( @{ Name = 'core-1'; Address = '10.0.0.1' }, @{ … } )`, a row a line when they are long |
| text | single quotes, `Community = 'public'`; an expression keeps its double quotes inside: `When = 'Tag("role") == "core"'` |
| a number, a switch | as it is: `Retries = 1`, `FailureRatio = 0.5`, `Follow = $false` |
| a duration | with its unit, `Timeout = '2s'`, or a `[timespan]` |
| a secret | its text, or a SecureString or PSCredential, read as the text it holds: `AuthPassword = Get-Secret -Name ops-auth` |

Keys are not case-sensitive, as in a file. A hashtable is the whole configuration: it is not laid over environment
variables or a credentials directory as a file is, so a script puts a secret in it itself, from a vault, and it is never
text in a file or the shell's history.

A hashtable can live in a file too: a PowerShell data file (`.psd1`), parsed and never run, so it holds literals only.
`Set-FathomContext -Path ./fathom.psd1` reads it as it reads YAML, with its overlay, the environment and a credentials
directory over it, followed as it is saved; `Export-FathomConfiguration -Path ./fathom.psd1` writes one from a session or a
hashtable. A script that adds what is not a literal reads it first: `$config = Import-PowerShellDataFile ./fathom.psd1`,
then `$config.Security.Users[0].AuthPassword = Get-Secret -Name ops-auth`, then `Set-FathomContext -Properties $config`. Every recipe of the [configuration cookbook](../configuration-cookbook.md) is
such a data file beside its YAML, in its PowerShell tab, and `HashtableSampleTests` holds each to its YAML key for key.
To change one section of the session's context in place, the section is a parameter of its own:
`Set-FathomContext -Watches @{ system = @{ Objects = @('sysName') } }`.

The object a builder or `New-FathomConfiguration` hands on is the same configuration as its hashtable, and either turns
into the other: `$configuration | Get-FathomConfiguration -AsHashtable` gives the hashtable (secrets `***` unless
`-IncludeSecret`), and `New-FathomConfiguration $hashtable` gives the object, so a script edits whichever it holds. The
sections Fathom's packages read are members of the object, read as the hashtable a file's section is and written whole:
`$configuration.Store = @{ BatchSize = 500; Retention = '30d' }`, or `$null` to take one away. What is read is a copy,
so `$configuration.Store.BatchSize = 750` is refused rather than lost; edit it in the hashtable and make the object again.

## What is in force, and who said it

The configuration a process runs is every source laid over the next — a file, environment variables, a key-per-file
directory, keys written in place — plus the defaults nobody wrote. To read it back with each value's source, and one
target's settled words with the level of the tree (or the policy) that settled each:

| | Every key, with its source | One target, with each word's origin |
| --- | --- | --- |
| C# | `context.GetEffectiveConfiguration()` | `context.GetEffectiveSettings("core-1")` |
| PowerShell | `Get-FathomConfiguration -Effective` | `Get-FathomConfiguration -Target core-1` |
| CLI | `fathom config show --config fathom.yaml` | `fathom config show --target core-1 --config fathom.yaml` |

A source is `file <path>`, `environment variables`, `command line`, `set in place`, `code` (a graph, dictionary or
hashtable the context was made from) or `default`; an origin is `default`, `environment <name>`, `scope <path>`,
`target row` or `policy <name>`. Secrets are withheld in every one. `fathom config validate --config fathom.yaml` exits
`0` for a configuration that composes and `2` with the problem and its key for one that does not.

## What stays in code

Everything a file can carry is a key. Two things are not, deliberately, because they are code rather than data:

- **A policy's or a watch's lambda.** `p.Where(t => …)` and a sample predicate written as a C# delegate. The
  configuration form is the string (`When: Tag("role") == "core"`, `Observed: …`), which compiles to the
  same predicate; `FathomContext.From(configuration)` refuses a lambda by name, since a file cannot hold one.
- **Channel decorators.** `AddSnmpChannelDecorator(...)` wraps every channel in a handler you wrote — a type,
  not a value. What a decorator is usually wanted for is already a key: the wire words (`Timeout`, `Retries`,
  `Breaker`, `Deadline`, `InFlight`, `Rate`), `Logging`, and a policy's `Set`.

An agent's richer state — a live twin, an implementation of your own, a VACM view — is supplied by
`AddSnmpAgent`; a saved capture needs no code (`Serves`).

## Secrets

Anything marked `[Secret]` (`FathomTaxonomy.Secret`) — communities, passphrases — is classified data.
`AddFathom` registers the erasing redactor for that classification, so a host that enables redaction never
logs one. Keep them out of the file: a key-per-file directory (`AddKeyPerFile`, the way Docker, Kubernetes and
systemd's `LoadCredential` mount secrets) or environment variables lay them over the configuration by the same
keys: `Fathom__Security__Users__0__AuthPassword`.

## Next

- [Configuration cookbook](../configuration-cookbook.md): everyday tasks as complete files.
- [Expressions](expressions.md): what `When`, `Where` and `Observed` can say.
- [Files and formats](file-formats.md): the files beside the configuration, and what Fathom prints and serves.
- [The fluent surface](fluent-surface.md): the same graph, written in code.
- [Run as a service](../how-to/run-as-a-service.md) and [Scale an environment](../how-to/scale-an-environment.md).
