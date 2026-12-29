# 6. Configure from a file

The config of [step 2](02-the-environment.md) is the same words in a file. Any configuration provider binds it — YAML, JSON,
environment variables, a secrets directory — and the tree follows the file while it runs.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines, then these:

<!-- snippet: tutorial-configure-from-a-file-usings -->
```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
```

.NET has no YAML provider, so reference `Fathom.Snmp.Configuration` for `AddYamlFile`, which reads YAML as JSON is read
(YAML 1.2, so any JSON document is a valid file). JSON needs nothing.

```bash
dotnet add reference ../fathom/src/Fathom.Snmp.Configuration/Fathom.Snmp.Configuration.csproj
```

## The file

Save the YAML tab as `fathom.yaml` beside `Program.cs`. The C# tab is the same config with no file.

# [C#](#tab/csharp)

<!-- snippet: tutorial-configure-from-a-file-the-file -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab
        .Variable("sysUpTime", counters => counters.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromSeconds(1)))
        .WithInterval(TimeSpan.FromSeconds(10))         // the environment's word
        .WithStagger(TimeSpan.FromSeconds(4))
        .WithTimeout(TimeSpan.FromSeconds(2))
        .WithRetries(1)
        .Scope("dc-a", dc => dc
            .WithInterval(TimeSpan.FromSeconds(5))
            .WithStagger(TimeSpan.FromSeconds(2))
            .Variable("system")
            .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromSeconds(2)))   // the deepest word wins
            .Target("core-1", "127.0.0.1:17161", core1 => core1.WithCommunity("public"))
            .Target("core-2", "127.0.0.1:17162", core2 => core2
                .WithCommunity("public")
                .WithChannel(channel => channel.WithTimeout(TimeSpan.FromSeconds(1)))))
        .Scope("dc-b", dc => dc
            .Target("edge-1", "127.0.0.1:17163", edge1 => edge1.WithCommunity("public").Variable("system"))));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-configure-from-a-file-the-file -->
```yaml
Fathom:
  Environments:
    lab:
      Interval: 00:00:10        # the environment's word
      Stagger: 00:00:04
      Timeout: 00:00:02
      Retries: 1
      Variables:                # what every target in lab pulls, at its own cadence
        - { Objects: [ sysUpTime, ifInOctets.1 ], Interval: 00:00:01 }
      Scopes:
        dc-a:
          Interval: 00:00:05
          Stagger: 00:00:02
          Variables:
            - Objects: [system]
            - Objects: [ifTable]
              Interval: 00:00:02          # the deepest word wins
          Targets:
            core-1:
              Address: 127.0.0.1:17161
              Community: public
            core-2:
              Address: 127.0.0.1:17162
              Community: public
              Channel:
                Timeout: 00:00:01
        dc-b:
          Targets:
            edge-1:
              Address: 127.0.0.1:17163
              Community: public
              Variables:
                - Objects: [system]
```

---

## Bind it

The program reads the file from the folder it runs in, so the project copies it there at each build:

```xml
<ItemGroup>
  <None Update="fathom.yaml" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

<!-- snippet: tutorial-configure-from-a-file-bind-it -->
```csharp
IConfiguration file = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddYamlFile("fathom.yaml", optional: false, reloadOnChange: true).Build();

await using FathomHost fathom = FathomHost.From(file);   // a host over its Fathom section
// or, in a container:
await using ServiceProvider provider = new ServiceCollection().AddFathom(file).BuildServiceProvider();
FathomEnvironment environment = provider.GetRequiredService<FathomEnvironments>()["lab"];
```

In a host, `AddFathom()` with no section binds the host's own `Fathom` section: `appsettings.json`,
environment variables (`Fathom__Environments__lab__Scopes__dc-a__Interval`), the command line, an `AddKeyPerFile` secrets
directory, layered as the host layers them.

The binder is strict: a key the graph does not have stops the start, naming the key.

```text
'ErrorOnUnknownConfiguration' was set on the provided BinderOptions, but the following properties were not found on the instance of Fathom.FathomScopeOptions: 'Intervl'
```

## The cascade, seen

What one plan becomes at every leaf, from the deeper four-level tree in `samples/Configured`
(`samples/Configured/environment.yaml`, which adds `east`/`west` scopes and tighter timeouts):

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

# [C#](#tab/csharp)

<!-- snippet: tutorial-configure-from-a-file-discovery -->
```csharp
FathomConfig discovered = new FathomConfig()
    .Environment("lab", lab => lab
        .Scope("switches", switches => switches
            .Discover("snmp://switches", service => service.WithCommunity("public")))   // Services:switches:snmp: [ ... ] in config
        .Scope("campus", campus => campus
            .Discover("10.20.0.0/24", sweep => sweep.WithCommunity("public"))));        // a sweep: a target per host address
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-configure-from-a-file-discovery -->
```yaml
Fathom:
  Environments:
    lab:
      Scopes:
        switches:
          Discover:
            Service: snmp://switches       # Services:switches:snmp: [ ... ] in configuration
            Community: public
        campus:
          Discover:
            Service: 10.20.0.0/24          # a sweep: a target per host address
            Community: public
```

---

The `campus` scope [scans its network](../reference/network-requirements.md#what-scans-a-network): every read or poll over
it asks all 254 addresses, the empty ones too. Name only a network you are responsible for.

`snmp://switches` resolves through .NET service discovery (`Microsoft.Extensions.ServiceDiscovery`) from the `Services:`
configuration section. A target addressed by host name resolves through the same discovery before the tree composes, and
again when the host's addresses change.

## Every section

`Security` (USM users a target names), `Secrets`, `Mibs`, `Identify`, `Policies`, `Resilience`, `Environments` (each holding `Scopes`,
`Targets`, `Variables`, `Discover`, `Policies`, `Exempt`), `Targets` (devices without an environment:
the `default` one's), `Receivers`, `Agents`, `Watches`, `Sinks`, `Api`, `Logging`, `Telemetry`, `Exchange`. Every word is a property of
`FathomConfig` and its sections, so IntelliSense on the fluent verbs is the reference for the file.

## Next steps

[7. Serve and proxy](07-serve-and-proxy.md): the other side of the same engine.
