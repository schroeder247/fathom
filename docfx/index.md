---
_layout: landing
---

# Fathom

**An SNMP SDK for .NET: the network as ordinary C#**, with a PowerShell module and a command line (`fathom`) on the
same engine.

*To fathom* — to measure the depth of, and to understand.

SNMP libraries hand you bytes and a manual. Fathom hands you the network as ordinary C#: a device is a
name you read, an environment is one tree you read at any depth with one verb and watch as one
stream, and the whole of it is one configuration. Manager and agent live in one engine, so every example on this
site runs on loopback with no hardware.

Name a device in a configuration — in code, or as the YAML a file says for the same thing:

# [C#](#tab/csharp)

<!-- snippet: index-configuration -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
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

A context realises it, and the device is read by name:

<!-- snippet: index-read-one-device -->
```csharp
await using FathomContext context = FathomContext.From(configuration);

SnmpVariableSet system = await context.Environments.Targets["core-1"].GetSubtreeAsync("system");
Console.WriteLine(system.Get<string>("sysName"));
Console.WriteLine(system.Get<string>("sysDescr"));
```

Output:

```text
core-1
Fathom lab core router
```

The device here is served by the same SDK, so the example runs with no hardware; in production `16161` is `161` on
a switch and this block, which opens `Program.cs`, is not needed:

<!-- snippet: index-device -->
```csharp
using System.Net;
using Fathom;
using Fathom.Snmp;

await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Fathom lab core router")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
```

## Where to go

| If you are… | Start at |
| --- | --- |
| new to SNMP | [SNMP in five minutes](articles/get-started/snmp-primer.md) |
| new here | [Overview](articles/overview.md), then [Install](articles/get-started/install.md) and a quickstart |
| coming from Net-SNMP | [Coming from Net-SNMP](articles/how-to/coming-from-net-snmp.md) |
| in **C#** | [Quickstart: C#](articles/get-started/quickstart.md) → [Tutorial: build a monitored environment](articles/tutorial/index.md) |
| at a **PowerShell** prompt | [Quickstart: PowerShell](articles/get-started/quickstart-powershell.md) → [Fathom for PowerShell](articles/powershell/index.md) |
| in a **shell** | [Quickstart: the CLI](articles/get-started/quickstart-cli.md) |
| running it as a service | [Run as a service](articles/how-to/run-as-a-service.md) · [Scale an estate](articles/how-to/scale-an-environment.md) |
| here for one task | [How-to guides](articles/how-to/compose-a-request.md) · [Cookbook](articles/cookbook.md) |
| after the ideas | [Concepts: the model](articles/concepts/model.md) |
| looking something up | [Glossary](articles/reference/glossary.md) · [The fluent surface](articles/reference/fluent-surface.md) · [Cmdlet reference](powershell/Fathom.md) · [API reference](api/index.md) |
| after a quick answer, or the project itself | the [wiki](https://github.com/schroeder247/fathom/wiki): [FAQ](https://github.com/schroeder247/fathom/wiki/FAQ) · [Releases](https://github.com/schroeder247/fathom/wiki/Releases) · [Roadmap](https://github.com/schroeder247/fathom/wiki/Roadmap) |

## Every example here runs

The code on this site is the code of the samples (`samples/Snippets`, `samples/Tour`, `samples/Cookbook`,
`samples/Configured`, `samples/Service`) and the tests, which run against agents Fathom serves on loopback in CI, and against real
net-snmp agents and a real Zabbix in the lab suite. The output shown under an example is what a run printed.

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).
It is provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors
are not liable for any outage, data loss or misconfiguration that results from using it. Try it against a
lab agent before you point it at production devices — a write (`Set-SnmpValue`, a SET from the SDK) changes a device's live configuration.
