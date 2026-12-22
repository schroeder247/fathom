# Quickstart: C#

Five minutes once the repository is built: name a device in a configuration, read it by name through the context, walk a table, watch it. So that
nothing needs hardware, step 1 has Fathom serve the device itself on loopback; against a real switch you skip it and
put the switch's address in the configuration, and nothing else changes.

## Prerequisites

- The .NET 11 SDK, and a checkout of the repository ([Install: build from source](install.md#build-from-source)).
- No SNMP knowledge is assumed beyond [SNMP in five minutes](snmp-primer.md).

## 0. A project

Beside your checkout of `fathom`, make a console project and reference the environment layer, which brings the layers
beneath it:

```bash
dotnet new console -n FirstRead
cd FirstRead
dotnet add reference ../fathom/src/Fathom.Snmp.Environment/Fathom.Snmp.Environment.csproj
```

Empty `Program.cs` and start it with `using System.Net; using Fathom; using Fathom.Snmp;`. Each step below adds its
block to the end of the file, and `dotnet run` prints the outputs shown. Port `16161` stands in for SNMP's own port,
161, which needs elevation to bind.

## 1. A device to talk to (lab only)

Fathom is an agent as well as a manager, so a stand-in switch is one statement. With a real device, skip this step:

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
        core-1:
          Address: 127.0.0.1:16161
          Community: public
```

---

The context composes it, and the read is by MIB name — `sysName` is the scalar's one instance, `sysName.0`:

<!-- snippet: quickstart-read-by-name -->
```csharp
await using FathomContext context = FathomContext.From(configuration);
SnmpVariableSet read = await context.Environments.Targets["core-1"].GetVariablesAsync(["sysName"]);
Console.WriteLine(read.Get<string>("sysName"));
```

Output:

```text
core-1
```

## 3. Walk a table

<!-- snippet: quickstart-walk-a-table -->
```csharp
SnmpTable ifTable = await context.Environments.Targets["core-1"].GetTableAsync("ifTable");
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

- [Tutorial: build a monitored environment](../tutorial/index.md), ten steps from one device read by name to a service with history.
- [Tutorial: build with the parts](../parts/index.md), six steps from an `SnmpEngine` and a channel up to the tree, for the C# developer who builds on the layers directly.
- [Your MIBs](../tutorial/03-your-mibs.md): add your vendor's MIB to the configuration, read it by name, compile it into C# types.
- [Cookbook](../cookbook.md): every recipe, with the output of a run.
