# The config file

Everything the fluent verbs compose in C# can come from a file, and a file can say everything a verb can,
because both write the same graph: `FathomConfig` (`Fathom`), bound by the framework's
configuration binder from any provider — JSON ships with the runtime, YAML is the `Fathom.Snmp.Configuration` package
(`AddYamlFile`, read as JSON is read: any JSON document is a valid `fathom.yaml`), environment variables, key-per-file
secrets and the command line come free. XML is not supported: its reader turns the attribute that marks a one-item
list into a `Name` key, which the binder refuses. This page is the complete schema: every key, its type, its default,
and what it means. The source is `FathomConfig` in `Fathom.Snmp.Hosting`; a key not on this page is a
key the binder refuses (`ErrorOnUnknownConfiguration` is on, so a typo is a startup failure that names itself).
A key said in the wrong shape is refused the same way: `Discover: 10.0.0.0/30` where a section belongs, or
`Rate: { PerSecond: 50 }` where one value does.

## A file to start from

The smallest file names one device. `fathom get core-1 sysName --config fathom.yaml`, `Set-FathomConfig` and
`AddYamlFile("fathom.yaml")` all read it the same way:

```yaml
Fathom:
  Targets:
    core-1:
      Address: 10.0.0.1
      Community: public
```

A file for a site says each setting once, at the level it is true for, and everything beneath inherits it. This one
is three switches; five hundred are the same file with more rows under `Targets`:

```yaml
Fathom:
  Environments:
    campus:
      Community: public              # said once: every target beneath inherits it
      Timeout: 2s
      Retries: 1
      Variables:                     # what to pull from every target beneath, and how often
        - Name: system
          Objects: [ sysName, sysUpTime ]
          Interval: 5m
        - Name: ports
          Objects: [ ifOperStatus, ifHCInOctets, ifHCOutOctets ]
          Interval: 1m
          Stagger: 30s               # spread the polls so 500 switches are not asked in the same second
      Scopes:
        building-a:
          Targets:
            a-sw-01: { Address: 10.10.0.1 }
            a-sw-02: { Address: 10.10.0.2 }
        building-b:
          Timeout: 5s                # a slower link: overrides the campus word for this building only
          Targets:
            b-sw-01: { Address: 10.20.0.1 }
  Watches:                           # a watch polls nothing: it subscribes to what the variables pull
    ports-down:
      Where: 'Object.Name.StartsWith("ifOperStatus")'
      Sinks: [ audit ]
      Rules:
        - { When: 'Value == 2', Level: Warning, Message: "a port went down" }
  Sinks:
    audit: { Kind: log, Settings: { Level: Warning } }
```

Check a file before anything runs it: `fathom config validate --config fathom.yaml` exits `0`, or `2` naming the key
that is wrong; `fathom config show` prints what is in force and which source said it. The rest of this page is every
key those two files may hold, section by section in the order of the table under [The root](#the-root-fathom).

## One graph, two faces

<!-- snippet: config-file-two-faces -->
```csharp
// Fathom reads the host's own configuration, its Fathom section, followed as the host reloads it.
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFathom();

// Or a config given explicitly (its Fathom section is read); or one in code; or a hashtable from a shell.
await using FathomHost fathom = FathomHost.From(config);
```

`configuration` there is any `IConfiguration`, built as in [Configure from a file](../tutorial/06-configure-from-a-file.md).

Keys are case-insensitive. A duration is written with its unit (`500ms`, `5s`, `2m`, `1h`, `1d`) or as `TimeSpan` text (`00:00:05`), from a file, an environment variable or any other source alike; a number with no unit is refused where it is read, naming the key, because the framework would take `5` as five days. A list is a sequence; `Resilience` follows the same pattern (`Resilience:` at root, assigned by name on the tree), and a named thing
(environments, scopes, watches, policies, resilience pipelines, targets, receivers, agents, sinks, secret stores) is a map whose key is the name, so a
name declared twice is one entry by construction. The validator walks the whole graph at start: a bad address, a breaker ratio outside 0..1,
a deadline shorter than one attempt's timeout, a sweep wider than /16, a `Discover` without a `Service` are
each a failure naming the key.

## The schema, for your editor

`docs/fathom.schema.json` describes this whole config, and it is **derived from the options types rather
than written**: a test renders it from the same classes the binder fills, so a key the code does not have
cannot appear in it and a key the code gains cannot be missing from it. Point an editor at it and the file
completes and validates as you type, instead of at startup.

```json
{ "$schema": "./fathom.schema.json", "Fathom": { "Environments": { "lab": { } } } }
```

In YAML, the first line of the file names the schema for editors that run the YAML language server (VS Code's YAML
extension among them):

```yaml
# yaml-language-server: $schema=https://raw.githubusercontent.com/schroeder247/fathom/main/docs/fathom.schema.json
Fathom:
  Environments: { lab: { } }
```

Startup still refuses an unknown key (`ErrorOnUnknownConfiguration`); the schema only moves the moment you
find out from the first run to the keystroke.

## The root: `Fathom`

The root is the host — the access point. Beneath it, three sections answer three different questions
(`Environments` the tree and what it pulls, `Watches` the subscriptions, `Policies` enforcement) and the rest belong to the process.
A file with no `Fathom:` at its root is refused, naming the file and what its root does hold — it is not read
as an empty host.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Exchange` | section | defaults | the socket set every channel shares, below |
| `Logging` | section | none | levels for everything the host does, below |
| `Telemetry` | section | none | whether metrics name each device, below |
| `Secrets` | map | empty | named secret stores, for a secret that is referred to instead of written, below |
| `Security` | section | none | USM users, below |
| `Mibs` | section | the embedded corpus | where MIB modules come from, below |
| `Policies` | map | empty | named policies: a condition and an effect, in force where assigned |
| `Resilience` | map | empty | named resilience pipelines: Polly's strategies, in force where assigned |
| `Environments` | map | empty | named environments: each an address space, and the tree beneath it |
| `Targets` | map | empty | devices without an environment: the `default` environment's targets, below |
| `Receivers` | map | empty | where traps and informs arrive |
| `Agents` | map | empty | agents this process serves |
| `Watches` | map | empty | named watches: a subscription over what the `Variables` collect (`Where`, `Sinks`, `Rules`); a watch polls nothing |
| `Identify` | section | none | when the tree asks its devices what they are, below |
| `Sinks` | map | empty | named sinks: where the data goes, below |
| `Api` | section | none | the host over HTTP, below |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-top-level -->
```yaml
Fathom:
  Environments:
    lab:
      Interval: 00:00:30
      Timeout: 00:00:02
      Retries: 1
      Variables:
        - { Objects: [sysUpTime, sysName] }   # what every target in lab pulls
      Scopes:
        dc-a: { Targets: { core-1: { Address: 10.0.0.1 } } }
  Watches:
    system: { Where: 'Object.Name == "sysUpTime"' }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-top-level -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab
        .WithInterval(TimeSpan.FromSeconds(30))
        .WithTimeout(TimeSpan.FromSeconds(2))
        .WithRetries(1)
        .Variable("sysUpTime", system => system.WithObjects("sysName"))   // what every target in lab pulls
        .Scope("dc-a", dc => dc.Target("core-1", "10.0.0.1")))
    .Watch("system", system => system.Where("Object.Name == \"sysUpTime\""));
