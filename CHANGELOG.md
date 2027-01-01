<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Unreleased

## Added

- **Targets from a device's ARP table.** `Discover: { Service: arp://core-1, Networks: [10.40.2.0/24] }` makes every machine core-1 has
  talked to in those networks a target, where `lldp://core-1` takes the devices cabled to it. `arp://*` asks every device. It reads the IPv6
  neighbour cache too, and an older device's `ipNetToMediaTable`. Each machine is asked with the scope's community, whether or not it
  speaks SNMP, so `Networks` is required. In C#: `FathomDiscoverOptions.ArpScheme` and `IsNeighborSource`.

- **One PowerShell SET for several objects.** `Set-SnmpValue core-1 -Bindings ([ordered]@{sysName='core-1'; sysLocation='rack 4'})`
  prompts once per device. Each entry uses the loaded MIB. Each response binding echoes the submitted value.
  Use `Get-SnmpValue` to observe a row transition or an incremented serial.

- **A configured channel from a selected target.** `host.Channels.Create(node, overrides)` retains the node's
  environment, resilience and channel decorators. Dispose the returned channel after use. A channel can also
  run `ProbeAsync()` directly. A notification sender can select the same environment with `Create(target, node.Path)`.

- **Transport security through the engine.** Pair `TsmCodec` with `ISnmpSecureExchange` and a v3 target
  without a USM user. TLS and DTLS implement this transport contract. Context discovery is per channel.

- **Columns of the tables that extend a table.** `fathom table sw-1 ifTable --columns ifName,ifOperStatus,ifAlias` and
  `Get-SnmpTable -Column` put `ifXTable`'s names beside `ifTable`'s states: the MIB says the two have the same rows (AUGMENTS).
  In C#: `SnmpTable.Columns`, and `SnmpTable.TryGetDefinition` says whether an object is a table.

- **`fathom set` writes a scope.** `fathom set campus/hq sysContact noc@example.net` writes every device beneath the scope, as
  `Set-SnmpValue` does. It asks about each device (`y`, `a` for all the rest, `n`, `q`), tries every one, and names and counts
  those that did not take the write.

- **Secrets in the operating system's own store.** `Fathom.Snmp.Secrets.System` adds the secret store kinds `dpapi` (Windows),
  `keychain` (macOS) and `secret-service` (Linux) with `AddFathomSystemSecrets()`; the command line and the module have them.
  `fathom secret init`, `set`, `list` and `remove`, and `Set-`, `Get-` and `Remove-FathomSecret`, write them: a secret is asked for
  or piped in, never taken on the command line and never printed. In C#: `FathomSecretVault`, `FathomSecretReference`.

- **An alert names the port, and a port somebody shut is none.** A rule asks what the rest of the row said in the same poll:
  `Value == "down" && Column("ifAdminStatus") != "down"`. When the variable polls `ifName` and `ifAlias` too, the alert says
  `Gi1/0/2 (uplink to core)`, and the webhook has it as `interface`. In C#: `sample.Column(name)`, `FathomAlert.Interface`. The samples of a poll
  now reach their readers together, when the poll has read them all.

- **The Zabbix template takes the rules the alert page teaches**: `Object.Name.StartsWith("ifOperStatus")`, a label
  (`Value == "down"`), `Rate * 8 > …`, `Column(…)` and `IsUnreachable`, and `ZabbixTemplateImporter` reads them back. An imported trigger over a
  table's rows is now a rule that matches them.

- **A quick look, without writing a config first.** `fathom watch sw-1 ifOperStatus --interval 5s` and
  `Watch-SnmpValue -Target sw-1 ifOperStatus -Interval 5s` read a device, a scope or an address over and over.
  `fathom table --columns` and `Get-SnmpTable -Column` read only the columns named. In C#: `device.Watch(objects, every)` and
  `SnmpTable.Columns`.

- **`fathom compare`** says what differs between two recordings, or a recording and the device now, as `Compare-SnmpValue` does.

- **Several devices by one `-Target`**: a scope's path (`campus/hq`), a wildcard (`sw-*`) or `*`, as the command line has it.

- **CDP neighbours.** A Cisco device that hears no one by LLDP is asked by CDP, so `NeighborsAsync` and
  `LinksAsync` work on a network that runs CDP alone. `SnmpNeighbor.Source` says which it was.

- **A trap says who sent it.** `fathom trap listen` and `Receive-SnmpTrap` give the name of the config's target at the address it
  came from. In C#: `scope.ByAddressAsync()`.

- **Alerts.** A rule waits with `For: 5m`, says it again with `Repeat: 1h`, and says when it is over (event 1055). It can ask
  whether a device is silent (`IsUnreachable`: one alert a device) and how fast a counter goes (`Rate * 8 > 800000000`).
  The `webhook` sink posts each alert to chat, a pager or a script, and the `file` sink keeps samples as lines of JSON, a file a
  day; `fathom watch` and the PowerShell module run both. In C#: `samples.Alerts(rules)`, `FathomAlert`, `IFathomAlertSink`.

- **A config built from the command line.** `fathom config init campus` starts a file, and `fathom config add 10.0.0.0/24` asks
  every address its name and puts the devices that answer in it, a line each; your comments and layout stay. `--to campus/hq`
  says where, `--what-if` shows it first, `--no-probe` adds an address without asking. In PowerShell it is
  `Find-SnmpDevice -Network 10.0.0.0/24 | Add-SnmpTarget -Environment campus`, then `Save-FathomConfig`. In C#:
  `SnmpSweep.SweepAsync`, `FathomConfigText.AddTargets` and `FathomConfigFile.Write`.

- **`Test-FathomConfig`** says whether a file would load, true or false, with what is wrong and where, and starts nothing:
  `fathom config validate` for a script. `FathomConfigFile.UserFolder` and `InFolder` are the folder both shells read from.

- **`WithBuffer(n)` on the plane and a monitor, and `Buffer` on a sink**: how many samples may wait for that reader, in place of
  the default. `-Buffer` on `Add-FathomSink` and `Set-FathomSink`.

- **`SnmpVersion.ParseName`** reads a version as snmpget's `-v` takes it (`1`, `2c`, `3`), and **`SnmpText.Escape`** makes a device's
  text safe to print. **`FathomHost.ReleaseListeners()`** closes a context's agents and receivers for the one taking its place.

- **`FathomHost.GetConfigToSave(out elsewhere)`**: the configuration to write into the file a context follows,
  and the keys left out because another source supplies them, each with that source.

- **Docs: the C# pages are programs you can follow.** The quickstart's device answers `sysUpTime`, so its watch prints
  instead of waiting forever; the front page serves its device before it reads it; each tutorial step says what its
  `Program.cs` starts with, shows every `using`, project and package it needs, and never declares a name twice; the watch
  step starts its context, so its rule fires; and Install gives the two project-file items that turn a vendor's `.mib` into
  C# when you reference a checkout. A test compiles each page as one program and runs the first two.

- **The build says when a MIB's parent is missing.** A module whose objects hang under a name no `.mib` file in the project
  defines compiled to an empty class in silence; it is now warning FA2001, in the words of the run-time import.

- **`FathomSecrets.Register<T>()`**: name a model whose properties carry `[Secret]`, and its keys are redacted,
  encrypted and audited like the SDK's own. Naming the type is what keeps the marks in a trimmed or native AOT binary;
  `Register(Assembly)` stays for an untrimmed application and says so.

