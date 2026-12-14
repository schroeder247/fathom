<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Quickstart: C#

Ten minutes: serve a device, read it by name, walk a table, watch it. Everything runs on loopback; swap
the address for a real switch's and nothing else changes.

## Prerequisites

- [Install](install.md): a project referencing `src/Fathom.Snmp.Core/Fathom.Snmp.Core.csproj`.
- `using Fathom; using Fathom.Snmp; using System.Net;` at the top of `Program.cs`.

## 1. A device to talk to

Fathom is an agent as well as a manager, so the device is two lines:

<!-- snippet: quickstart-device -->
```csharp
await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(18161)),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
```

## 2. Read it by name

The configuration names the target — in code, or as the YAML a file says for the same thing:

# [C#](#tab/csharp)

<!-- snippet: quickstart-configuration -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: quickstart-configuration -->
```yaml
Fathom:
  Environments:
    lab:
      Targets:
        - Name: core-1
          Address: 127.0.0.1:16161
          Community: public
```

---

The context composes it, and the read is by MIB name — `sysName` is the scalar's one instance, `sysName.0`:

<!-- snippet: quickstart-read-by-name -->
```csharp
await using FathomContext context = FathomContext.From(configuration);
SnmpVariableSet read = await context.Environments.Targets["core-1"].ReadAsync(["sysName"]);
Console.WriteLine(read.Get<string>("sysName"));
```

Output:

```text
core-1
```

## 3. Walk a table

<!-- snippet: quickstart-walk-a-table -->
```csharp
SnmpTable ifTable = await context.Environments.Targets["core-1"].TableAsync("ifTable");
Console.WriteLine($"{ifTable.Count} row(s); first ifDescr = {ifTable[0]["ifDescr"].As<string>()}");
```

Output:

```text
1 row(s); first ifDescr = eth0
```

## 4. Watch it

A plan is what to poll and how often; every level of the tree may refine it. `Observe` starts the polls;
the monitor is the stream.

<!-- snippet: quickstart-watch -->
```csharp
await using FathomMonitor monitor = context.Environments.Observe(new FathomPollPlan(["sysName", "ifInOctets.1"], TimeSpan.FromSeconds(2)));
await foreach (SnmpVariableSample sample in monitor.Take(2))
    Console.WriteLine($"{sample.Environment}/{sample.Target} {sample.Object.Name} = {sample.Value}");
Console.WriteLine(monitor.Status);
```

Output:

```text
lab/core-1 sysName.0 = core-1
lab/core-1 ifInOctets.1 = 18161
FathomPollStatus { Polls = 1, Answering = 1, Broken = 0, Ticks = 1, Failures = 0, LastTickAt = 11/30/2026 16:01:15 +00:00, LastDuration = 00:00:00.0014340, LastFailureAt = , LastFailure =  }
```

## 5. The same, in a host

Inside any host the host's configuration is the configuration: `AddFathom()` binds the `Fathom` section of
`appsettings.json` — step 2's configuration, the keys of its fathom.yaml tab written as JSON — and what the
configuration declares starts with the host. This step also needs the
`Microsoft.Extensions.Hosting` package and `using Microsoft.Extensions.DependencyInjection;` and
`using Microsoft.Extensions.Hosting;`.

<!-- snippet: quickstart-host -->
```csharp
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFathom();
using IHost host = builder.Build();
await host.StartAsync();
FathomEnvironments environments = host.Services.GetRequiredService<FathomEnvironments>();
```

## Next steps

- [Tutorial: build a monitored environment](../tutorial/index.md), nine steps from one value to a service with history.
- [Cookbook](../cookbook.md): every recipe, with the output of a run.