```

---

## `Breaker`

Leaves a device that stopped answering alone for the break instead of asking it every tick. May be said at
an environment, a scope, a target's `Channel`, a `Discover`'s `Channel`, a policy's `Set`.

| Key | Type | Default |
| --- | --- | --- |
| `FailureRatio` | 0..1 | 0.5 |
| `MinimumThroughput` | int ≥ 2 | 10 |
| `SamplingDuration` | duration | 30s |
| `BreakDuration` | duration | 30s |

`FathomTargetNode.Circuit` and `FathomPollStatus.Broken` say when a target is being left alone.

## `Exchange`

The socket set every channel shares: one set per container, demultiplexed by request id — or one per
environment that declares its own. A change is followed: a new set is opened from the changed words, requests go
out on it from then on, and the set it replaces closes once what it was waiting for has answered. Words that
cannot be opened, such as a `Bind` this host does not have, leave the set in use in use (event 1058). A
registration in code (`SnmpExchangeOptions`) wins over the config, and is not followed.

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
FathomConfig config = new FathomConfig()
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

May be said at the root (host-wide, category `Fathom.{Kind}`), an environment, a scope, a target, a
variable branch. Categories are `Fathom.{Kind}.{environment}.{scope}.{target}`; a word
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
FathomConfig config = new FathomConfig()
    .WithLogging(logging => logging
        .WithLevel(LogLevel.Information)
        .WithKind(FathomLogKind.Wire, LogLevel.Debug)
        .WithProvider("Console", LogLevel.Warning)
        .WithBuffer(LogLevel.Debug));
```

---

## `Telemetry`

What the Fathom host's metrics say beyond the defaults. Where they go is the host's: it adds the exporter and subscribes to
the SDK's meters and sources ([Diagnostics](diagnostics.md#metrics-and-traces-beside-the-log)).

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `PerDevice` | bool | `false` | name the device on `fathom.poll.duration`, `snmp.client.operation.duration` and `snmp.client.retransmits`: a series per device, for an estate your exporter can hold |

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-telemetry -->
```yaml
Fathom:
  Telemetry: { PerDevice: true }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-telemetry -->
```csharp
FathomConfig config = new FathomConfig()
    .WithTelemetry(telemetry => telemetry.PerDevice = true);
```

---

## `Secrets`

**Where secrets are kept.** A store is a kind registered in code, as a sink's is, and named here. Any secret in the
config may then be a reference to one, `secret://store/path`: a community at any level, in a policy or on an
agent, and a user's passphrases and keys.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-secrets -->
```yaml
Fathom:
  Secrets:
    ops: { Kind: files, Settings: { Path: /run/secrets } }
  Security:
    Users:
      - { Name: ops, Auth: HmacSha256, AuthPassword: secret://ops/core-routers/auth }   # the file /run/secrets/core-routers__auth
  Environments:
    lab:
      Community: secret://ops/lab
```

# [C#](#tab/csharp)

<!-- snippet: config-file-secrets -->
```csharp
FathomConfig config = new FathomConfig()
    .SecretStore("ops", ops => ops
        .WithKind("files")
        .WithSetting("Path", "/run/secrets"))
    .AddUser("ops", AuthProtocol.HmacSha256, "secret://ops/core-routers/auth")   // the file /run/secrets/core-routers__auth
    .Environment("lab", lab => lab.WithCommunity("secret://ops/lab"));
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `Kind` | string, required | a registered kind: `files`, `environment`, or one registered with `AddFathomSecretStore(kind, add)` |
| `Refresh` | duration | how often the store is read again while the host runs; when unset it is read again only when the config refers to a secret not read yet |
| `Allow` | list | the only secrets this config may read from the store, as paths with wildcards (`core-routers/*` for one level, `snmp/**` for everything beneath); every secret when empty |
| `Settings` | map | the kind's own words, below; a store's settings cannot themselves refer to a secret |

| Kind | Reads | Settings | `secret://ops/core-routers/auth` is |
| --- | --- | --- | --- |
| `files` | a directory of one file per secret, as Docker, Kubernetes and systemd mount them | `Path`, required | the file `core-routers__auth` |
| `environment` | the process's environment variables | `Prefix`, taken off the name | `core-routers__auth` after the prefix |
| `azure-key-vault` | Azure Key Vault, with `AddFathomAzureKeyVault()` | `Uri`, required; `ClientId`, a user-assigned managed identity; `TenantId` | the secret `core-routers--auth` |
| `hashicorp-vault` | HashiCorp Vault's KV version 2 engine, with `AddFathomHashiCorpVault()` | `Address`, else `VAULT_ADDR`; `Mount`, `secret` when it is not said; `Namespace`; `Role` or `RoleId`; `AuthMount`; `AllowInsecureHttp`, only for development on numeric loopback | the field `auth` of the secret `core-routers` |
| `aws-secrets-manager` | AWS Secrets Manager, with `AddFathomAwsSecretsManager()` | `Region`, else the SDK's own; `Prefix`, what every secret's name starts with | the key `auth` of the secret `core-routers` |
| `dpapi` | on Windows, a file of values the Data Protection API encrypted, with `AddFathomSystemSecrets()` | `Scope`, `CurrentUser` when it is not said, or `LocalMachine`; `Path`, the file | the secret `core-routers/auth` |
| `keychain` | on macOS, a keychain, with `AddFathomSystemSecrets()` | `Keychain`, a keychain's file, else the default one; `Service`, `fathom-snmp` when it is not said | the password whose account is `core-routers/auth` |
| `secret-service` | on Linux, the Secret Service of the user's session (GNOME Keyring, KWallet), with `AddFathomSystemSecrets()` | `Service`, `fathom-snmp` when it is not said | the item named `core-routers/auth` |
| `powershell` | whatever `Get-Secret` reads, in the PowerShell module only | `Vault`; the default vault when unset | the secret named `core-routers/auth` |

A secret is read when a target, a user or an agent is made from it. One that is missing, empty or not allowed, or a
store that does not answer, is refused at start naming the key and the store; in a changed file the change is refused
and what was running stays. A line end after a secret is not part of it. A reference at a key that is not a secret is
refused too; a sink's `Settings` may hold one.

`azure-key-vault` signs in as the process is, with a managed or a workload identity or whoever is signed in on a
developer's machine, and needs the `Key Vault Secrets User` role on the vault. It fetches the secrets the config
refers to and no others.

`hashicorp-vault` reads the last part of a reference as the field, so a user's two passphrases are one secret; a reference
of one part, `secret://ops/lab`, is the field `value` of the secret `lab`. `Role` signs in to Kubernetes auth with the pod's
service account, `RoleId` to AppRole with the secret id in `VAULT_SECRET_ID`, and neither uses the token in `VAULT_TOKEN`
or the one `vault login` left. `AuthMount` says where that sign-in is mounted when it is not at its own name. A Vault
address uses HTTPS and redirects are not followed. For a development Vault on this machine only, `AllowInsecureHttp: true`
permits HTTP when `Address` is a numeric loopback address such as `http://127.0.0.1:8200`.

`aws-secrets-manager` signs in as the AWS SDK does everywhere, from the environment, a profile or the role it runs with,
and needs `secretsmanager:GetSecretValue` on the secrets. The last part of a reference is a key of the secret's key/value
pairs; a reference of one part, `secret://ops/lab`, is the whole of a secret stored as plain text. With `Prefix: snmp/`
those two are the secrets `snmp/core-routers` and `snmp/lab`.

`dpapi`, `keychain` and `secret-service` are the operating system's own stores. The command line and the PowerShell module have
the three without registering them, and [write them](../how-to/keep-secrets-in-the-os-store.md): `fathom secret set`,
`Set-FathomSecret`, and in C# `FathomSecretVault`. A config that names another system's kind is refused, naming this one's, and
so is a setting the kind does not have.

With `Refresh`, a secret that changed in its store reaches the targets, users, agents and sinks that use it, and nothing
else is made again. A store that stops answering takes nothing away: the secrets read before stay in use, event 1052
says why, and the health check is Degraded until it answers.

Everything that shows the config (an export, a log, `GET /config`) shows the reference and never the value.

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
FathomConfig config = new FathomConfig()
    .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase");
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `Users[].Name` | string | the USM user name a target's `User` refers to |
| `Users[].Auth` | net-snmp's `MD5` · `SHA` · `SHA-224` · `SHA-256` · `SHA-384` · `SHA-512`, or `HmacMd5` · `HmacSha1` · `HmacSha224` · `HmacSha256` · `HmacSha384` · `HmacSha512`; `None` | the authentication protocol, in any case |
| `Users[].AuthPassword` | string, `[Secret]` | the authentication passphrase, at least 8 octets (RFC 3414 §11.2; a shorter one is refused, naming the row); a key-per-file secret or an environment variable is where it belongs. With no `Auth` to use it, it is refused |
| `Users[].Priv` | net-snmp's `DES` · `AES` · `AES-192` · `AES-256` · `AES-192C` · `AES-256C`, or `Des` · `Aes128` · `Aes192` · `Aes256` · `Aes192Reeder` · `Aes256Reeder`; `None` | the privacy protocol, in any case |
| `Users[].PrivPassword` | string, `[Secret]` | the privacy passphrase, at least 8 octets. With no `Priv` to use it, it is refused |
| `Users[].AuthKey` | hex, `[Secret]` | the authentication key instead of the passphrase (RFC 3414 §2.6's Ku, from `ConvertTo-SnmpUsmKey` or `UsmCrypto.Ku`); a store that holds this holds no passphrase. It is exactly the authentication hash's digest long — 16 octets (32 hex digits) for MD5, 20 for SHA, 28 (56 hex digits) for SHA-224, 32/48/64 for SHA-256/384/512 — and any other length is refused |
| `Users[].PrivKey` | hex, `[Secret]` | the privacy key instead of the passphrase |

Composed first (its section's `Order` is 10), so a target may name a user declared below it in the file.

## `Identify`

**When the tree asks its devices what they are.** Declared, the host identifies every device when it starts
— `sysObjectID`, `sysORTable` — follows every `Discover: lldp://…` or `arp://…` this many hops out, and asks again on
`Every` when one is given. Those are the only times the identifying reads happen: a query never sends them,
and a policy's `Implements(...)` reads what the last pass recorded on the target. `Implements` takes a module
(`Implements("LLDP-MIB")`) or one of its groups or compliances (`Implements("ifCompliance3")`). A compliance the
device claims also claims the groups it mandates, and a module the device lists claims all of them.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-identify -->
```yaml
Fathom:
  Identify: { Every: 01:00:00, Hops: 2 }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-identify -->
```csharp
FathomConfig config = new FathomConfig()
    .WithIdentify(every: TimeSpan.FromHours(1), hops: 2);
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `Every` | duration | how often to ask again; once, at start, when unset |
| `Hops` | 1–16 | how many cables out an exploration follows from each seed; 1 by default. Outside the range the config is refused at start, naming `Fathom:Identify:Hops` |

In code, `root.IdentifyAsync()` and `root.ExploreAsync(hops)` do the same on demand.

Identifying asks every target, so a scope that discovers from a network is
[scanned](network-requirements.md#what-scans-a-network) each time, and exploring asks devices the config does not list.

## `Mibs`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Directories` | list | empty | directories of modules, or globs beneath one (`vendors/cisco/**`, `**/*-MIB`, `/usr/share/snmp/mibs/*.txt`): the part before the first wildcard is the directory, the rest is matched beneath it. A relative path is the process's working directory's |
| `Modules` | list | empty | individual module files |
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
    Settle: 00:00:05
```

# [C#](#tab/csharp)

<!-- snippet: config-file-mibs -->
```csharp
FathomConfig config = new FathomConfig()
    .WithMibs(mibs =>
    {
        mibs.Directories.Add("/usr/share/snmp/mibs");
        mibs.Directories.Add("vendors/**/*-MIB");
        mibs.Modules.Add("mibs/ACME-MIB.mib");
        mibs.Settle = TimeSpan.FromSeconds(5);
    });