- **A failure says which device, which object, why, and whether to ask again.** Every `SnmpException` carries `Target`
  (the device's name) and `IsTransient`; `SnmpErrorException.Object` is the object the agent's index points at, resolved
  against the request that was actually sent; `SnmpAuthenticationException.Reason` says which v3 failure it is
  (`WrongDigest`, `UnknownUserName`, `NotInTimeWindow`, ...) and `Counter` the usmStats object a Report named.

- **`sample.IsFailure` and `sample.TryGetValue(out value)`** on `SnmpVariableSample`: the one question to ask of each
  sample in a stream across devices. `TryGetValue` is false for a failure and for `noSuchObject`, `noSuchInstance` and
  `endOfMibView`.

- **`GetOrDefaultAsync` for strings and other reference types**: `string? name = await channel.GetOrDefaultAsync(SnmpV2Mib.SysName)`,
  on a channel, a client and a target; on a scope it answers by device, as `GetAsync` does.

- **Docs: lifetime and thread safety.** A concept page that says, type by type, what is safe to share between
  threads, who disposes it and what disposing it ends, from each type's own "Threads and ownership" remarks. The
  dependency injection reference now says an injected channel, listener or receiver follows the configuration and is
  not ended by disposing it.
- **The value types serialize whole.** System.Text.Json writes an `Oid` as its dotted text (also as a dictionary
  key), an `SnmpValue` as `{"type":"Counter32","value":42}` (octets as `"0x…"`), and a `Varbind` as both, and reads
  each back as the same value; an `Oid` also converts from text through `TypeDescriptor`. An OID used to come out as an
  array of numbers and a value as its type alone.

- **`SnmpValue.TryGetInt64`, `TryGetUInt64`, `TryGetOid`, `TryGetBytes`**: the conversions that answer `false`
  rather than throw. And **exact unsigned comparisons**: `value > someUInt64` and `value == someUInt32` compare a
  Counter64 as the number it is, and a comparison with a whole `double` is exact too.

- **More ways to a module's client.** `site.GetClients<IfMib.Client>()` is one per device beneath a scope or an environment, by
  name; `factory.Create<IfMib.Client>("core-1")` takes a name known at run time; and with one device declared with its client,
  the client is injected by its type alone. `mib[oid]` is the object an OID is, or is an instance of.
- **Ask whether a v3 device is known, without asking the device.** `UsmEngineCache.TryGetValue(endPoint, user, out var engine)` says
  what discovery learned, and `engine.IsAuthenticated` whether the device took the user's key: what the CLI says after a timeout.
- **Traps are MIB types.** `IfMib.LinkDown` is the notification and `IfMib.LinkDownNotification` a record of the objects it
  carries. `sender.Trap(new IfMib.LinkDownNotification { IfIndex = 3 }).SendAsync()` sends one, `receiver.OfType(IfMib.LinkDown)`
  streams them typed with who sent it, and `notification.As(IfMib.LinkDown)` reads one. A project's own `.mib` files give the
  same, and `Trap(oid).Add(...)` still sends anything.
- **`CompiledMibs.All`: every MIB module your project was built with, in one list.** `services.AddSnmpMib(mib => mib.With(CompiledMibs.All))`
  lets a configuration, a shell and a channel asked by string say `acmeFanTable`. The generator writes it, and includes the
  modules of the projects yours references. Typed reads, writes and watches need no MIB.
- **`Watch`, at every level.** `await foreach (var port in site.Watch(IfMib.IfTable))` joins the poll the configuration's
  `Variables` declare, on an environment, a scope, a target or a branch, typed by the MIB and stamped with the device. A channel,
  a module client or a tree composed by hand says how often itself: `channel.Watch(SnmpV2Mib.SysUpTime, TimeSpan.FromSeconds(10))`.
  A scalar or a cell is a `SnmpValueSample<T>`. Watching what nothing polls is an error that names the variable to add.
- **The loader audits what it loads.** The check the MIB compiler makes before it signs an assembly (nothing in
  `System.IO`, sockets, HTTP, the loader, a process or native code) is asked again of the bytes about to be loaded, and
  now also refuses reflection by name (`Type.GetType`, `GetMethod`, `InvokeMember`, `Delegate.DynamicInvoke` and the
  rest of `System.Reflection` beyond attributes). A correctly signed assembly that reaches for any of them is refused
  (event 2012). The rules are public as `MibAssemblyRules`.
- **One `SetAsync`, at every level.** A module client, a variable branch, a target, a scope and an environment now write as
  a channel does: `await site.SetAsync(SnmpV2Mib.SysContact, "noc@example.net")` writes every device beneath, at once, and
  answers what each now holds by name. If any device did not take the value, `FathomSetException` names the ones that failed,
  with why, and the ones that were written. `ISnmpWritable` is the interface.
- **Guards at every level.** `AsReadOnly()` and `WithinSubtree(...)` work on a module client, a branch, a target, a scope and
  an environment, and hold for everything reached from there, a client the target mints included.
- **Your MIB becomes C# types from the packages alone.** The MIB source generator now ships inside `Fathom.Snmp.Core`, and
  every package above it passes it on. Put `ACME-FAN-MIB.mib` in your project and `Fathom.Mibs.AcmeFanMib` has the vendor's
  tables, enumerations and client: no project item and no class to declare. `[MibModule]` still gives a module a class of
  your own, `[assembly: MibModules]` a namespace (`Fathom.Mibs` when it names none, where it was the assembly's name), and
  `EnableDefaultMibItems=false` leaves the files alone. Before, build-time typing needed the Fathom source beside the project.
  The generator targets `netstandard2.0`, which every compiler host loads. Each release's packages are proven by a
  project outside the repository (`tools/package-smoke`).
- **`Api:WritePolicy`, and a record of every write.** `PUT /configuration/{key}` may require its own authorization
  policy, and each write (1046) or refusal (1047) is logged with the user and the key, never the value.
- **`Fathom.Snmp.Secrets.Aws`.** `AddFathomAwsSecretsManager()` registers the `aws-secrets-manager` secret store kind,
  signed in as the AWS SDK is. The last part of a reference is a key of the secret's key/value pairs.
- **`Fathom.Snmp.Secrets.HashiCorpVault`.** `AddFathomHashiCorpVault()` registers the `hashicorp-vault` secret store kind
  over the KV version 2 engine, signed in with a token, AppRole or Kubernetes. The last part of a reference is the field.
- **`Fathom.Snmp.Secrets.AzureKeyVault`.** `AddFathomAzureKeyVault()` registers the `azure-key-vault` secret store kind:
  Microsoft's own configuration provider, signed in as the process is, fetching only the secrets the configuration refers to.

- **Secrets from the shell and the command line.** The PowerShell module has a `powershell` secret store kind, any vault
  `Get-Secret` reads, and `Get-`, `Add-`, `Set-` and `Remove-FathomSecretStore`; the passphrase parameters of the
  `SnmpUser` cmdlets take a `secret://` reference as text. `fathom config validate` checks references without asking a
  store, and `--resolve` reads them; a host composes the same way with `AddUnreadFathomSecrets()`.

- **Rotated secrets while the host runs.** A secret store's `Refresh` says how often it is read again. A secret that
  changed reaches the targets, users, agents and sinks that use it and leaves the rest as they were (event 1054); a store
  that stops answering leaves the last good secrets in use, says so once (1052, then 1053) and makes the health check
  Degraded. A sink's `Settings` may refer to a secret.

- **Secrets by reference.** Any secret in the configuration may be `secret://store/path`, read from a store the new
  `Secrets:` section names. `files` and `environment` are built in; `AddFathomSecretStore(kind, add)` registers another
  over any configuration provider. A secret that cannot be read is refused naming the key and the store, `Allow` limits
  what a configuration may read, and every view and export shows the reference, never the value. `PUT /configuration`
  writes no store and no new reference.

- **Docs for the architect.** A *Dependency injection* reference: every registration call, the package it is in, what
  it lets you inject, the keyed services, and what to register first to replace a default. *Compatibility and support*:
  platforms, SNMP versions and transports, which packages are AOT-compatible, what an alpha may break and where fixes
  go. The API reference now covers `Fathom.Snmp.AgentX`, `Fathom.Snmp.Configuration`, `Fathom.Snmp.Mib.Runtime` and
  `Fathom.Snmp.Compute`.
- **Docs for the person who runs it.** An *Operate* group in the how-to guides: *Deploy Fathom* (as a hosted service,
  under systemd, in a container), *Monitor Fathom* (every metric instrument, the health check, what to alert on),
  *Harden a deployment*, *Alert on a condition*, a symptom table at the top of *Troubleshoot* and a capacity section in
  *Scale an environment*. New reference pages *Network requirements* (every port and direction) and *Limits and known
  issues*, and a concept page *Reliability: what a restart keeps*. Every whole `fathom.yaml` a page shows is now bound
  by a test with the product's reader, whether or not it has C# beside it.

- **`SnmpServerLimits`: a listener's bounds in one place.** `TcpSnmpListener` and `TlsSnmpListener` take one record that
  says how many connections they hold (`MaxConnections`, 1024), how many from one address (`MaxConnectionsPerAddress`,
  64), how long a connection has to be admitted (`AdmissionTimeout`, 10 s), may say nothing between messages
  (`IdleTimeout`, 5 min) or may take to finish a message it began (`MessageTimeout`, 10 s), and how large a message may
  be (`MaxMessageSize`, 1 MiB). The defaults apply when none is given.

- **Bounds on the DTLS listener and the AgentX master.** `DtlsSnmpListener` takes the same `SnmpServerLimits` as the
  stream listeners (sessions held, and held by one address). `Fathom:AgentX:Master` gains `MaxConnections` (64),
  `OpenTimeout` (10 s), `MaxSessionsPerConnection` (16) and `MaxRegistrationsPerSession` (4,096); a refusal is event 1819.

- **`SnmpTarget.MaxWalkRows` and `SnmpAgent.MaxVarbindsPerRequest`.** A walk reads at most a million objects of one
  subtree unless its target says otherwise, and an agent resolves at most 2,000 bindings of one request.
- **`fathom trap send` and `fathom trap listen`: notifications from the CLI** (beta NET-001). `fathom trap send <manager> <notification>
  [<object> <value>]...` sends a trap, or with `--inform` an inform it waits to see acknowledged (exit 3 when none is),
  its payload typed by the MIB as `set` types a value and the manager reached with the options every read takes (port
  162 unless the address gives one). `fathom trap listen` prints each trap and inform it hears, acknowledging informs, until
  Ctrl-C or `--first` have arrived: on the configuration's receiver, or where `--listen` says (0.0.0.0:162 without
  either), in any stream format. `Send-SnmpTrap` and `Receive-SnmpTrap` from a shell, and snmptrap and snmptrapd's place.
- **Docs for a reader who has never used SNMP.** *SNMP in five minutes* (agent and manager, OIDs and MIBs, scalars and
  tables, the operations, communities and USM, traps and informs) opens Get started; the glossary and *Coming from
  Net-SNMP* are site pages now, the first with SNMP's own words and the second with a PowerShell column, `snmpbulkget`,
  and where `snmp.conf` and `MIBDIRS` went (the wiki keeps a pointer to each). The README and Install state the
  requirements up front, the overview says when to choose Fathom and which path to take, the C# quickstart starts from
  `dotnet new console`, and the configuration reference opens with a one-device file and a site file, both checked
  with `fathom config validate`. `DocsSiteTests` holds the site's links, anchors, navigation, headings, code blocks
  and retired words.

- **`AddSnmp()`: the devices without the tree.** `services.AddSnmp(configuration).AddClient<AcmeFanMib.Client>()` injects
  `[FromKeyedServices("fan-1")] AcmeFanMib.Client` and `ISnmpChannel` for every target the configuration declares, with no
  tree, plane or polling composed (`AddHttpClient`'s place); with a host, the agents and receivers the configuration
  declares bind and open when it starts. `AddFathom()` is now `AddSnmp()` plus the tree, and
  still lends the tree's own channel to a keyed client. `ConfigureChannelDefaults` on the builder wraps every channel.
  Overloads take a configuration section or a chain, as `AddFathom` does.
- **One SNMP engine per process (`SnmpEngine`).** The sockets, this entity's one engine ID (RFC 3411), the v3 engine cache
  and each target's resilience pipeline now have one owner, and every channel is a cheap view minted from it
  (`engine.CreateChannel(target)` picks the v1/v2c or v3 channel). A target's breaker is shared by every channel to it and
  survives the channel being recreated on a reload, where before each channel built its own. A receiver with no engine
  identity of its own, and v3 notifications, speak under the engine's identity, so the process no longer mints one per
  receiver and another for its senders.

- **PowerShell without the SDK's types.** No PowerShell page needs a `[Fathom.…]` literal any more, and a documentation
  test keeps it so: `Compare-SnmpValue` compares two reads the way `Compare-Object` does (one row per difference,
  `-ExcludeCounter` for drift rather than traffic, a recording as a side); `Send-SnmpTrap` sends a trap or an inform with
  its payload typed by the MIB; `Get-`, `Add-`, `Set-` and `Remove-SnmpAgent` put agents in the context.

- **Agents follow the configuration.** An agent written into a running context is bound then, one whose words change is
  bound again on them, and one taken out is closed; one that cannot be bound is event 1606 and the rest serve on. An
  agent's `Serves` takes an snmpsim `.snmprec` recording as well as a saved variable set, and `SecurityLevel` is the
  least level it answers at (`AuthPriv`: signed and encrypted v3 only, v1 and v2c silenced; `SnmpSecurityFloor`).

- **`FathomHost.Types`** (the modules the context knows as types) and **`SnmpTable["3"]`** (a row by its index as text).

- **A v3 manager's time synchronization is not a refusal.** The `usmStatsNotInTimeWindows` report that answers a request
  at boots and time zero (RFC 3414 §4's second discovery step) is no longer logged as event 1603, as discovery's
  `usmStatsUnknownEngineIDs` was not; a clock that is really out of the window still is.

- **Predicates as script blocks.** `Watch-SnmpValue -Where`, a watch's `-Where` and rule `When`, a policy's `-When` and
  `-Observed` and a sink's `-Where` take a script block (`{ $_.Value -eq 'down' }`, `{ $_.Name -like 'core-*' }`) as well
  as predicate text; comparison, `-like` prefixes and suffixes, `-in`, `-contains`, `-and`/`-or`/`-not`, tags and
  caller variables translate to the predicate grammar, and anything without a counterpart is refused where it was written.

- **`Get-FathomAssignment`: what is in force at a device, and who put it there.** Every variable a device pulls and every
  policy applied or armed there, each with the level that assigned it (`environment lab`, `scope lab/dc-a`,
  `target row`); `-Target` takes names and wildcards or piped targets, `-Kind` narrows to variables or policies.

- **A logging word written into a running context is in force at once.** The configuration's `Logging` words become the
  host's filter and buffer rules again whenever the context changes, not only at start.

- **The context, a noun at a time.** `Get-`, `Add-`, `Set-` and `Remove-` for every section a configuration holds:
  `FathomEnvironment`, `FathomScope`, `SnmpTarget`, `SnmpUser`, `FathomWatch`, `FathomPolicy` and `FathomSink`. Each
  writes straight into the session's context (or `-Config`), validated and announced once per pipeline, so what is
  running follows at once; `Save-FathomConfig` keeps it. `Add` refuses a name that is there, `Set` changes only the
  words it is given (a list given is the whole list), `Remove` takes the item out, and removing a policy or a sink also
  unassigns it everywhere it was named. Items pipe between them (`Get-SnmpTarget -Environment lab | Set-SnmpTarget
  -Timeout 5s`), never carrying a redacted community back.

- **Identification follows the configuration.** An `Identify` section written into a running context (`Set-SnmpIdentitySchedule`,
  or `context.Set("Identify:Hops", 1)`) starts, re-paces or stops identification in place.

- **One context per session, started from your own file, and others beside it.** A PowerShell session's context
  starts from `$env:FATHOM_CONFIG`, else `fathom.yaml`/`.yml`/`.json` in the user's Fathom folder (`~/.config/fathom`,
  `%APPDATA%\fathom-snmp`), else empty. Every cmdlet that works in a context takes `-Config` (bound by property name too);
  `New-FathomConfig [-Path]` makes one beside the session's, and `Save-FathomConfig [-Path]` writes what was written in
  place into the followed file and reads it back. In the SDK, `FathomHost.Set(key, null)` over a followed file now
  hides the file's key, `Reload()` reads the followed file again and drops what was written over it, and `IsModified`
  says whether anything is.

- **What is in force at a device, and who put it there.** `IFathomTargetNode.InForce` lists the variables a device
  pulls and the policies applied or armed there as `FathomInForce` records (`Kind`, `Name`, `AssignedAt`, a variable's
  `Objects` and `Interval`, a policy's `Armed`), each with the level that assigned it or the policy that appended it.

- **A value compares with a number.** `SnmpValue` has `==`, `!=`, `<`, `>`, `<=`, `>=` with `int`, `long` and `double`
  (`IComparisonOperators`), and `Number` (an `Int128?`): an INTEGER, a counter, a gauge and TimeTicks compare as the
  number they are, a Counter64 past `long` exactly; a value that is no number matches no comparison. So a rule says
  `Value > 90` rather than `Value.ToInt64() > 90`, and the docs, samples and Zabbix import now write it that way.

- **A sample carries its target's tags.** `SnmpVariableSample.Tags` and `Tag(key)` are stamped by the target node
  with the target as the tree settled it, so a watch's `Where` (and any sample predicate) selects by them:
  `Tag("role") == "core"`.

- **A cmdlet variable has a name.** `-Variables` on Add-FathomEnvironment, Add-FathomScope and Add-SnmpTarget, and
  `Add-FathomPolicy -Add @{ Variables }`, take an object's name (a variable of it, named after it) or a hashtable of a
  variable's own keys: `@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' }`.

- **HMAC-SHA-224 (RFC 7860 `usmHMAC128SHA224AuthProtocol`).** `AuthProtocol.HmacSha224`, read as `SHA-224` on every
  face: 28-octet keys, a 16-octet MAC. .NET ships no SHA-224, so it is the one hash Fathom computes itself, held to
  FIPS 180-4's examples and RFC 4231's HMAC vectors; every other algorithm is still the platform's.

- **SNMP-TLS-TM-MIB's outgoing tables (RFC 6353 §5.3.1, §7).** `SnmpTlsTargetMap` says, per target, which certificate a
  TLS or DTLS session presents (`snmpTlstmParamsTable`) and how the agent is known: a pinned fingerprint, or an identity
  its validated certificate must carry, `*` for any (`snmpTlstmAddrTable`). `Options(targets)` is what a
  `TlsSnmpExchange` takes; `ToVarbinds()` serves both tables, and `ServeOn(agent)` serves them writable.

- **Configuration tables a manager changes over SNMP.** `SnmpNotifyConfiguration.ServeOn(agent, targets)` and
  `SnmpTlsCertificateMap.ServeOn(agent)` serve SNMP-TARGET-MIB, SNMP-NOTIFICATION-MIB and `snmpTlstmCertToTSNTable` rows
  writable (`SnmpStorageType`, nonVolatile by default), and from then on read the rows the agent holds: a manager's SET
  adds, moves, retypes, filters or retires a destination, and adds or retires a certificate rule, with no restart.
  `notify.Targets` and `notify.Senders(factory)` give the destinations as the tables stand. `ToVarbinds` takes a storage
  type. A certificate rule's fingerprint may now be SHA-384 or SHA-512 as well as SHA-256.

- **SNMP-TLS-TM-MIB certificate map table.** `SnmpTlsCertificateMap.ToVarbinds()` serves `snmpTlstmCertToTSNCount` and
  `snmpTlstmCertToTSNTable` (RFC 6353 §7) read-only, a row per rule.
- **Refinements in the built-in MIB index.** The shipped corpus now carries each compliance's OBJECT refinements in a
  `refinements` column (JSON), so `SnmpMib.Default["ifCompliance3"].Refinements` answers without compiling the module
  text. `MibIndex.ParseRefinements` and `FormatRefinements` read and write the column for an index of your own.
- **Notification configuration (RFC 3413 §4–§7).** `SnmpNotifyConfiguration` selects targets by tag as traps or
  informs and filters what each may see (`AddNotify`, `AddFilter`, `Filter`); `Senders(factory, targets)` sends
  accordingly (event 1508 for a filtered send), and `ToVarbinds(targets)` serves the SNMP-TARGET-MIB and
  SNMP-NOTIFICATION-MIB tables read-only.
- **Context engine discovery (RFC 5343).** `channel.ContextEngineIdAsync()` reads an agent's `snmpEngineID.0` under
  `localEngineID`. A `UsmEngine` answers the snmpEngine group (ID, boots, time, max message size) itself, and
  `agent.WithEngine(identity)` answers it for an agent served over TLS or DTLS.
- **RFC 2580 refinements.** The MIB compiler reads a MODULE-COMPLIANCE's OBJECT clauses and an AGENT-CAPABILITIES
  statement's VARIATIONs (syntax, write syntax, least or actual access) into `MibNode.Refinements`. A device whose
  `sysORTable` lists a capabilities statement has the objects it marks `not-implemented` in
  `SnmpDeviceIdentity.NotImplemented`, and its polls leave them out by themselves (event 1037).
- **SNMP-TLS-TM-MIB session counters (RFC 6353 §10).** Every TLS and DTLS listener and exchange counts its
  sessions in `Statistics` (`SnmpTlstmStatistics`): opens, closes, open errors, accepts, unnamed clients, and
  untrusted agents (unknown vs invalid certificate). `ToVarbinds()` gives the `snmpTlstmSession` group as an agent serves it.
- **Notifications over DTLS.** `DtlsSnmpNotificationReceiver` (in `Fathom.Snmp.Dtls`) takes traps and informs on
  port 10162 from senders its `SnmpTlsCertificateMap` names; the ordinary sender sends over `DtlsSnmpExchange`. The
  TLS and DTLS receivers share one notification application.
- **SNMPv3 over DTLS (RFC 6353 §5), in the new optional `Fathom.Snmp.Dtls` package.** `DtlsSnmpListener` serves an
  agent over DTLS 1.2 with a cookie exchange and idle-session close, and `DtlsSnmpExchange` lets the ordinary channel
  read over one session per agent. Both take the TLS transport's certificates, `SnmpTlsCertificateMap` and client
  options. The package is built on BouncyCastle; `Fathom.Snmp.Core` keeps no dependency.
- **SNMP over TCP (RFC 3430).** `TcpSnmpListener` serves an agent over TCP, v1 and v2c through the codec and v3
  through a `UsmEngine`, and `TcpSnmpExchange` lets every channel read over one kept connection per agent. TCP and
  TLS now share one stream core, so the TLS session and connection events (1307, 1308, 1614, 1615, 1618) name their
  transport.
- **USM key change (RFC 3414 §5).** `V3SnmpChannel.ChangeKeysAsync(replacement)` changes a user's keys on an
  agent with one SET of `usmUserTable`'s `KeyChange` columns, so the new keys never cross the wire. `UsmEngine` takes
  a user's change of its own keys. `UsmKeyChange` is the convention itself.
- **Notifications over TLS (RFC 6353).** `TlsSnmpNotificationReceiver` takes traps and informs on port 10162 from
  senders its `SnmpTlsCertificateMap` names, and is the stream of what arrives, as the UDP receiver is. An inform is
  acknowledged on the session it came in on. The ordinary `SnmpNotificationSender` sends over TLS when composed with
  `TlsSnmpExchange` and `TsmCodec`.
- **SNMPv3 over TLS (RFC 6353, RFC 5591).** `TlsSnmpListener` serves an agent over TLS and names each client by its
  certificate through an `SnmpTlsCertificateMap` (fingerprint rules: a specified name, a subjectAltName, or the
  CommonName). The agent sees that name under the Transport Security Model, so VACM grants it like any principal
  (`Vacm.AddPrincipal`). On the manager side, `TlsSnmpExchange` and `TsmCodec` let the ordinary `SnmpChannel` read and
  write over one TLS session per agent, pinned by fingerprint with `SnmpTls.Expect`.
- **The notify view is enforced (RFC 3413 §3.3).** `sender.WithVacm(vacm)` sends a notification to a target only
  when its trap OID and every varbind lie in the notify view of the target's community or USM user; otherwise the
  send answers `false` and the withheld notification is logged.
- **VACM access selection (RFC 3415 §4).** `Grant` takes a context (exact or prefix), a security model and a least
  security level, and a request is served by the grant that fits it best, so a write view can be granted at
  `AuthPriv` only. `AddContext` declares the contexts the agent serves; a v3 request in any other is answered with a
  Report of `snmpUnknownContexts` and counted in `Vacm.UnknownContexts`. View subtrees take a mask
  (`Include(subtree, [0xFF, 0xA0])`), whose cleared bits leave arcs as wildcards.
- **RowStatus (RFC 2579 §2.6).** A served agent creates a table row on `createAndGo` (active) or `createAndWait`
  (notInService) with the read-create columns the same SET carries, and removes it on `destroy`. Creating what exists
  or activating what does not is `inconsistentValue`; a column of a missing row is `inconsistentName`. `StorageType`
  keeps `permanent` rows from being destroyed and `readOnly` rows from being written, and a `TestAndIncr` such as
  `snmpSetSerialNo` works as the advisory lock the RFC describes.
- **AGENT-CAPABILITIES (RFC 2580 §6).** A vendor's capabilities statement listed in `sysORTable` claims the groups its
  `SUPPORTS … INCLUDES` clauses name, so `Implements("ifStackGroup2")` selects a device whose agent states it.
- **Policies select by group or compliance.** `When: Implements("ifCompliance3")` and `Implements("ifGeneralInformationGroup")`
  work as `Implements("IF-MIB")` does. `SnmpDeviceIdentity.Conformance` lists the RFC 2580 groups and compliances the
  device's `sysORTable` claims, including the groups a claimed compliance mandates and every group of a claimed
  module.
- **A module's groups and compliances are interfaces (RFC 2580).** The MIB compiler keeps what each OBJECT-GROUP,
  NOTIFICATION-GROUP and MODULE-COMPLIANCE names, in the same pass. Each group becomes an interface of the client's
  reads of its objects, and each compliance an interface that inherits the groups it mandates. The module's `Client`
  implements them all. `node.Implements<IfMib.IIfCompliance3>()` answers from what the device said when it was
  identified, or from the reads the node has already made when its `sysORTable` is empty, and `node.TryAs(out IfMib.IIfGeneralInformationGroup? g)` returns the client as that interface, only
  when the device implements it. `MibNode.Members` gives a group's objects and a compliance's mandatory groups. The
  built-in corpus now carries this membership, taken as names from the modules' own texts.
- **Resilience pipelines, by name: what Polly means by a policy.** A new `Resilience` section declares named pipelines
  in Polly's own options types (`Retry`, `Timeout`, `CircuitBreaker`, `RateLimiter`), spelled as Polly spells them.
  `Resilience: [name]` assigns them on an environment, a scope, a target or a policy's `Set`, and the nearest level
  that names any wins. A strategy a pipeline states takes the place of the matching wire word (`Retries`, `Deadline`,
  `Breaker`, `InFlight`/`Rate`). `GetEffectiveSettings` names the level that assigned it. Undeclared names, empty
  entries and values Polly's validation refuses fail at startup, naming the key. In code,
  `.Resilience(name, r => r.Strategies(builder => …))` works on Polly's own builder through `AddFathom`. Policies keep
  their meaning: selection and enforcement.
- **A benchmark project for the hot paths.** `benchmarks/Fathom.Snmp.Benchmarks` measures BER encode and parse, the v3
  envelope at authPriv and a GETBULK walk over loopback with BenchmarkDotNet, and `benchmarks/README.md` records the
  first baseline.
- **A host an application builds has a context of its own.** `builder.AddFathom()` on a `HostApplicationBuilder` or a
  `WebApplicationBuilder` composes the SDK over the host's own `Fathom` configuration, with a writable layer over it, and
  registers `FathomHost.Over(host)`: the context over that host, borrowed, so it never starts, stops or disposes it.
  A write through it is validated as the configuration would then stand, the tree follows, and a list written replaces
  the host's whole; what is in force names the host's own sources beneath the layer. `PUT /configuration/{key}` writes
  through it in such a host, where it answered `409`; a change to the host's own configuration that would not compose is
  refused and said (event 1027) from the host's start. `FathomHost.Over` refuses a host composed with
  `services.AddFathom()`, naming the fix (design/SERVER-DESIGN.md §13, phase 0a).
- **AgentX (RFC 2741), both ways: `Fathom.Snmp.AgentX`.** A Fathom agent is the master that net-snmp's subagents, and
  any other, register with, and a Fathom agent can be served into another master as a subagent.
  - `AddAgentXMaster()` on an agent's builder, or `Fathom:AgentX:Master`, makes the agent the master. Subagents connect
    where snmpd's would (`unix:/var/agentx/master`, or `tcp:localhost:705`), and the subtrees they register become part
    of its tree. Authority follows RFC 2741 §7.1.4: the most specific registration, then the lowest priority value,
    across contexts and range registrations. A walk crosses between the agent's objects and a subagent's, a GETBULK asks
    for whole columns, and a SET is tested, committed and undone across every part.
  - The agent's communities, write grants and VACM cover the subagents' objects too, whatever order they were
    registered in. The master enters through `ISnmpAgentExtension`, which the agent host applies beneath the decorators.
  - The master serves the AgentX MIB (RFC 2742): `snmpwalk` shows its connections, sessions and registrations, and
    setting `agentxSessionAdminStatus` to `down` closes a session. It also serves sysORTable from the subagents'
    capabilities.
  - Subagents' notifications are a stream (`ReadNotificationsAsync`), and can be sent on to channel profiles
    (`NotificationTargets`).
  - `AddSnmpAgentXSubagent(name, agent)`, or `Fathom:AgentX:Subagents` with a `Serves` file, serves an agent into
    another master. It reconnects with backoff and re-registers, pings its master, and is an `ISnmpNotificationSender`
    whose traps go through the master.
  - `fathom serve <recording> --agentx-master [address]` serves a recording as a master. `--subagent-of <address>
    --subtree <oid>` serves it into a running snmpd. The service host reads `Fathom:AgentX` from its configuration.
  - Readiness: the health check `fathom-agentx` reports a master that is not listening, and a subagent with no session
    or a refused subtree. A subagent's reconnection is a Polly pipeline on the host's telemetry.
  - Held to net-snmp 5.9 in the lab, both ways. `snmpd -X` registers 393 regions with Fathom's master, and Fathom's
    subagent is read through snmpd.
- **`ISnmpAgentExtension`: what a bound agent serves, extended in the container**, beneath its decorators.
  HttpClientFactory's handler filters are the precedent. `SnmpAnswerBuilder` is public, for any `ISnmpAgent` to hold its
  answer to the requester's size budget.
- **`Get-FathomConfig` shows a summary; `FathomHost.Files` names the files it reads.** With no view, a context
  printed every property: the MIB's first nodes as record text, the service provider, the configuration's sources.
  It now shows its files, any configuration error, its environments and targets, how its polls are going, its
  receivers and agents, and how many modules its MIB has (`Format-List *` still shows everything). `Files` is the
  configuration's files as full paths, for code as for the view.
- **`Get-Help Set-FathomConfig -Parameter Security` answers.** The thirteen section parameters (`-Environments`,
  `-Security`, `-Watches`, ...) were documented under one combined heading, which the help compiler read as one
  parameter, so each had no help of its own. Each now has its own, saying what its section holds.
- **A USM protocol reads by the name an administrator gives it, on every face.** The names are net-snmp's (`MD5`,
  `SHA`, `SHA-256`, `AES`, `AES-256`, `AES-256C`) or the enumeration's (`HmacSha256`, `Aes256Reeder`), in any case. The
  command line took net-snmp's names, but the module's `-Auth`/`-Priv`, a configuration file's `Auth:`/`Priv:` and a
  credential file took only the enumeration's, so `Auth: SHA`, written as snmpd.conf writes it, was refused. One parser
  in Wire serves all four: `AuthProtocol.ParseName("SHA-256")` and `PrivProtocol.TryParseName(...)`, C# 14 static
  extension members on the enumerations. A number is no longer taken as a protocol. `SHA-224`, which net-snmp also
  offers, is refused as what it is -- RFC 7860's protocol that .NET has no SHA-224 to compute -- with the three to use
  instead, not as "not an authentication protocol".
- **`SnmpValue.OctetString(string)`: text as its UTF-8 octets.** An `SnmpAdminString` per RFC 3411 §5, and a
  `DisplayString` when the text is ASCII. `SnmpValue.OctetString("core-1")` replaces
  `SnmpValue.OctetString("core-1"u8.ToArray())`, which 35 places in the docs and samples spelled out, the landing
  page's example among them.
- **Telemetry from the tree and the host, one source and one meter per package.** `Fathom.Snmp.Environment` and
  `Fathom.Snmp.Hosting` have their own, so `AddSource("Fathom.Snmp.*")` and `AddMeter("Fathom.Snmp.*")`
  (`FathomTelemetryNames.All`) hear everything. New spans: `fathom.identify`, `fathom.explore`, `fathom.reconcile`,
  `fathom.discovery`, `fathom.config.reload`, `fathom.mib.import`, the last four with a duration beside them. New
  counters: `fathom.sink.samples` and `fathom.sink.failures`. A tree built without a host now reports too.
  - `snmp.poll` is `fathom.poll`, and always a trace of its own: a poll started by a request, or by the reload that added
    its target, used to put every later tick into that one trace.
  - `fathom.poll.duration` includes the ticks that failed, tagged `error.type`; `fathom.poll.ticks` and `fathom.poll.failed`
    are gone, being its counts. `error.type` is a word where there is one (`timeout`, `auth_failed`; `FathomErrorType`),
    otherwise the exception's full type name.
  - Poll metrics no longer name the device unless the new `Telemetry: { PerDevice: true }` asks; spans, logs and
    `context.Status` always do.
  - `FathomEnvironmentMetrics` takes over the tree's instruments from `FathomMetrics`; `fathom.targets` and
    `fathom.plane.readers` are up-down counters.
- **`fathom` sends its telemetry to a collector.** With `OTEL_EXPORTER_OTLP_ENDPOINT` set, every command exports its spans,
  metrics and log over OTLP, secrets erased; unset, nothing is recorded. `samples/Service` does the same, and now enables
  redaction. Compiling a MIB is a span, `fathom.mib.compile`, with `fathom.mib.compile.duration` beside it.
- **Every client operation is one span and one duration, at v3 as at v2c.** `SNMP get`, `SNMP get_next`, `SNMP get_bulk`,
  `SNMP set`, `SNMP walk` and `SNMP discover`, with `snmp.client.operation.duration` (by operation, version and transport,
  and `error.type` when it failed), `snmp.client.retransmits` and `snmp.client.active_requests`. v3 requests were not
  counted at all, and a channel or a `new SnmpEngine()` outside a host reported nothing.
  - They replace the `snmp.exchange` span and `fathom.reads`, `fathom.exchange.retransmits` and `fathom.exchange.pending`.
    A walk is one span counting its requests in `snmp.requests`; a request sent again is an `snmp.retransmit` event on it.
  - `Telemetry: { PerDevice: true }` names the device on these too, as `server.address` and `server.port`. The retransmit
    counter no longer names its target otherwise.
  - `SnmpEngine` takes an `ILogger`, for its own sockets and any channel given none. A v3 request's log events carry its
    request-id, which was always 0.
- **Agents, notifications, sessions and AgentX are traced and measured too.** Each request an agent answers is a server
  span with `snmp.server.operation.duration`, over UDP, TCP, TLS and DTLS; what a listener refuses is counted in
  `snmp.server.rejected` by why. A trap or inform is a span where it is sent and where it arrives, with
  `snmp.notification.sent`, `snmp.notification.received` and `snmp.notification.dropped`. A session is `SNMP session_setup`
  (on the source `Experimental.Fathom.Snmp.Core`), `snmp.session.setup.duration` and `snmp.session.active`. An AgentX PDU is a span on both sides, with
  `fathom.agentx.dispatch.duration`.
  - `fathom.usm.stats`, its tag `fathom.usm.counter` and `fathom.usm.engine_boots` are `snmp.usm.stats`,
    `snmp.usm.counter` and `snmp.engine.boots`. `fathom.agentx.sessions` and `fathom.agentx.registrations` are up-down
    counters, and `fathom.agentx.pdu` is spelled as the span is (`get_next`, not `GetNext`).
  - A listener or a receiver made in code reports without a host, and its loop no longer joins the trace of whoever
    started it.
- **`FathomTelemetryNames`: every instrument, span and tag name as a constant.** A view, an alert or a dashboard written in code names them (`FathomTelemetryNames.PollDuration`, `TagNode`), and a conformance test holds the meter's instruments to the constants.
- **`AddHealthChecks().AddFathom(name, failureStatus, tags, timeout)`.** A host registers Fathom's health check in its own words, as every `IHealthChecksBuilder` extension takes them. A readiness endpoint that selects checks by tag can now include it. It replaces the check `AddFathom` registers by itself, whichever of the two calls comes first, so there is never a duplicate name.
- **A mistyped object name is answered with what it most likely meant.** `fathom get 10.0.0.1 sysNmae.0` and `Get-SnmpValue -Object ifDecsr.2` now say *did you mean sysName.0?* (or `ifDescr.2`). `SnmpMib.Suggest` returns the descriptors sharing the longest start with the one written (at least three letters, and at least half of it), keeping the instance. `SnmpUnknownObjectException.Suggestions` carries them for code. A name with nothing near it gets no suggestion.
- **The MIB source generator reports what it could not read, against the `.mib` file.** It used to drop the parser's diagnostics, so a skipped definition just went missing from the types and a file that was no MIB generated nothing, with no message. Now **FA2001** (warning) reports a skipped definition, and **FA2002** (error) a file with no module the parser could read. Both rules are tracked in `AnalyzerReleases.Unshipped.md`, with help links.
- **`-Verbose` shows how a read went on the wire.** A read cmdlet run with `-Verbose` (or with `$VerbosePreference` set to show it) writes its own requests, retransmits, replies and error-statuses as verbose records. They are scoped to that invocation, so a poll running meanwhile is not shown, and without the switch the shell stays quiet about them as before.
- **`SnmpServedTwins.WhenServedAsync(target)`: await a twin instead of polling for it.** A twin is bound when its target first reports. The tutorial and cookbook polled `Count` with `Task.Delay` until then; they now await `Task.WhenAll` of the targets they read. The task faults with `ObjectDisposedException` if the twins close first.
- **`Receive-SnmpTrap`: a receiver's traps and informs on the pipeline.**
  - It reads the context's receiver (the `Receivers` section) and writes each `SnmpNotification` as it arrives.
  - It stops on Ctrl+C, after `-First` notifications, or when `-Timeout` passes. A timeout with nothing received is not an error.
  - `-Receiver` can be left out when the context declares one receiver, and it tab-completes.
  - The receiver stays open after the command, so the next run starts with what arrived in between. The cmdlet warns when the buffer dropped any.
  - In the shell a notification gains `Notification` (`linkDown`) and `Payload` (`ifIndex.2 = 2`), named by the session's MIB.
  - The prompt shows a notification as one row, never unrolled into its varbinds.
  - The traps step (`06-traps.md`) reads with the cmdlet instead of a hand-held cursor.
  - It shares one streaming loop with `Watch-SnmpValue`, with live log records and a count progress bar.
- **Every package says what it is and where its source is.**
  - `Fathom.Snmp.Core`, `.Wire` and `.Asn` gained descriptions.
  - Every library package carries the README, the repository and project links, and tags.
  - Each package has a `.snupkg` symbol package (nuget.org's symbol server takes them).
  - SourceLink maps each PDB to the commit it was built from.
  - CI builds are deterministic in their paths.
- **Native AOT is checked, not only claimed.** `tools/aot-smoke` composes a context over a served device and reads it
  typed. CI's `aot` job publishes it as one native binary with warnings as errors, and runs it. Fathom's own code
  publishes with no trim or AOT warning (the last three, in the compiled-MIB reader, are documented: no module
  assembly can be loaded at run time under native AOT). System.Linq.Dynamic.Core, which only
  `FathomDataPlane.Where(string)` reaches, reports its own.
- **`now - before` on a counter is its increase.** `Counter32` and `Counter64` implement `ISubtractionOperators`.
  The difference is wrap-safe, under `checked` too (RFC 2578 gives a counter meaning only as a difference). Through
  the implicit conversion to an integer it was a plain subtraction, which throws in a checked context at the wrap
  a counter is defined to make.
- **`Export-FathomConfig -NoClobber`, `-WhatIf` and `-Confirm`.** An export says what it would write and
  whether credentials are in it, and keeps a file it is told to keep. A file written with `-IncludeSecret` is
  created owner-only (0600) on macOS and Linux, and an existing file is narrowed before the credentials go in.
- **Every RFC 3416 error-status has a name.** `SnmpErrorStatus` named 8 of the 19. `WrongType`, `WrongLength`,
  `WrongEncoding`, `WrongValue`, `NoCreation`, `InconsistentValue`, `ResourceUnavailable`, `CommitFailed`,
  `UndoFailed`, `NotWritable` and `InconsistentName` join them, so a caller compares `refused.ErrorStatus` against a
  name instead of a number.
- **`SetValueAsync`: a write is one awaited call, typed by the MIB.**
  `string now = await channel.SetValueAsync(SnmpV2Mib.SysName, "edge-9")` writes a scalar and answers what the agent
  now holds. `SetValueAsync(IfMib.IfAdminStatus, index, IfAdminStatusValue.Down)` writes a cell, and also takes a
  row key. The value goes out as the object's syntax: an enum as its number, a `[Flags]` BITS value as its octets,
  a `PhysicalAddress` as six octets. A refusal throws the agent's error-status. `SetAsync` stays the protocol's
  verb, but it streams, so as a bare statement it sent nothing.
- **Fathom installs every way a platform installs software.** Each release now also carries:
  - **Windows:** an MSI per architecture (`fathom-snmp-<version>-win-x64.msi`, `-win-arm64.msi`; WiX v7), per machine, with
    three features: the command line on the system PATH (always), the PowerShell module in PowerShell 7's all-users
    module path (on by default), and the SDK's NuGet packages registered as the machine-wide source `Fathom SNMP (installed)`
    (off by default; `ADDLOCAL=ALL` for a silent install with everything).
  - **Linux:** deb, rpm and Arch packages for x64 and arm64, split as distributions split optional parts (`fathom`,
    `fathom-snmp-powershell`, `fathom-snmp-sdk`), and a `PKGBUILD` for an AUR `fathom-snmp-bin` package.
  - **macOS:** a `.pkg` per architecture with the same three choices.
  - **Anywhere:** a bundle per platform (`fathom-snmp-<version>-<rid>-bundle.tar.gz` or `.zip`) holding the command line,
    the module and the SDK packages with an install script (`install.sh`, `install.ps1`), for a system-wide or
    per-user install by hand; the command line as a .NET tool (`dotnet tool install --global Fathom.Snmp.Cli`); and the
    Homebrew formula, Scoop manifest and winget manifests, rendered with the release's own checksums.
  The command line is a self-contained folder in every one of them (`Program Files\Fathom SNMP\bin`, `/usr/lib/fathom-snmp`,
  `/usr/local/lib/fathom-snmp`, each linked onto the PATH), not a single file that unpacks itself into every user's temp
  folder, where no uninstall could reach it. Every uninstall removes what its install placed and nothing it shares,
  and the machine's MIB cache goes with a full uninstall (`apt purge`, `dnf remove`, `pacman -R`, the MSI's uninstall,
  the macOS `uninstall.sh`) but never with an upgrade; a bundle records what it placed and `--uninstall --purge` takes
  your own cache too. The installers are unsigned for now, so SmartScreen and Gatekeeper warn on first run. The
  release builds each one on its own platform and installs, uses, upgrades and removes it there, checking the machine
  is left as it was, before anything is published (`.github/workflows/packages.yml`).
- **Releases publish where each ecosystem looks.** A tag's GitHub Release carries every file above with
  `SHA256SUMS.txt`, a build provenance attestation per file (`gh attestation verify`) and notes from this changelog;
  the SDK's packages go to GitHub Packages and the command line's image to `ghcr.io/schroeder247/fathom-snmp`. With their
  secrets set, the same run publishes to nuget.org, the PowerShell Gallery, a Homebrew tap, a Scoop bucket, winget
  (stable releases) and the AUR (CONTRIBUTING, *Releasing*).
- **`Chunk(size, interval)` on a stream of samples**: the BCL's `Chunk` with a time limit. A chunk goes when it holds
  `size` samples, and what a quiet stream holds goes when `interval` passes on the given clock, so a writer never sits
  on its last few; when the stream ends, faults or is cancelled, the chunk it holds goes first and the fault or the
  cancellation after it. It was the store's private batching loop, and the store now writes through it
  (design/SERVER-DESIGN.md §14, phase 0a).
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
  `tests/Fathom.Snmp.Templates.Tests/Golden`; the lab hands the same files to the real tools.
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

- **Record a device, play it back.** `fathom record` and `Export-SnmpRecording` record what a device answers in
  snmpsim's `.snmprec` format; `fathom serve`, `Import-SnmpRecording` and `SnmpRecording` read it back and answer as
  the device did, so a real device becomes a fixture. snmpsim's and LibreNMS's recordings read the same way.
- **Discovery knows a device by its chassis.** An LLDP exploration recognises a device it already holds by the
  chassis id it claims, whatever it is named or whichever address a neighbour advertises, and discovers a new device
  two seeds hear at two addresses once.
- **Discovered targets in the effective view.** `config show --target` and `Get-FathomConfig -Target` settle a
  target a sweep, a service or an exploration found, its words attributed to `discovery <service>`.

- **The docs' C# cannot drift from the code.** A page's C# fence headed `<!-- snippet: name -->` is checked word for
  word against the `#region` of a sample that builds (`SnippetTests`, `FATHOM_WRITE_SNIPPETS=1`), the Azure SDK's
  convention; the cookbook's recipes all are. The site's copies of `docs/COVERAGE.md` and `docs/RFC-CONFORMANCE.md`
  are rendered from them (`MirroredPageTests`) instead of kept by hand.
- **UTF-8 text on every wire value.** `ISmiValue<TSelf>` and every SMI value, `Oid`, `Oid<T>` and `Varbind` implement
  `IUtf8SpanFormattable` and `IUtf8SpanParsable<TSelf>` beside their UTF-16 pair (`SnmpValue` formats), so JSON, HTTP
  and the exporters write them without a string between. The UTF-8 parse is the UTF-16 parser behind a transcode, so
  the two accept exactly the same text. The CLI's `--output json` writes them this way.
- **Collection expressions.** `SnmpMib`, `FathomScopeCollection`, `SnmpVariableScopeCollection` and
  `SnmpNotificationSenderCollection` take `[a, b]`, as `Oid` already did.
- **The Repeat workflow** runs the fast and loopback tiers five times on every OS each night and never retries a
  failure; its first runs found two macOS flakes, both fixed.
- **Eight more design-conformance facts:** every clock read goes through a `TimeProvider`; every text value speaks both
  encodings; every buildable collection takes a collection expression; every keyed indexer has a lookup that does not
  throw; every open class is one its assembly derives from; no public mutable collections; no static state but frozen
  snapshots and weak identity; every layer is trimmable. `design/PHILOSOPHY-APPLIED.md` §7 is rewritten against today's
  code, with the register of the five audits run for wave 5.
- **A name means every instance it names.** `sysName` reads `sysName.0`; `ifDescr` reads every row's `ifDescr`;
  `ifTable` and `system` read what they hold — in a read, a cmdlet, the CLI and a configured watch alike, because
  the MIB-aware channel asks for what the MIB says a name is (a scalar's one instance, RFC 2578 §7.1.12; a column,
  row, table or branch walked). An instance is still asked exactly as written, and a scalar's instances still go
  in one GET. The same rule holds wherever names are read — a twin, a target node over a twin or any other source,
  a branch — and a variable set looks a scalar up by the same bare name (`set.Get<string>("sysName")`). A write
  means it too: `SnmpMib.Instance(reference)` names the instance a write changes, so `Set-SnmpValue -Object
  sysLocation` and `fathom set … sysLocation` write `sysLocation.0`, and their `-WhatIf` and `--what-if` say so.
  Writing `.0` is no longer needed anywhere; the documentation, samples and CLI help now say names.
- **`Fathom.Snmp.Configuration`: every source a configuration is read from — `fathom.yaml` for any host, JSON-compliant, and
  one way to read a file.** `FathomConfigFile.Read` and `builder.AddFathomConfig(path)` lay the file in any format, its environment's overlay (`fathom.Production.yaml` beside `fathom.yaml`), the environment's `Fathom__…` variables, and the credentials directory `CREDENTIALS_DIRECTORY` names, farthest to closest as a host lays its own, and follow every file as it is saved; a file saved broken
  is not thrown on the watcher, and a following context keeps its last good configuration. The CLI's `--config` and the
  module's `-Path` read through it, so they now take INI and a key-per-file directory, layer the environment over the
  file, and follow it (the CLI read once and alone).
- **YAML, JSON-compliant.** .NET reads JSON, INI, environment variables, the
  command line and key-per-file natively and has no YAML provider; the one Fathom carried was internal and compiled
  into the CLI, the module and each sample, so a C# host could not read the file every face documents. It is a
  package now: `AddYamlFile` and `AddYamlStream`, with `AddJsonFile`'s overloads and defaults (required, read once,
  unless the call says `optional` or `reloadOnChange`), over YamlDotNet. Plain scalars resolve by the YAML 1.2 core
  schema, so any JSON document read as YAML gives exactly the JSON provider's map — `null`, `~` or nothing is null
  (it was the text `null`), `true`/`false` read as JSON's do, `{}` and `[]` are kept, a key said twice in any case is
  refused — and YAML 1.1's `on`, `yes`, `0123` and `1:30` stay text. XML is not supported. A sink's switch is written
  as a file gives it, `WithSetting("Rates", true)`.
- **The module takes and gives the configuration however PowerShell holds it.** A hashtable, in the configuration's own
  shape, wherever a configuration is taken (`Set-FathomConfig -Properties`, `Import-FathomConfig -Properties`,
  piped into a builder verb or an export) — and splatted onto `Set-FathomConfig`, whose parameters are the
  configuration's keys; JSON text with `-Json`; a file in any format with `-Path`. Out again,
  `Get-FathomConfig -AsHashtable [-IncludeSecret]` is that hashtable, for `ConvertTo-Json` and
  `ConvertFrom-Json -AsHashtable`, and `Export-FathomConfig` writes the session's configuration (or one given)
  as YAML, JSON, INI, an environment file (`.env`, for `docker run --env-file`) or a key-per-file directory
  (`-Format KeyPerFile`).
- **The README's quickstart is one configuration, three faces**: the lab's `lab.yaml` read from C#, PowerShell and the
  CLI, each beside the same configuration said without a file. Its C# is compiled regions, its YAML is paired with its
  code, and its PowerShell runs against the lab, as every documentation page's does.
- **One configuration, every assembly** (CONVENTIONS §2b): every Fathom assembly, and the server to come, reads the one
  `Fathom` section from any source .NET layers, with the framework's precedence and Fathom's tree cascade over it.
- **A part of Fathom claims its own section of the configuration**, the way .NET configures a library it hosts:
  `[FathomSection("Name")]` on its options type and `services.AddFathomSection<TOptions>(bind)` where it is added. The
  options pattern binds it from the same `Fathom` section the core binds, follows it on reload and validates it at
  start, and the core binds every section but the claimed ones, so a typo on either side is still refused naming the
  key — and a section no part of the process claims is refused as one. The store is the first: its words are
  `Fathom:Store` (`BatchSize`, `FlushInterval`, `Retention`), in the same file as the estate.
- **Every configuration the documentation shows, shown both ways** (DOCS-PLAN §3, rule 10). Wherever a page
  configures Fathom it shows the C# that does it without a file and the `fathom.yaml` that says the same, as two tabs;
  a PowerShell page exports what its cmdlets built with `Export-FathomConfig`. `ConfigurationPairTests` binds
  every YAML face through the product's own reader and strict binder and holds it to its C# region — the
  configuration it built, or the one the container it composed holds — so neither face can drift alone. The
  cookbook's recipes are paired too, and `samples/Cookbook/README.md` now shows the same fences as the cookbook
  page, checked by the same two tests. The pairs found and fixed: a watch
  assigned but never declared, a user named but not defined, and a truncated signing key.

- **A user is a verb in the shell, and its secrets are never text.** `Add-SnmpUser` writes `Security:Users` as the
  other builder verbs write their sections, with every secret a `SecureString` (`-AuthPassword`, `-AuthKey`,
  `-PrivPassword`, `-PrivKey`) or the user's name and authentication passphrase together as `-Credential`. A
  `SecureString` or a `PSCredential` anywhere in a configuration hashtable (`Set-FathomConfig -Security @{ … }`) is the
  passphrase it holds, and `-Community` takes one too.
- **A read says its retries.** `-Retries` on every cmdlet that reads or writes a target, as the command line's
  `--retries`: `-Retries 0` asks once, so a silent target costs one timeout rather than three.
- **`-Target` takes several.** `Get-SnmpValue -Target core-1, core-2 -Object sysName` reads both, as the same list
  piped does.

- **The command line gains what an administrator reaches for in the first hour:**
  - `--output jsonl`, one JSON object a line written as it arrives, for `watch` and anything a script reads as it goes.
  - `FATHOM_COMMUNITY`, so a community need not be an argument the process list and shell history keep.
  - `FATHOM_CONFIG`, then `fathom.yaml` in the per-user configuration folder, as the configuration when `--config`
    is not given.
  - `fathom set --type` for an object no loaded MIB defines (`integer`, `string`, `hex`, `oid`, `ipaddress`,
    `counter32`, `gauge`, `timeticks`, …, and net-snmp's one-letter types), where such a value was sent as an
    OCTET STRING by guess.
  - `fathom completion bash|zsh|fish|pwsh` prints a completion script for commands, options and values.
  - `-` as the target reads targets from standard input, one a line.
  - `--verbose` puts the wire log (each request, each retransmit) on stderr; `--quiet` keeps stderr to failures.
  - `fathom --help` lists the exit codes, the environment variables and their precedence.

## Changed

- **The public API is written down.** Every package lists its public surface in `PublicAPI.Unshipped.txt`, and the build fails
  on a public member that is added, changed or removed without the list saying so (`Microsoft.CodeAnalysis.PublicApiAnalyzers`).
  The building blocks stay public. Three helpers nothing outside the SDK used are internal now: `VarbindCodec`,
  `SnmpWriteGrants` and `FathomPolicies` (breaking only for code that named them).

- **The docs and the help say what scans a network.** `fathom config add`, `Find-SnmpDevice`, `Add-FathomScope`,
  `Set-FathomScope`, `Set-SnmpIdentitySchedule`, `about_Fathom` and every page that names a network say it, and
  [Network requirements](https://schroeder247.github.io/fathom/articles/reference/network-requirements.html#what-scans-a-network)
  lists them all. The help of `config add --what-if` said it sends nothing; it asks every address, and now says so.

- **Breaking: `fathom identify` and `Get-SnmpIdentity` lead with vendor, model, version and serial number**, read from the
  device's chassis in ENTITY-MIB. The CLI's columns are `target  answered  vendor  model  version  serial  modules`, it asks only
  the devices of the scope given, and it no longer logs each one. In C#: `device.HardwareAsync()`.

- **The site's front page starts at the front door.** What Fathom is in two sentences, the three ways in (C#,
  PowerShell, the command line) as cards to their quickstarts, what it does, then one short example whose first read is a typed MIB read
  (`GetAsync(SnmpV2Mib.SysName)`) at one device and at the whole environment, and a shorter "find your way" table.
  The lab-device block is folded under the example.

- **Every shared part says what it promises about threads and ownership**, and a test holds each sentence: a channel,
  the engine, the channel factory, a context, the data plane and a monitor are safe to share; a receiver has one reader;
  what you minted or opened is yours to dispose, and what a container injected by name is the container's.

- **The documentation has three homes.** The README is a short front door with a quickstart; the
  [docs site](https://schroeder247.github.io/fathom/) is the learning path and reference; the new
  [wiki](https://github.com/schroeder247/fathom/wiki) holds the FAQ, a glossary, a Net-SNMP translation table, the
  releases, the architecture, the roadmap and how to contribute. The wiki is written in `wiki/` and published on merge.
  The architecture, roadmap, conventions and coverage pages moved off the site to the wiki and the repository.

- **A scope may hold scopes, and a scope's key may be its path.** `Scopes: { dc-a/rack-4: {...} }` is the scope
  `rack-4` inside `dc-a`, composed exactly as the nested form, so a deep tree is written flat; a level a path passes
  through need not be declared. A scope inside a scope was refused at start and is now a level of the tree. One path
  names one scope: declaring it both ways, or a path with an empty segment, is refused naming where.
- **Internal design notes moved out of the user documentation.** The decision log, the server proposal, the docs
  plan, the security tooling research and the alpha.2 review now live in `design/`, which the README and the
  documentation site no longer link; `docs/` holds only user and contributor pages.
- **Two .NET release lines: the latest LTS and the latest STS.** The SDK packages target both .NET 10 (the LTS) and .NET 11 (the STS), each built against its own runtime and its own Microsoft.Extensions, ASP.NET Core, EF Core and `System.*` packages: 10.0.16 for .NET 10, 11.0.1 for .NET 11, the December 2026 servicing releases and their security fixes. A consumer on .NET 10 is never handed an 11.0 package. Where .NET 11 adds an API the code uses it on that build (`JsonSerializerOptions.GetTypeInfo<T>()`). The command line and the PowerShell module stay on the LTS, which is what PowerShell 7.6 runs and what a self-contained folder carries: the release ships runtime 10.0.16, whose notice, now with ICU's, `THIRD-PARTY-NOTICES.md` reproduces. As a .NET tool the command line rolls forward, so a machine with only .NET 11 runs it. The repository builds with the .NET 11 SDK and runs every library test on both runtimes; the analysers are 11.0's, and the language stays C# 14, the LTS's.
- **Every package is at its latest release:** the dotnet/extensions packages (Resilience, Telemetry, Compliance, ServiceDiscovery) 11.1.0, Polly 8.7, PowerShell 7.6.11, System.CommandLine 3.0.1, YamlDotNet 18.1.2, System.Linq.Dynamic.Core 1.8.0, ML.NET 6.0, NuGet.Packaging 8.0.1, xunit.v3 4.0.4. No package the solution restores has a known vulnerability. Roslyn is the one held back on purpose: the MIB compiler uses 5.0, the version PowerShell 7.6 loads.
- **`fathom get --next` over a scope goes past a device that does not answer**, as `get` does: what answered is printed, the dark device is named on stderr, and the exit code is the partial one, where the GETNEXT loop ended on the first device that failed.
- **A listener names the target that reaches it**: `listener.Target`, and `listener.Target with { Community = "private" }` for anything else, rather than a target rebuilt from its endpoint. **A scope's snapshot narrows as one set does**: `SnmpVariableSetCollection.Subtree`. **`FathomPollPlan` compares as a record promises**: two plans over the same objects are equal, where the list was compared by reference.
- **The Tour and the Cookbook name every OID by its typed object** (`SnmpV2Mib.SysName.Instance`, `IfMib.IfInOctets.Instance(i)`), not by a dotted string.
- **A v3 message's MAC is computed on the stack, and an outgoing one is written into its own field.** `UsmCrypto.Authenticate` has destination-span overloads, as the BCL's `HMACSHA256.HashData(key, source, destination)` has, which the codec uses: no array for the HMAC and none for its truncation, on every message sent or received. The `byte[]` overloads remain.
- **A received v3 message is authenticated without copying the datagram.** The HMAC is computed over the message before the auth field, zeros, and the message after it (RFC 3414 §6.3.2), instead of over a copy with the field cleared.
- **The command line ships English resources only, as the module does.** It drops the dozen localized folders of System.CommandLine and Roslyn.
- **CI fails when the build or the tests change the tree.** Generated files (help, notices, the Debian copyright file) are committed, so a step that rewrites or adds one is drift. A test also holds the module manifest's `ModuleVersion` and `Prerelease` to the version the module is built as.
- **Every package version is written once, in `Directory.Packages.props`** (central package management). Restore uses nuget.org only: `nuget.config` clears every other source. `LangVersion` (14) and `AnalysisLevel` (`10.0-all`) are pinned, so an SDK that rolls forward cannot bring a new rule that fails an unchanged build.

- **`AddFathom(configuration)` reads a root's `Fathom` section, as `FathomHost.From` does.** `builder.Services.AddFathom(builder.Configuration)` and `AddFathom(yaml)` bind without `.GetSection("Fathom")`, which every caller wrote. A section given directly binds as before.

- **The direct `Microsoft.Extensions.*` runtime packages are aligned on 10.0.14.** Every shipped closure now holds
  one version of each package Fathom references. `Features`, `Http` and `ObjectPool` stay at the 10.0.11 floor the
  10.9 extension packages require.

## Fixed

- **`fathom config add --community` keeps the config to its owner.** A community written as text makes the file readable by its
  owner alone (`0600`), as `fathom config init` does, and says so when others could read it. A `secret://` reference leaves the
  file's permissions as they are.

- **`lldp://` discovery where several scopes or environments use it.** Two that named the same seed shared one answer, so a scope could get
  devices outside its own `Networks`, and an environment those of another, with its own community sent to them. A device of the same name or
  address in another environment hid a neighbour. And a named seed that did not answer emptied its scope: what it gave before now stands.

- The CLI and PowerShell retain environment-specific source addresses across target overrides, one-step reads,
  writes and notifications. PowerShell keeps each read channel open for enumeration and disposes it afterwards.
- A twin publishes an entire SET together. AgentX validates privately, commits the prepared changes and can
  restore deleted or newly created cells on undo. Custom agents opt in through `ISnmpStagingAgent` and
  `ISnmpSetTransaction`. A participant without staging support refuses AgentX writes.
- SET applies MIB numeric ranges, octet sizes, StorageType rules and the required columns and active-row
  restrictions in the SNMP target address and parameters tables.
- Response budgets account for the TSM context. Oversized informs stop before delivery. GETBULK preserves the
  ordered response prefix when a request exceeds the binding cap. Multi-root walks honor cancellation between items.
- BER supports the full first packed OID subidentifier and leading zeroes in definite lengths. DateAndTime
  conversion returns false outside the CLR range. Built-in v3 retries refresh the message ID.

- **A user without administrator rights could choose the key the machine's MIB cache signs with**, by making the cache folder
  in ProgramData before an administrator did. Fathom now makes the folder writable by administrators alone, and refuses to
  read a key from one that was there with other permissions.

- **An IP address reads as one in every table.** An `InetAddress` (the address column of `ipNetToPhysicalTable`, and of many newer
  tables) was printed as hex at the command line; it is `10.0.0.9`, `fe80::1%4` or a DNS name now, and `fathom set` takes it so.

- **The rpm installs on openSUSE.** It asked for OpenSSL by the name Fedora and RHEL give the package, `openssl-libs`; it takes
  SUSE's `libopenssl3` as well.

- **The installers name the module they install.** The macOS and Windows installers and the Linux package said
  `Import-Module Fathom`; it is `Fathom.Snmp`.

- **`fathom secret init` says when the config is not there**, and that `fathom config init` starts one,
  where it said that it writes YAML or JSON.

- **A clone in a folder named `src` builds.**

- **A reload that changes every device costs the same for each, however many there are.** Every device whose retries, breaker or
  other resilience words changed looked through every other device's pipeline for its own old one, so the reload cost the
  square of the devices: at 4,000 it took 800 MB of memory traffic for that alone. It is now one lookup.

- **AgentX follows the config.** `Fathom:AgentX` was read once, when the host first needed it. It is followed now
  through the section's own `IOptionsMonitor`, as every other part follows the config: a subagent the config stops naming
  is stopped, one it starts naming is started, and one whose words changed (master, subtrees, priority, context,
  description, what it serves) closes its session and opens the next from them, staying the same `SnmpAgentXSubagent`.
  The master takes its limits and timeouts from the next connection or session, opens an address its `Listen` starts
  naming and closes one it stops naming with the sessions it has left open, and forwards notifications to the targets
  now named (event 1820). Words that cannot be taken, such as an address already in use, leave that part as it was
  (1821). Not followed: a master added to or removed from a running host, and a change of the agent it extends, which
  are built into the agent when it is composed.

- **The socket settings follow the config.** `Exchange` (how many sockets, what they bind, their buffers), on the host
  and on an environment, was read once when the sockets were opened, so a change waited for a restart while everything
  around it was followed. A change now opens a socket set from the new words, requests go out on it from then on, and
  the set it replaces closes once what it was waiting for has answered (event 1057). Words that cannot be opened, such
  as a `Bind` this host does not have, leave the set in use in use and say so (1058). An environment that starts or
  stops naming an `Exchange` moves between its own set and the host's the same way. An `SnmpExchangeOptions` that code
  registered is still that always.

- **A tree built with no container follows its config the way a host's does.** `FathomEnvironments.Build(section)`
  followed the section's reload token itself; it now follows the framework's `IOptionsMonitor<FathomConfig>` like every
  other part, so there is one way a change arrives. A change that does not bind leaves the last good config in force.

- **`FathomHost.ConfigError`** clears once a corrected file is in force. It cleared a moment sooner, so a script that waited for it
  could still read the settings the file had replaced.

- **`Watch-SnmpValue -First`** ends when the rules have judged the last sample it wrote, not a tenth of a second later: on a busy
  machine the warning went to the next command.

- **Five wrong answers in a network admin's day.**
  - `fathom get`, `probe`, `walk`, `table` and `identify` over a scope whose devices a `Discover` finds read nothing and exited 0.
    They now find the devices first, as `fathom watch` and the module do. `config validate` says that it does not count them.
  - A table row now has the INDEX objects the agent cannot answer, decoded from the row's OID, before its other columns:
    `dot1qTpFdbTable` shows the VLAN and the MAC address, in C# (`SnmpRow`), the CLI and `Get-SnmpTable`. `MibNode.FixedLength` is
    the size that makes a MAC address readable there. `ipNetToMediaPhysAddress` and `atPhysAddress` print as a MAC address too.
  - `Get-SnmpArpEntry` read only `ipNetToPhysicalTable`, so an older switch looked as if it had no neighbours. It now falls back to
    `ipNetToMediaTable`.
  - `fathom config validate` called a file valid whose sinks it could not run. It now names each one, still with exit 0, since the
    kind may be your service's; `Test-FathomConfig` answers false, as `Set-FathomConfig` would refuse it.
    `FathomHost.GetUnregisteredSinks()` is the same question in C#.
  - `Value == "down"` in a watch, a rule, a sink, a policy or `fathom watch` was refused, though the module's scriptblock took it.
    It compares the label, ignoring case.

- **What a PowerShell session reads and hears is what it asked for** (beta round 3, PowerShell). Four faults in the module:
  - `Import-SnmpMib -Config $other` replaced the session's context with `$other`, so the next command read a different device. The
    import now goes into the context it names. It changes that context in place, so its file is still followed and
    `Save-FathomConfig` works after it, and a trap waiting in a receiver is kept. A module edited and imported again is read again.
  - A receiver or an agent opened before the first v3 user was declared never took that user's messages, in any host. It does now.
  - A context a script disposed kept its file watchers and logging. They end with it.
  - `Get-SnmpNeighbor` and `Get-SnmpArpEntry` ignored `-Community`, `-Timeout`, `-Version` and `-User` beside a name in the context.

- **A context with thousands of targets loads and changes quickly** (beta round 3). Reading the configuration grew with the square of its
  size: with 5,000 targets, each change took 6 to 9 seconds and now takes about 1.5.

- **A refusal in PowerShell has its own error id and says which word was wrong** (beta round 3). A missing file, a file that does not
  parse, an undeclared user, an unknown watch or scope and a rule, variable or policy word that means nothing were all
  the shell's general errors. One bad name piped to `Get-SnmpIdentity`, or one bad file to `Import-SnmpRecording`, no longer
  ends the rest. *about_Fathom* lists the ids. A script that matched `UnknownObject` from `Get-SnmpMibNode` or `Resolve-SnmpName`
  now matches `SnmpUnknownObject`, as every read writes.

- **Mistakes that were taken in silence are refused** (beta round 3): a rule whose level or key is misspelt, an agent's `WriteUsers` naming
  a user nobody declares, a `Discover` source with a space in it, a timeout of zero or less, a sink's `Buffer` below 1, a
  scope path that names no scope, and a `.snmprec` recording that says one object twice. An INI export refuses a name INI would change.

- **Text from a device cannot reverse the line it is shown in.** `SnmpText.Escape` shows Unicode's direction overrides as escapes too
  (`\u202E`), as it does control characters.

- **More of the module fits the pipeline and the Tab key** (beta round 3). Names complete for every noun, and from `-Config` when it is given;
  a sample or a node pipes into `Get-SnmpMibNode` and `Resolve-SnmpName`; a rule's warning comes from the `Watch-SnmpValue -First`
  that saw the sample; and `ConvertTo-Xml` works on a configuration that has an agent. `NeighborsAsync` on a channel names its target.

- **History and alerts keep every reading of a burst** (beta round 3). Each reader of the plane held 1,024 samples, and one
  tick of a 200-port switch's `ifTable` is 4,200, so the store kept about 40% of them and rules missed alerts. A reader now
  holds up to 1,048,576, using memory only for what waits. A host that stops, or whose configuration changes, gives each
  sink and rule what was already polled before it ends.

- **Writing the configuration over HTTP cannot reveal a community** (beta round 3). A caller allowed to `PUT` an address could
  point a device at a machine of their own and be sent the community `GET /configuration` shows as `***`. A write that would send
  a held community to a new address is now `403` (event 1047) unless it says that community itself. This covers a new device
  that inherits one, a cleared `Community`, a v3 device taken down to v2c, a policy and a `Discover`.

- **A PowerShell session that listens on a fixed port can be changed.** `Import-SnmpMib` and `Set-FathomConfig -Path` failed with
  "Address already in use", the holder being the session itself. The ports are handed over, and taken back when the new
  configuration cannot start. A port another program holds is named in the message, in C# and the CLI too.
- **A received trap's community is withheld in every view**, as a target's is. `Format-List *`, `ConvertTo-Json` and `Export-Clixml`
  showed it in clear.
- **What a device or a trap says cannot drive the terminal.** Control characters are escaped in the PowerShell views, `Text` and
  `Payload`, and in the CLI's text and table output. `Value`, JSON and CSV carry the text as it was sent. The cells of
  `Get-SnmpTable` and the two sides of `Compare-SnmpValue` print the same way: `-eq` and JSON have the text as it was sent, while
  `-match`, `Export-Csv` and the screen have the escapes. Line breaks in a cell stay.
- **A row of a table no module compiled prints as a row.** `Get-SnmpTable core-1 eventTable` printed a list of `Key` and `Value` pairs.
- **`Test-SnmpTarget` survives an odd device**: a `sysUpTime` that is no time leaves `UpTime` empty, with the reason in `Error`,
  where it ended the whole pipeline.
- **`ConvertTo-Json` of a sample carries its number**, in `Value.Number`, where it wrote `{}`.
- **Sessions that change one shared context at once lose nothing**: `Add-SnmpTarget -Config $shared` in parallel runspaces dropped targets.
- **`-Version 1` is SNMPv1** in PowerShell. It was v2c.

- **What you hold follows a reload.** A target, a scope, an environment or a typed client taken before the configuration
  changed went on reading, and writing, the device at its old address. It now asks the one the configuration has, and fails by
  name once the configuration has it no longer. A service given its `IFathomTargetNode` in a constructor sees every reload.
- **A read of many devices never comes back short in silence.** One overtaken by a dispose throws `ObjectDisposedException`,
  one across more devices than `Exchange:InFlight` waits its turn, and a device there was still no room to ask is a
  `SnmpOverloadedException`, whose message now names the key to raise. Each used to look like devices that did not answer.
- **A guarded watch outside its subtree is refused at once**, where it waited for ever.
- **A tree declared in code (`AddFathom(f => ...)`) is a configured one to `Watch`**: watching what nothing polls names the variable
  to add, and an interval in the call is refused.

- **A YAML file with a circular alias is refused** naming the key and line, where it ran the process out of stack: one bad
  save of a followed file ended the shell or the service.
- **`Remove-FathomScope` takes the scopes written by path beneath it** (`dc-a/rack-4` with `dc-a`). They stayed, and their
  devices were polled with another level's community.
- **`Get-FathomConfig -AsHashtable` keeps whole numbers whole**, so `ConvertTo-Json` writes `1` and not `1.0`, which
  Fathom would not read back.

- **A host disposed without being stopped ends quietly.** A short program that started a host with `AddFathom()` and let it go
  logged a failed BackgroundService at Critical on its way out.
- **Nothing is not zero** (beta NEW-001, PSA-001, BRK-013, DEV-004). A typed row, group, snapshot or notification read `0`, `false` or an
  enum's first member for what the device never answered, and a served one put those zeros on the wire. It is `null` now, and
  nothing is served for it.
- **A cell answered as another type says so** (beta DEV-003): the column is `null` and the row's `Unreadable` holds what the agent sent,
  where it used to be a silent `0`. Text answered for an enumerated INTEGER, a truth value or a MAC no longer converts into an
  invented member, `false` or an empty address: `As<T>()` throws `InvalidCastException`.
- **Octets read are the octets written back** (beta DEV-002). A binary column was a `string` such as `"0xDEADBEEF"`, and writing or serving it
  put those ten letters on the device. A module compiled from a `.mib` file also keeps its conventions' DISPLAY-HINT (DEV-005).

- **`Save-FathomConfig` never loses somebody else's change** (beta PSX-002). It reads the file again first and keeps what
  changed there beside what the session wrote; when both changed the same key, or the file as it stands does not validate,
  it refuses and names what would be lost. `-Force` writes over it. `FathomHost.GetConflicts()` is the same question in C#.
- **A configuration file is replaced whole or not at all** (beta PSX-029): a full disk used to leave it cut in the middle.
- **A change the tree could not follow is refused, not half taken** (beta PSX-019). A target naming a USM user nobody declares, or a
  variable naming an unknown object, was accepted; the tree then ignored every later change, and Save wrote a file nothing could
  open. `Set`, `Reload`, the noun cmdlets and a followed file's change are refused now, naming the word.
- **No export of a session's items carries a credential** (beta PSX-010): `Export-Clixml` and a deep `ConvertTo-Json` of a
  target, a user or the context wrote communities and SNMPv3 passphrases in clear text.

- **Two devices of one name are two devices** (beta BRK-001, BRK-002, BRK-003, PSX-017). With a `core-1` in two
  environments, a snapshot, a topology, a served twin, a health check and a PowerShell row could answer with the other
  one's values, or lose one of the two. Samples are now told apart by the device that answered, not by its name, and a
  sample carries the name the configuration gave the device even when its channel was built with another. The second twin
  of a shared name is served under its path, `globex/core-1`.
- **`fathom ... >> file` twice appends twice** (beta DOC-001): two commands sharing one output file overwrote each other.
- **PowerShell takes an `[ipaddress]` as a target** (beta PSX-018), where it used to look for a device of another name.
- **Durations and numbers in a policy's `-Set` do not depend on the culture** (beta PSX-025): `2.5` on a machine that writes
  `2,5` was refused or read as something else. A bare number is seconds, as in every other duration parameter.

- **A bound written on the configuration is enforced** (design review AOT-02). An agent's `Concurrency` (1 to 4096)
  and `Bind`, a receiver's `Bind`, a user's `Name`, a policy's `Retries`, `MaxRepetitions`, `InFlight` and `Rate`, and
  a level's `Retries` (0 to 16) were annotated and checked by nothing: `Agents:edge:Concurrency: 5000000` started. Each
  is now refused at start, naming its place, by the validator the framework generates from the annotation. The
  reflective `ValidateDataAnnotations()` on the root, which saw none of them, is gone, and with it the
  `Microsoft.Extensions.Options.DataAnnotations` dependency.

- **A secret stays masked in a trimmed or native AOT binary** (AOT-03). The set of secret keys was filled by scanning
  each assembly for `[Secret]`, which finds only what a trimmer kept, so a key could drop out and its value be shown
  by `context["...:Community"]`. The SDK now names its marked models, which keeps them.

- **The native AOT check covers every package that claims it** (AOT-01, AOT-04). `tools/aot-smoke` references and
  roots all nine AOT-compatible packages, so the compiler analyses each one's whole public surface, and runs a typed
  table read, a watch's, a sink's and a policy's condition written as text, a secret read by key and as JSON, and a
  refused bound. The six places that read a configuration without a dynamic-code warning now say why that holds
  (the text is interpreted under AOT, and CI runs it) instead of "a configuration without one compiles nothing".

- **What `AddSnmp` leaves no longer depends on the order or the number of calls.** In a plain `ServiceCollection`,
  `AddSnmp()` before the configuration was registered silently read nothing from it; whether code or the file won for a
  target, an agent or a receiver depended on which verb came first; and every `AddSnmpTarget`, `AddSnmpAgent` or
  `AddSnmpChannelDecorator` registered another validator and another copy of a dozen services. The configuration is
  now read when the options are made, code always speaks after the file, and the registrations are made once.

- **A write to a context is read back at once, even while a followed file is being taken.** `Add-FathomWatch`, or `context.Set(...)`, made
  while a save to the file was still being heard on another thread could return before the configuration showed it.
- **An injected channel or client names with the MIBs loaded now.** The channel factory kept the MIB it was built with, so a module
  added to a followed `Mibs:Directories` folder was known to the container and unknown to every channel and client already injected,
  and to every one made after it.
- **A device's breaker survives a change that is not about it.** A target that names a `Resilience` pipeline got a
  new pipeline, and so a closed breaker and a fresh rate limiter, on every reload of anything in the configuration, and
  the old one was kept for the life of the process. A pipeline is now rebuilt only when the words of the target or of a
  pipeline it names change, and the ones a device's earlier words built are let go.

- **An agent and a trap receiver injected by name are the ones running now.** After a reload changed an agent's words,
  `[FromKeyedServices("sim")] ISnmpListener` was the closed listener, and a receiver's changed words (`Bind`, `Buffer`)
  were never taken at all. Both are now views that follow the name, and receivers follow the configuration as agents do:
  one `await foreach` over an injected receiver reads on across the change and ends when the name is taken out. A
  receiver a change cannot open is logged by name (event 1509) and the others keep receiving. Disposing either view
  ends nothing; the factory closes what it opened.

- **Disposing an injected channel ends nothing.** `await using var channel = provider.GetRequiredKeyedService<ISnmpChannel>("core-1")`
  used to make that name throw `ObjectDisposedException` for everyone else in the process when no tree was composed.
  The injected channel is the container's: disposing it is harmless, what was minted for it is released when the
  configuration it was minted under is replaced, and at the container's end. A channel from
  `ISnmpChannelFactory.Create` is still the caller's own to dispose.

- **A reload that does not validate no longer stops what was injected.** With `services.AddSnmp(...)` or
  `services.AddFathom(...)` over a configuration that reloads, one typo in the file used to make every injected channel,
  client, agent and receiver throw from every call until the file was fixed. The last configuration that validated now
  stays in force for every reader of `IOptionsMonitor<FathomConfig>`: the refusal is said once (event 1027), the
  change that validates again is taken (1028), and the health check is `Degraded` with the reason in between. A host that
  starts on an invalid configuration is still refused at once.

- **A reload binds the configuration once.** Hearing whether the options refuse a change made the whole configuration a second
  time, on every reload of a host composed with `AddFathom()`. With 2,000 targets a reload is about a fifth faster.
- **A target or variable built by hand over a plain channel names and walks as the channel does.** Given no MIB, it asked for a watched
  table as if it were one instance and never answered; it now uses the names its channel has, the standard modules at least.
- **A channel injected by a device's name speaks the container's MIB.** `[FromKeyedServices("fan-1")] ISnmpChannel` resolved names
  against the standard modules alone, so a module the configuration or `AddSnmpMib` added was unknown to it and known everywhere else.
- **A secret store's refresh no longer stops the host on a configuration that does not bind.** A followed change with a value the binder cannot convert (an interval of `banana`) is refused and said once (1027), and the refresh waits for the next change instead of failing the host.
- **YamlDotNet 18.1.2.** 18.1.1 has a high-severity advisory (GHSA-r5w3-c3gf-w53h), which failed every restore with warnings as errors.
- **An `enc.v1.` secret in the configuration is read with the passphrase the host composed.** `AddFathomSecretProtection`
  registered a protector nothing used: an encrypted community was refused with the right passphrase, and an encrypted
  v3 passphrase or key was accepted and its ciphertext used as the passphrase, so every exchange failed to
  authenticate. Communities (levels, targets, discovery, policies, agents) and USM passphrases and keys now all go
  through one reader, which opens the token or refuses it at start naming the key; a reload or a write that brings in a
  token nothing can open is refused and the last good configuration stays. `FathomConfig.Declared`,
  `FathomConfig.Settled`, `SnmpSecurityOptions.ToUsers` and `FathomEnvironments.Build` take the protector where
  there is no container.
- **Predicate text is bounded before it is parsed** (CFG-S05). A `where` on `GET /plane`, a watch's or rule's predicate
  and a policy's `When` are refused past 2,048 characters or 32 nested brackets, so the text's author does not choose
  how deep the parser's stack goes.

- **A walk the agent never ends no longer grows until the manager runs out of memory.** The walk checked that object
  identifiers increased, which stops a loop and not a climb. It now stops at `MaxWalkRows` with an
  `SnmpProtocolException` that says it was cut short, after yielding the rows it read.

- **A DTLS hello with a valid cookie no longer always gets a thread.** The listener had no session cap, one handshake
  thread per hello, and a session that ended on an unexpected exception kept its slot for ever. Sessions are capped,
  overall and per address (1620), a session is always forgotten when it ends, and one bad datagram cannot end the
  receive loop.

- **The AgentX master is bounded.** Connections were never counted, a connection that never opened a session was held
  for ever, one connection could open sessions without end, and a description of a megabyte was kept, served and logged.
  A session or capability description over 255 octets (RFC 2741 §6.2.1) is now answered `parseError`.

- **An agent stops working on a GET or GETNEXT once the answer is `tooBig`.** It used to resolve every remaining binding
  through the requester's view for a reply that would carry none, and a request naming more bindings than
  `MaxVarbindsPerRequest` is now answered `tooBig` unresolved.

- **A stream listener can no longer be locked out by one host.** A TCP or TLS connection that had sent one message was
  never timed out, and one address could take every connection slot: a thousand connections of two octets each and the
  listener accepted no one else. A connection is now closed when it idles or leaves a message unfinished (1618), and
  one address holds a share of the slots (1615 for the one past it). A declared message length no longer reserves its
  memory before the octets arrive.
- **A stream session that never opens is given up.** The TCP and TLS client had no connect or handshake deadline, and
  every request to that agent waited on the one stalled open. It has ten seconds, then fails as unreachable, and the
  next request opens anew.
- **The AgentX master goes on accepting after a failed accept.** One refused connection (the host out of descriptors)
  ended the accept loop for good; it now backs off and continues (1814).

- **Certificates are held to the name, not only the issuer.** The DTLS client judged the agent's chain and never its
  name, so without a pin any certificate the host trusted was accepted for any agent; it is now held to the host name
  or address the target was reached by, as the TLS transport's is (an address target now presents its address, where
  it presented an empty name).
- **A certificate-to-securityName rule reads the field it names.** `SanRfc822Name` and `SanAny` took the subject's
  `emailAddress` when the subjectAltName had no rfc822Name, and `CommonName` fell back to the organizational unit, the
  organization or the e-mail. Each rule now reads its own field (RFC 6353 snmpTlstmCertToTSN) or yields no name.
- **The trap receiver delivers notifications only.** A v1 or v2c GET, SET or Response sent to the trap port was handed to
  readers as a notification. It is dropped and logged (1502).
- **A configured `Where` works in a native AOT binary** (beta PERF-001). A watch's or sink's `Where` and a policy's
  `When` failed at start under native AOT ("Type 'Object.Name' not found", then "Operator '&&' incompatible"): trimming
  had taken the members the grammar names and the operator signatures Dynamic LINQ reflects over. They are kept now, and
  CI's AOT smoke test runs a configured watch.

- **`Get-SnmpTarget | Get-SnmpValue` reads the targets** (beta DOCS-001). A piped target's unset words (`Retries`,
  `Timeout`) bound as null and failed validation, and with them given the read went to the target's address without the
  context's words. A row naming a device the context holds is now that device, with only the words said on the command
  line over it, and a null word piped by property is not said. The page's example printed the error as its output; it
  prints the reads now, and a test refuses a binding failure as any page's output.
- **An agent that cannot bind is not kept** (beta PS-003). `Add-SnmpAgent` or `Set-SnmpAgent` on a port another holds
  is an error and the context is left as it was, where the agent stayed in the configuration and was saved with it.
  `Get-SnmpAgent` no longer throws for an agent that cannot bind: it lists it with no `EndPoint` and a `Refused` reason.

- **A flood of bad datagrams is one log line, not one per datagram** (beta SEC-005). An agent's undecodable (1600) and
  refused (1603) requests, and a receiver's undecodable (1502) and refused (1506) notifications, are said once every
  ten seconds each; the next line after the window says how many were held (event 1623). A sender could make an agent
  write 448 MB of Warning lines in 30 seconds.
- **An outage costs a line per state change** (beta PERF-003, PERF-004, DEV-005). A node that keeps failing says so
  once at Warning (1006, 1002), then at Debug (1040, 1042), and once when it answers again (1041, 1043). A timeout per
  attempt (1300) is Debug. The breaker says its turns naming the target (1311 open, 1312 half-open, 1313 closed).
  Polly's lines for Fathom's pipelines name the target (`fathom/core-1`) and are Debug, so a host composed with
  `AddFathom()` no longer writes two Information lines per poll; another pipeline in the host keeps Polly's severities.

- **A TLS or DTLS read gets an answer from net-snmp** (beta PROTO-002). A `TsmCodec` named RFC 5343's `localEngineID`
  in every request, and net-snmp drops any request but the discovery probe that does. The channel now discovers the
  agent's context engine before its first request (one GET of `snmpEngineID.0`, shared by requests that wait on it,
  event 1111) and names it from then on; `TsmCodec.ContextEngineId` says which. An agent serving no `snmpEngineID` is
  addressed by `localEngineID` as before.
- **A client sends its CA chain** (beta PROTO-003). `SnmpTls.Client(..., chain:)` sends the issuing CA certificates with
  the client's own, over TLS and DTLS, so an agent that maps clients by their CA (net-snmp's `certSecName … --ca`)
  matches them.
