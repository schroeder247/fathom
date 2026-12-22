# Quickstart: C#

Five minutes once the repository is built: name a device in a configuration, read it through its MIB's types, read a table, watch it. So that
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

Empty `Program.cs` and start it with these lines:

<!-- snippet: quickstart-usings -->
```csharp
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
```

Each step below adds its block to the end of the file, and `dotnet run` prints the outputs shown. Port `16161` stands in for SNMP's own port,
161, which needs elevation to bind.

## 1. A device to talk to (lab only)

Fathom is an agent as well as a manager, so a stand-in switch is one statement. With a real device, skip this step:

<!-- snippet: quickstart-device -->
```csharp
await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(123456)),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(18161)),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
```

## 2. Read it

The configuration names the target — in code, or as the YAML a file says for the same thing:

# [C#](#tab/csharp)

<!-- snippet: quickstart-configuration -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .Variable("sysUpTime", up => up.WithInterval(TimeSpan.FromSeconds(2)))
        .Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: quickstart-configuration -->
```yaml
Fathom:
  Environments:
    lab:
      Variables:
        - Objects: [sysUpTime]
          Interval: 2s
      Targets:
        core-1:
          Address: 127.0.0.1:16161
          Community: public
```

---

The context composes it, and the MIB says the type: `SNMPv2-MIB` defines `sysName` as text, so the read is a `string`:

<!-- snippet: quickstart-read-by-name -->
```csharp
await using FathomContext context = FathomContext.From(configuration);
IFathomTargetNode core1 = context.Environments.Targets["core-1"];
string name = await core1.GetAsync(SnmpV2Mib.SysName);
Console.WriteLine(name);
```

Output:

```text
core-1
```

## 3. Read a table

A table is its rows, by index:

<!-- snippet: quickstart-walk-a-table -->
```csharp
IReadOnlyDictionary<int, IfMib.IfEntry> ports = await context.Environments.Targets["core-1"].GetAsync(IfMib.IfTable);
Console.WriteLine($"{ports.Count} row(s); port 1 is {ports[1].IfDescr}, {ports[1].IfInOctets} octets in");
```

Output:

```text
1 row(s); port 1 is eth0, 18161 octets in
```

The standard modules ship as types; a vendor's `.mib` file in your project becomes types too, once the
project has the generator's lines ([Install: compile your MIBs](install.md#compile-your-mibs)). To read by name instead, with no type:
`GetVariablesAsync(["sysName"])`.

## 4. Watch it

The configuration's `Variables` say what is polled and how often. `Watch` subscribes to it, at any level: an
environment's watch is every device beneath it, and watchers of one object share the one poll.

<!-- snippet: quickstart-watch -->
```csharp
await foreach (SnmpValueSample<TimeSpan> up in context.Environments.Watch(SnmpV2Mib.SysUpTime).Take(2))
    Console.WriteLine($"{up.Environment}/{up.Target} has been up {up.Value}");
```

Output:

```text
lab/core-1 has been up 00:20:34.5600000
lab/core-1 has been up 00:20:34.5600000
```

## 5. The same, in a host

Inside any host the host's configuration is the configuration: `AddFathom()` binds the `Fathom` section of
`appsettings.json` — step 2's configuration, the keys of its fathom.yaml tab written as JSON — and what the
configuration declares starts with the host. This step needs one more package,
`dotnet add package Microsoft.Extensions.Hosting`, and two more lines at the top of the file:

<!-- snippet: quickstart-host-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
```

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
