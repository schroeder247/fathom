# Dependency injection

Every registration call Fathom has, the package it is in, and what you can then inject. The idea behind it is in
[Composition](../concepts/composition.md); the steps are in
[Inject devices into an app](../how-to/inject-devices.md).

## The entry points

| Call | Package | Registers |
| --- | --- | --- |
| `services.AddSnmp(section)` or `AddSnmp(configure)` | `Fathom.Snmp.Hosting` | the engine, the channel, agent, receiver and sender factories, the MIB, every named target, agent and receiver as a keyed service |
| `services.AddFathom(...)` | `Fathom.Snmp.Environment` | everything `AddSnmp` does, then the tree, the plane, the watches and the health check |
| `builder.AddFathom()` on an `IHostApplicationBuilder` | `Fathom.Snmp.Environment` | `AddFathom` over the host's own `Fathom` section, and a `FathomHost` over the host |
| `FathomHost.From(...)` | `Fathom.Snmp.Environment` | a host of its own with `AddFathom` in it, for a script or a console program |

`AddFathom` calls `AddSnmp`, so an application calls one of them, not both.

## What you can inject

All of these are singletons, built when the host starts and disposed by the container.

| Service | From | What it is |
| --- | --- | --- |
| `SnmpEngine` | `AddSnmp` | the one owner of sockets and engine identity for the process |
| `ISnmpChannelFactory` | `AddSnmp` | `Create(name)` gives a declared target's channel |
| `ISnmpAgentHostFactory` | `AddSnmp` | `Create(name)` gives a declared agent's listener |
| `ISnmpNotificationReceiverFactory` | `AddSnmp` | `Create(name)` gives a declared receiver |
| `ISnmpNotificationSenderFactory` | `AddSnmpNotificationSender` | sends traps and informs |
| `SnmpMib` | `AddSnmp` | the MIB as it is now; resolved fresh each time, so it follows a reload |
| `MibTypes` / `MibTypesSource` | `AddSnmp` | compiled MIB type registrations (including runtime-compiled modules from `AddSnmpMibCompiler`) |
| `IOptionsMonitor<FathomConfig>` | `AddSnmp` | the config, followed as it reloads |
| `FathomMetrics` | `AddSnmp` | the wire's and the agents' instruments: [Monitor Fathom](../how-to/monitor-fathom.md) |
| `FathomEnvironmentMetrics` | `AddFathom` | the instruments of the polls, the tree, the plane and the sinks |
| `TimeProvider` | `AddSnmp` | the system clock, unless you registered another first |
| `FathomEnvironments` | `AddFathom` | the root of the tree; also as `IFathomScope`, `IFathomNode` and `ISnmpQueryable` |
| `FathomDataPlane` | `AddFathom` | everything the variables pull, as one stream; resolving it fails if nothing is polled |
| `FathomHost` | `builder.AddFathom()` | the Fathom host over this host |

## Keyed services: every name is a key

| Inject | Key | From |
| --- | --- | --- |
| `[FromKeyedServices("core-1")] ISnmpChannel` | a target's name | `AddSnmp` |
| `[FromKeyedServices("core-1")] IfMib.Client` | a target's name | `AddClient<T>()` on the builder, or `AddSnmpClient<T>()` |
| `IfMib.Client`, with no key | none: the one device declared with its client | `AddSnmpClient<T>(name, address)`; with none or several, an error says how to name one |
| `[FromKeyedServices("edge")] ISnmpListener` | an agent's name | `AddSnmp` |
| `[FromKeyedServices("traps")] ISnmpNotificationReceiver` | a receiver's name | `AddSnmp` |
| `[FromKeyedServices("core-1")] IFathomTargetNode` | a target's name | `AddFathom` |
| `[FromKeyedServices("lab")] IFathomEnvironment` or `FathomEnvironment` | an environment's name | `AddFathom` |

A keyed channel, listener, receiver, client or node is the container's: it follows the config across a
reload, and disposing one you resolved ends nothing, so an `await using` on it is harmless. A name the config
does not declare fails when it is resolved, with a message naming the config; the container cannot check a key
before then.

What a factory's `Create(name)` returns is yours to dispose instead, and so is the `Channel` of
`factory.Create<IfMib.Client>(name)`. Who owns what, type by type, is
[Lifetime and thread safety](../concepts/lifetime-and-thread-safety.md).

## What each add-on registers