- **A rule naming a private CA works without trusting it host-wide** (beta SEC-009). A rule's CA fingerprint now pins
  that CA as the trust anchor of the client's chain, whether the client sends the CA or the map holds it in the new
  `SnmpTlsCertificateMap.Anchors`; before, the CA had to be in the operating system's trust store.

- **The docs name the package a first program needs.** Install, the C# quickstart and "Inject devices" pointed at
  `Fathom.Snmp.Core` (or a `Fathom` package that never existed) for `FathomHost` and `AddFathom()`, which have lived in
  `Fathom.Snmp.Environment` since the layers were split; the install table now has the Hosting and Environment rows.
  Also corrected: four different cmdlet counts, a watch described as what is collected (the `Variables` are; a watch
  subscribes), two snapshot cmdlets missing from the module page, a broken cookbook anchor, a second `## Targets`
  heading nothing could link to, a `ConvertTo-SnmpUsmKey` example that passed a string where a `SecureString` binds,
  and install pages that promised installers on the current alpha, which predates them. The release workflow pushed the
  container image as `ghcr.io/<owner>/fathom`; it is `fathom-snmp`, as every page says.
- **A pinned certificate must still be in date** (beta SEC-004). A client certificate that the map pins by fingerprint
  was admitted over TLS and DTLS after it expired; it is now refused like any other and counted as
  `snmpTlstmSessionInvalidClientCertificates`. `SnmpTls.Expect` and a `SnmpTlsTarget` server pin refuse an agent whose
  certificate is expired or not yet valid too. Pinning replaces the trust anchor, not the validity period (RFC 6353 §5.3).

