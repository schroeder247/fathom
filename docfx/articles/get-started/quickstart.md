# Quickstart: C#

Five minutes once the repository is built: name a device in a config, read it through its MIB's types, read a table, watch it. So that
nothing needs hardware, step 1 has Fathom serve the device itself on loopback; against a real switch you skip it and
put the switch's address in the config, and nothing else changes.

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

The config names the target — in code, or as the YAML a file says for the same thing:

# [C#](#tab/csharp)

<!-- snippet: quickstart-configuration -->
```csharp
FathomConfig config = new FathomConfig()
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

The host composes it, and the MIB says the type: `SNMPv2-MIB` defines `sysName` as text, so the read is a `string`:

<!-- snippet: quickstart-read-by-name -->
```csharp
await using FathomHost fathom = FathomHost.From(config);
IFathomTargetNode core1 = fathom.Environments.Targets["core-1"];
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
IReadOnlyDictionary<int, IfMib.IfEntry> ports = await fathom.Environments.Targets["core-1"].GetAsync(IfMib.IfTable);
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

The config's `Variables` say what is polled and how often (step 2 declared `sysUpTime` ahead for this step, while
on-demand reads work for any object). `Watch` subscribes to it, at any level: an environment's watch is every device
beneath it, and multiple readers observing the same object share one poll. `.Take(2)` is built into .NET 10's
`System.Linq` (no extra async LINQ package needed):

<!-- snippet: quickstart-watch -->
```csharp
await foreach (SnmpValueSample<TimeSpan> up in fathom.Environments.Watch(SnmpV2Mib.SysUpTime).Take(2))
    Console.WriteLine($"{up.Environment}/{up.Target} has been up {up.Value}");
```

Output:

```text
lab/core-1 has been up 00:20:34.5600000
lab/core-1 has been up 00:20:34.5600000
```

## 5. The same, in a host

Keep the lab agent from step 1 running in this program. Save the following as `appsettings.json`
beside `Program.cs` and run from that directory. This is the same target and poll as step 2.
The log level keeps the console focused on the result.

<!-- file: appsettings.json -->
```json
{
  "Logging": { "LogLevel": { "Default": "Warning" } },
  "Fathom": {
    "Environments": {
      "lab": {
        "Variables": [ { "Objects": [ "sysUpTime" ], "Interval": "2s" } ],
        "Targets": {
          "core-1": { "Address": "127.0.0.1:16161", "Community": "public" }
        }
      }
    }
  }
}
```

The Environment reference brings in `Microsoft.Extensions.Hosting`. If you reference it directly,
match the version for your target framework. Add these two imports at the top of `Program.cs`.

<!-- snippet: quickstart-host-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
```

Append the following block. `builder.Services.AddFathom()` reads the host's `Fathom` section.
For a writable layer and notification sender, see [Inject devices into an app](../how-to/inject-devices.md).
This read uses the target from the host's services so a missing configuration is visible.

<!-- snippet: quickstart-host -->
```csharp
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFathom();
using IHost host = builder.Build();
await host.StartAsync();
try
{
    FathomEnvironments environments = host.Services.GetRequiredService<FathomEnvironments>();
    Console.WriteLine(await environments.Targets["core-1"].GetAsync(SnmpV2Mib.SysName));
}
finally
{
    await host.StopAsync();
}
```

Output:

```text
core-1
```

## Next steps

- [Tutorial: build a monitored environment](../tutorial/index.md), ten steps from one device read by name to a service with history.
- [Tutorial: build with the parts](../parts/index.md), six steps from an `SnmpEngine` and a channel up to the tree, for the C# developer who builds on the layers directly.
- [Your MIBs](../tutorial/03-your-mibs.md): add your vendor's MIB to the config, read it by name, compile it into C# types.
- [Cookbook](../cookbook.md): every recipe, with the output of a run.
