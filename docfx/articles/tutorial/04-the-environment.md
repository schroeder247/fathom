<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# 4. The environment

Three devices are one tree: an environment of scopes, each of targets, each of variable branches. Every
node reads with the same verb, and the words a level says about cadence reach everything beneath it.

## Prerequisites

The [Setup](index.md#setup) block: `core-1`, `core-2` and `edge-1` served.

## The configuration

The fluent verbs write the one options graph, and a file says the same graph in the same words: the two tabs
below are one configuration ([step 8](08-configure-from-a-file.md) binds the file).

# [C#](#tab/csharp)

<!-- snippet: tutorial-the-environment-configuration -->
```csharp
FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
    .WithInterval(TimeSpan.FromSeconds(10)).WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1).WithStagger(TimeSpan.FromSeconds(4))
    .Scope("dc-a", scope => scope.WithInterval(TimeSpan.FromSeconds(5)).WithStagger(TimeSpan.FromSeconds(2))
        .Variable("system")
        .Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(2)))
        .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
        .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public").WithChannel(c => c.Timeout = TimeSpan.FromSeconds(1))))
    .Scope("dc-b", scope => scope
        .Target("edge-1", "127.0.0.1:17163", t => t.WithCommunity("public").Variable("system"))));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-the-environment-configuration -->
```yaml
Fathom:
  Environments:
    lab:
      Interval: 00:00:10                  # the environment's word
      Timeout: 00:00:02
      Retries: 1
      Stagger: 00:00:04
      Scopes:
        dc-a:
          Interval: 00:00:05
          Stagger: 00:00:02
          Variables:
            - OidPrefix: system
            - OidPrefix: ifTable
              Interval: 00:00:02          # the nearest word wins
          Targets:
            - { Name: core-1, Address: 127.0.0.1:17161, Community: public }
            - Name: core-2
              Address: 127.0.0.1:17162
              Community: public
              Channel: { Timeout: 00:00:01 }
        dc-b:
          Targets:
            - Name: edge-1
              Address: 127.0.0.1:17163
              Community: public
              Variables:
                - OidPrefix: system
```

---

A context realises the configuration; the environment is its tree:

<!-- snippet: tutorial-the-environment-context -->
```csharp
await using FathomContext context = FathomContext.From(configuration);
FathomEnvironment environment = context.Environments["lab"];
```

An environment is an address space; `WithInterval` is its cadence, `WithTimeout` the timeout, `WithRetries`
the retransmits, `WithStagger` the stagger across a level's children — every verb is its key, prefixed
`With`. A scope's `Variable` branches reach every target beneath it, added to the target's own. The nearest
word wins.

## The tree

<!-- snippet: tutorial-the-environment-tree -->
```csharp
foreach (IFathomScope scope in environment.Scopes)
    Console.WriteLine($"{scope.Name}: {string.Join(", ", scope.Targets.Select(t => t.Name))}");

IFathomTargetNode core = environment.Scopes["dc-a"]["core-1"];
Console.WriteLine($"{core.Target.Name} at {core.Target.EndPoint}, branches: {string.Join(", ", core.Variables.Select(b => b.Branch.Name))}");
```

Output:

```text
dc-a: core-1, core-2
dc-b: edge-1
core-1 at 127.0.0.1:17161, branches: system, ifTable
```

`environment.Targets["core-1"]` finds a target by name at any depth; `environment.Scopes["dc-a"]["core-1"]` walks
the path; `environment.Targets` is every target's record.

## One verb at any depth

A read on the environment is one read across everything beneath it, merged in the order the answers arrive,
each sample stamped with where it came from.

<!-- snippet: tutorial-the-environment-one-verb -->
```csharp
await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName"]))
    Console.WriteLine($"{sample.Scope}/{sample.Target}: {sample.Value}");
```

Output:

```text
dc-a/core-2: core-2
dc-b/edge-1: edge-1
dc-a/core-1: core-1
```

`Where` narrows to a scope with every verb still on it; the narrowed scope is a scope.

<!-- snippet: tutorial-the-environment-where -->
```csharp
IFathomScope cores = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));
await foreach (SnmpVariableSample sample in cores.GetAsync(["sysDescr"]))
    Console.WriteLine($"{sample.Target}: {sample.Value}");

SnmpVariableSetCollection systems = await environment.SnapshotAsync("system");
Console.WriteLine($"{systems.Count} sets; core-2 sysName.0 = {systems["core-2"].Get<string>("sysName")}");
```

Output:

```text
core-1: lab switch core-1
core-2: lab switch core-2
3 sets; core-2 sysName.0 = core-2
```

## The same tree from a container

Inside a container (`using Microsoft.Extensions.DependencyInjection;`) the one door is `AddFathom(snmp => …)`, or
`AddFathom()` over the host's configuration — the same words, from a file:

# [C#](#tab/csharp)

<!-- snippet: tutorial-the-environment-container -->
```csharp
await using ServiceProvider provider = new ServiceCollection()
    .AddFathom(snmp => snmp.Environments.Add("lab", lab => lab.Scope("dc-a", scope => scope
        .WithInterval(TimeSpan.FromSeconds(5))
        .Variable("system")
        .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public")))))
    .BuildServiceProvider();
FathomEnvironment environment = provider.GetRequiredService<FathomEnvironments>()["lab"];
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-the-environment-container -->
```yaml
Fathom:                                   # the host's configuration: AddFathom() binds this section
  Environments:
    lab:
      Scopes:
        dc-a:
          Interval: 00:00:05
          Variables: [ { OidPrefix: system } ]
          Targets: [ { Name: core-1, Address: 127.0.0.1:17161, Community: public } ]
```

---

## Next steps

[5. Watch the environment](05-watch.md): the same tree, polled on a plan.