- **Disposing a context ends every stream it handed out** (beta DEV-001, DEV-002). A reader of a monitor from
  `Environments.Observe(plan)` now finishes when the context that owns it is disposed, instead of waiting forever; reading
  a monitor already disposed throws `ObjectDisposedException` at once instead of hanging.
- **`builder.Services.AddFathom()` says a refused reload** (beta DEV-003). A host composed through the service collection
  (the worker template's door) now logs 1027 when a changed configuration does not bind or validate, once per reason,
  and 1028 when a later change is taken again, as `IHostApplicationBuilder.AddFathom()` already did.

- **A vendor column is the type its convention is** (beta MIB-002, MIB-003). A column typed by a convention that another
  `.mib` file of the build defines (`FnIndex`, `ArubaAPStatus`), or that the module imports from SNMPv2-TC and no file
  given defines (`RowStatus`, `StorageType`, `InetAddressType`), was a `string?` holding the number in the build, and
  `RowStatus` was in the run-time compiler too; it is now the `int` or the enum, as the wire carries it. Compiled MIB
  assemblies are compiled again (emitter version 6).
- **`Implements<T>` and `TryAs<T>` work for a vendor module the context was never given** (beta MIB-004, MIB-005). A
  vendor compliance in a device's `sysORTable` now claims its groups, a vendor group is learned from its objects'
  answers, and a vendor compliance once every group it mandates has answered; each was always false unless the module
  had been folded into the context's MIB by hand, and a vendor compliance was never learned at all. A generated module's
  group and compliance nodes now carry their `Members`.
- **A MIB with a definition the parser cannot read no longer imports as if it were whole** (beta SEC-012, MIB-009). An
  OID assignment not written `::= { parent n }` (`::= goodMib 1 }`) used to define nothing, in silence, or take the next
  object's OID; a brace never closed swallowed the object after it. Each is now a diagnostic at its line, naming the
  object and quoting one line of the clause, and the objects after it still parse. `fathom mib import`, `Import-SnmpMib`
  and the run-time compiler refuse such a file at its line (`MibCompileException`), as a compiler refuses a syntax error.
  `SmiDiagnostic.Line` carries the line, and the build's FA2001 points at it.
- **A cache of compiled MIBs costs every command less** (beta MIB-001). The CLI folded each cached module into the
  corpus on its own, re-folding the whole corpus each time; it now composes every entry at once and folds once. With 38
  modules cached, `fathom resolve sysName` went from 5.5 s to 3.3 s. Loading the compiled modules is still about 70 ms
  each.
- **A missing anchor is said once** (beta MIB-009). A module whose root is in a MIB that is not there said one warning
  per descendant (201 for HP-SN-AGENT-MIB); it now says the anchor once, with how many definitions beneath it were left
  out (event 2001 counts them).
- **Modules of macros only compile to nothing** (beta MIB-012). SNMPv2-CONF, RFC-1212 and RFC-1215 failed `fathom mib
  import` with "holds no MIB module", so a standard MIB folder exited `1`; they are a note now, as a module of textual
  conventions only is. `SmiParsedModule.Macros` lists what a module defines.
- **The CLI says what a MIB import found** (beta MIB-008). `fathom mib import` writes each warning of a file that compiled
  (a string closed where the author forgot to, a module it imports that no file defines) on stderr at the file and line,
  `--quiet` keeping them back; `Import-SnmpMib` writes them as warnings. `--mibs` on any command counts its import's
  errors and warnings, and `--verbose` says each. `IMibAssemblyCompiler.Compile` and `MibAssemblyCompiler.Build` take a
  `diagnostics` collection for them.
- **An idle connection can no longer take down a TLS or TCP agent** (beta SEC-001). A connection now has ten seconds to
  finish its handshake and send its first message, or it is closed (event 1618); at most 1,024 connections are served at
  once, and past that the kernel's backlog waits; and an accept the operating system refuses (out of descriptors) is
  logged (event 1622) and retried, where it ended the listener. Twenty thousand idle connections used to exhaust the
  process's descriptors and abort it. `TlsSnmpListener` and `TcpSnmpListener` take a `timeProvider` for the deadline.
- **A trap receiver's buffer is bounded by default** (beta SEC-002). A receiver given no policy, or a `Receivers:` entry
  with no `Buffer`, is `FathomStreamPolicy.Wait(1024)`: lossless in the process, and the kernel drops when it is full.
  It was `Unbounded`, so forged traps grew memory without limit. `Unbounded` is still there to ask for.
  `ISnmpNotificationReceiver.Policy` says which policy a receiver runs.
- **An unauthenticated v3 GETBULK is held to one MTU** (beta SEC-003). A noAuthNoPriv request's `msgMaxSize` is the
  requester's word alone, so its answer is capped at 1,472 octets as a community's is; 109 octets in had come back as
  65,448 at a forged source.

- **A configuration that does not parse says why and where.** The CLI, the module and `FathomConfigFile.Read`
  printed only "Failed to load configuration from file"; they now say the parser's reason with its line and column
  (an unclosed `{` or `[`, a tab used to indent, a key said twice), and a followed file saved broken says the same
  rather than that it is "now empty".

- **YAML aliases cannot expand without bound.** A file whose anchors repeat one another ("billion laughs": 519 bytes
  that read as a hundred million keys) is refused in milliseconds, naming why; anchors that share a list are read as
  before.

- **A stray key is refused by its path, every one at once.** `Fathom:Environments:lab:Scopes:nyc:Variables:0:Objcets:
  'Objcets' is not a word of a variable; did you mean 'Objects'?`, and a word that belongs to another level says where
  it is said (`'Watches' is said at Fathom:Watches, not here`), where the binder named only a .NET type.

- **The JSON schema's references all resolve.** `Tags`, `Settings`, `Communities` and the logging levels referred to
  definitions the schema did not hold, so every validator stopped at the first file with tags; they are now inline.

- **A rule or predicate comparing types that do not compare is refused at its key.** `Value == "down"` in a watch's
  rule said only the expression library's words; it is now refused as `Fathom:Watches:ports:Rules:0:When`, and a USM
  user nobody declares names the level that said it and the target by its name.

- **A scriptblock predicate compares text as the shell does.** `{ $_.Target -eq 'CORE-2' }`, `-ieq`, `-like 'IFOPER*'`
  and `-in` ignore case, as `Where-Object` does, and `-ceq`, `-cne`, `-clike` and `-cin` tell case apart; before, every
  form was case-sensitive and a watch written in capitals never fired. Text is stored as
  `string.Equals(Target, "CORE-2", StringComparison.OrdinalIgnoreCase)`, which a query still prunes by.

- **`Compare-SnmpValue` compares several devices device by device.** A side holding more than one target was folded
  into one instant, so one device's value stood for another's and false drift was reported; each target is now
  compared with itself, and the rows carry a `Target` column.

- **An unterminated DESCRIPTION no longer takes the next object's OID.** A quoted string still open when an OID
  assignment is followed by the next definition is closed there and said as a warning naming the line it opened on;
  before, the name silently resolved to the next object's OID and the next object was lost.

- **`MODULE::name` says the module's own node when it reuses a standard descriptor.** PowerNet-MIB's
  `experimental ::= { products 4 }` resolved to SNMPv2-SMI's `experimental`; `PowerNet-MIB::experimental` is now
  1.3.6.1.4.1.318.1.4, as net-snmp has it, and the bare name still means the standard node.

- **A walk cut short says so.** A reply that carries no variable bindings (from a v1, v2c or v3 agent) no longer ends a
  walk as if the subtree were done, or asks again for ever: the rows already read are yielded and the walk throws
  `SnmpProtocolException`, naming the agent and the last object reached.

- **A MIB-named target's breaker is counted.** A target whose objects are named through a MIB is counted as broken in
  the status while its breaker is open, as one named by OID always was.

- **What is in force says the cadence that runs.** `InForce`, `Get-FathomAssignment` and the effective settings report the
  interval a policy enforces, and name it (`IntervalBy`, "policy fast; the variable says every 00:00:15"), where they
  reported the variable's own; a target a policy's user made v3 says so in its Version and Community origins.

- **One name at two places is said, and a lookup by it refuses.** A target name declared at more than one place in an
  environment is event 1039 (a warning naming the paths), and `Targets["rtr-1"]`, `TryGetValue` and
  `GetEffectiveSettings("rtr-1")` refuse rather than answer with whichever came first; ask by path (`corp/nyc/rtr-1`).

- **A module read across a scope leaves out a target that could not be read, and asks it once.** A scope's
  `SnapshotAsync<TSnapshot>` bound a dark target from nothing: it was in the answer as an empty module, which reads like
  a device with nothing to say. And each table was walked across the whole scope, so the scope waited on the dark target
  again for every table: six times for `IfMib.Snapshot`. Now a target that fails is left out, as a typed read of every
  target leaves it out (PHILOSOPHY-APPLIED §5.9ai), and each table is walked only across the targets that answered
  every read before it.
- **`fathom serve --verbose` logs each request it answers, and each it declines.** Its help promised each request and
  each answer, but the agent was served with no logger, so `--verbose` said nothing. An agent now traces at Debug what
  it answered (event 1604: the operation, the asker, the request id, the error-status) and what it declined (1605),
  which is how a wrong community looks from the agent's end, so a manager's timeout has a trace at both ends. The
  community is never in either. Without `--verbose` a served agent's warnings still show. And a receive that fails on
  an agent's socket is said (1613), as a client's is (1304): it was swallowed, so an agent gone deaf left no trace.
- **`fathom mib remove` on Windows waits out a moment's hold instead of failing.** An antivirus scan of an assembly
  just compiled, the indexer, or another Fathom reading the entry holds the file, and Windows refuses its deletion
  until they let go. Removing then failed, and could say the account "may not write" the cache. Removal
  (`MibAssemblyStore.Remove`, which the compiler's replace step uses too) now waits such a hold out for about three
  seconds (3.1 s: five tries from 100 ms, doubling) through a Polly retry, and a hold that outlasts it is reported as
  held, not as a permission problem. Found
  by the Windows pass, where `mib remove --yes` failed once under a full run's load.
- **A served variable set names the key it got wrong.** An agent's `Serves` file is one an administrator edits. A
  misspelled key (`"Vaule"`) was dropped, so the agent served the object empty -- an INTEGER as 0, a reading nobody
  made -- and a key written twice kept whichever came last. `SnmpVariableSet.FromJson` now reads strictly (System.Text.Json's `UnmappedMemberHandling` and
  `AllowDuplicateProperties`) and refuses either with a `FormatException` naming the key and where it is; an agent
  that cannot serve its file names itself and the file as well.
- **`$scope | Get-SnmpValue -Timeout 1s` uses the 1 s.** A word given beside the context's devices (`-Community`,
  `-Timeout`, `-Retries`, `-Version`, `-User`) is the call's override of the configuration. It applied to
  `-Target core-1` and was dropped for the same device piped as a scope's node, which took the configuration's words
  alone. Found timing a dark device in the lab, where the 1 s override took the configuration's 2 s. The same was true
  of a neighbour the context knows.
- **A followed file that is deleted keeps its targets even when an environment variable says a key over it.** The guard
  asked whether the whole configuration had gone empty. A `Fathom__…` environment variable, which a followed file's
  configuration reads over the file, kept it from being empty. A deleted or emptied file was then taken as a
  configuration with no targets, and every target was dropped. Now the guard asks whether the file layers went empty.
  Found because a test that sets such a variable could, running in parallel, empty another test's context.
- **On Windows, a read no longer times out because another socket took its replies.** The exchange read on one dual-mode IPv6 socket, whose port Windows reserves only among IPv6 sockets. An IPv4 socket bound later, by another agent or another process, could be given the same port number, and every reply to `127.0.0.1:port` then went to it. Reads timed out now and then on a busy machine, in whichever test or poll was reading. The exchange now has one socket per address family: IPv4 targets go from IPv4 sockets, whose ports the IPv4 allocator reserves, exclusively on Windows. IPv6 sockets open at the first IPv6 target. This was the cause of the loopback stalls on Windows CI.
- **The Windows bundle's `-Uninstall` no longer reports success while leaving the module behind.** A PowerShell that had imported Fathom.Snmp held its assemblies loaded, and the uninstall swallowed each failed delete. It printed "removed", deleted its manifest, and left a half-module on the module path that no second run could find. It now names the files it could not remove and keeps its manifest. Run again from a session that hasn't loaded them, it finishes the job.
- **The command line's Ctrl-C handler returns at once.** It cancelled the command's token on the runtime's signal thread, which ran every cancellation callback there. It now cancels asynchronously, so no callback can hold that thread.
- **The bundle's install registers the SDK packages in the user's NuGet configuration, wherever it is run from.** `install.sh` and `install.ps1` ran `dotnet nuget add source` in the current folder. Run inside a project or repository that has a `nuget.config`, the source went into that project's file, and the uninstall later removed it from there. They now run it from the filesystem root, so NuGet writes the user's own configuration.
- **A compiled MIB assembly loads nothing from beside it.** Its load context resolved any DLL of a requested name from the cache entry's folder, through a dependency resolver with no `.deps.json` to read. The cache hashes and signs the module assembly alone, so such a file was unchecked. A module references only the host's Fathom assemblies and the framework, which still resolve; any other name is refused.
- **A burst of changes is one discovery refresh, not one each.** A Wi-Fi reconnect raises several address changes, and an editor saves several times. Each change started its own re-resolution of every name, overlapping the last. Now one refresh runs, and at most one more follows to answer everything asked meanwhile.
- **Host names resolve on a Windows machine whose DNS server is on one adapter among several.** The framework's DNS resolver found no servers there and refused to start ("At least one DNS server is required"). On Windows, when it ends up with none, it is now given the servers that every adapter that is up reports.
- **A MIB with a negative enumeration compiles under any culture.**
  - `Import-SnmpMib` and the source generator wrote numbers in the current culture. Under a culture whose minus sign is U+2212 (sv-SE and nb-NO with ICU), an enumeration's `-1` came out as `−1` in the generated C#, and the module did not compile.
  - The generator now writes every interpolation in the invariant culture.
  - The libraries no longer set `InvariantGlobalization`. It only turned off the culture analyzers (CA1305/1307/1310/1311) for code that runs in a shell under the user's culture. The CLI, an app, and the test projects keep it.
  - The analyzers then found the rest: OID arc formatting, number parses in the SMI parser and name resolution, and ordinal string searches.
- **An encode leaves no community or plaintext PDU in the shared buffer pool.**
  - The v1/v2c and v3 encoders return their pooled 64 KB scratch with the bytes they wrote zeroed. That is the tail of the buffer, since they write tail-first, so the cost is not 64 KB per message.
  - Those bytes held the community in the clear, and a v3 message's scoped PDU before encryption. `ArrayPool<byte>.Shared` belongs to the whole process, so the next renter could read them.
  - The receive loops clear their buffer when they end, and a community longer than 256 bytes is cleared too.
  - The GET path encodes into the pooled writer, which clears on return, instead of a new array per request.
- **The suite and the format gate pass on Windows.**
  - The tests of a send the host refuses address `0.0.0.0:0`, the one destination Linux, macOS and Windows all refuse. Windows sends a broadcast from a dual-mode socket.
  - `.editorconfig` says `end_of_line = lf`, as `.gitattributes` checks out. `dotnet format` had wanted CRLF on Windows.
  - Each project's test-count floor is the lowest any CI platform runs: Windows skips five CLI tests.
  - The all-users signing-key test skips on Windows unless the account is elevated, since that key is administrators-only by design.
- **A lifted policy hold lets go of its timer, and says when it cannot re-route.** Each denial kept a timer and a
  stop registration for the data plane's whole life, and a re-route that failed when the hold lifted was dropped
  without a word. The timer and its registration now go when the hold lifts, and a failed re-route is logged
  (event 1035).
- **One failed identify pass no longer ends the cadence.** A pass that failed as a whole stopped identification for
  good, and the failure surfaced only when the host stopped. It is now logged (event 1036), and the next pass runs
  on the cadence.
- **Display hints:**
  - The `*` repeat indicator (RFC 2579 §3.1) takes its count from the value's next octet, with the terminator after
    the last repetition. It used to render the count octet as data.
  - A negative INTEGER under an `x`, `o` or `b` hint shows its sign: `-1`, not `FFFFFFFFFFFFFFFF`.
  - A Gauge32 or Counter32 convention takes its integer hint (a temperature in hundredths as `d-2` reads `21.50`).
- **Naming an instance no longer scans the corpus.** `SnmpMib.Find(oid)`, behind every rendered sample, walked back
  from the OID's place in the sorted corpus across every sibling subtree to its definition: milliseconds per sample
  in a large corpus. It now binary-searches each prefix, longest first, through the span `BinarySearch` with a
  ref-struct comparable, without allocating.
- **The tutorial reads a table in one verb.** Step 3 walked, collected and shaped `ifTable` by hand. `TableAsync`
  does all three, on a channel as on a node.
- **Two names for one OID both resolve.** A module that named an arc another module had already named (a vendor's
  `acmeSystem ::= { mib-2 1 }`) folded in under the newcomer's name, and `system` stopped resolving. The first name
  stays the node's, and the second is in `MibNode.Aliases` and resolves too.
- **Tab completes what the session holds.** `-Environment`, `-Scope` (a path such as `acme/hq`, or beneath the
  `-Environment` already typed), `-User` and a sink's `-Kind` complete from the context. MIB name completion filters
  before it sorts, so a Tab no longer sorts the whole corpus.
- **An ARP entry names the device it came from, and prints as a table.** `'core-1', 'core-2' | Get-SnmpArpEntry`
  was one list of entries that did not say which device heard each. Each entry carries `Target`, and a table view
  shows Target, Address, PhysicalAddress, Interface and State. The drive's `arp` folder lists the same.
- **The module says what it runs on and where it comes from.** The manifest declares `CompatiblePSEditions = Core`,
  the `PSEdition_Core` and platform tags, `ProjectUri` and `ReleaseNotes`. Every cmdlet's help carries its online
  page, so `Get-Help Get-SnmpValue -Online` opens it.
- **Docs:**
  - RFC-CONFORMANCE's v1 mapping table put `inconsistentValue(12)` under `noSuchName`. RFC 3584 §4.4, and the code,
    map it to `badValue`.
  - The codec's summary named a codec and an option that do not exist.
  - An example used `WithUser` for `AddUser`.
  - The scope reads' remarks said a silent target fails the read, where it is left out of the answer.
- **A request's timeout runs on the clock it is given.** The exchange waited for a reply on the real clock, whatever
  `TimeProvider` the container held, so a test of a silent device waited the timeout out in real time.
  `UdpSnmpExchange` takes a clock, and the container passes it its own. The clock rule (CONVENTIONS §0a) is now
  the compiler's: library code that reads the time, delays or times out other than through a `TimeProvider` fails
  the build (RS0030, `BannedSymbols.txt`). Before, a regex over the source saw clock reads but missed delays and
  timeouts.
- **A blank cell in a target CSV is a value not given.** A row from `Import-Csv` binds its columns by name, and an
  empty cell arrives as the empty string:
  - a blank `Community` was sent as an empty community, and the agent stayed silent;
  - a blank `Timeout` refused to bind;
  - a blank `Retries` became 0.
  Each now reads as the parameter's default (`public`, 5 seconds, 2), and a blank `Version` or `User` as not given.
- **`Get-ChildItem ./mibs | Import-SnmpMib` realises the session once, not once per file.** Each piped file rebuilt
  and restarted the whole context. The imports are now collected and realised after the last. `-Path` expands
  wildcards (`./mibs/*.mib`), and `-LiteralPath` takes a path as written (what a piped file binds to).
- **A MIB cache entry is written whole and moved into place.** A reader (another process loading the cache, or
  `fathom mib verify`) could land between the manifest and its signature, and report the entry refused. An entry
  is now written beside itself and moved in at once, and an entry still being written is not listed.
- **A script can tell a timeout from a refusal.** Every failure a cmdlet wrote was `SnmpFailed`. The error ID now
  says which kind it was: `SnmpNoAnswer`, `SnmpAuthenticationFailed`, `SnmpErrorStatus`, `SnmpNoSuchObject`,
  `SnmpProtocolError`, `SnmpRefused`, `SnmpUnknownObject`, `SnmpOverloaded`, `SnmpMessageTooLarge` or `SnmpBusy`. A
  refusal by this process's own policy, and a name no MIB defines, have categories (PermissionDenied,
  InvalidArgument) instead of NotSpecified. **BREAKING** for a script that matched `SnmpFailed`.