```

---

The embedded standard set is always beneath what a config adds. A module file, or a directory word's directory, that is not there is refused at start naming its key (`Fathom:Mibs:Modules:0`). A compiled assembly that is missing, stale or does not verify is not an error: it is logged (events 2011, 2012) and its module stays names only. The types the section makes are the host's `MibTypes` ([MIBs as types](mibs-as-types.md#compiled-at-run-time)); they follow the section: a changed `Mibs` section, or an edited MIB file under `Follow`, composes them again and swaps them in (event 2016), and a set that cannot be composed leaves the working one in place (event 2017).

## `Policies`

**Enforcement: if the device is this, then this must hold — over whatever its row said.** A policy is a
*definition*, declared once here by name, and an *assignment*: in force wherever a node names it
(`Policies: [name]` on an environment, a scope, a target or a variable), and nowhere else: a policy no node
assigns is in force nowhere, and the start says so (warning 1038).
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
      Add: { Variables: [ { Objects: [cpmCPUTotalTable] } ], Tags: { detail: full } }
    no-v1:
      When: Version == "V1"
      Effect: Deny
    seen:
      When: In("10.99.0.0/16")
      Effect: Audit
      Log: { Level: Warning, Message: a device in the quarantine range }
    port-down:                            # reacts to what the device reports
      Observed: Object.Name == "ifOperStatus.1" && Value == 2
      Holds: 00:05:00
      Effect: Modify
      Set: { Interval: 00:00:10 }
  Environments:
    acme:
      Policies: [no-v1, cisco-detail, seen, port-down]   # in force beneath the environment, and nowhere else
      Scopes:
        hq:
          Policies: [v3-for-core]         # and beneath hq
          Targets:
            lab-1: { Address: 10.40.9.1, Exempt: [no-v1] }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-policies -->
```csharp
FathomConfig config = new FathomConfig()
    .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
    .Policy("v3-for-core", policy => policy
        .Where("Tag(\"role\") == \"core\"")
        .Modify(set => set.WithUser("ops")))                  // a user Security declares
    .Policy("cisco-detail", policy => policy
        .Where("Tag(\"vendor\") == \"cisco\"")
        .Append(add => add.Variable("cpmCPUTotalTable").WithTags("detail=full")))
    .Policy("no-v1", policy => policy
        .Where("Version == \"V1\"")
        .Deny())
    .Policy("seen", policy => policy
        .Where("In(\"10.99.0.0/16\")")
        .Audit("a device in the quarantine range", LogLevel.Warning))
    .Policy("port-down", policy => policy                 // reacts to what the device reports
        .Observing("Object.Name == \"ifOperStatus.1\" && Value == 2")
        .WithHolds(TimeSpan.FromMinutes(5))
        .Modify(set => set.WithInterval(TimeSpan.FromSeconds(10))))
    .Environment("acme", acme => acme
        .Assign("no-v1", "cisco-detail", "seen", "port-down") // in force beneath the environment, and nowhere else
        .Scope("hq", hq => hq
            .Assign("v3-for-core")                            // and beneath hq
            .Target("lab-1", "10.40.9.1", lab => lab.Exempt("no-v1"))));
