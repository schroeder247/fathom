# 8. Configure from a file

The configuration of step 4 is the same words in a file. Any configuration provider binds it — YAML, JSON,
environment variables, a secrets directory — and the tree follows the file while it runs.

## Prerequisites

[Step 4](04-the-environment.md). A YAML provider is not in the framework; the samples carry a small
`AddYamlFile` over YamlDotNet (`src/Fathom.Cli/YamlConfiguration.cs`, linked into each sample project); JSON needs nothing.

## The file

```yaml
Fathom:
  Watches:
    counters:
      Interval: 00:00:01
      Objects: [ sysUpTime.0, ifInOctets.1 ]
  Environments:
    lab:
      Interval: 00:00:10        # the environment's word
      Stagger: 00:00:04
      Timeout: 00:00:02
      Retries: 1
      Scopes:
        dc-a:
          Interval: 00:00:05
          Stagger: 00:00:02
          Variables:
            - OidPrefix: system
            - OidPrefix: ifTable
              Interval: 00:00:02          # the deepest word wins
          Targets:
            - Name: core-1
              Address: 127.0.0.1:17161
              Community: public
            - Name: core-2
              Address: 127.0.0.1:17162
              Community: public
              Channel:
                Timeout: 00:00:01
        dc-b:
          Targets:
            - Name: edge-1
              Address: 127.0.0.1:17163
              Community: public
              Variables:
                - OidPrefix: system
```

## Bind it

<!-- snippet: tutorial-configure-from-a-file-bind-it -->
```csharp
IConfiguration configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddYamlFile("fathom.yaml").Build();

using FathomContext context = FathomContext.From(configuration.GetSection("Fathom"));   // a context over the section
// or, in a container:
await using ServiceProvider provider = new ServiceCollection().AddSnmp(configuration.GetSection("Fathom")).BuildServiceProvider();
SnmpEnvironment environment = provider.GetRequiredService<SnmpEnvironments>()["lab"];
```

In a host, `AddSnmp()` with no section binds the host's own `Fathom` section: `appsettings.json`,
environment variables (`Fathom__Environments__lab__Scopes__dc-a__Interval`), the command line, an `AddKeyPerFile` secrets
directory, layered as the host layers them.

The binder is strict: a key the graph does not have stops the start, naming the key.

```text
'ErrorOnUnknownConfiguration' was set on the provided BinderOptions, but the following properties were not found on the instance of Fathom.SnmpScopeOptions: 'Intervl'
```

## The cascade, seen

What one plan becomes at every leaf, from `samples/Configured`:

```text
asked: every 10s, timeout 5s, retries 3, 4 objects
lab/east/dc-a/core-1/system            every    1s  timeout  0.5s  retries 1  objects 2
lab/east/dc-a/core-1/ifTable           every  0.5s  timeout  0.5s  retries 1  objects 2
lab/east/dc-a/core-2/system            every    3s  timeout  0.5s  retries 1  objects 2
lab/west/edge-1/system                 every    2s  timeout    1s  retries 1  objects 2
```

## The tree follows the file

Save the file and the options re-bind; the environment composes itself again, keeping every node whose
words did not change, with its poll untouched; a reader attached to the plane sees a new target's samples
on the stream it already holds. Discovery follows the same way.

```yaml
Fathom:
  Environments:
    lab:
      Scopes:
        switches:
          Discover:
            Service: snmp://switches       # Services:switches:snmp: [ ... ] in configuration, or DNS SRV _snmp._udp.switches
            Community: public
        campus:
          Discover:
            Service: 10.20.0.0/24          # a sweep: a target per host address
            Community: public
```

A target addressed by host name resolves through the same discovery before the tree composes, and again
when the host's addresses change.

## Every section

`Security` (USM users a target names), `Mibs`, `Identify`, `Policies`, `Environments` (each holding `Scopes`,
`Targets`, `Variables`, `Discover`, `Policies`, `Watches`, `Exempt`), `Channels` (named profiles, minted on
demand), `Receivers`, `Agents`, `Watches`, `Sinks`, `Api`, `Logging`, `Exchange`. Every word is a property of
`FathomConfiguration` and its sections, so IntelliSense on the fluent verbs is the reference for the file.

## Next steps

[9. Keep history](09-keep-history.md).