- **A MIB's layout no longer changes what it means.**
  - `SEQUENCE  OF` and `OCTET  STRING` with two spaces now read as the types they are; before, a table read as a
    scalar.
  - A row type not named `*Entry` is recognised by the `SEQUENCE` its module declares.
  - A DESCRIPTION containing the word EXPORTS no longer blanks the text after it.
- **A target written without a port is the SNMP port.** `IPEndPoint.Parse("10.0.0.5")` and a `DnsEndPoint` without
  a port carried port 0, where a datagram goes nowhere.
- **Metrics:**
  - The poll-duration histogram has buckets for polls, from a millisecond to thirty seconds; the default
    boundaries put every poll in the first bucket or two.
  - The meter and the activity source carry the release's version.
  - `SnmpTable.TryGetRow` tells the compiler its row is not null when it returns true.
- **A module conflict stops the import at once, saying which.** A session holds one version of each assembly. When
  another module (one of the Az modules, say) had already loaded an older copy of a `Microsoft.Extensions` assembly
  Fathom ships, the first cmdlet that touched it threw a `FileLoadException` that named neither the module nor the
  fix. The import now compares what the session holds with the highest version the module's own assemblies
  reference, read from their metadata. On a conflict it refuses, naming each assembly, both versions, where the
  older one was loaded from, and the fix. Loading the dependencies in a context of their own, which would remove
  the conflict, changes how the module is laid out and installed, and is still to do.
