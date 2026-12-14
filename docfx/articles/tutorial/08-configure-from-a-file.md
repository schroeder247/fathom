<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# 8. Configure from a file

The configuration of step 4 is the same words in a file. Any configuration provider binds it — YAML, JSON,
environment variables, a secrets directory — and the tree follows the file while it runs.

## Prerequisites

[Step 4](04-the-environment.md). .NET has no YAML provider: add the `Fathom.Snmp.Configuration` package for `AddYamlFile`, which
reads YAML as JSON is read (YAML 1.2, so any JSON document is a valid file). JSON needs nothing.

## The file

# [C#](#tab/csharp)

<!-- snippet: tutorial-configure-from-a-file-the-file -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Watch("counters", counters => counters.WithInterval(TimeSpan.FromSeconds(1)).WithObjects("sysUpTime", "ifInOctets.1"))
    .Environment("lab", lab => lab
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
  Watches:
    counters:
      Interval: 00:00:01
      Objects: [ sysUpTime, ifInOctets.1 ]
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

---

## Bind it

<!-- snippet: tutorial-configure-from-a-file-bind-it -->
```csharp
IConfiguration configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddYamlFile("fathom.yaml", optional: false, reloadOnChange: true).Build();

await using FathomContext context = FathomContext.From(configuration);   // a context over its Fathom section
// or, in a container:
await using ServiceProvider provider = new ServiceCollection().AddFathom(configuration).BuildServiceProvider();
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

# [C#](#tab/csharp)

<!-- snippet: tutorial-configure-from-a-file-discovery -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .Scope("switches", switches => switches
            .Discover("snmp://switches", service => service.WithCommunity("public")))   // Services:switches:snmp: [ ... ] in configuration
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

A target addressed by host name resolves through the same discovery before the tree composes, and again
when the host's addresses change.

## Every section

`Security` (USM users a target names), `Mibs`, `Identify`, `Policies`, `Environments` (each holding `Scopes`,
`Targets`, `Variables`, `Discover`, `Policies`, `Watches`, `Exempt`), `Channels` (named profiles, minted on
demand), `Receivers`, `Agents`, `Watches`, `Sinks`, `Api`, `Logging`, `Exchange`. Every word is a property of
`FathomConfiguration` and its sections, so IntelliSense on the fluent verbs is the reference for the file.

## Next steps

[9. Keep history](09-keep-history.md).