```

---

| Key | Type | Meaning |
| --- | --- | --- |
| `When` | expression | which devices: a predicate over the target — `Tag("role") == "core"`, `Name.StartsWith("edge-")`, `In("10.0.0.0/8")`, `ResolvedEndPoint.Port == 161`, `Version == "V3"`, `Implements("ifCompliance3")`. Every device when unset |
| `Observed` | expression | which samples put the policy in force: a predicate over a sample, in the plane's grammar — `Object.Name == "hrStorageUsed.1" && Value > 90`. Unset, the policy applies when the tree composes; set, it applies at the device from the sample that matches |
| `Holds` | duration | how long an observed policy stays in force after its last matching sample — hysteresis, so a device flapping across a line is not re-paced every tick. Zero when unset; an observed `Deny` must state it |
| `Effect` | `Modify` · `Append` · `Deny` · `Audit` | what happens to a device the condition selects; `Modify` by default |
| `Set` | section | what `Modify` states: `Community`, `Version`, `User`, `Timeout`, `Retries`, `MaxRepetitions`, `Breaker`, `Deadline`, `InFlight`, `Rate`, `Resilience`, `Interval`, `Stagger` |
| `Add` | section | what `Append` adds: `Tags` (map), `Variables` (branches) |
| `Log` | section | what `Audit` says: `Level`, `Message` |

**Order.** The tree settles a device first, nearest winning. The policies in force at it then apply, root
first: the ones assigned nowhere (by name), then each level's assignments from the environment down to the
row, so **the nearest assignment speaks last** and a scope's policy overrides the environment's. A policy's
`Interval` is enforced over the watch's own cadence, which nothing in the tree could reach. An `Exempt` on a
node removes a policy for that node and everything beneath, whatever assigned it above.

**Observed.** A policy with `Observed` is *armed* at the devices its `When` selects and applied by the data
plane, sample by sample: a sample that matches puts it in force at the device that reported it — that
device is routed again at the policy's cadence, with its variables, or off every route for a `Deny` — and a
later sample of the same object that does not match releases it once `Holds` has passed since the last
match. A denied device is not polled, so nothing polled can lift the denial; its `Holds` does. What the plane
can apply live is the cadence, a watch, a denial and an audit: a credential or a wire word is settled when
the device is composed, and an observed policy stating one is refused where it is written. Each activation
and release is an event (1017–1019) under `Fathom.Rules`.

A device addressed by a name nothing has resolved yet has no address, so `In(...)` and
`ResolvedEndPoint` do not select it. A condition that does not parse, a `User` no `Security` declares, an
effect without its payload, or an assignment of a name the config does not declare is a startup failure
naming the key.

A condition a file cannot spell is a lambda in code: `snmp.Policies.Add("x", p => p.Where(t => …).Modify(…))`
through `AddFathom`; `FathomHost.From(options)` refuses it by name, since it reads the graph as a config.

## `Resilience`

What Polly calls a policy: a resilience pipeline that every exchange with a device goes through. A pipeline is declared
once, by name, and assigned by name with `Resilience: [name, …]` on an environment, a scope, a target or a policy's
`Set`. As with every reach word, the nearest level that names any wins, so a scope that names its own replaces what its
environment named.

| Key | Type | Meaning |
| --- | --- | --- |
| `Retry` | Polly `RetryStrategyOptions` | ask again when the device does not answer: `MaxRetryAttempts`, `Delay`, `BackoffType`, `UseJitter`, `MaxDelay` |
| `Timeout` | Polly `TimeoutStrategyOptions` | the most a whole exchange may take, retries included: `Timeout` |
| `CircuitBreaker` | Polly `CircuitBreakerStrategyOptions` | leave a device alone once it stops answering: `FailureRatio`, `MinimumThroughput`, `SamplingDuration`, `BreakDuration` |
| `RateLimiter` | Polly `RateLimiterStrategyOptions` | how many exchanges may be outstanding: `DefaultRateLimiterOptions: { PermitLimit, QueueLimit, QueueProcessingOrder }` |

The keys are Polly's own options types, spelled as Polly's documentation spells them, so nothing is mapped in between.
A strategy a pipeline states takes the place of the wire word of the same kind: `Retry` replaces `Retries`, `Timeout`
replaces `Deadline`, `CircuitBreaker` replaces `Breaker`, and `RateLimiter` replaces `InFlight` and `Rate`. A word
the pipeline says nothing about still applies. Several names wrap the exchange in the order they are listed, the first
outermost.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-resilience -->
```yaml
Fathom:
  Resilience:
    fragile:
      Retry: { MaxRetryAttempts: 4, BackoffType: Exponential, Delay: 00:00:00.200 }
      Timeout: { Timeout: 00:00:10 }
  Environments:
    lab:
      Scopes:
        dc-a/rack-4:
          Resilience: [fragile]          # every device in rack-4 goes through it
          Targets:
            edge-1: { Address: 10.0.4.1 }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-resilience -->
```csharp
FathomConfig config = new FathomConfig()
    .Resilience("fragile", fragile =>
    {
        fragile.Retry = new() { MaxRetryAttempts = 4, BackoffType = DelayBackoffType.Exponential, Delay = TimeSpan.FromMilliseconds(200) };
        fragile.Timeout = new() { Timeout = TimeSpan.FromSeconds(10) };
    })
    .Environment("lab", lab => lab
        .Scope("dc-a/rack-4", rack => rack
            .WithResilience("fragile")                                       // every device in rack-4 goes through it
            .Target("edge-1", "10.0.4.1")));
```

---

`fathom.GetEffectiveSettings("edge-1")` reports `Resilience: fragile, from scope lab/dc-a/rack-4`. A name no
`Resilience` entry declares, an entry that states no strategy, and a value Polly's own validation refuses (a
`MaxRetryAttempts` below one, a `FailureRatio` above one) are each a startup failure naming the key.

What only code can say, such as a `ShouldHandle` predicate, an `OnRetry` callback or a hedging strategy, goes on
Polly's own builder: `.Resilience("hedged", r => r.Strategies(builder => builder.AddHedging(…)))` through `AddFathom`.

## `Environments`

**The tree: an address space, and how it is reached.** A customer, a VRF, a site behind its own management
network. Two environments may both hold `10.0.0.1`; a device's identity is its environment, its address and
its credential. Every word here cascades to the devices beneath, nearest wins.

| Key | Type | Meaning |
| --- | --- | --- |
| `Name` | string | what to call it; the map key when unset; stamped on every sample as `Environment` |
| `Community`, `Version`, `User` | as a target's | the credential every device beneath is spoken to with, unless a level nearer says otherwise |
| `Timeout`, `Retries`, `MaxRepetitions`, `Deadline`, `InFlight`, `Rate`, `Breaker` | wire words | cascade to every device's channel |
| `Resilience` | list of names | the resilience pipelines every device's exchanges go through; nearest level that names any wins |
| `Interval`, `Stagger` | duration | the cadence a watch with none of its own falls back to, and how wide the first ticks spread |
| `Exchange` | section | this environment's own socket set, `Bind` to the address that reaches its address space; unset, the host's one set |
| `Logging` | section | levels for everything beneath |
| `Variables` | list | branches every device beneath watches |
| `Scopes` | map | scopes beneath, below |
| `Targets` | map | devices at the top of the environment |
| `Discover` | section | devices from a service, below |
| `Policies`, `Exempt` | lists of names | assignments in force beneath this node |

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
        hq: { Community: hq-ro, Targets: { core-1: { Address: 10.40.1.1, Tags: { role: core } } } }
    globex:
      Scopes:
        dc: { Targets: { core-1: { Address: 10.40.1.1 } } }   # the same address, a different device
```

# [C#](#tab/csharp)

<!-- snippet: config-file-environments -->
```csharp
FathomConfig config = new FathomConfig()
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

A **scope**: a place in an environment where targets live — a datacentre, a hall, a rack — and the reach every
target in it shares. A scope may hold scopes, as deep as the deployment is, and its key is its **path**:
`dc-a/rack-4` is the scope `rack-4` inside `dc-a`, so a deep tree is written flat, each level once. A level a path
passes through need not be declared; one that is not says nothing. One path names one scope, so writing it both as a
path and nested is refused at start, with both places named. Where a device lives is one answer per device, which a
tree holds; anything cross-cutting (a role, a vendor) is a [tag](#targets) or a [policy](#policies), which select a
target wherever it sits. A site never
changes the address space, and it never selects: what a class of device must have is a policy, what a class
of device collects is a [watch](#watches).

In code the path is the same: `fathom.Environments["lab"]["dc-a"]["rack-4"]["core-1"]`, and `Targets["core-1"]`
reaches a target wherever it sits.

| Key | Type | Meaning |
| --- | --- | --- |
| `Name` | string | what to call it; the map key when unset |
| `Community`, `Version`, `User`, `Interval`, `Timeout`, `Retries`, `MaxRepetitions`, `Stagger`, `Deadline`, `InFlight`, `Rate`, `Breaker`, `Resilience`, `Logging` | as an environment's | the scope's words, for everything beneath |
| `Variables` | list | branches every target beneath watches, added to what the levels above watch, below |
| `Targets` | map | the scope's targets |
| `Discover` | section | targets from a service, below |
| `Policies`, `Exempt` | lists of names | assignments in force beneath this node |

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
            - { Objects: [system] }
            - { Objects: [ifTable], Interval: 00:01:00 }
          Targets:
            core-1: { Address: 10.0.0.1, Community: public }
            10.0.7.1: { Tags: { rack: "7" } }      # a row with no name
            10.0.7.2: { Tags: { rack: "7" } }
        campus:
          Discover: { Service: 10.20.0.0/16, Community: public }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-scopes -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab
        .Scope("dc-a", dc =>
        {
            dc.WithInterval(TimeSpan.FromSeconds(15))
                .Variable("system")
                .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))
                .Target("core-1", "10.0.0.1", core => core.WithCommunity("public"));
            dc.Targets["10.0.7.1"] = new SnmpTargetOptions { Tags = { ["rack"] = "7" } };   // keyed by its address: the key is its name too
            dc.Targets["10.0.7.2"] = new SnmpTargetOptions { Tags = { ["rack"] = "7" } };
        })
        .Scope("campus", campus => campus
            .Discover("10.20.0.0/16", discover => discover.WithCommunity("public"))));