- **A column typed by its module's own convention is that convention's type at build time too.** The source
  generator read `SYNTAX AcmeHealth` as text, so a `[MibTable]` row made the column a `string`, and a
  `[MibModule]` class lost its type and labels. The runtime compiler made it the enum. Both generators now
  reduce a SYNTAX through the conventions its file defines, so the three agree.
- **A reload and a policy change no longer race on the same polls.** A changed configuration (`Reconcile`) and a
  sample that put a policy in force (`RerouteAsync`) both replace each observation's polls, and nothing kept them
  apart. They now take one route change at a time. The reroute waits asynchronously, and the reconcile no longer
  holds a thread-affine lock while it waits. A configured host's sinks are started and stopped under a gate, so a
  reload that lands while the host stops can't corrupt which sinks are running. The poll hands each sample to its
  readers without copying the reader list under every lock.
- **A descriptor is its own module's.** Importing two vendors' MIBs that each define `products` anchored the second
  vendor's objects under the first vendor's arc. Every descriptor resolved in one first-wins namespace, while RFC
  2578 makes a descriptor unique only within its module. A definition now anchors on its own module's descriptor
  first, then on another module's, then on the shipped corpus. Each module's node stays its own.
- **An SMIv1 module reads as RFC 3584 translates it.** Older vendor MIBs lost three things:
  - A plain type assignment such as `OldState ::= INTEGER { on(1), off(2) }` (or RFC1213-MIB's own
    `DisplayString ::= OCTET STRING`) was not a type, so the objects that named it had none. It is now a convention
    without a hint.
  - `ACCESS write-only` read as not-accessible. It is now read-write.
  - A `TRAP-TYPE` was dropped without a word, so the trap a v1 agent sends was never named. It is now the
    notification `enterprise.0.n`, and a generic trap (`ENTERPRISE snmp`) is `snmpTraps.(n+1)`.
- **The PowerShell drive's rows are the rows `Get-SnmpTable` writes, and the drive reads a device once per
  command.**
  - A row from `Fathom:\...\ifTable` was the raw `SnmpRow`, a dictionary. `Where-Object ifOperStatus -eq down`
    matched nothing, and `Format-Table` listed its cells.
  - It is now the module's compiled record when there is one, else a property per column, as `Get-SnmpTable`'s
    rows are.
  - PowerShell resolves a path several times for one command (`Get-Item` asks whether it exists, whether it is a
    folder, then for it), and each resolution walked the table again. A drive read is now kept for two seconds, and
    `Set-SnmpValue` forgets it.
- **Security: a MIB cache's key is trusted only when another user could not have written it.** Every compiled MIB
  in a scope verifies under the `signing.pub` beside it, so whoever could write that file decided what loaded. On
  Windows any user may create files in ProgramData, where the machine's cache lives, so a user could plant a key
  and a signed DLL for every other user of the machine, administrators included, to load.
  - The key must now be owned by the user, Administrators, SYSTEM or TrustedInstaller, and writable by no broad
    group. Elsewhere it must not be writable by every user.
  - A key that fails this signs nothing. Every entry under it is refused (event 2012), and `fathom mib verify` says
    why.
  - The compiler writes the machine's key readable by users and writable by administrators alone.
  - `MibAssemblyStore.Distrusted(scope)` answers why a scope's key is refused.
- **`using Fathom;` no longer gives every dictionary an `Add(name)`.** The section verbs `Add(name)` and
  `Add(name, configure)` extended any `IDictionary<string, T>` whose `T` had a parameterless constructor, so a
  program's own dictionaries gained a verb that adds a new `T`. They now take only Fathom's named rows: the eight
  option types implement `IFathomNamedOptions`.
- **A textual convention laid out across lines got the wrong type.** A convention's SYNTAX was read as the rest of
  its line plus the lines indented under it. `SYNTAX` alone on its line, a blank line among the labels, or a
  closing brace in the first column lost the labels or took in the next definition's words. The SYNTAX is now
  read as one type expression with balanced braces and parentheses, wherever the module breaks it.
- **A vendor MIB's objects typed by a standard convention had no type.** A module that imports `TruthValue`,
  `MacAddress`, `RowStatus` or `DisplayString` from SNMPv2-TC names conventions that the shipped corpus holds
  only through the objects it types. Its objects reduced to no syntax at all, with no labels and no hint, so
  `fathom set` and `Set-SnmpValue` sent `true` as four ASCII octets and the agent answered wrongType. A convention
  an import names but does not define is now read from the corpus objects that use it.
- **An SNMPv3 credential failure says what to change.** `usmStatsWrongDigests Report … the engine refused user`
  now reads "the authentication passphrase or protocol for 'ops' is not the agent's". An unknown user, a wrong
  privacy passphrase and an unsupported security level are each named the same way.
- **The second reader of a trap receiver got a stream that had already ended.** The guide reads traps with
  `await using var traps = Receivers.Create("traps")`. Disposing it closed the receiver the factory had cached,
  and the next `Create` handed back that closed receiver. A receiver its reader closed is now opened again by the
  next `Create`.
- **A configuration that failed validation, then a changed MIB file, ended the process.** The corpus rebuilds on a
  timer when a followed MIB file changes, and it read the configuration outside the guard that keeps a failed
  import from escaping. Validation that refuses the configuration throws from that read, and an exception on a
  timer's thread ends the process. The read is now inside the guard: the refusal is logged (event 1014) and the
  corpus that imported stays in place.
- **A TimeTicks value shows the hundredths it carries.** `sysUpTime` read `00:05:11.0300000`: a `TimeSpan`'s seven
  decimals, five of them digits no agent sent. It now reads `00:05:11.03` (a day and more as `3.04:05:06.07`) in
  the command line, the module, `ToString()` and string interpolation alike, and `TimeTicks.Parse` reads it back.
- **A sink whose own deadline passed ended without a word.** Every cancellation inside a configured sink, or a
  reader of the data plane, was taken for a stop. An HTTP sink whose `HttpClient` timed out throws
  `TaskCanceledException`, so it ended silently. Only a stop that Fathom asked for is a stop now; anything else is
  the sink failing, logged with its name (event 1024).
- **The documentation reached a target in a way that throws.** Six pages wrote `environment["core-1"]`, but an
  environment's indexer is by site and throws `KeyNotFoundException` naming the fix. They now write
  `environment.Targets["core-1"]`. Every example also disposes a `FathomHost` with `await using`, never
  `using`, which blocked a thread on its asynchronous shutdown.
- **BITS read backwards, showed as raw bytes and could not be written.** RFC 3417 §8(3) puts bit 0 in the high-order
  bit of the first octet; `As<BitArray>()` numbered from the low-order bit, so LLDP's bridge(2) and router(4) read as
  bits 3 and 5. A BITS object now:
  - reads in the RFC's order;
  - shows by the names of its set bits (`bridge, router`), and `Parse` takes them back by name or number;
  - is a `[Flags]` enum in generated types (`LldpMib.LldpSystemCapabilitiesMap`, so
    `caps.HasFlag(LldpSystemCapabilitiesMap.Router)`). A generated BITS column used to be a `string` holding the raw
    octets as characters. **BREAKING** for code that read those columns as strings.
  `SnmpValue.From` and a typed write send a `BitArray`, a `[Flags]` enum, a `PhysicalAddress` and a `DateTimeOffset`
  as the octets they are read from. Before, each went out as the text of its `ToString()`.
- **A MIB with a MAC address column compiled to an assembly the cache refused.** A `MacAddress` column binds to
  `System.Net.NetworkInformation.PhysicalAddress`, and the audit that reads every compiled MIB before it is signed
  admitted no type from that assembly, so `Import-SnmpMib` and `fathom mib import` refused any module with one (most
  vendor interface and bridge MIBs) as reaching "beyond what a MIB's types need". The audit now admits that one type;
  the rest of the assembly (`Ping`, `NetworkInterface`) reaches the host and is still refused.
- **A MIB saved with a byte order mark was compiled again on every load.** The compiler hashed a source's decoded
  text, which drops the mark, while the cache checks the file's bytes, so such a module never matched its own
  manifest. Both now hash the bytes on disk.
- **A host whose DNS resolver could not start could not read even an address.** The framework's DNS resolver, which
  discovery uses for the names a configuration lists, throws "At least one DNS server is required" from its
  constructor on a host where it finds no server -- a Windows 11 host that lists one did -- and discovery built it
  whenever a host composed or opened a channel, so the shipped `fathom get 127.0.0.1:1161 sysName.0` failed there.
  Discovery now builds it when a configured name first needs resolving: an address never does, and a name that cannot
  be resolved fails as that resolution, logged, its scope empty and the host running.
- **The notices say what ships.** `THIRD-PARTY-NOTICES.md` named only the MIB text in the corpus, while the command
  line, the module and the .NET tool carry some sixty libraries under MIT, Apache-2.0 and BSD-3-Clause, and the command
  line the .NET runtime too. It now lists every one with its version, licence, copyright and source, gives each
  licence's text, and reproduces word for word the notices the components carry (the runtime's among them), and the
  .NET tool package carries it as every archive and installer does. `ThirdPartyNoticesTests` renders it from the build's
  own `*.deps.json` and each package's `.nuspec` (`FATHOM_WRITE_NOTICES=1`), so a new or updated dependency fails the
  gate until it has its entry; `tools/release.ps1` checks the runtime each folder carries against it.
- **Every installer's licence says what it installs.** The rpm `License`, the Arch `license` (the packages and the AUR's
  PKGBUILD), the Homebrew formula, the Scoop and winget manifests and the container image's label said `MPL-2.0`; each is
  now the SPDX expression of what it installs, such as `MPL-2.0 AND Apache-2.0 AND BSD-3-Clause AND MIT AND MIT-CMU` for
  the command line, and the same test holds each one to it. The NuGet packages declared no licence at all; each now has
  its SPDX expression too -- `MPL-2.0`, with the MIB text's licences for `Fathom.Snmp.Core` and `Fathom.Snmp.Mib.Runtime`
  and its libraries' for the .NET tool. The deb's copyright file is machine-readable (DEP-5), one paragraph per licence,
  rendered with the notices, and the Arch packages (and the AUR's PKGBUILD) carry each licence's own text beside them. The module's build folder no longer holds a
  `System.Management.Automation.dll` the published module never had (`PowerShellStandard.Library` is reference-only).
- **A configuration read from a file releases its watchers.** .NET disposes a file source's provider but not the file
  provider it reads through, so every file read with reload kept a watcher -- on Linux an inotify instance, of which a
  user has 128 -- for the life of the process: a PowerShell session that set its context from files over and over
  stopped with "the configured user limit (128) on the number of inotify instances has been reached". A file and its
  environment's overlay now share one file provider, the configuration disposes the file providers with itself, and
  the module ends the configuration a context was read from when the context is replaced.
- **Identifying, exploring and finding links read the tree at once.** Each looped over the targets itself, with every
  read in its own `catch`, because a read across a scope used to end on its first failure. `LinksAsync`, and
  `ExploreAsync`'s chassis and neighbour reads, went one device after another, so every dark device cost a timeout of its
  own. Now each is the scope's own read (PHILOSOPHY-APPLIED §5.9ai): one GET or walk across the devices at once, its
  answers grouped by the environment and target the tree stamps on them, and any second read only of the devices that
  answered the first. A dark device is logged or left out as before, and the dark devices' timeouts now run side by side,
  not one after another. `fathom walk --page-size` over a scope walks a scope of the channels it mints, so it names a
  dark target on stderr and prints the rest, as `walk` does, where before it stopped at the first.
- The diagnostics page's event tables were a hand copy and had drifted: they lacked 1030, 1031, 2010–2017 and
  `Fathom.Snmp.Analysis`'s 1400, while `docs/EVENT-IDS.md` covered only `Fathom.Snmp.Core` and `Fathom.Snmp.Wire`. Both are rendered
  now from the `[LoggerMessage]` attributes of every assembly that declares one, and a test fails on either copy that
  drifts. Every warning and error is filed on one of the page's lists of failures (logged and thrown, logged and not
  thrown, quietly degraded), and a test fails on one left off.
- A reader of the data plane that fell behind lost samples without a trace. Each live reader holds 1,024 samples and
  a full buffer gives its oldest up to the newest, so a slow reader never makes a poll wait; but the buffer was made
  without the channel's item-dropped callback, the one place a discard is seen, so nothing counted what a slow sink --
  the history, the rules -- had lost, against the rule that every buffer's drop is counted (PHILOSOPHY-APPLIED §5.3).
  Every drop is counted now: `FathomMonitor.DroppedCount` and `FathomDataPlane.DroppedCount`, the observable counter
  `fathom.plane.dropped` on the hosted plane, and the reader says so on its own side -- event 1032 when it falls
  behind, 1033 with how many it lost once it has caught up, never a line per sample. A plane takes the logger for
  them (`new FathomDataPlane(monitor, logger)`, `FathomDataPlane.Watching(root, watches, logger)`); the hosted plane is
  given the `Fathom.Polls` category. Found by the server design's review (`design/SERVER-DESIGN.md` §5).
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
- **A variable set enumerates in tree order** and a row in the agent's column order; both came back in hash order.
  `SnmpVariableSet.Subtree` is a binary-searched range.
- **A duplicate scope name is refused** by `FathomScopeCollection` instead of hidden behind the first.
- **The default notification `sysUpTime` never runs backwards**: it is anchored to the process start once and counted
  on the monotonic clock.
- The exchange's receive loop reuses one `SocketAddress` and allocates nothing for a datagram it drops.
- **A configured watch of a table, column or bare scalar polled exception values.** `Objects: [ifTable]`, as the
  configuration reference shows it, asked the agent for the table's own OID every interval and got `noSuchObject`;
  `sysUpTime` without `.0` got `noSuchInstance`. Both now poll what they name.
- **A target built over a twin answered a bare name `noSuchObject`**, because only a channel minted with the MIB
  asked for what a name means. A target or branch that knows its MIB now reads names by it over any source.
- **On macOS and Windows a read could time out because its reply went to another socket.** Both give an IPv6 socket an
  ephemeral port without checking IPv4 sockets, so the exchange's dual-mode socket could share a port with an IPv4
  socket bound to an address (an agent or twin served on a free port, in this process or another), and replies sent to
  that address went to the other socket. There the exchange now lets the IPv4 allocator choose its port and binds it by
  name; Linux already checked both families.
- The PowerShell tests could open a session with no providers, so no `/` drive: PowerShell caches an assembly's
  cmdlets before its providers, and a session built between the two got the cmdlets alone. The tests build the
  process's first session alone, as `pwsh` does.

- **The module:**
  - A read's `Value` compares, sorts and sums. `Where-Object Value -eq 'core-1'` matched nothing, `-gt 1000` failed as
    "not IComparable", `Measure-Object Value -Sum` as "not numeric" and `$s.Value * 8` for want of an operator, because
    the shell was handed the wire value; see the breaking change below.
  - One unusable item in a piped list is that item's error, and the rest are read. A host name that no longer
    resolves, or a row with no device column, ended the run before anything was read. `Test-SnmpTarget` answers for
    such an item (`Answers` false, the reason in `Error`) and writes no error, so
    `Import-Csv hosts.csv | Test-SnmpTarget | Where-Object -Not Answers` finds the decommissioned.
  - Any object names its device by a property, as a row does: a directory's computer object (`DNSHostName`), or a
    record of a class a script declares, was refused as "not a target".
  - `-Every 1d` is a day. The shell reads an unquoted `1d` as the decimal literal 1 before a cmdlet sees it, and a
    bare number is seconds, so it bound as one second; the interval is now read from the text that was typed. A
    literal whose suffix is no unit of time (`2l`) is refused.
  - A `SecureString` under `AuthPassword` reached the configuration as the text `System.Security.SecureString`, so
    the user it declared could never authenticate.
  - Ctrl+C reaches `Get-SnmpIdentity`, `Get-SnmpLink`, `Find-SnmpDevice` and `Import-SnmpMib`: they run on the
    engine's own stop token, as the reads do, where they waited out every timeout of a fleet first.
  - `Export-SnmpRecording` given a second device refuses it, where it replaced the first device's recording at the
    same `-Path` without a word.
- **The release's PowerShell Gallery step publishes the folder the release zips** (`Fathom.Snmp`); it named a folder
  the archive does not hold, so the first publish would have failed.
- **Two tests waited on a sleep.** The clock probe and the poll-offset test assumed a continuation had run after
  twenty milliseconds, which a loaded runner disproved one night in five; each now waits on what it needs.

- **A value written the way the screen shows it is that value.** `SnmpMib.Parse`, which `fathom set` and
  `Set-SnmpValue` use, ignored DISPLAY-HINT, so a MAC written as `00:1A:2B:3C:4D:5E` was sent as seventeen ASCII
  octets and a DateAndTime as its characters. An OCTET STRING whose convention renders it takes the text in that
  form (`DisplayHint.ParseOctets`, the inverse of `FormatOctets`), and text not in it is refused naming the hint.
