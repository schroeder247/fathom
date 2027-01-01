---
_layout: landing
---

<div class="fathom-hero">
<img src="images/fathom.svg" alt="" class="fathom-hero-mark" />
<h1>Fathom</h1>
<p class="fathom-tagline">An SNMP SDK for .NET: the network as ordinary C#</p>
<p class="fathom-lede">Read, watch and serve network devices over SNMP v1, v2c and v3, by name instead of by number. One engine, three ways to use it: a C# SDK, a PowerShell module and the <code>fathom</code> command line.</p>
<p>
<a class="btn btn-primary btn-lg" href="articles/get-started/install.md">Get started</a>
<a class="btn btn-outline-secondary btn-lg" href="articles/get-started/snmp-primer.md">New to SNMP? Five minutes</a>
</p>
</div>

## Pick how you work

<div class="row row-cols-1 row-cols-md-3 g-3 fathom-cards">
<div class="col"><div class="card h-100"><div class="card-body">
<h3 class="card-title">C#</h3>
<p class="card-text">Reference the SDK, name a device in a config, read it. Then inject devices into an app or run a monitoring service.</p>
<a class="stretched-link" href="articles/get-started/quickstart.md">Quickstart: C#</a>
</div></div></div>
<div class="col"><div class="card h-100"><div class="card-body">
<h3 class="card-title">PowerShell</h3>
<p class="card-text">Cmdlets that return objects: get a value, walk a table, send a trap, watch a device from a prompt or a script.</p>
<a class="stretched-link" href="articles/get-started/quickstart-powershell.md">Quickstart: PowerShell</a>
</div></div></div>
<div class="col"><div class="card h-100"><div class="card-body">
<h3 class="card-title">Command line</h3>
<p class="card-text">One self-contained <code>fathom</code> binary: get, walk, set and watch from any shell, with names from the MIB.</p>
<a class="stretched-link" href="articles/get-started/quickstart-cli.md">Quickstart: the CLI</a>
</div></div></div>
</div>

Each quickstart takes about five minutes and needs no hardware: Fathom serves its own lab device on loopback.
Coming from `snmpget` and `snmpwalk`? See [Coming from Net-SNMP](articles/how-to/coming-from-net-snmp.md).

## What you can do with it

- **Read with the MIB's own types**. Every MIB compiles to C# types, so `SnmpV2Mib.SysName` is a `string` and `IfMib.IfTable` is rows with properties, not OIDs and bytes. [Read a device](articles/tutorial/01-read-a-device.md)
- **Describe the network once**. Devices, sites and credentials in one config, in code or in a `fathom.yaml`. [The environment](articles/tutorial/02-the-environment.md)
- **Use the same verbs at every level**. What reads one device reads a site or the whole environment. [One set of verbs, at every level](articles/concepts/every-level.md)
- **Watch it**. Poll what you name and get every device as one stream you can filter, alert on and store. [Watch the environment](articles/tutorial/05-watch.md)
- **Receive and send traps**. Traps and informs, v1 to v3. [Traps and informs](articles/how-to/traps-and-informs.md)
- **Serve an agent**. Answer SNMP from your own program, or stand in for a device in a test. [Serve an agent](articles/how-to/serve-an-agent.md)
- **Run it as a service**. Deploy, monitor, harden and scale. [Deploy Fathom](articles/how-to/deploy.md)

## Get in with C#

**1. Reference the SDK.** Fathom is not on nuget.org yet, so reference the project from a checkout
([Install](articles/get-started/install.md) has the other ways). `Fathom.Snmp.Environment` brings the layers beneath it:

```bash
dotnet new console -n FirstRead
cd FirstRead
dotnet add reference ../fathom/src/Fathom.Snmp.Environment/Fathom.Snmp.Environment.csproj
```

Empty `Program.cs` and start it with these lines; each block below goes under the one before it:

<!-- snippet: index-usings -->
```csharp
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
```

**2. Give it a device.** With no switch to hand, the same SDK serves one on your own machine. Against a real switch, leave
this block out and use the switch's address and port 161 in the next:

<!-- snippet: index-device -->
```csharp
await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Fathom lab core router")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
```

**3. Name the device in a config**, in code or as the YAML a file says for the same thing:

# [C#](#tab/csharp)

<!-- snippet: index-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: index-configuration -->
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