```

---

A deeper tree, written flat: `dc-a` once with its own words, and its rack by path. The fluent `Scope` takes the same path.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-scope-paths -->
```yaml
Fathom:
  Environments:
    lab:
      Scopes:
        dc-a:
          Interval: 00:00:30
        dc-a/rack-4:                  # the scope rack-4, inside dc-a
          Timeout: 00:00:01
          Targets:
            core-1: { Address: 10.0.4.1 }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-scope-paths -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab
        .Scope("dc-a", dc => dc.WithInterval(TimeSpan.FromSeconds(30)))
        .Scope("dc-a/rack-4", rack => rack                                   // the scope rack-4, inside dc-a
            .WithTimeout(TimeSpan.FromSeconds(1))
            .Target("core-1", "10.0.4.1")));
```

---

### `Variables`

**What to pull.** A variable names objects, and every target beneath the level that says it pulls them, at the
variable's cadence: this is the only thing that polls. Declarable on an environment, a scope and a target. How
the wire behaves is the target's conversation, one channel for every variable on it, so a variable says how
often and never how long. A config with no variable pulls nothing, and its host has no plane.

| Key | Type | Meaning |
| --- | --- | --- |
| `Objects` | list, required | what to pull, by name or OID: `sysUpTime`, a whole table or subtree (`ifTable`, `system`), `1.3.6.1.2.1.2.2` |
| `Name` | string | what to call it — a Zabbix template is cut per variable and named by it; the first object when unset |
| `Interval`, `Stagger` | duration | its cadence; unset, the level's, and one minute where the tree says nothing |
| `Logging` | section | its rules; its level is its target's |
| `Policies`, `Exempt` | lists of names | policies in force on what it pulls: a cadence enforced on it, or a denial of it |

**Variables add up.** A level adds what it pulls to what the levels above pull. "What should this device be
asked" is a set-valued question — a device is a switch *and* PoE-capable *and* an edge device, and it is
asked for the objects of all three — so every level may answer it and none has to know what the others said. This
is the same rule the protocol follows: a fact whose answer must be singular gets one source, and a fact
whose answer is a union gets as many as care to speak.

An object named at more than one level is still pulled **once**, at the words of the nearest level that named
it, exactly as every other word cascades. So restating an object is how a level re-paces it:

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-variables -->
```yaml
Fathom:
  Environments:
    lab:
      Variables:
        - { Objects: [system] }                          # everything in lab pulls this
      Scopes:
        east:
          Variables:
            - { Objects: [ifTable], Interval: 00:01:00 }  # ... and everything in east pulls this too
          Targets:
            core-2:
              Address: 10.0.0.2
              Variables:
                - { Objects: [ifTable], Interval: 00:00:05 }   # one branch, re-paced, not a second
                - { Objects: [1.3.6.1.4.1] }                   # and one more, added
```

# [C#](#tab/csharp)

<!-- snippet: config-file-variables -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab
        .Variable("system")                                                        // everything in lab pulls this
        .Scope("east", east => east
            .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))   // ... and everything in east pulls this too
            .Target("core-2", "10.0.0.2", core => core
                .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromSeconds(5)))   // one branch, re-paced, not a second
                .Variable("1.3.6.1.4.1"))));                                       // and one more, added
```

---

core-2 pulls three things: `system`, `ifTable` every five seconds, and the enterprise subtree.

