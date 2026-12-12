---
_layout: landing
---

# Fathom

**An enterprise SNMP SDK for .NET.**

*To fathom* — to measure the depth of, and to understand.

SNMP libraries hand you bytes and a manual. Fathom hands you the network as ordinary C#: a device is a
channel you read by name, an estate is one tree you read at any depth with one verb and watch as one
stream, and the whole of it is one configuration. Manager and agent live in one engine, so every example on this
site runs on loopback with no hardware.

Read one device by name. The device here is served by the same SDK; in production `16161` is `161` on a
switch.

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

The configuration names it — in code, or as the YAML a file says for the same thing:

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
        - Name: core-1
          Address: 127.0.0.1:16161
          Community: public
```

---

The context realises it, and the read is by name:

<!-- snippet: index-read-one-device -->
```csharp
await using FathomContext context = FathomContext.From(configuration);

SnmpVariableSet system = await context.Environments.Targets["core-1"].SnapshotAsync("system");
Console.WriteLine(system.Get<string>("sysName"));
Console.WriteLine(system.Get<string>("sysDescr"));
```

Output:

```text
core-1
Fathom lab core router
```

## Where to go

| If you are… | Start at |
| --- | --- |
| new here | [Overview](articles/overview.md), then [Install](articles/get-started/install.md) and a quickstart |
| learning, from the basics to the most advanced | [Learn Fathom](articles/learn/index.md): one path for C#, one for PowerShell, one for the CLI, in levels with exercises |
| in **C#** | [Quickstart: C#](articles/get-started/quickstart.md) → [Learn Fathom in C#](articles/learn/csharp.md) |
| at a **PowerShell** prompt | [Quickstart: PowerShell](articles/get-started/quickstart-powershell.md) → [Learn Fathom for PowerShell](articles/learn/powershell.md) |
| in a **shell** | [Quickstart: the CLI](articles/get-started/quickstart-cli.md) → [Learn the fathom command line](articles/learn/cli.md) |
| used to **Net-SNMP** | [Coming from Net-SNMP](articles/learn/coming-from-net-snmp.md) |
| running it as a service | [Run as a service](articles/how-to/run-as-a-service.md) · [Scale an estate](articles/how-to/scale-an-environment.md) |
| here for one task | [How-to guides](articles/how-to/compose-a-request.md) · [Cookbook](articles/cookbook.md) |
| after the ideas | [Concepts: the model](articles/concepts/model.md) |
| looking something up | [The fluent surface](articles/reference/fluent-surface.md) · [Cmdlet reference](powershell/Fathom.md) · [API reference](api/index.md) |

## Every example here runs

The code on this site is the code of the samples (`samples/Snippets`, `samples/Tour`, `samples/Cookbook`,
`samples/Configured`, `samples/Service`) and the tests, which run against agents Fathom serves on loopback in CI, and against real
net-snmp agents and a real Zabbix in the lab suite. The output shown under an example is what a run printed.

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).
It is provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors
are not liable for any outage, data loss or misconfiguration that results from using it. Try it against a
lab agent before you point it at production devices — a write (`Set-SnmpValue`, a SET from the SDK) changes a device's live configuration.