| Call | Package | Adds |
| --- | --- | --- |
| `AddSnmpAgent(...)` | `Fathom.Snmp.Hosting` | an agent served with the host; returns a builder for `AddVacm`, `AddDecorator`, `AddAgentXMaster` |
| `AddSnmpTarget(...)` | `Fathom.Snmp.Hosting` | a declared target and its keyed channel |
| `AddSnmpNotificationReceiver(...)` | `Fathom.Snmp.Hosting` | a keyed notification receiver |
| `AddSnmpNotificationSender()` | `Fathom.Snmp.Hosting` | `ISnmpNotificationSenderFactory` |
| `AddSnmpClient<T>()` | `Fathom.Snmp.Hosting` | a module's typed client, keyed by target name |
| `AddSnmpChannelDecorator(...)` | `Fathom.Snmp.Hosting` | a channel decorator applied to created channels |
| `AddMibDirectory`, `AddMibModuleFile`, `AddMibModule` | `Fathom.Snmp.Hosting` | MIB sources beside the ones the `Mibs:` section names |
| `AddSnmpMibCompiler()` | `Fathom.Snmp.Mib.Runtime` | compiling MIB text into types at run time |
| `AddFathomSink<T>(create)` | `Fathom.Snmp.Hosting` | a sink kind of your own, named by `Kind:` in the `Sinks:` section |
| `AddFathomSecretStore(kind, add)` | `Fathom.Snmp.Hosting` | a secret store kind of your own over any configuration provider, named by `Kind:` in the `Secrets:` section |
| `AddFathomAzureKeyVault(client)` | `Fathom.Snmp.Secrets.AzureKeyVault` | the `azure-key-vault` secret store kind, signed in as the process is |
| `AddFathomHashiCorpVault(client)` | `Fathom.Snmp.Secrets.HashiCorpVault` | the `hashicorp-vault` secret store kind, signed in with a token, AppRole or Kubernetes |
| `AddFathomAwsSecretsManager(client)` | `Fathom.Snmp.Secrets.Aws` | the `aws-secrets-manager` secret store kind, signed in as the AWS SDK does |
| `AddFathomSystemSecrets()` | `Fathom.Snmp.Secrets.System` | the operating system's secret store kinds: `dpapi` on Windows, `keychain` on macOS, `secret-service` on Linux |
| `AddUnreadFathomSecrets()` | `Fathom.Snmp.Hosting` | composing to check a config only: secrets keep their form and store checks, and no store is asked |
| `AddFathomSection<T>(bind)` | `Fathom.Snmp.Hosting` | a section of your own under `Fathom:`, bound to your options and left out of the core's strict binding |
| `AddFathomSecretProtection(passphrase)` | `Fathom.Snmp.Hosting` | reading the protected secrets an export wrote; without it a protected secret is refused at start, never sent as it is |
| `AddFathomStore(database)` | `Fathom.Snmp.Store` | the `store` sink over an EF Core database |
| `AddFathomAnalysis()` | `Fathom.Snmp.Analysis` | the `spikes` sink |
| `AddSnmpAgentX`, `AddSnmpAgentXMaster`, `AddSnmpAgentXSubagent` | `Fathom.Snmp.AgentX` | AgentX from the `AgentX:` section, a master, or a subagent |
| `services.AddHealthChecks().AddFathom(...)` | `Fathom.Snmp.Environment` | the `fathom` check with your tags, failure status or timeout |
| `endpoints.MapFathom(path)` | `Fathom.Snmp.AspNetCore` | the HTTP routes over the host |

## Config sources

These go on an `IConfigurationBuilder`, before the services are built.

| Call | Package | Reads |
| --- | --- | --- |
| `AddFathomConfig(path)` | `Fathom.Snmp.Configuration` | a `fathom.yaml`, reloaded when it changes |
| `AddYamlFile(path)`, `AddYamlStream(stream)` | `Fathom.Snmp.Configuration` | any YAML as config |

## Replace a default

The defaults are registered with `TryAdd`, so a registration of your own made **before** `AddSnmp` or `AddFathom`
wins.

| To change | Register first |
| --- | --- |
| The clock, in a test | `TimeProvider` |
| The wire, in a test | `ISnmpExchange` |
| Where USM users come from | `IUsmUserStore` |
| How secrets are decrypted | `IFathomSecretProtector` (or call `AddFathomSecretProtection`) |

To change one target's channel, use a decorator, not a replacement
([Write handlers and decorators](../how-to/handlers-and-decorators.md)).

## Next steps

- [Composition](../concepts/composition.md).
- [Test SNMP code](../how-to/test-snmp-code.md).
- [Extend Fathom](../how-to/extend-fathom.md).