Restating is not removal. A union cannot express subtraction, and an object a device does not implement
answers `noSuchObject` and costs one exchange — or none, once the device has said what it implements
(`Identify`). A variable is a cadence, not a fence: a read of an object no variable names (`GetAsync`,
`WalkAsync`, the CLI's `get`) is still asked.

### `Discover`

A scope whose targets come from a service instead of a list.

| Key | Type | Meaning |
| --- | --- | --- |
| `Service` | string | a name the framework's service discovery resolves: the `Services:` section of config (`Services:switches:snmp: [10.0.0.1, ...]`), a hostname, a network in CIDR notation (IPv4, no wider than /16: a target per host address), a seed device's neighbours (`lldp://core-1`), or the machines in its ARP table (`arp://core-1`); `lldp://*` and `arp://*` take every device already in the environment as a seed |
| `Networks` | list | the networks this source may discover into, in CIDR notation (`[10.0.0.0/8, 192.168.0.0/16]`); `[0.0.0.0/0, ::/0]` is every address there is — both, because membership is per family, so `0.0.0.0/0` alone leaves out a neighbour that has only an IPv6 address. A discovered address in none of them does not become a target. **A neighbour source (`lldp://`, `arp://`) must name at least one** — every other source states its own extent (a sweep is a prefix, `Services:` is a list, a hostname is one device), so this is the only one that has to say what it reaches, and a config that does not say is refused where it is written |
| `Community`, `User`, `Version` | as a target's | what every discovered target is spoken to with |
| `Tags` | map | what every discovered target is — `{ source: sweep, site: branch }` — so a swept range is selectable afterwards |
| `Channel` | section | the wire words for every discovered target |

> [!IMPORTANT]
> A `Service` that is a network scans it. Every host address is a target, the empty ones too, so each read, poll or
> identify over the scope asks them all, with the scope's community, and a poll does it at every interval. `arp://` does the
> same to every machine the seed has talked to, inside `Networks`. See
> [What scans a network](network-requirements.md#what-scans-a-network).

Discovered targets arrive and leave under a reader that is never restarted: the source's change token
(a config reload, a DNS record's period) is the same reconcile a config change takes.

**Neighbours.** `lldp://<seed>` names nothing until the tree explores: `root.ExploreAsync(hops)` identifies
every device, reads the seed's LLDP neighbours, and the management address each neighbour reports becomes a
discovered target spoken to with this block's words — then the tree composes again, and the next hop starts
from the devices that arrived. `Networks` is what keeps an exploration inside the address space it belongs to,
and a neighbour source without it is refused when the config binds — `Identify:Hops` says how far out an
exploration walks and never how wide, so the config states the width. A `Deny` policy over `In(...)` is a
different question: what a target may be asked, not what becomes one, since a denied device the tree holds is
still a device it holds. The `Channel` says which port the neighbours answer on when it is not 161. A neighbour the environment
already holds — a target with the system name LLDP reports, one at the address and port the neighbour would be
read at, or one that claims the chassis id LLDP reports it by (`lldpLocChassisId`, whatever it is named here and
whichever of its addresses the neighbour advertises) — is that target, not a second one; and a new device two seeds
hear at two of its addresses is discovered once, as one target per chassis. A seed that names no target in its environment explores nothing,
and says so (warning 1029, naming the seed and the targets the environment holds). When the seed you named does not answer, what it gave
before stands.

**ARP tables.** `arp://<seed>` is explored the same way, from the seed's ARP table and its IPv6 neighbour cache
(`ipNetToPhysicalTable`, and `ipNetToMediaTable` on an older device). Use it where devices do not speak LLDP: a router knows every
machine it has talked to on its networks.

```yaml
Fathom:
  Environments:
    campus:
      Community: public
      Targets:
        core-1: { Address: 10.40.0.1 }
      Scopes:
        floor-2:
          Discover: { Service: arp://core-1, Networks: [10.40.2.0/24] }
  Identify: { Every: 01:00:00 }
```

- **Every machine in `Networks` becomes a target**, a laptop as well as a switch, and one that is no agent is asked and stays silent. Keep
  `Networks` to where your devices are. Every exploration after the first, and every further `Identify:Hops`, asks each of them what it is.
- **A machine is one target.** One with IPv4 and IPv6 is reached at its IPv4 address. A device the environment already holds is known by any address
  it says is its own, so a router is not added again for each network it is on.
- **What is left out:** the seed's own addresses, entries nobody answered, and broadcast, multicast and IPv6 link-local addresses.
- **An entry that ages out of the table leaves the scope** at the next exploration. Polling a machine through the router keeps its entry alive.

Several scopes may name one seed, each with its own `Networks`. A device that two sources hear is found by one of them.

## `Targets`

A map, keyed by the device's name: `Targets: { core-1: { Address: 10.0.0.1 } }`. The key is unique at its level, it
is how `environment.Targets["core-1"]` finds the device, and it is the address too when the row states none — so a
device known by its DNS name is just `core-1.example.net: {}`. Two environments or scopes may each hold a `core-1`: from
above them, say which by its path, `acme/core-1`. A name that fits more than one device is refused, never guessed.

| Key | Type | Meaning |
| --- | --- | --- |
| `Address` | string | `host`, `host:port`, `[::1]:161`; the key when unset; a name resolves through discovery before the tree composes and re-resolves on the record's period and when the host's addresses change |
| `Name` | string | what to call it; the key when unset |
| `Version` | `V1` · `V2c` · `V3` | `V2c` when unset. `1`, `2c` and `3` are read as snmpget reads them; any other number is refused |
| `Community` | string, `[Secret]` | for v1/v2c; `public` when unset |
| `User` | string | a USM user's `Name` from `Security`, for v3 |
| `Timeout`, `Retries`, `MaxRepetitions`, `Deadline`, `InFlight`, `Rate`, `Breaker`, `Resilience` | wire words | the target's own, as an environment's or a scope's are; nearest wins |
| `Channel` | section | the port, and the wire words as a section, below |
| `Variables` | list | what this target pulls, added to what the levels above it pull |
| `Tags` | map | what the device is — `{ role: core, site: dc-a, poe: "" }` — for a condition to select on |
| `Interval`, `Stagger` | duration | the target's cadence words, for a variable with none of its own |
| `Logging` | section | the target's levels |
| `Policies`, `Exempt` | lists of names | policy assignments in force at this device |

A target is its name and its conversation (address, version, credential), so the same row declared at two levels of
one environment is one target, polled once, at the first place it was declared. Two names on one address are
two targets — two views of one agent — and each is found by its own name. A row keyed by its address alone (and every
target `Discover` finds) is the device by its conversation alone: it joins a target already declared there
rather than polling it a second time.

### `Channel` (a target's, a `Discover`'s)

On a target the row and its `Channel` are one level: a wire word is said in one of the two places
(`{ Address: 10.0.0.1, Timeout: 00:00:02 }` and `{ Address: 10.0.0.1, Channel: { Timeout: 00:00:02 } }` mean the
same), and a word said in both is refused at start, naming both keys.

| Key | Type | Meaning |
| --- | --- | --- |
| `Port` | 1..65535 | 161 when unset |
| `Timeout` | duration | one exchange |
| `Retries` | 0..16 | retransmits |
| `MaxRepetitions` | int ≥ 1 | a walk's page size: how many successors each GETBULK step asks for; 25 when no level says; halved for the rest of a walk when the agent answers `tooBig` |
| `Breaker` | section | as above |
| `Deadline` | duration | the whole exchange |
| `InFlight` | int ≥ 1 | outstanding at once |
| `Rate` | number > 0 | a second |

## `Targets` at the root

Devices without an environment: the shorthand for `Environments: { default: { Targets: … } }`, for an application that
only talks to a few devices or an estate small enough to need no tree. Each row is a target, with every key a target
has; the graph folds them into the `default` environment when it is bound, so a name declared both here and there is
refused. Every target, wherever it is declared, is a keyed service by its name (`[FromKeyedServices("uplink")]
ISnmpChannel`) and is minted by `ISnmpChannelFactory.Create(name)`.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-targets -->
```yaml
Fathom:
  Targets:
    lab-core-1: { Address: 127.0.0.1:18161, Community: public, Timeout: 00:00:01 }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-targets -->
```csharp
FathomConfig config = new FathomConfig()
    .Target("lab-core-1", "127.0.0.1:18161", target => target
        .WithCommunity("public")
        .WithTimeout(TimeSpan.FromSeconds(1)));
```

---

## `Receivers`

Where traps and informs arrive: a stream, not a node of the tree. Opened when the host starts; also a keyed
service (`ISnmpNotificationReceiver`). An inform is acknowledged from the socket it arrived on.

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Bind` | string, required | | `host`, `host:port`, `[::]:162`; port 162 by default; an unspecified address is one socket per address the host has |
| `Buffer` | int | 1024 | how many notifications may wait for the reader; always bounded, because a trap needs no credentials and its source can be forged |
| `WhenFull` | `Wait` · `DropOldest` · `DropNewest` · `DropWrite` | `Wait` | what to do when the buffer is full; waiting is lossless and still acknowledges informs; `DropNewest` and `DropWrite` both discard the arriving notification; every drop is counted and logged (event 1505) |
| `EngineId` | hex | | this receiver's engine identity for v3 informs (RFC 3414 §2.2), stable across restarts |
| `EngineIdFile` | path | | where a receiver engine identity and boot count are kept across restarts |
| `Enterprise` | number | 99999 | the IANA Private Enterprise Number used when minting a receiver engine identity |

## `Agents`

An agent this process serves. A config names it, says where it binds, who may read and write it, and —
with `Serves` — what it answers from: a variable set saved as JSON. Code can supply anything richer instead
(`AddSnmpAgent("sim", provider => new SnmpAgent(values))`); an agent is given one or the other, and one with
neither is refused when it binds, naming both ways.

| Key | Type | Meaning |
| --- | --- | --- |
| `Bind` | string, required | `host`, `host:port`, `[::]:161`; 161 by default; an unspecified address is one socket per address, and a reply leaves from the address it was asked on |
| `Community` | string, `[Secret]` | who may read it; anyone when unset, unless the agent serves v3 (users and an engine identity): then no v1 or v2c request is answered until a community is named here or in `Communities` (event 1607) |
| `WriteCommunity` | string, `[Secret]` | who may write it, and read it (net-snmp's `rwcommunity`); no community writes when unset, and the read `Community` never does. Like `Community`, it is the word for a request from no listed network: it never writes from a network `Communities` restricts |
| `WriteCommunities` | map CIDR → community, `[Secret]` | a write community per source network (`rwcommunity ops-rw 10.0.0.0/8`); a request from a network `Communities` or this map lists — the longest prefix across both — writes only with that network's entry here |
| `WriteUsers` | list of user names | the USM users whose SET it applies (net-snmp's `rwuser`); every other user it serves reads and is refused a write. A name `Security: Users` does not declare is refused |
| `Serves` | path | what it answers from: a file `SnmpVariableSet.ToJson()` wrote (`.json`) or a `.snmprec` recording; relative to the working directory; a path that is not there is refused at startup |
| `SecurityLevel` | `NoAuthNoPriv` · `AuthNoPriv` · `AuthPriv` | minimum accepted security level. `AuthNoPriv` or `AuthPriv` also excludes v1 and v2c |
| `Concurrency` | 1..4096 | how many requests it handles at once |
| `Communities` | map CIDR → community | a community per source network, longest prefix first; a request from a listed network must carry that network's community |
| `EngineId` | hex | this engine's identity, which a v3 client discovers and localises every credential against. It must be stable across restarts. Its starts are counted (`snmpEngineBoots`, RFC 3414 §2.2, which replay protection rests on): in `EngineIdFile` when that is given too, otherwise in `fathom-snmp/engines/<EngineId>.state` under the process's state directory — systemd's `STATE_DIRECTORY`, or the account's local application data. An agent that cannot keep the count is refused when it binds, naming `EngineIdFile`; one with USM users and neither key serves v1 and v2c only, and says so (event 1602) |
| `EngineIdFile` | path | where an engine identity is kept across restarts: alone, one minted there once with its count of starts, for an agent with no fixed one to give; beside `EngineId`, that identity's count |
| `Enterprise` | number | the IANA Private Enterprise Number an identity is minted under; the documentation's 99999 when unset |

**Serving v3.** The agent's USM engine verifies against whatever `IUsmUserStore` the host registered — the
config's own `Security:Users:`, a folder of
credential files, a keyring — so the identities a manager uses and the identities an agent accepts are one set. A host that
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
FathomConfig config = new FathomConfig()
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

**The saved variable set.** `set.ToJson()` writes a variable set — a capture from `GetSubtreeAsync`, a set built
by hand — and `SnmpVariableSet.FromJson(json)` reads it back; `Serves` is the second, done for you. One entry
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

**A subscription: a named view of what the variables pull.** A watch polls nothing. It narrows the one
`FathomDataPlane` the container hands out with its `Where`, feeds the sinks it names, and raises an alert when a rule
matches; `plane.Watch("name")` (and `Watch-SnmpValue -Watch name`) is its stream. What is pulled, and how often,
is the variables' business; which of it a consumer cares about is the watch's.

| Key | Type | Meaning |
| --- | --- | --- |
| `Where` | expression | which samples, in the plane's `Where(string)` grammar: `Object.Name == "ifOperStatus.1"`, `Scope == "hq/rack-1"` (a sample's `Scope` is its scope's path), `InScope("hq")` (a scope and every scope under it), `Target.StartsWith("core-")`, `Tag("role") == "core"` (the tags of the target it came from); every sample when unset |
| `Sinks` | list of names | the sinks it feeds; a sink receives only what the watches naming it let through |
| `Rules` | list | what raises an alert: the keys below |

A rule raises an alert when it becomes true of an object, and clears it, once, when it stops being
([Alert on a condition](../how-to/alert-on-a-condition.md)):

| Key of a rule | Type | Meaning |
| --- | --- | --- |
| `When` | expression | the condition, in the same grammar. One that names no object and no value, `IsUnreachable`, is about the device: one alert for each device |
| `Level` | level | at what level it is logged (events 1010 and 1055), and the `level` a webhook is told |
| `Message` | string | what to say |
| `For` | duration | how long it must stay true first; at once when unset |
| `Repeat` | duration | how often to say it again while it stays true; once when unset, at every poll when `0s` |

A value is compared with a number or with the label the MIB gives it: `Value == 2` and `Value == "down"` are the same
question of `ifOperStatus`, and case does not matter in the label. `Text` is the rendered value itself, for a part of it:
`Text.StartsWith("Gi")`. `Column("ifAdminStatus")` is what another column of the same row said in the same poll, compared as a
value is; it is empty when the same variable does not poll that column. `Rate` is how fast a polled counter went up since the poll before, in its units a second, and
`IsUnreachable` whether the device did not answer.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-watches -->
```yaml
Fathom:
  Environments:
    acme:
      Variables:
        - { Objects: [ ifTable ], Interval: 00:00:30 }                       # pulled from every target in acme
      Scopes:
        branch:
          Variables:
            - { Objects: [ ifHCInOctets, ifHCOutOctets ], Interval: 00:15:00 }   # pulled here only
          Targets: { branch-1: { Address: 10.50.0.1 } }
  Watches:
    core-ifs:
      Where: Target.StartsWith("core-")                         # the samples it subscribes to
      Rules:
        - { When: 'Object.Name == "ifOperStatus.1" && Value == 2', Level: Warning, Message: "port 1 went down" }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-watches -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("acme", acme => acme
        .Variable("ifTable", ifs => ifs.WithInterval(TimeSpan.FromSeconds(30)))   // pulled from every target in acme
        .Scope("branch", branch => branch
            .Variable("ifHCInOctets", wan => wan
                .WithObjects("ifHCOutOctets")
                .WithInterval(TimeSpan.FromMinutes(15)))  // pulled here only
            .Target("branch-1", "10.50.0.1")))
    .Watch("core-ifs", ifs => ifs
        .Where("Target.StartsWith(\"core-\")")           // the samples it subscribes to
        .Rule("Object.Name == \"ifOperStatus.1\" && Value == 2", LogLevel.Warning, "port 1 went down"));
```

---

A sink a watch names must be one the config declares. A sink no watch names receives nothing, and a
policy no level assigns is in force nowhere: both are said at start (warning 1038), not refused, so a central
library of definitions can sit beside the levels that use some of them.

## `Sinks`

**Where the data goes.** A sink kind is registered in code — the way a logging provider is — and named here,
the way `Logging: Providers` names one. From the host's start the data plane feeds each sink the samples of the
watches that name it (`Sinks: [name]` on a watch), narrowed again by the sink's own `Where`, and the sink takes it from there: windows it, rates it, stores it, scores it.

# [fathom.yaml](#tab/yaml)

<!-- configuration: config-file-sinks -->
```yaml
Fathom:
  Watches:
    ports: { Where: 'Object.Name.StartsWith("if")', Sinks: [audit, history, odd] }   # a sink is fed by the watches that name it
  Sinks:
    audit:   { Kind: log,    Where: 'Object.Name == "ifOperStatus.1"', Settings: { Level: Warning } }
    history: { Kind: store,  Where: 'Object.Name.StartsWith("if")', Settings: { BatchSize: 500, FlushInterval: 30s } }
    odd:     { Kind: spikes, Settings: { Confidence: 99, History: 60, Rates: true } }
```

# [C#](#tab/csharp)

<!-- snippet: config-file-sinks -->
```csharp
FathomConfig config = new FathomConfig()
    .Watch("ports", ports => ports
        .Where("Object.Name.StartsWith(\"if\")")
        .WithSinks("audit", "history", "odd"))               // a sink is fed by the watches that name it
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
| `Kind` | string, required | a registered kind: `log`, `file` and `webhook` (always), `store` (`AddFathomStore`), `spikes` (`AddFathomAnalysis`), or one the host registered with `AddFathomSink<TSink>()` |
| `Where` | expression | which samples, in the plane's grammar; every sample when unset |
| `Buffer` | int | how many samples may wait for the sink while it is busy; 1,048,576 when unset, at about 240 bytes each. A full buffer drops its oldest, counted and logged (events 1032 and 1033) |
| `Settings` | map | the kind's own words — `Level` for `log`; `Path` for `file`; `Url`, `Body` and `Authorization` for `webhook`; `BatchSize` (samples per write) and `FlushInterval` (the longest a sample waits in a partial batch; `10s` by default) for `store`, overriding `FathomStoreOptions` for that sink; `Confidence`, `History`, `Rates`, `Level` for `spikes` |

**`file`** writes each sample as a line of JSON to `Path`, and creates the folder. A `{date}` in the path is the sample's
day in UTC, so `history-{date}.jsonl` is a file a day; deleting old ones is yours.

**`webhook`** takes alerts and not samples: it posts what the rules of the watches that name it raise and clear, so one of
those watches must have `Rules`. `Body` is the JSON to send in place of the default, with `{text}`, `{state}`, `{level}`,
`{message}`, `{environment}`, `{scope}`, `{target}`, `{interface}`, `{object}`, `{value}`, `{rate}`, `{since}` and `{at}` where they go;
`Authorization` is sent as that header.

A kind nobody registered is a startup failure naming the key. A sink that fails is logged with its name and
the plane continues without it. A sink of your own is a class with a `Kind` and a constructor taking its
name and options (`IFathomSink`, `IFathomSinkKind`), registered with `AddFathomSink<TSink>()`.

## `Api`

**The Fathom host over HTTP, where the config says.** `app.MapFathom()` in an ASP.NET Core host mounts the control
plane and the data plane at `Path`.

| Key | Type | Meaning |
| --- | --- | --- |
| `Path` | string | where the routes are; `/snmp` by default |
| `Writable` | bool | whether `PUT /config/{key}` writes the config; off by default |
| `WritableSections` | list | the sections a write may reach, by the key's first word; `Environments` and `Watches` when none is named. A key anywhere else is `403` (event 1047) |
| `WritePolicy` | string | the authorization policy `PUT /config/{key}` requires as well as `AuthorizationPolicy`; none when unset |
| `Plane` | bool | whether `GET /plane` streams the data plane and `GET /plane/status` reports it; on by default |
| `AuthorizationPolicy` | string | the ASP.NET Core authorization policy every route requires; the host's default policy when unset |
| `AllowAnonymous` | bool | serve every route to anyone, without authorization (a loopback lab); off by default |

A changed `Writable`, `WritableSections` or `Plane` is followed by the next request. `Path`, `AuthorizationPolicy`,
`WritePolicy` and `AllowAnonymous` are read once, when `MapFathom` maps the routes, because ASP.NET Core fixes a route and
what it requires at that moment: restart the host to change them.

| Route | What it is |
| --- | --- |
| `GET /config`, `PUT /config/{key}` | the config, read (a secret as `***`, a reference to one as it is); written when `Writable` and the container holds a `FathomHost`: one `FathomHost.From` built, or a host composed with `builder.AddFathom()`. A write to `Secrets`, of a new reference to a secret, or that would send a community it does not itself say to a new address, is refused (`403`) |
| `GET /environments`, `GET /environments/{env}/targets`, `GET /targets`, `GET /targets/{name}` | the tree; never a credential |
| `GET /targets/{name}/get?objects=a,b`, `GET /targets/{name}/table/{table}` | a read through the tree; an unknown object is `400`, an unknown table `404`, as problem details naming it |
| `POST /identify`, `POST /explore?hops=n` | the root asks its devices what they are, follows the cables; either can [scan a network](network-requirements.md#what-scans-a-network) |
| `GET /plane?where=…`, `GET /plane/status` | the data plane as server-sent events, filtered in its own grammar |

Every route requires authorization unless `AllowAnonymous`, the reads of the config, the tree and the plane
included, and a host without `AddAuthorization` cannot mount them: `MapFathom()` refuses at startup. It returns the
route group, so the host's own conventions compose on it: [Serve the Fathom host over HTTP](../how-to/serve-over-http.md).

## Sections other parts of Fathom read

The sections above are the core's. A part of Fathom beyond the core keeps its own words in a section of the same
`Fathom` config, which it claims when it is added, so one file says the estate and every part of the process:

```yaml
Fathom:
  Environments: { lab: { Targets: { core-1: { Address: 10.0.0.1 } } } }
  Store:                       # claimed by AddFathomStore: how much history, how eagerly written
    BatchSize: 500
    FlushInterval: 00:00:10
    Retention: 30.00:00:00     # unset keeps everything
```

| Section | Claimed by | Keys |
| --- | --- | --- |
| `Store` | `AddFathomStore` (`Fathom.Snmp.Store`) | `BatchSize` (samples per write, 100), `FlushInterval` (the longest a sample waits, `00:00:10`), `Retention` (unset: keep everything) |
| `AgentX` | `AddSnmpAgentX` (`Fathom.Snmp.AgentX`) | `Master` (listener endpoint, timeout, notification targets) and `Subagents` (a map of names to `Master`, `Priority` and `Subtrees` settings) — see [Extend an agent with AgentX](../how-to/agentx.md) |

A claimed section is as strict as the core's: a key its owner does not have is refused naming it. A section no part of
the process claims is refused too, as the typo it may be, naming it; it is not ignored. A part's own options delegate
(`AddFathomStore(db, store => store.BatchSize = 1)`) runs over what the file said. A part of your own claims a section
the same way: mark its options type `[FathomSection("Name")]` and add it with
`services.AddFathomSection<TOptions>((section, options) => section.Bind(options))`.

## How a file is read

Every face reads a config file the same way, the way a host reads its `appsettings.json`: `fathom --config`,
`Set-FathomConfig -Path`, `New-FathomConfig -Path`, and a host that adds `AddFathomConfig(path)` to
its own builder (`Fathom.Snmp.Configuration`). Farthest to closest, each source winning the keys it holds:

1. The file: YAML (`.yaml`, `.yml`), JSON, INI, or a directory of one file per key.
2. Its environment's overlay beside it: `fathom.Production.yaml` for `fathom.yaml`, optional. The environment is named
   by `DOTNET_ENVIRONMENT`, and is `Production` when nothing says otherwise.
3. The environment's variables: `Fathom__Environments__lab__Timeout=00:00:05`.
4. The credentials directory `CREDENTIALS_DIRECTORY` names, one file per key, as systemd's `LoadCredential`, Docker and
   Kubernetes hand a process its secrets.

Every file is followed: a save reaches the tree without a restart, and a save that does not parse is not taken. The last
good config stays live, and the host says why.

## What is in force, and who said it

The config a process runs is every source laid over the next — a file, environment variables, a key-per-file
directory, keys written in place — plus the defaults nobody wrote. To read it back with each value's source, and one
target's settled words with the level of the tree (or the policy) that settled each:

| | Every key, with its source | One target, with each word's origin |
| --- | --- | --- |
| C# | `fathom.GetEffectiveConfig()` | `fathom.GetEffectiveSettings("core-1")` |
| PowerShell | `Get-FathomConfig -Effective` | `Get-FathomConfig -Target core-1` |
| CLI | `fathom config show --config fathom.yaml` | `fathom config show --target core-1 --config fathom.yaml` |

A source is `file <path>`, `environment variables`, `command line`, `set in place`, `code` (a graph, dictionary or
hashtable the host was made from) or `default`; an origin is `default`, `environment <name>`, `scope <path>`,
`target row` or `policy <name>`. Secrets are withheld in every one. `fathom config validate --config fathom.yaml` exits
`0` for a config that composes and `2` with the problem and its key for one that does not.

The running tree says the same of a device as objects: `fathom.Environments.Targets["core-1"].InForce` lists each
variable it pulls and each policy in force there (`Kind`, `Name`, `AssignedAt`, and a variable's `Objects` and
`Interval`, a policy's `Armed`), outermost first, each with the level that assigned it or the policy that appended it.

## What stays in code

Everything a file can carry is a key. Three things are not, deliberately, because they are code rather than data:

- **A policy's or a watch's lambda.** `p.Where(t => …)` and a sample predicate written as a C# delegate. The
  config form is the string (`When: Tag("role") == "core"`, `Observed: …`), which compiles to the
  same predicate; `FathomHost.From(config)` refuses a lambda by name, since a file cannot hold one.
- **A resilience pipeline's strategies in code.** `r.Strategies(builder => …)` works on Polly's own builder, so
  it is code. The config form is the `Retry`, `Timeout`, `CircuitBreaker` and `RateLimiter` keys.
  `FathomHost.From(config)` refuses strategies in code by name.
- **Channel decorators.** `AddSnmpChannelDecorator(...)` wraps every channel in a handler you wrote — a type,
  not a value. What a decorator is usually wanted for is already a key: the wire words (`Timeout`, `Retries`,
  `Breaker`, `Deadline`, `InFlight`, `Rate`), `Logging`, and a policy's `Set`.

An agent's richer state — a live twin, an implementation of your own, a VACM view — is supplied by
`AddSnmpAgent`; a saved capture needs no code (`Serves`).

## Keeping secrets out of the file

Anything marked `[Secret]` (`FathomTaxonomy.Secret`) — communities, passphrases — is classified data.
`AddFathom` registers the erasing redactor for that classification, so a host that enables redaction never
logs one. Keep them out of the file: refer to a store ([`Secrets`](#secrets)), or lay them over it. A key-per-file directory (`AddKeyPerFile`, the way Docker, Kubernetes and
systemd's `LoadCredential` mount secrets) or environment variables lay them over the config by the same
keys: `Fathom__Security__Users__0__AuthPassword`. `Save-FathomConfig` leaves them there: it writes the file's own keys and
the ones written in place, never what another source supplies. In C#, `fathom.GetConfigToSave(out var elsewhere)`
gives the same config, and the keys left out with the source of each.

## Next

- [The fluent surface](fluent-surface.md): the same graph, written in code.
- [Run as a service](../how-to/run-as-a-service.md) and [Scale an environment](../how-to/scale-an-environment.md).
