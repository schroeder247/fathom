# Learn Fathom in C#

This path takes a C# developer from reading one value off one device to a service that polls an environment, keeps
history, serves agents of its own, and is tested and observed. It has seven levels, and each builds on the ones before
it. It holds no code of its own: it sends you to the quickstart, the tutorial, the how-to guides and the cookbook, whose
code is compiled from `samples/` on every build, and each exercise's hint names the section whose code solves it.

> [!NOTE]
> Working at a PowerShell prompt or a terminal rather than in C#? Follow [the PowerShell path](powershell.md) or
> [the CLI path](cli.md) instead.

| Level | Stage | When you finish it, you can |
| --- | --- | --- |
| [1. Read a device](#level-1-read-a-device) | Beginner | Reference Fathom, read objects off a device by OID and by name, and handle a device that doesn't answer |
| [2. Read the environment](#level-2-read-the-environment) | Beginner | Walk subtrees, read tables as typed rows, and read many devices described as one configuration with one verb |
| [3. Configure from a file](#level-3-configure-from-a-file) | Intermediate | Bind the configuration from YAML or `appsettings.json`, follow it as it changes, and inject devices into an application |
| [4. Write and secure](#level-4-write-and-secure) | Intermediate | Write safely, read through SNMPv3 users, and keep every secret out of code and files |
| [5. Poll and react](#level-5-poll-and-react) | Advanced | Poll on a plan, query the stream with async LINQ, run the configuration's watches and rules, and export templates |
| [6. Run it in production](#level-6-run-it-in-production) | Advanced | Run as a service, make the wire resilient, keep history, read the diagnostics, and test without a device |
| [7. Serve and extend](#level-7-serve-and-extend) | Advanced | Serve agents and twins, send and receive notifications, control access, compile MIBs, and extend Fathom |

Each level has the same parts:

- **What you'll learn:** the skills the level adds.
- **Read:** the pages and sections to read, in order.
- **Try it:** exercises against [the lab](lab.md), each with a hint naming the section whose code solves it.
- **Check yourself:** what you should be able to do before you move on.

## Before you start

- You write C#: `async` and `await`, `await foreach`, LINQ, and `IServiceCollection` when a level uses a host.
- You have the .NET SDK that [Install](../get-started/install.md#build-from-source) names, and a checkout of the
  repository, or Fathom's packages from a release.
- [The lab](lab.md) is running, for the exercises that read it.
- SNMP is new to you? Read [SNMP and Fathom, in plain words](snmp-and-fathom.md) first.

> [!TIP]
> The [API reference](../../api/index.md) has every type and member, and the XML documentation behind it is in
> IntelliSense. The words on these pages are the types' own, so a word you read here is a name you can type.

## Level 1: Read a device

**Stage:** Beginner. **Before it:** [Before you start](#before-you-start).

### What you'll learn

- Reference Fathom's packages or projects, and compose a context.
- Read one object by OID through a channel, and what a target holds.
- Read by name through the MIB, and several objects in one request.
- Turn a value into a .NET type, such as a `TimeSpan` for an uptime.
- Catch a read that fails, and tell a device that didn't answer from one that refused.

### Read

1. [Install](../get-started/install.md): [Reference the projects](../get-started/install.md#reference-the-projects), or a
   release's packages.
2. [Quickstart: C#](../get-started/quickstart.md), end to end.
3. The tutorial's [Setup](../tutorial/index.md#setup), then [1. Read one value](../tutorial/01-read-one-value.md) and
   [2. Read by name](../tutorial/02-read-by-name.md).
4. [The components](../concepts/components.md), its first four sections: the wire values, the target, the channel, and
   the MIB.
5. [The model](../concepts/model.md): [The values](../concepts/model.md#the-values) and
   [A reference](../concepts/model.md#a-reference).

### Try it

**Exercise 1.1: Read the lab.** Read `sysName`, `sysLocation` and `sysUpTime` from the lab's `core-1`
(`127.0.0.1:1161`, community `public`) in one request, by name, and print the uptime as a `TimeSpan`.

<details>
<summary>Hint</summary>

[Read by name](../tutorial/02-read-by-name.md#read-by-name) reads by name, and
[Compose a request: Read several objects in one PDU](../how-to/compose-a-request.md#1-read-several-objects-in-one-pdu)
puts them in one request. `As<T>()` turns a `TimeTicks` value into a `TimeSpan`: [The values](../concepts/model.md#the-values).

</details>

**Exercise 1.2: Read nothing, well.** Read `sysName` from `127.0.0.1:9`, where nothing answers, with a one-second
timeout. Catch what it throws, and print its message. Then read `core-1` with the community `wrong`: what's different,
and why?

<details>
<summary>Hint</summary>

[Troubleshoot: Catch the family, not the members](../how-to/troubleshoot.md#1-catch-the-family-not-the-members), and
[Errors and exceptions](../reference/errors.md) for which exception means what. A wrong community is answered with
silence, as the standard requires, so it fails the way a dark device does.

</details>

### Check yourself

- You can say what an `Oid`, an `SnmpValue`, a `Varbind`, an `SnmpTarget`, an `ISnmpChannel` and the `SnmpMib` are for.
- You know why `sysName` reads `sysName.0`, and when you'd write an instance yourself.
- You know which exception a timeout throws, and that a wrong community and a dark device look the same.

## Level 2: Read the environment

**Stage:** Beginner. **Before it:** level 1.

### What you'll learn

- Walk a subtree as a stream, and stop it early.
- Read a table as rows, and bind a row to a type of your own.
- Snapshot a branch into a variable set, and diff two of them.
- Describe several devices as one configuration in code, an environment of scopes of targets.
- Read with one verb at any depth, and narrow the tree with `Where` and indexers.

### Read

1. Tutorial: [3. Walk a subtree and read a table](../tutorial/03-walk-and-tables.md) and
   [4. The environment](../tutorial/04-the-environment.md).
2. [Walk a subtree and read tables](../how-to/walk-and-tables.md), all five sections, and
   [Compose a request](../how-to/compose-a-request.md), sections 2 to 4.
3. [Where a fact is said](../concepts/where-a-fact-is-said.md): the tree, the cascade, and why a policy is not a scope.
4. The [cookbook](../cookbook.md), recipes 1 and 3 to 9.

### Try it

**Exercise 2.1: Find the dark ports.** Describe the lab as one environment, `lab`, with a scope `dc-a` holding `core-1`
and `core-2`, and the community said once, on the environment. Then print every port that is not up, with its switch
and its description.

<details>
<summary>Hint</summary>

[4. The environment: The configuration](../tutorial/04-the-environment.md#the-configuration) describes devices in code,
and [One verb at any depth](../tutorial/04-the-environment.md#one-verb-at-any-depth) reads them. A table across every
target is [Walk every target at once](../how-to/walk-and-tables.md#5-walk-every-target-at-once); filter its rows with
LINQ. The lab has one dark port.

</details>

**Exercise 2.2: See a change.** Snapshot `core-1`'s `system` group, change its `sysLocation` (with `fathom set` or
`Set-SnmpValue`, or wait for level 4), snapshot it again, and print the difference.

<details>
<summary>Hint</summary>

[3. Walk a subtree and read a table: Snapshot and diff](../tutorial/03-walk-and-tables.md#snapshot-and-diff).

</details>

### Check yourself

- You can walk, snapshot, and read a table, and say which you'd use for what.
- You can say what an environment, a scope and a target node are, and which words cascade from one to the next.
- You know that a read at a scope answers for every target beneath it, and goes on past a target that fails.

## Level 3: Configure from a file

**Stage:** Intermediate. **Before it:** level 2.

### What you'll learn

- Bind the same configuration from YAML, JSON, environment variables or a key-per-file directory.
- Compose it in a host with `AddFathom()`, and follow the file as it changes, with no restart.
- Read what is in force, and which source and which level of the tree said each word.
- Inject a device, a scope or the whole tree into your services by name, and into ASP.NET Core endpoints.

### Read

1. Tutorial: [8. Configure from a file](../tutorial/08-configure-from-a-file.md).
2. [The configuration file](../reference/config-file.md): [How a file is read](../reference/config-file.md#how-a-file-is-read)
   and [What is in force, and who said it](../reference/config-file.md#what-is-in-force-and-who-said-it); skim the rest.
3. [Composition](../concepts/composition.md): the same graph by hand and through the container.
4. [Inject devices into an app](../how-to/inject-devices.md).
5. The [configuration cookbook](../configuration-cookbook.md), for the files your service's operators will write, and
   [Files and formats](../reference/file-formats.md) for the files beside them.

### Try it

**Exercise 3.1: Move the configuration into a file.** Write exercise 2.1's configuration as `fathom.yaml`, bind it, and
read `core-2`'s `sysName` by its name.

<details>
<summary>Hint</summary>

[8. Configure from a file: The file](../tutorial/08-configure-from-a-file.md#the-file) and
[Bind it](../tutorial/08-configure-from-a-file.md#bind-it). The lab's own `samples/Lab/lab.yaml` is the answer's YAML.

</details>

**Exercise 3.2: Change it while it runs.** With the program from 3.1 running, give `core-2` a timeout of its own in the
file, save it, and print which level of the tree said `core-2`'s timeout before and after.

<details>
<summary>Hint</summary>

[The tree follows the file](../tutorial/08-configure-from-a-file.md#the-tree-follows-the-file), then
`GetEffectiveSettings`: [What is in force, and who said it](../reference/config-file.md#what-is-in-force-and-who-said-it).

</details>

**Exercise 3.3: Inject a device.** In a worker or a web application, take `core-1` as a keyed `ISnmpChannel` and read
its `sysName` from an endpoint.

<details>
<summary>Hint</summary>

[Inject devices into an app: Inject one device](../how-to/inject-devices.md#3-inject-one-device) and
[Endpoints in ASP.NET Core](../how-to/inject-devices.md#6-endpoints-in-aspnet-core).

</details>

### Check yourself

- You can configure Fathom in code or in a file, and know the two are one configuration.
- You can say which source wins when a file, an environment variable and a credentials directory name the same key.
- You can find out where any word a target runs with came from.

## Level 4: Write and secure

**Stage:** Intermediate. **Before it:** level 3.

### What you'll learn

- Write objects, handle a refused write, and put related changes in one request.
- Make channels that can't write, or can write only beneath one subtree.
- Read and write through an SNMPv3 user at authPriv, and declare users in the configuration.
- Keep communities and passphrases out of code and files, and rotate them without a restart.

### Read

1. [Security](../concepts/security.md): communities, USM, engine identity, VACM, and secrets.
2. [Write safely](../how-to/write-safely.md), all seven sections.
3. [Use SNMPv3](../how-to/snmpv3.md), sections 1 to 3.
4. [Manage credentials at scale](../how-to/credentials-at-scale.md), and
   [The configuration file: Secrets](../reference/config-file.md#secrets).

### Try it

**Exercise 4.1: Write and put it back.** Set `core-1`'s `sysLocation` to `dc-a, rack 9`, read it back, and set it back
to `dc-a, rack 4`.

<details>
<summary>Hint</summary>

[Write safely: Write one object](../how-to/write-safely.md#1-write-one-object). The lab's `public` community writes.

</details>

**Exercise 4.2: A channel that can't write.** Make a channel to `core-1` that refuses every write, and see what a write
through it does.

<details>
<summary>Hint</summary>

[Write safely: Make a channel that cannot write](../how-to/write-safely.md#4-make-a-channel-that-cannot-write).

</details>

**Exercise 4.3: Read through a v3 user.** Serve a v3 agent on loopback, and read it at authPriv with a user the
configuration declares. Then give the wrong passphrase, and catch what it throws.

<details>
<summary>Hint</summary>

[Use SNMPv3: Serve v3](../how-to/snmpv3.md#4-serve-v3), [Read with authPriv](../how-to/snmpv3.md#1-read-with-authpriv) and
[Name the user in the configuration](../how-to/snmpv3.md#2-name-the-user-in-the-configuration).
[Troubleshoot: SNMPv3 authentication failures](../how-to/troubleshoot.md#4-snmpv3-authentication-failures) says what a
wrong passphrase looks like.

</details>

**Exercise 4.4: Take the secret out of the file.** Remove the community from exercise 3.1's `fathom.yaml`, and supply it
from an environment variable instead, then from a key-per-file directory.

<details>
<summary>Hint</summary>

[The configuration file: Secrets](../reference/config-file.md#secrets) names the keys, and
[Run as a service: Secrets as files](../how-to/run-as-a-service.md#3-secrets-as-files) reads the directory.

</details>

### Check yourself

- You know a SET is all or nothing, and can make a channel that never writes.
- You can choose a v3 security level, and know why an engine identity must persist on an agent.
- Your configuration files hold no secret, and you know which source supplies each one.

## Level 5: Poll and react

**Stage:** Advanced. **Before it:** level 4.

### What you'll learn

- Poll on a plan with `Observe`, at any depth, and read `Current` and `Status`.
- Query the stream of samples with async LINQ, and window it in time.
- Run the configuration's `Watches:` as the plane, shared by every consumer, with rules and sinks.
- Export a plan or a variable set as a Zabbix template or a Prometheus module.

### Read

1. Tutorial: [5. Watch the environment](../tutorial/05-watch.md) and [7. Export a template](../tutorial/07-export-a-template.md).
2. [How watching works](../concepts/watching.md) and [Streams and queries](../concepts/streams-and-queries.md).
3. [Analysis and sinks](../reference/analysis.md).
4. The [cookbook](../cookbook.md), recipes 10 to 13 and 20 to 21.
5. [Scale, buffer and back-pressure](../how-to/scale-and-buffering.md): sections 1 and 2.

### Try it

**Exercise 5.1: Report only what changes.** Poll `ifOperStatus` on both lab switches every two seconds, and print a line
only when a port's status differs from the last sample of that port. Change a port with a write to see it.

<details>
<summary>Hint</summary>

[5. Watch the environment: Observe](../tutorial/05-watch.md#observe) and
[The stream is LINQ](../tutorial/05-watch.md#the-stream-is-linq). Key the last value by the sample's target and object.

</details>

**Exercise 5.2: Let the configuration poll.** Declare the same poll as a `Watches:` entry with a rule that logs a
warning when a port goes down, and read the plane's status.

<details>
<summary>Hint</summary>

[5. Watch the environment: The plane](../tutorial/05-watch.md#the-plane), and the cookbook's
[recipe 21](../cookbook.md#21-the-integration-point-the-data-plane-over-the-configurations-watch).

</details>

**Exercise 5.3: Hand it to Zabbix.** Export the plan from 5.1 as a Zabbix template, and the `ifTable` of `core-2` as a
Prometheus module.

<details>
<summary>Hint</summary>

[7. Export a template](../tutorial/07-export-a-template.md). To import the template into a real Zabbix:
[Verify a template in Zabbix](../how-to/verify-in-zabbix.md).

</details>

### Check yourself

- You know that two consumers of one node are two polls, and that the plane is one poll for everyone.
- You can say what `Current` and `Status` hold, and what happens to a sample nobody reads in time.
- You can turn what you poll into a template another system polls.

## Level 6: Run it in production

**Stage:** Advanced. **Before it:** level 5.

### What you'll learn

- Run the configuration as a service under systemd or Windows, with secrets as files and a health check.
- Give the wire its words: timeout, retries, deadline, breaker, in-flight and rate, and catch an open circuit.
- Size the substrate and the buffers for tens of thousands of targets.
- Keep history in a database, and read it back as the stream it was.
- Read the log events, the meter and the traces, and find out why something failed.
- Test code that reads SNMP with no device and no network.

### Read

1. Tutorial: [9. Keep history](../tutorial/09-keep-history.md), and [Keep a durable store](../how-to/durability.md).
2. [Run as a service](../how-to/run-as-a-service.md), and the `samples/Service` program it describes.
3. [Add resilience](../how-to/resilience.md), [Scale, buffer and back-pressure](../how-to/scale-and-buffering.md) and
   [Scale an environment](../how-to/scale-an-environment.md).
4. [Diagnostics and log events](../reference/diagnostics.md), [Errors and exceptions](../reference/errors.md) and
   [Troubleshoot](../how-to/troubleshoot.md).
5. [Test SNMP code](../how-to/test-snmp-code.md), and [Serve the context over HTTP](../how-to/serve-over-http.md).

### Try it

**Exercise 6.1: Run it, and break it.** Run the lab's configuration as a worker service with its health check. Stop the
lab, and read what the health check, the status and the log say.

<details>
<summary>Hint</summary>

[Run as a service: The host](../how-to/run-as-a-service.md#1-the-host) and [Health](../how-to/run-as-a-service.md#5-health);
[Troubleshoot: Read the status](../how-to/troubleshoot.md#7-read-the-status).

</details>

**Exercise 6.2: Trip the breaker.** Give `core-2` a breaker, stop the lab, and catch the open circuit rather than
waiting out every timeout.

<details>
<summary>Hint</summary>

[Add resilience: The words, on one target](../how-to/resilience.md#1-the-words-on-one-target) and
[Catch an open circuit](../how-to/resilience.md#3-catch-an-open-circuit).

</details>

**Exercise 6.3: Keep an hour.** Keep the plane's samples in SQLite, and read back the last hour of `core-1`'s
`sysUpTime`.

<details>
<summary>Hint</summary>

[Keep a durable store: Keep the plane](../how-to/durability.md#2-keep-the-plane) and
[Read the history](../how-to/durability.md#3-read-the-history).

</details>

**Exercise 6.4: Test without a device.** Write a test for a method of yours that counts the ports that are down. Run it
once against a device served on loopback, and once against a target whose first two attempts go unanswered.

<details>
<summary>Hint</summary>

[Test SNMP code: Serve a fixture on loopback](../how-to/test-snmp-code.md#1-serve-a-fixture-on-loopback) and
[Control the agent](../how-to/test-snmp-code.md#2-control-the-agent).

</details>

### Check yourself

- Your service starts with the host, stops within its shutdown timeout, and reports its health.
- You can say what a retransmit is, what a breaker does, and where each word is said.
- You can find any failure from its log event id, and reproduce it without the device.

## Level 7: Serve and extend

**Stage:** Advanced. **Before it:** level 6.

### What you'll learn

- Serve a variable set as an agent, a twin that follows its target, and the plane as one twin per target.
- Send traps and informs, and receive them as a stream.
- Give communities and v3 users views of their own (VACM), and serve v3.
- Be an AgentX master that `snmpd`'s subagents register with, or a subagent of one.
- Compile MIB modules into types, and write decorators, exporters, stores and sources of your own.

### Read

1. Tutorial: [6. Serve and proxy](../tutorial/06-serve-and-proxy.md).
2. [Serve an agent](../how-to/serve-an-agent.md), [Send and receive traps and informs](../how-to/traps-and-informs.md),
   [Control access (VACM)](../how-to/access-control.md) and [Extend an agent with AgentX](../how-to/agentx.md).
3. [Use and author typed MIBs](../how-to/typed-mibs.md) and [MIBs as types](../reference/mibs-as-types.md).
4. [Channels and decorators](../concepts/channels-and-decorators.md), then
   [Write handlers and decorators](../how-to/handlers-and-decorators.md).
5. [Extend Fathom](../how-to/extend-fathom.md) and [Build a Dataflow graph](../how-to/dataflow.md).

### Try it

**Exercise 7.1: Be the device.** Serve a variable set of your own with a `sysName` and two interface rows, and read it
with `fathom table` or `Get-SnmpTable`.

<details>
<summary>Hint</summary>

[Serve an agent: Serve a set](../how-to/serve-an-agent.md#1-serve-a-set).

</details>

**Exercise 7.2: Say a link went down.** Send a `linkDown` trap and an inform to a receiver of your own, and print each
notification as it arrives.

<details>
<summary>Hint</summary>

[Send and receive traps and informs: Send a trap and receive it](../how-to/traps-and-informs.md#1-send-a-trap-and-receive-it)
and [Send an inform and know it arrived](../how-to/traps-and-informs.md#4-send-an-inform-and-know-it-arrived).

</details>

**Exercise 7.3: Two views.** Serve one agent that answers the community `ops` with everything and `audit` with the
`system` group only.

<details>
<summary>Hint</summary>

[Control access: Give two communities two different views](../how-to/access-control.md#1-give-two-communities-two-different-views).

</details>

**Exercise 7.4: Count the requests.** Write a channel decorator that counts the requests and the varbinds it sends, and
apply it to every channel the container mints.

<details>
<summary>Hint</summary>

[Write handlers and decorators: Write your own channel decorator](../how-to/handlers-and-decorators.md#2-write-your-own-channel-decorator)
and [Apply a decorator to every channel the container mints](../how-to/handlers-and-decorators.md#3-apply-a-decorator-to-every-channel-the-container-mints).

</details>

### Check yourself

- You can serve what you read, and know when a twin beats a second poll of the same device.
- You can say what VACM decides, and what a refusal looks like to the manager.
- You know where Fathom expects you to extend it, and which interface each extension implements.

## Go further

- The [API reference](../../api/index.md), and the [feature catalog](../reference/feature-catalog.md): every feature, and
  the page that teaches it.
- [Architecture](../reference/architecture.md) and [Design conventions](../reference/conventions.md), if you contribute.
- The [PowerShell path](powershell.md) and the [CLI path](cli.md): the same engine for the administrators you work with.
