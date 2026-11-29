# Quickstart: C#

Ten minutes: serve a device, read it by name, walk a table, watch it. Everything runs on loopback; swap
the address for a real switch's and nothing else changes.

## Prerequisites

- [Install](install.md): a project referencing `src/Fathom.Core/Fathom.Core.csproj`.
- `using Fathom; using Fathom.Snmp; using System.Net;` at the top of `Program.cs`.

## 1. A device to talk to

Fathom is an agent as well as a manager, so the device is two lines:

<!-- snippet: quickstart-device -->
```csharp
await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
    new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
    new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(18161)),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
```

## 2. Read it by name

The configuration names the target; the context composes it; the read is by MIB name.

<!-- snippet: quickstart-read-by-name -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));

using FathomContext context = FathomContext.From(configuration);
SnmpVariableSet read = await context.Environments.Targets["core-1"].ReadAsync(["sysName.0"]);
Console.WriteLine(read.Get<string>("sysName.0"));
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
await using SnmpMonitor monitor = context.Environments.Observe(new SnmpPollPlan(["sysName.0", "ifInOctets.1"], TimeSpan.FromSeconds(2)));
await foreach (SnmpVariableSample sample in monitor.Take(2))
    Console.WriteLine($"{sample.Environment}/{sample.Target} {sample.Object.Name} = {sample.Value}");
Console.WriteLine(monitor.Status);
```

Output:

```text
lab/core-1 sysName.0 = core-1
lab/core-1 ifInOctets.1 = 18161
SnmpPollStatus { Polls = 1, Answering = 1, Broken = 0, Ticks = 1, Failures = 0, LastTickAt = 11/29/2026 18:02:57 +00:00, LastDuration = 00:00:00.0012911, LastFailureAt = , LastFailure =  }
```

## 5. The same, in a host

Inside any host the host's configuration is the configuration: `AddSnmp()` binds the `Fathom` section of
`appsettings.json`, and what the configuration declares starts with the host. This step also needs the
`Microsoft.Extensions.Hosting` package and `using Microsoft.Extensions.DependencyInjection;` and
`using Microsoft.Extensions.Hosting;`.

<!-- snippet: quickstart-host -->
```csharp
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSnmp();
using IHost host = builder.Build();
await host.StartAsync();
SnmpEnvironments environments = host.Services.GetRequiredService<SnmpEnvironments>();
```

## Next steps

- [Tutorial: build a monitored environment](../tutorial/index.md), nine steps from one value to a service with history.
- [Cookbook](../cookbook.md): every recipe, with the output of a run.