- **`Set-SnmpValue -Type`** writes an object no loaded MIB defines (`-Type Integer`, as snmpset's `i`); such a write
  without it is refused before anything is sent, where it went out as an OCTET STRING by guess and came back
  `wrongType`.
- **One cell an agent got wrong failed the whole typed table.** A Gauge32 answered where `ifInOctets` is a Counter32,
  or a date written as HOST-RESOURCES-MIB writes "unknown" (year zero, RFC 2790), threw out of the bind and every row
  the walk had read was lost. The cell keeps its type's default, as a column the agent did not report does.
  `DateAndTime.TryParse` says whether octets are a date (RFC 2579's ranges, a leap second read as the second before),
  and `DateAndTime.Parse` refuses what is not one by name.
- **Every target's node held the community and every user's passphrase in clear for its life.** The key that decides
  whether a node is kept across a reload was the configuration's text — the row, its reach words, and the whole
  Security, Policies and Watches sections — so twenty thousand targets also held twenty thousand copies of the
  sections. A node keeps the SHA-256 of those words instead, and the sections' part is computed once a composition.
- **A table index an agent got wrong could exhaust the manager's memory.** A length arc of 2147483647 overflowed the
  bound it was checked against and asked for a two-gigabyte array; an arc above 255 was truncated into a different
  octet; an IpAddress index of fewer than four arcs was read as an INTEGER. Such an entry, and the ones after it, is
  null (RFC 2578 §7.7), and the read goes on.
- **A channel profile that named a user went out as v2c with the community `public`.** `Channels: uplink: { User: ops }`
  never read its user. It speaks SNMPv3 as that user now, and a user the Security section does not declare is
  refused naming the ones it does. A hand-built `SnmpTarget` with a `User` and no `Version` is SNMPv3 likewise, as a
  configuration row with a user always was.
- **The command line:**
  - **Ctrl-C escaped as an unhandled exception** (a stack trace, exit 134) from every command but `watch` and
    `serve`, and a prompt ignored it until Enter. The process owns its signals: the first Ctrl-C or SIGTERM stops the
    command where it is and exits 130 or 143 with nothing said, a second ends it at once, and a prompt ends at once.
  - **Failures an operator causes crashed with a stack:** `serve` on a port that is taken or privileged, `config show
    --target` naming a target the file does not, `mib remove --scope all-users` without elevation, `snapshot --out`
    to a folder that is not there or not writable (which now fails before the walk, keeping any recording it would
    have replaced). Each is one `fathom:` line saying what to do, and anything nobody designed for is reported as an
    internal error with its own code.
  - **A closed pipe never ended a walk:** `fathom walk host 1.3.6.1 | head -1` walked the whole device, because the
    console stream swallowed the broken pipe. Standard output reports it, the walk stops asking the target, and the
    command exits 0 with nothing said, as `head` expects.
  - Standard output is UTF-8 without a byte order mark everywhere; stderr's colour follows stderr, not stdout.
  - `table` over a scope names each target that did not answer, as `get` does.
  - A word given beside a configuration's target (`--community`, `--timeout`, `--retries`, `--snmp-version`, `--user`)
    reaches it over the file's, as the help's precedence says.
  - `probe` and `Test-SnmpTarget` leave reachability blank where no ICMP echo could be sent from here (a container
    without the capability, a host with no ping), rather than reporting the host unreachable.
  - A key `mib build` signs with is created owner-only, rather than created with the umask's mode and narrowed after.

- **The manager, against an agent that is broken or hostile:**
  - **A reply that did not decode left as the decoder's own exception,** outside `SnmpException`, so `fathom get`
    ended with a stack trace, one such device ended a whole PowerShell read and `SnmpProbe` missed it. It is
    `SnmpProtocolException` naming the target, as is a v3 discovery not answered with a Report naming an engine.
  - **A send the host refused (no route to the network or host) left as a raw `SocketException`,** neither retried
    nor counted by the breaker. It is `SnmpUnreachableException` (logged as 1050), asked again like silence.
  - `SnmpUnreachableException` names its target and says why: `Reason` is `NoAnswer`, `CircuitOpen`,
    `DeadlineExceeded` or `SendFailed`, where the endpoint was null for a timeout and code told the cases apart by
    which properties were null.
  - Two requests in flight under one request-id threw `InvalidOperationException` (roughly once in 36 minutes at
    1,000 requests a second with 1,000 in flight). Replies are matched by request-id and source address together,
    as documented, and an id already in flight to the same target is drawn again.
  - A request reflected back to its sender was read as a Response of NULL values; a reply must be a Response.
  - An agent that answers a walk with OIDs that do not increase ends it as `SnmpProtocolException` after the rows
    already read, where it ended as if the table were complete.
  - SNMPv3: a reply that fails authentication is discarded and the request waits for the genuine one, where anyone
    who saw the message-id could fail every poll (logged as 1051); a failed engine discovery is asked again by the
    next caller instead of being handed to it, and one caller's cancellation no longer fails the others waiting on
    it; a Report outside the usmStats counters is raised naming its counter, not as a `genErr` the agent never sent;
    the engine clock is adopted only after the reply's engine ID is checked, and an error-status reply is held to
    the same checks; an inform names its sender's engine as its context (RFC 3413 §3.3).
  - Values at the edge of their syntax: an INTEGER wider than Integer32 is a decode error, and is not encoded; an
    IpAddress that is not four octets is a decode error rather than an `ArgumentException` wherever it was
    rendered; a NULL with content and an OID sub-identifier padded with `0x80` are refused (X.690 §8.19.2); a
    TimeTicks made from a duration past 497 days wraps as TimeTicks do. An OID of one arc is refused where it is
    asked, before anything is sent.
- **The agent:**
  - **One 37-byte GETBULK pinned a worker for seconds.** With non-repeaters 0, max-repetitions 2147483647 and one
    binding past the end of the tree, the repetitions ran max-repetitions times though nothing was left to repeat.
    They stop after the first repetition in which every repeater has ended (RFC 3416 §4.2.3).
  - A GETBULK answer is positional, as RFC 3416 §4.2.3 lays it out: a repeater that has ended keeps
    `endOfMibView` in its slot of every later repetition, where it was dropped and the next repeater's binding
    took its place; and a non-repeater that does not fit ends the response there, rather than leaving a hole the
    repeaters filled.
  - The response budget is the size of the whole message: it was spent on the bindings alone, so an answer left
    larger than the requester's maximum by its envelope (a v3 answer under msgMaxSize 484 was 738 bytes), and under
    the largest msgMaxSize the agent could build a datagram the socket refused, which the manager saw only as
    silence.
  - A SET is size-checked before it is applied, so a `tooBig` answer never leaves the store half-written; and a v1
    error answer carries the request's bindings back (RFC 1157 §4.1.2), `tooBig` included.
  - A held object no MIB describes stays writable, as documented; it was refused as `notWritable` by the access of
    the nearest node above it.
  - A VACM group granted no read view (or nothing at all) is answered `authorizationError` (RFC 3413 §3.2 (5)),
    not `noSuchObject`, which told a manager the agent had no such objects.
  - A v1 trap carrying a Counter64 is refused before it is sent (RFC 3584 §3.2 (6)) rather than sent with a tag v1
    has not got, and a v1 trap's agent-addr is the address it leaves from, not always `0.0.0.0`.
- **SNMPv3 and the trap receiver:**
  - **A listener with no USM engine served a community message labelled version 3 as an authenticated v3
    principal.** A wrong community got silence at v2c and an answer at "v3", and a community equal to a write user's
    name could write. A version-3 datagram is now the engine's or is dropped, and the community codec refuses one.
  - **A configured `EngineId` started at snmpEngineBoots 0 on every start,** so after a restart a captured
    authenticated SET could be replayed once engineTime came back within the 150-second window (RFC 3414 §2.2,
    §3.2). Its starts are counted in `EngineIdFile` when given and in the engine's own state file otherwise; an
    agent that cannot keep the count does not start.
  - **The configuration's users were handed out anew for every datagram,** so the engine re-derived every key (the
    1 MB password expansion, RFC 3414 §2.6) per inbound v3 message under one lock: about 47 ms a probe with three
    users. The users are the same snapshot until the configuration changes.
  - **Senders under one engine identity each counted their own engine time,** so the second's traps arrived
    behind the first's and a receiver dropped them as not in its time window. The time is the identity's.
  - **One trap whose `sysUpTime.0` was not TimeTicks ended the receiver for the life of the process.** The uptime is
    read as the TimeTicks it must be, anything else refuses that notification alone, and every datagram is handled
    on its own, so one that faults is logged (1045) and the next arrives, at every version.
  - **A user from a directory or a keyring was never checked,** so one with an authentication protocol and no
    passphrase took every v3 user down; such a user is skipped and logged (1109) and the rest authenticate.
    `UsmUserText` honours `authKey`, `privKey` and `engineId`, and refuses a key it does not know by name.
  - A message that fails authentication no longer derives its user's privacy key (the Reeder AES-192/256 extension
    over MD5 or SHA-1 cost a 1 MB expansion per forged trap).
  - A user on a protocol the host cannot offer (MD5 or DES where the platform's cryptography refuses them) is
    refused by user and protocol where the engine is built, not as a `CryptographicException` from every datagram.
- The CI, Repeat and Lab workflows run with a read-only token, as the others already did: no job in them writes to
  the repository, so none is given a token that could.

## Breaking changes

- **HashiCorp Vault is read over HTTPS only.** An `http://` address is refused before a credential is read, and a redirect is
  not followed. For a development vault on the same machine, set `AllowInsecureHttp: true` in the store's `Settings` and give
  the address as a number, `http://127.0.0.1:8200`.

- **A SHA-1 certificate fingerprint is refused.** Replace SHA-1 pins with SHA-256, SHA-384 or SHA-512 before upgrading.

- **The compiled MIB cache trusts its key only when nobody else could have replaced it.** The key and every folder above it
  are checked. A machine cache made on Windows by an earlier version let every user write in it, so it is refused, as is one
  on Linux or macOS that a group may write: remove the folder `fathom mib verify` names, as an administrator, and compile again.

- **A UDP reply counts only from the address and port that were asked.** An agent that answers from another
  port now times out.

- **An AgentX subagent registers with a master on this host alone.** `Master`, and `fathom serve --subagent-of`, take a Unix
  socket or loopback; any other address is refused. It answers for the subtrees and the context it registered and for nothing
  else its agent holds. For a master on another host, end a mutually authenticated tunnel on the subagent's loopback.

- **An AgentX master listens on this host alone.** `Fathom:AgentX:Master:Listen` takes a Unix socket or loopback, and any other
  address is refused at start: AgentX authenticates no one, so whoever could connect could answer for any object. For a
  subagent on another host, end a mutually authenticated tunnel on the master's loopback. Event 1801, which warned of this, is gone.

- **A table asked for is a table.** `fathom get` and `walk`, `Get-SnmpValue` and `Invoke-SnmpWalk` give a table's rows, as
  `fathom table` and `Get-SnmpTable` do, whether it is named by table, by row (`ifEntry`) or by OID. `--list` (`-AsList`) gives
  its objects one by one, as before. Aligned columns are the default at the command line, folded into parts on a narrow
  terminal; `--output text` has the tabs.

- **Only SNMP commands.** `fathom neighbors` and `links`, `Get-SnmpNeighbor`, `Get-SnmpLink` and `Get-SnmpArpEntry` are gone,
  and so is an `SnmpNeighbor` as a `-Target`: what they read is a table, `fathom table sw-1 lldpRemTable` or `ipNetToPhysicalTable`
  (`ipNetToMediaTable` on an older device). Discovery by `lldp://`, and `NeighborsAsync` and `LinksAsync` in C#, stay.

- **A watch's rule speaks when it becomes true, not at every sample.** A port that stays down is one record of event 1010, and
  one of the new event 1055 when it is up again; before, it was a record a poll. `Repeat: 0s` on the rule (`Repeat` on
  `FathomLogRule`) gives the old behaviour. A device that does not answer neither ends nor repeats the alerts on its ports.

- **It is called a config, everywhere.** One thing had three names: a "context" in PowerShell and C#, a "configuration" in
  types and commands, and `--config` at the command line; and SNMPv3 already means something else by "context" (RFC 3411), which
  is now the only thing the word means here. The old names are gone, with no alias. The file itself is unchanged: a `fathom.yaml`,
  `--config`, `fathom config` and `FATHOM_CONFIG` all work as they did.

  | Was | Is |
  |---|---|
  | `Set-`, `New-`, `Save-FathomContext` | `Set-`, `New-`, `Save-FathomConfig` |
  | `Get-FathomContext`, and `Get-FathomConfiguration` with `-Effective`, `-Target` or `-AsHashtable` | `Get-FathomConfig`, with the same switches |
  | `Get-FathomConfiguration` alone | `(Get-FathomConfig).Options` |
  | `Export-FathomConfiguration -Configuration` | `Export-FathomConfig -InputObject`; it also takes what `Get-FathomConfig` returns |
  | `-Context` on every cmdlet | `-Config` |
  | the `Context` property of what a cmdlet returns | `Config` |
  | error ids `Configuration…` | `ConfigNotReadable`, `ConfigRefused`, `ConfigNotWritten`, `ConfigExists`, `ConfigChanged` |
  | `FathomContext` | `FathomHost` |
  | `FathomConfiguration`, `FathomConfigurationFile`, `AddFathomConfiguration` | `FathomConfig`, `FathomConfigFile`, `AddFathomConfig` |
  | `GetEffectiveConfiguration()`, `GetConfigurationToSave()` | `GetEffectiveConfig()`, `GetConfigToSave()` |
  | `GET` and `PATCH /configuration` | `/config` |
  | the metric and span `fathom.configuration.reload…` | `fathom.config.reload…` |

- **Eight commands say what they do.** The old names are gone; at the command line three of them say what to type instead.

  | Was | Is | Why |
  |---|---|---|
  | `fathom trap` | `fathom trap send` | `trap` and `traps` were one letter apart and opposite |
  | `fathom traps` | `fathom trap listen` | |
  | `fathom export` | `fathom template` | it writes a monitoring template, not the config |
  | `fathom snapshot` | `fathom record` | `fathom serve` plays a recording |
  | `Export-`, `Import-SnmpSnapshot` | `Export-`, `Import-SnmpRecording` | the same file, the same word |
  | `Get-FathomInForce` | `Get-FathomAssignment` | it lists what is assigned to a device, and where |
  | `Set-SnmpIdentify` | `Set-SnmpIdentitySchedule` | a noun, and beside `Get-SnmpIdentity` |

- **`Set-SnmpIdentitySchedule` changes only what it is given**, as every other `Set-` does. A `-Hops` alone used to drop the period
  the config had, so a device was no longer asked again; `-Every $null` takes the period out.

- **PowerShell starts from the same file as the command line.** With `FATHOM_CONFIG` unset, a session looked for `fathom.yaml` in a
  folder named `fathom` and the CLI in one named `fathom-snmp`, so a config kept for one was invisible to the other. Both now read
  `fathom-snmp`: `~/.config/fathom-snmp` on Linux, `~/Library/Application Support/fathom-snmp` on macOS and
  `%APPDATA%\fathom-snmp` on Windows. Move a file kept for PowerShell there.

- **`SnmpNotification.Community` is a `ProtectedSecret`**, not a string: `notification.Community.Reveal()` reads it, and `IsEmpty` is
  what `null` was. `SnmpValue.Number` is a `decimal?`, not an `Int128?`.
- **A typed read of a scope throws `SnmpOverloadedException`** when this process had no room to ask one of its devices, where
  that device was left out of the answer.
- **A setting said in the wrong shape stops the start.** A value where a section or a list belongs (`Discover: 10.0.0.0/30`,
  `Variables: [ sysName ]`, `Targets: core-1`), keys beneath a word that is one value (`Rate: { PerSecond: 50 }`), and a
  number for a word that is one of a few names are refused by their key. All of them were ignored, or misread, without a
  word. `Version` takes `1`, `2c` and `3` as snmpget does; `Version: 1` used to speak v2c, and `Version: 2` put a version
  that does not exist on the wire.
- **`Save-FathomConfig` writes the file's own keys and the ones written in place**, and no longer what an environment
  variable, the credentials directory or an `X.Production.yaml` lays over the file: those secrets were copied into it.
  `Export-FathomConfig -IncludeSecret` still writes everything in force.

- **Every property of a generated row, group, snapshot and notification is nullable**, INDEX parts excepted: `port.IfInOctets` is a
  `Counter32?`. Write `?? 0` where a missing value may count as zero. `SnmpNeighbor.ChassisIdSubtype` is nullable for the same reason.
- **An OCTET STRING is `byte[]` unless its module says it is text** (`DisplayString`, `SnmpAdminString`, a convention with a text DISPLAY-HINT):
  `HostResourcesMib.HrPrinterDetectedErrorState`, for one. `Encoding.UTF8.GetString(...)` reads one a vendor meant as text. INDEX parts
  stay `string`. MIBs compiled into the cache are compiled again on first use.

- **A passphrase or key without its protocol is refused** (beta PSA-006). A USM user with `AuthPassword` and no `Auth`, or
  `PrivPassword` and no `Priv`, was taken and spoken to unauthenticated or in clear; `Add-SnmpUser`, a file and
  `UsmUser.Validate` now say which word is missing.
- **`FathomConfigurationSource.Tree` is no longer public**: it held the credentials as written, where any serializer found
  them. Read the configuration through `FathomHost.Options` or `GetSection`.

- **A name that fits more than one device is refused.** `scope["core-1"]`, a typed read or write across a scope,
  `GetClients<T>()`, `SnapshotAsync` of a module, a CLI word and a PowerShell `-Target` used to pick one of the devices that
  share a name. They now fail before anything is sent, naming the paths to choose from (`acme/core-1`, `globex/core-1`), and
  `TryGet` answers `false`. The untyped streams are unchanged.
- **An IPv4 address is four decimal numbers.** `IpAddress.Parse`, a value written to an IpAddress object and an
  `InetAddress` refuse the shorthand the BCL accepts (`10.1` is 10.0.0.1, `010.0.0.1` is 8.0.0.1), so a typing mistake is an
  error and never another address (beta PSX-013).
- **A bare number for a duration in a policy's `-Set` is seconds** in PowerShell, not days.

- **An agent or a receiver with no `Bind` is refused at start**, also one registered with a factory
  (`AddSnmpAgent("sim", provider => ...)` needs `agent => agent.Bind = "..."` or `Agents:sim:Bind`). The annotation
  always said so; an empty `Bind` used to resolve the empty host name, which binds whatever address the machine's own
  name answers to.

- **A mistake in the program beneath a scope is thrown, not said as failure samples.** A read, walk or write across a
  scope used to turn anything a device's channel threw into failure samples, so an `ObjectDisposedException` or a null
  in a decorator looked like a device that did not answer, and a typed read silently left the device out. Only what a
  device or the network can cause is an answer now (`SnmpException`, a socket, stream, handshake or timeout failure);
  anything else reaches the caller.

- **Channel decorators wrap first-registered-outermost, as documented.** Two decorators registered with
  `ConfigureChannelDefaults` or `AddSnmpChannelDecorator` used to wrap in the reverse order, and a device's own
  (`AddSnmpTarget(...).AddDecorator(...)`) sat outside the defaults. Now the first registered sees a request first, and
  the defaults sit outside a device's own, so a default guard such as `AsReadOnly()` cannot be stepped around.
  Only a host with two or more decorators sees a difference.

- **`SnmpValue`'s conversions check.** `ToInt64`, `ToInt32`, `ToUInt32`, `ToUInt64`, `ToTimeSpan`, `ToOid`,
  `ToByteArray`, `ToIPAddress`, the explicit casts and `As<T>()` for those types throw `InvalidCastException` for a
  value that is not what was asked for (a string, NULL or `noSuchInstance` read as a number used to be 0; a number read
  as an OID used to be the empty OID) and `OverflowException` for a number that does not fit (a Gauge32 of
  3 000 000 000 through `ToInt32()` used to be negative). Any number converts to any numeric type it fits. A query
  written `Value.ToInt64() > 1000` over values that are not all numbers now throws: write `Value > 1000`, which holds
  for no string. `AsInt64`, `AsUInt64`, `AsOid` and `AsBytes` stay as the unchecked views.
- **`default(SnmpValue)` is NULL**, not INTEGER 0, and equals `SnmpValue.Null`.
- **Values copy the arrays they are made from.** `new Oid(uint[])`, `SnmpValue.OctetString(byte[])`, `Opaque(byte[])`,
  `IpAddress(byte[])` and `FromParts` copy, and `Deconstruct` hands out a copy: changing the array afterwards no
  longer changes the value (or a dictionary key).

- **`Observe` is `Watch`**, everywhere, with no alias: `IFathomPollable.Watch(plan)`. The typed table form with an interval is for a
  node composed by hand; a node the configuration composed refuses an interval, because its `Variables` say it.
- **Watchers of the same objects, as often, on one node share one poll.** Each used to start its own, so a device answered once
  for every watcher. Each still gets every sample, and the poll ends with the last of them.
- **An instance runs only the MIB code it compiled itself.** `Mibs:TrustedKeys`, `Mibs:Assemblies`, `fathom mib key`,
  `fathom mib build` and `MibAssemblyCompiler.Build` are removed. A configuration names MIB text and nothing else
  (`Import-SnmpMib` writes only `Mibs:Modules` or `Mibs:Directories`; a tool that lists cache entries uses
  `MibTypes.FromEntries`): there is no longer a key a configuration can name to vouch for an
  assembly built somewhere else, so supplying a configuration is never the same as running code in the host. A
  compiled MIB assembly loads only where Fathom compiled it, as this user or for this machine, from MIB text that is
  still there; any other is refused (event 2012) and the refusal says to name the `.mib` file instead. Ship the MIB
  text: each host compiles it for itself on first start, and a new container or a replaced machine does the same.
  MIBs compiled into your application at build time are unaffected.
- **One `GetAsync` for every MIB object.** `GetValueAsync`, `RowAsync`, `TableAsync(IfMib.IfTable)` and
  `SnapshotAsync<IfMib.Snapshot>()` are all `GetAsync`: the argument says whether a value, a row, a table or a module comes
  back. The names that take strings say what they return: `ReadAsync(names)` is `GetVariablesAsync`, `TableAsync("ifTable")`
  is `GetTableAsync`, and `SnapshotAsync(branch)` is `GetSubtreeAsync`. `GetValueOrDefaultAsync` is `GetOrDefaultAsync` and
  `SetValueAsync` is `SetAsync`. There are no aliases.
- **`IFathomNode` can be written.** It is an `ISnmpWritable`, so a node of your own implements `SetAsync(bindings)`;
  `ISnmpChannel.SetAsync` is now declared there.
- **A user needs a write grant to change its own USM keys** (design review V3-01). The engine applied a
  `usmUserOwnAuthKeyChange` / `usmUserOwnPrivKeyChange` SET before the security floor, VACM or the agent's write grants
  were asked, so any holder of a shared read-only user could lock the others out. The SET now passes every layer a
  SET passes: the user must be one of the agent's `WriteUsers`, or hold a VACM write view that includes those columns.
- **`PUT /configuration/{key}` writes `Environments` and `Watches` only, unless the plan names more** (CFG-S03).
  `Api:WritableSections` lists the sections a write may reach; a key in any other is `403`. One policy used to reach
  every key of the graph: the users, an agent's write community, the MIB assemblies the host loads.

- **LDAP support is removed.** The `Fathom.Snmp.Ldap` package is gone, with `AddFathomDirectory`,
  `AddSnmpDirectoryUsers`, `AddDirectoryVacm`, its schema files and events 1700 to 1704. Describe the environment in
  YAML, JSON or code; v3 users still come from the configuration, credential files, systemd credentials or the keyring.
- **An agent that serves v3 and names no community answers no community.** A hosted agent with USM users and an engine
  identity, and no `Community`, `Communities` or write community, answered every v1 and v2c community: what a user was
  declared to protect could be read by asking in v2c. It now answers no v1 or v2c request and says so once (event
  1607, naming the key). Name a community to answer one; an agent that serves no v3, a simulator, is unchanged.
- **Every `MapFathom` route requires authorization.** `GET /configuration`, the tree routes and the `/plane` stream were
  served to anyone even when `Api: { AuthorizationPolicy }` was set; only the routes that send SNMP or write carried the
  policy. The policy (or the host's default) is now on the whole group. `Api: { AllowAnonymous: true }` still serves
  everything to anyone.

- **A module client is a view, not a channel.** `AcmeFanMib.Client` holds its channel (`fans.Channel`) and reads
  through it, but is no longer an `ISnmpChannel` and is not disposable: drop `await using` on clients and dispose the
  channel you made (`await using var channel = …; var fans = new AcmeFanMib.Client(channel);`). Reads, walks, typed
  methods and names stay on the client; a SET goes through `fans.Channel.SetAsync(…)`. `factory.Create<TClient>(name)`
  and `factory.Create<TClient>(target)` are removed: write `new AcmeFanMib.Client(factory.Create(name))` and keep the
  channel. Generated method names no longer dodge channel members, so a module object called `next` reads as
  `GetNextAsync`.
- **Core is three packages.** `Fathom.Snmp.Core` keeps the SNMP parts (engine, channels, MIBs, agent and notification
  applications, resilience) and takes no hosting dependency; `Fathom.Snmp.Hosting` holds the options graph, `AddSnmp`
  and keyed clients; `Fathom.Snmp.Environment` holds the tree, the plane, watches, policies, sinks and `AddFathom`. All
  three keep the `Fathom` namespace: reference `Fathom.Snmp.Environment` for everything you had before.
  `FathomConfig.Build(...)` is now `FathomEnvironments.Build(...)`; the scope and target-node overloads of
  `SnmpSnapshot` moved to `FathomSnapshots`; the `Resolve` and `Instance` extensions moved from `SnmpNaming` to `SnmpMibReferences`.
  `AddSnmpAgentX` adds SNMP (`AddSnmp()`), not the tree.
- **The `AddSnmp*` verbs add SNMP, not the tree.** `AddSnmpAgent`, `AddSnmpNotificationReceiver`,
  `AddSnmpNotificationSender` and `AddSnmpChannelDecorator` now call `AddSnmp()` as `AddSnmpTarget` and `AddSnmpClient`
  do; call `AddFathom()` as well for the tree and the plane. `SnmpSecurityOptions.ToUsers()` replaces
  `FathomEnvironmentComposition.Users`; `FathomEnvironmentComposition.ToBreaker` and `Pulls` are gone; `NeighborScheme`
  moved from `FathomEnvironments` to `FathomDiscoverOptions`.
- **Channel profiles are gone; every device is a target.** `Channels:`, `SnmpChannelProfileOptions`, `AddSnmpChannel`,
  `ISnmpChannelBuilder` and the root `Channel(name, …)` verb are removed. A device outside your environments is a
  top-level target: `Targets: { bench: { Address: 10.9.0.5 } }` in a file, `snmp.Target("bench", "10.9.0.5")` in code,
  or `services.AddSnmpTarget("bench", "10.9.0.5").AddDecorator(…)` (`ISnmpTargetBuilder`). Top-level targets are the
  `default` environment's, so they appear in the tree there. `AddSnmpClient<T>(name, address, configure)` takes the
  address instead of a profile delegate. `ISnmpChannelFactory.Create(name)` mints a channel to any declared target, and
  AgentX `NotificationTargets` name targets. `FathomConfig.Targets(...)` (the static listing) is now
  `FathomConfig.Declared(...)`, since `Targets` is the section.
- **A keyed channel or module client is one view per name.** `[FromKeyedServices(name)] ISnmpChannel` and a keyed module
  client are now container singletons that follow the live configuration on every call (a reload that moves the device
  is followed by the instance you hold), not a transient minted per resolution. They own nothing; disposing one is
  harmless. `AddSnmpClient<T>()` no longer composes the tree; call `AddFathom` when you want it.
- **Resilience words left `SnmpTarget`.** `Breaker`, `Deadline`, `InFlight`, `Rate` and `Resilience` are Fathom's words, not
  SNMP's, so they now travel beside the target as `FathomTargetResilience` (`Breaker`, `Deadline`, `InFlight`, `Rate`,
  `Pipelines`); `SnmpTarget` keeps what RFC 3413 says of a target (address, version, credentials, timeout, retries).
  `FathomBreaker` moved from the Wire assembly to Core. A target node says its words as `node.Resilience`;
  `FathomConfig.Settled(...)` gives each settled target beside its words; `ISnmpChannelFactory.Create`,
  `SnmpEngine.CreateChannel`, `FathomResilience.For/Wanted/Named` and `FathomRateLimits.AcquireAsync` take them. The
  configuration keys are unchanged. A channel profile's words no longer show on `channel.Target`.

- **A sample's `Scope` is its path.** `SnmpVariableSample.Scope` is the scope path from the environment down
  (`dc-a/rack-3`), not the innermost scope's name alone, so racks of one name under two sites are told apart; a
  predicate tests a whole path with `Scope == "hq/rack-1"` or a subtree with `InScope("hq")`.

- **One way into the context, and the drive is gone.** `Set-FathomConfig` takes a file (`-Path`) or a context piped in
  (`New-FathomConfig | Set-FathomConfig`); its `-Properties` hashtable, `-Json` text and per-section key parameters
  (`-Environments`, `-Watches`, `-Security`…) are removed, and so is `Import-FathomConfig` (use
  `New-FathomConfig -Path`) and the `Fathom:` drive (use `Get-SnmpTarget`, `Get-SnmpNeighbor`, `Get-SnmpArpEntry`,
  `Get-SnmpIdentity`). Each section is written with its noun cmdlets; one with no noun by its key path through the
  context, `$ctx['Receivers:traps:Bind'] = '127.0.0.1:0'`.

- **`New-FathomConfig` is gone, and the `Add-*` cmdlets write the context.** The builder verbs no longer take or
  pipe a `-Configuration` object: `Add-FathomEnvironment`, `Add-FathomScope`, `Add-SnmpTarget`, `Add-SnmpUser`,
  `Add-FathomWatch`, `Add-FathomPolicy` and `Add-FathomSink` write the session's context (or `-Config`), and
  `Set-SnmpIdentitySchedule` too. Start a new configuration with `New-FathomConfig`, build it with the nouns, and write it with
  `Save-FathomConfig`. The unused-definition warning (1038) is now said once, when a definition becomes unused.

- **Targets are keyed by name.** A level's `Targets` is a map, not a list: `Targets: { core-1: { Address: 10.0.0.1 } }`.
  The key is the device's name, unique at its level, and its address when the row states none, so a device known by
  its DNS name is just `core-1.example.net: {}`. `Address` is no longer required; configuration keys and validation
  messages name the device (`…:Targets:core-1:Community`, not `…:Targets:0 (core-1)`), and environment variables and
  key-per-file secrets follow (`Fathom__…__Targets__core-1__Community`). Rows list in key order; a row keyed by its
  address alone still joins a named target at the same conversation. `.Target(name, …)` said twice at one level is one
  target configured again; `Add-SnmpTarget` with a name the level holds replaces that row. No migration: rewrite `- Name: x` rows as `x:` keys.

- **One level type.** `FathomEnvironmentOptions`, `FathomScopeOptions` and `SnmpTargetOptions` derive from
  `FathomLevelOptions` (interface `IFathomLevelWords`): the reach words, `Interval`, `Stagger`, `Logging`,
  `Variables`, `Policies` and `Exempt` are stated once and mean the same at every level. A written configuration lists a
  level's name (or a target's address) first, then its words, then what it holds.