**4. Open a host and read the device by its name.** `FathomHost` is the front door: it takes the
config and gives you every device in it. `SnmpV2Mib.SysName` comes from the MIB, compiled to a C# type, so the
read returns a `string` with no OID and no cast:

<!-- snippet: index-read-one-device -->
```csharp
await using FathomHost fathom = FathomHost.From(config);
IFathomTargetNode core1 = fathom.Environments.Targets["core-1"];

string name = await core1.GetAsync(SnmpV2Mib.SysName);                 // typed by the MIB: a string, not bytes
string description = await core1.GetAsync(SnmpV2Mib.SysDescr);
Console.WriteLine($"{name}: {description}");
```

Output:

```text
core-1: Fathom lab core router
```

**5. Ask every device the same thing.** The same `GetAsync` works one level up: on a scope or on the whole
environment it returns the answer of each device, by name
([One set of verbs, at every level](articles/concepts/every-level.md)):

<!-- snippet: index-read-every-device -->
```csharp
IReadOnlyDictionary<string, string> names = await fathom.Environments.GetAsync(SnmpV2Mib.SysName);
foreach ((string target, string sysName) in names) Console.WriteLine($"{target} = {sysName}");
```

Output:

```text
core-1 = core-1
```

**In an application that already has a host**, there is no Fathom host to open. `AddFathom` reads the same
config from the host's `Fathom` section, and a device is injected by its name. This is a program of its own, with
the `Microsoft.Extensions.Hosting` package:

<!-- snippet: index-host-usings -->
```csharp
using Fathom;
using Fathom.Mibs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
```

<!-- snippet: index-in-an-application -->
```csharp
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.AddFathom();                                  // the Fathom section of the host's configuration
builder.Services.AddSingleton<Inventory>();

IHost host = builder.Build();
```

<!-- snippet: index-inject-a-device -->
```csharp
public sealed class Inventory([FromKeyedServices("core-1")] IFathomTargetNode core)
{
    public async Task<string> NameAsync() => await core.GetAsync(SnmpV2Mib.SysName);
}
```

From here: the [C# quickstart](articles/get-started/quickstart.md) goes on to tables and watching, and
[Inject devices into an app](articles/how-to/inject-devices.md) covers the application path.

## Find your way

| You want to | Go to |
| --- | --- |
| Learn it step by step (top down: config & host) | [Tutorial: build a monitored environment](articles/tutorial/index.md) · [PowerShell, step by step](articles/powershell/index.md) |
| Learn it step by step (bottom up: engine & channels) | [Tutorial: build with the parts](articles/parts/index.md) · [The layers](articles/concepts/layers.md) |
| Understand the ideas | [Overview](articles/overview.md) · [Concepts: the model](articles/concepts/model.md) |
| Do one task | [How-to guides](articles/how-to/compose-a-request.md) · [Cookbook](articles/cookbook.md) |
| Run it as a service | [Deploy](articles/how-to/deploy.md) · [Monitor](articles/how-to/monitor-fathom.md) · [Harden](articles/how-to/harden-a-deployment.md) · [Troubleshoot](articles/how-to/troubleshoot.md) |
| Look something up | [Glossary](articles/reference/glossary.md) · [The config file](articles/reference/config-file.md) · [Cmdlet reference](powershell/Fathom.md) · [API reference](api/index.md) |
| Know what to expect | [Compatibility and support](articles/reference/compatibility-and-support.md) · [Limits and known issues](articles/reference/limits-and-known-issues.md) |
| Ask, or follow the project | [FAQ](https://github.com/schroeder247/fathom/wiki/FAQ) · [Releases](https://github.com/schroeder247/fathom/wiki/Releases) · [Roadmap](https://github.com/schroeder247/fathom/wiki/Roadmap) |

## Every example here runs

The code on this site is the code of the samples (`samples/Snippets`, `samples/Tour`, `samples/Cookbook`,
`samples/Configured`, `samples/Service`) and the tests, which run against agents Fathom serves on loopback in CI, and against real
net-snmp agents and a real Zabbix in the lab suite. The output shown under an example is what a run printed.

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).
It is provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors
are not liable for any outage, data loss or misconfiguration that results from using it. Try it against a
lab agent before you point it at production devices — a write (`Set-SnmpValue`, a SET from the SDK) changes a device's live config.