- **Variables pull; watches subscribe; nothing is in force everywhere.** A breaking change to the configuration's
  shape, so a file says what each part of it is for:
  - A level's `Variables:` (`{ Name, Objects: [...], Interval, Stagger }`) are the only thing that polls: every target
    beneath pulls them, they add up going down, and an object named nearer re-paces it. `OidPrefix` is now `Objects`.
    A configuration with no variable has no plane.
  - A watch (`Watches:<name>: { Where, Sinks, Rules }`) is a named view of the plane and polls nothing: `plane.Watch(name)`,
    `Watch-SnmpValue -Watch name` and `fathom watch --watch name` read it. `Objects`, `Interval` and `Stagger` left the
    watch, and levels no longer assign watches (`Watches: [name]` on a level is refused by the binder).
  - A sink is fed only by the watches that name it in `Sinks:`. A policy is in force only where a level assigns it.
    A policy no level assigns, and a sink no watch feeds, is said at start (warning 1038), not refused.
  - A variable is a cadence, not a fence: a read of an object no variable names is still asked.
  - PowerShell: `-Variables` on Add-FathomEnvironment, Add-FathomScope and Add-SnmpTarget (and `-Policies` on
    Add-FathomEnvironment); Add-FathomWatch takes `-Where`, `-Sinks` and `-Rules`; `Add-FathomPolicy -Add @{ Variables }`.
  - Zabbix export cuts a template per variable; import writes variables and puts a template's triggers on a watch.

- **`SnmpTlsCertificateMap` is an `IReadOnlyList<SnmpTlsCertificateRule>`, no longer a `List`.** Rules are added with
  `Add` as before; `Insert`, `Remove` and the rest of `List`'s mutation surface are gone, so a served map cannot be
  changed behind the agent's rows.

- **A text predicate reads a tag with `Tag(name)`; a lookup on the tag map is refused.** System.Linq.Dynamic.Core 1.8 allows a dictionary's lookups only on the BCL's mutable and read-only dictionaries, so `Tags.ContainsKey("core")` and `Tags["core"]` in a `Where`, a `When` or a cmdlet's condition no longer parse; the refusal says to write `Tag("core") != null` or `Tag("core") == "yes"`, which every page already did. A lambda in C# is unaffected.
- **Metric tags carry Fathom's namespace, as the spans' already did.** `node`, `target`, `operation`, `agent` and `usm.counter` are now `fathom.node`, `fathom.target`, `fathom.operation`, `fathom.agent` and `fathom.usm.counter`. The same concept was `node` on a metric and `fathom.node` on its span, and an unprefixed `target` collides with other libraries' tags in a shared backend. `error.type` is unchanged. Dashboards that filter on the old tags need the new names.
- **`Varbind` is no longer ordered.** It sorted by OID but compared equal by OID and value, so two bindings of one OID with different values were neither ordered nor equal, and a `SortedSet<Varbind>` kept only one. Sort by the key instead: `varbinds.OrderBy(v => v.Oid)`.
- **A sender's `Trap(oid)` and `Inform(oid)` are extension members** (`SnmpNotificationSenderExtensions`), no longer default interface members. A default member is reachable only through the interface, so `sender.Trap(oid)` failed to compile on a variable typed as `SnmpNotificationSender`; now it works on any sender. An implementer that overrode them returns its builder from its own method.
- **An `InetAddress` is a `SnmpInetAddress`, not an `IPAddress`.**
  - `IPAddress` holds 4 or 16 octets, so a zoned address (`ipv4z`, `ipv6z`) or a DNS name read as `null`. Every such row of a table keyed on one collapsed onto one key: five rows came back as two.
  - The new struct holds the octets RFC 4001 §3 defines, is equal by them, and sorts as the INDEX does. It reads as `Address` (an IPv6 zone becomes its `ScopeId`), `Zone` or `Host`.
  - It prints as each type's display hint (`10.0.0.1%3`, `fe80::1%4`), parses the same text, and writes UTF-8.
  - The generator types `InetAddress`, `InetAddressIPv4z` and `InetAddressIPv6z` columns and index parts as `SnmpInetAddress`. `InetAddressIPv4` and `InetAddressIPv6`, always 4 or 16 octets, stay `IPAddress`.
  - An `IPAddress` converts implicitly, so `rows[(InetAddressType.Ipv4, IPAddress.Parse("10.0.0.1"))]` still compiles. A declared `IReadOnlyDictionary<(…, IPAddress), …>` must name `SnmpInetAddress`.
  - `Get-SnmpArpEntry` reads its address from the typed key, so a zoned neighbour shows as `fe80::1%4`, not hex.
- **`SnmpErrorStatus` is an enum.** It was a static class of `int` constants.
  - `SnmpErrorException.ErrorStatus` is a `SnmpErrorStatus`, so a caller switches on names, and a message or log
    shows `AuthorizationError`, not `16`.
  - `Pdu.Status` reads and writes the error-status field by name. `Pdu.ErrorStatus` stays the raw `int`, which a
    GETBULK uses for non-repeaters.
  - The RFC 3584 translation is now C# 14 extension members on the enum: `status.ToVersion1()`, `status.RfcName`,
    and `SnmpErrorStatus.ForVersion(version, pdu)`.
- **Absent is not zero: `Get<T>` of an object the agent does not hold throws `SnmpNoSuchObjectException`.**
  `SnmpVariableSet.Get<T>` and `SnmpRow.Get<T>` read `noSuchObject`, `noSuchInstance` and `endOfMibView` as a value —
  `0` for a counter, `TimeSpan.Zero` for an uptime, the text "noSuchInstance" for a string — and `TryGet<T>` said it
  had found one. `Get<T>` now throws `SnmpNoSuchObjectException` (an `SnmpException`, carrying the object and which
  exception value the agent answered), and `TryGet<T>` returns `false`. The typed read (`GetValueAsync`) throws the
  same type where it threw `SnmpProtocolException`. The value itself is still `set["ifInOctets.99"]`, whose
  `IsException` is true. In PowerShell the error's category is `ObjectNotFound`.

- **The command line's exit codes say what happened.** `1` was every device outcome, so a script retried a wrong
  passphrase as it would a timeout. Now: `0` done; `1` this machine could not (a file, a port, a permission); `2` the
  command was wrong; `3` no answer; `4` refused (credentials, or not permitted); `5` the agent answered with an
  error-status; `6` some targets answered and some did not; `7` an internal error; `130`/`143` interrupted. A script
  that checked for `1` after a timeout checks for `3`.

- **A duration in a configuration is written with its unit, and a bare number is refused.** The framework's binder
  read `Timeout: 5` as five days and `Interval: 30` as thirty, without a word, and refused `30s`, while the shell and
  the command line read `5` as seconds and take `500ms`, `30s`, `5m`. Every duration key now takes `500ms`, `5s`,
  `2m`, `1h`, `1d` or a time span (`00:00:05`), from a file, an environment variable or any other source alike; a
  number with no unit is refused where it is bound, naming the key and the fix (`write 5s`). Zero needs no unit. The
  JSON schema says the same. A configuration that wrote durations as time spans is unchanged.

- **In the shell, a sample's `Value` is the value an operator compares; the wire value is `Raw`.** `Get-SnmpValue`,
  `Invoke-SnmpWalk`, `Watch-SnmpValue`, `Set-SnmpValue` and every sample read from the context (`.Plane.Current`) show
  `Value` as a `Get-SnmpTable` cell already was: a counter or gauge a number, TimeTicks a `[timespan]`, an enumerated
  INTEGER its label (`up`), anything else as its MIB renders it, and `$null` for a v2 exception or a failed read. So
  the casts go (`[long]$s.Value` is `$s.Value`), `$s.Value.Type` is `$s.Raw.Type`, `$s.Value.IsException` is
  `$s.Raw.IsException` (or `$null -eq $s.Value`), and `[int]` of an enumeration is `[int]$s.Raw`. The members come
  from the module's types file, so import the module by its manifest (`Import-Module Fathom.Snmp`), not its DLL. The
  SDK's `SnmpVariableSample.Value` in C# is unchanged.
- **`ConvertTo-SnmpUsmKey -Passphrase` and `-PrivPassphrase` are `SecureString`.** A passphrase typed as an argument
  stays in the shell's history; take it with `Read-Host -AsSecureString` or from a vault.
- **The module compiles against PowerShell 7.6's own assembly** (`System.Management.Automation` 7.6.5, compile-time
  only) rather than the PowerShell Standard 5.1 contract. The manifest already required 7.6; nothing more is shipped.

- **A neighbour source must say which networks it may discover into.** A scope whose `Discover:Service` is
  `lldp://<seed>` (or `lldp://*`) now needs `Discover:Networks` — a list of networks in CIDR notation — and a
  configuration that names none is refused where it binds, naming the path. Every other source states its own
  extent: a sweep *is* a prefix (and none wider than a /16), the `Services:` section *is* a list somebody wrote, a
  hostname *is* one device. A neighbour source is the only one whose reach came from the estate rather than from
  the configuration, because `Identify:Hops` bounds how far out an exploration walks and never how wide, so one
  seed in a well-connected estate reached as far as that estate speaks LLDP. Name the networks the estate actually
  uses (`Networks: [10.0.0.0/8]`), or `Networks: [0.0.0.0/0, ::/0]` to ask for every address there is — both
  prefixes, because membership is per family and `0.0.0.0/0` alone leaves out a neighbour that advertises only an
  IPv6 management address. A neighbour left outside is said once a pass (event 1034). In code,
  `service.WithNetworks("10.0.0.0/8")`; in PowerShell, `Add-FathomScope -Discover 'lldp://core-1' -Networks
  '10.0.0.0/8'`.
- **DNS SRV is no longer a discovery source.** `Discover:Service` used to resolve `_snmp._udp.<name>.<suffix>`
  records through the framework's SRV provider; it no longer does, and a configuration that relied on those
  records now resolves nothing from them. SRV asked an estate to publish records of its own — a convention of
  service meshes, where the platform writes them, rather than of network estates, where nobody does — and it was
  the only source whose records somebody had to author. What replaces it needs none: the `Services:`
  section names the same endpoints (`Services:switches:snmp: [10.0.0.1, 10.0.0.2:1161]`), a hostname still
  resolves through DNS A/AAAA, and a network in CIDR notation still sweeps.
- **What ships is named `Fathom.Snmp`.** "fathom" is already other projects' name where Fathom is published: Debian
  and Ubuntu ship a `fathom` (a chess tablebase probe, at a version `apt` would prefer to Fathom's), Homebrew's `fathom`
  cask and winget's `Fathom.Fathom` are Fathom Video, and the AUR's `fathom-git` is Fathom Lite. So:
  - the projects, assemblies and NuGet packages are `Fathom.Snmp.*`: `Fathom.Core` → `Fathom.Snmp.Core`, and likewise
    `Wire`, `Asn`, `Configuration`, `Templates`, `Store`, `Analysis`, `AspNetCore`, `Mib.Runtime`; the .NET
    tool `Fathom.Cli` → `Fathom.Snmp.Cli`. Change a `PackageReference`'s `Include`; the namespace stays `Fathom`, so
    no code changes;
  - the PowerShell module is `Fathom.Snmp`: `Import-Module -Name Fathom.Snmp`; the cmdlets keep their names. **Remove the
    old module**, which no installer does: it is another name to PowerShell, so both stay installed, and in a session
    that has loaded `Fathom`, `Fathom.Snmp` fails to load. Close PowerShell, then in a new one:
    `Remove-Item -Recurse (Get-Module -ListAvailable -Name Fathom).ModuleBase`;
  - the meter and the trace source are `Fathom.Snmp.Core` (`FathomMetrics.MeterName`, `FathomTracing.SourceName`):
    change an `AddMeter("Fathom.Core")` or `AddSource("Fathom.Core")`. Log categories are unchanged;
  - a MIB assembly compiled before references the old assembly names: import it again (`Import-SnmpMib`, `fathom mib
    import`), as a new Fathom version would ask anyway;
  - the command is still `fathom`.
- **The MIB caches moved** to folders named for Fathom SNMP, each in its platform's place for state a program writes,
  so no other Fathom's folder is shared or removed: yours to `fathom-snmp/mibs` under your local application data
  (`~/.local/share`, `~/Library/Application Support`, `%LOCALAPPDATA%`), from `fathom/mibs`; the machine's to
  `/var/lib/fathom-snmp/mibs`, `/Library/Application Support/Fathom SNMP/mibs` and `%ProgramData%\Fathom SNMP\mibs`, from
  `/usr/local/share/fathom/mibs` and `%ProgramData%\Fathom\mibs`. Import your MIBs again (`Import-SnmpMib`, `fathom mib
  import`, with `-Scope AllUsers` or `--scope all-users` for the machine's), then delete the old folders.
- **`AddFathomStore(database, Action<FathomStoreOptions>? configure)`** takes an options delegate, run over the
  configuration's `Fathom:Store`, where it took a `FathomStoreOptions` instance: `store => store.BatchSize = 500` for
  `new FathomStoreOptions { BatchSize = 500 }`. `FathomStoreOptions`' properties are settable, as an options type's are.
- **`Snmp` names what SNMP defines; `Fathom` names the rest** (CONVENTIONS §6). The SDK's own product types are
  renamed, each `Snmp` → `Fathom` with the rest of the name unchanged: `ISnmpCircuit`, `ISnmpEnvironment`, `ISnmpNode`, `ISnmpPollable`, `ISnmpSampleSink`, `ISnmpScope`, `ISnmpScopeWords`, `ISnmpSecretProtector`, `ISnmpSink`, `ISnmpSinkKind`, `ISnmpTargetNode`, `SnmpAnalysis`, `SnmpAnalysisServiceCollectionExtensions`, `SnmpAnomalies`, `SnmpAnomaly`, `SnmpAnomalyOptions`, `SnmpApiOptions`, `SnmpBreaker`, `SnmpBreakerOptions`, `SnmpCircuit`, `SnmpContainer`, `SnmpDataPlane`, `SnmpDiscoverOptions`, `SnmpDiscovery`, `SnmpDuration`, `SnmpEnvironment`, `SnmpEnvironmentComposition`, `SnmpEnvironmentOptions`, `SnmpEnvironments`, `SnmpHealthCheck`, `SnmpLogKind`, `SnmpLogRule`, `SnmpLogRuleOptions`, `SnmpLogSink`, `SnmpLogTap`, `SnmpLogging`, `SnmpLoggingOptions`, `SnmpMeasurement`, `SnmpMetrics`, `SnmpMonitor`, `SnmpOptionsCardinality`, `SnmpOptionsGraphGenerator`, `SnmpPolicies`, `SnmpPolicyAddOptions`, `SnmpPolicyEffect`, `SnmpPolicyLogOptions`, `SnmpPolicyOptions`, `SnmpPolicySetOptions`, `SnmpPollOverrides`, `SnmpPollPlan`, `SnmpPollStatus`, `SnmpPredicates`, `SnmpQuery`, `SnmpQueryTerms`, `SnmpRateLimits`, `SnmpResilience`, `SnmpSampleQueries`, `SnmpSampleStore`, `SnmpScope`, `SnmpScopeCollection`, `SnmpScopeOptions`, `SnmpScopeTypedReads`, `SnmpSecretProtector`, `SnmpSecrets`, `SnmpSeriesSummary`, `SnmpServiceCollectionExtensions`, `SnmpSinkKind`, `SnmpSinkOptions`, `SnmpSinkServiceCollectionExtensions`, `SnmpSinks`, `SnmpSpikeSink`, `SnmpStoreDbContext`, `SnmpStoreOptions`, `SnmpStoreServiceCollectionExtensions`, `SnmpStoreSink`, `SnmpStreamPolicy`, `SnmpTargetCollection`, `SnmpTargetNode`, `SnmpTier`, `SnmpTracing`, `SnmpWatch`, `SnmpWatchOptions`.
  The verbs follow: `AddSnmp` → `AddFathom`, `AddSnmpSink` → `AddFathomSink`, `AddSnmpStore` → `AddFathomStore`,
  `AddSnmpSecretProtection` → `AddFathomSecretProtection`, `AddSnmpAnalysis` → `AddFathomAnalysis`; and the cmdlets
  `Add-SnmpEnvironment`, `Add-SnmpScope`, `Add-SnmpWatch`, `Add-SnmpPolicy`, `Add-SnmpSink` are `Add-Fathom…`.
  Configuration files are unchanged: no key carried the word. The wire, the MIB, values and variables, tables,
  targets, agents, channels, notifications, USM and VACM keep `Snmp`.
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
  failure (`SampleView.Failure`). A third-party `IFathomSink` sees failures and decides what to keep.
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

**Withdrawn, superseded by 0.1.0-alpha.6.** The repository was rebuilt after this release, and its tag no longer
passes today's format gate, so its assets were not re-published. Use 0.1.0-alpha.6 or later; the notes below say
what it carried.

Fixes the low-severity findings of the functional review ([design/REVIEW-0.1.0-alpha.2.md](design/REVIEW-0.1.0-alpha.2.md))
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

Fixes the medium-severity findings of the functional review ([design/REVIEW-0.1.0-alpha.2.md](design/REVIEW-0.1.0-alpha.2.md))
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
([design/REVIEW-0.1.0-alpha.2.md](design/REVIEW-0.1.0-alpha.2.md)), each with tests written first, and checked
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

The full list, tested against Net-SNMP 5.9.5, is in [design/REVIEW-0.1.0-alpha.2.md](design/REVIEW-0.1.0-alpha.2.md).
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
