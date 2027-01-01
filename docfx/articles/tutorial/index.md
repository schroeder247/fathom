# Tutorial: build a monitored environment

Ten steps that start where a program starts: a config, a host, and a device read by name. Each step adds
one idea on top, from one device to a whole environment that is watched, served, exported and kept; the last step
opens the layer underneath, for when you build on it directly. Every step runs on loopback against devices Fathom
serves itself, and the same code runs against a real environment by changing addresses. Every step's code is compiled
in `samples/Snippets/Tutorial`, one file per step, and its output is from a run against the devices below. The complete
programs that do the same things end to end are `samples/Tour`, `samples/Cookbook`, `samples/Configured` and
`samples/Service`, each with a README that says what it runs and how to run it. A C# developer who would rather start
from the parts and climb is served by the second track, [Tutorial: build with the parts](../parts/index.md).

## What you will build

```mermaid
flowchart LR
    S1["1–3: Read · Tree · MIBs"] --> S2["4–5: Tables · Watch"]
    S2 --> S3["6–7: YAML · Agents & Twins"]
    S3 --> S4["8–9: Templates · History"]
    S4 --> S5["10: Channels by hand"]
```

| Step | You will | The idea |
| --- | --- | --- |
| [1. Read a device](01-read-a-device.md) | name a device in a config and read it by name, then typed | the host is the front door |
| [2. The environment](02-the-environment.md) | describe three devices as one config and read them with one verb | the tree, the cascade |
| [3. Your MIBs](03-your-mibs.md) | configure a vendor's MIB, read its objects by name, compile it into C# types | the MIB is the vocabulary |
| [4. Walk a subtree and read a table](04-walk-and-tables.md) | walk `ifTable`, read it as rows, typed rows and your own row type, diff two variable sets | a walk is a stream; a table is rows |
| [5. Watch the environment](05-watch.md) | poll on a plan, query the stream with LINQ, read the status | monitors, the plane, rules |
| [6. Configure from a file](06-configure-from-a-file.md) | bind the same config from YAML; follow it live; discover targets | the config is the tree |
| [7. Serve and proxy](07-serve-and-proxy.md) | serve a set as an agent; serve the plane as twins; replay history | the other side of the same engine |
| [8. Export a template](08-export-a-template.md) | export a plan for Zabbix and a set for Prometheus | a plan is data |
| [9. Keep history](09-keep-history.md) | keep the stream in a database and read it back | the store is a sink |
| [10. Channels by hand](10-channels-by-hand.md) | build an exchange, a target and a channel yourself; read by OID | the layer under the host |

## Setup

Make a project as the [C# quickstart](../get-started/quickstart.md#0-a-project) does: a console project beside your checkout
that references `Fathom.Snmp.Environment`. A step that needs another project or package says so in its Prerequisites.

**Each step is a `Program.cs` of its own**, built from four parts in this order:

1. the `using` lines below, then any the step's Prerequisites add;
2. the Setup block below, which serves the three devices the whole tutorial reads;
3. the step's blocks, in the order the page shows them. Steps 4, 5, 7, 8 and 9 read step 2's environment, so they begin with
   step 2's [config](02-the-environment.md#the-config) and host blocks;
4. any `class` or `record` the page declares, last: C# wants types after the statements.

The `using` lines:

<!-- snippet: tutorial-index-usings -->
```csharp
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
```

The Setup block (lab-only scaffolding — you do not need to study the raw OIDs inside `Serve`; it runs three stand-in
switches on loopback so every step needs no hardware):

<!-- snippet: tutorial-index-setup -->
```csharp
static ISnmpListener Serve(string name, int port, int interfaces, int status = 1)
{
    var varbinds = new List<Varbind>
    {
        new(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString($"lab switch {name}")),
        new(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(123456)),
        new(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(name)),
        new(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(interfaces)),
        new(Oid.Parse("1.3.6.1.4.1.99999.7.2.1.3.1.1"), SnmpValue.Gauge32(4200)),   // a vendor's object, ACME-FAN-MIB (step 3)
        new(Oid.Parse("1.3.6.1.4.1.99999.7.2.1.3.1.2"), SnmpValue.Gauge32(3900)),
    };
    for (int i = 1; i <= interfaces; i++)
    {
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.1.{i}"), SnmpValue.Integer(i)));
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString($"eth{i - 1}")));
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.8.{i}"), SnmpValue.Integer(status)));      // ifOperStatus: 1 is up, 2 is down
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.10.{i}"), SnmpValue.Counter32((uint)(1000 * i + port))));
    }
    return SnmpVariableSet.From(varbinds, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, port), community: "public");
}

await using ISnmpListener core1 = Serve("core-1", 17161, interfaces: 2);
await using ISnmpListener core2 = Serve("core-2", 17162, interfaces: 3);
await using ISnmpListener edge1 = Serve("edge-1", 17163, interfaces: 1, status: 2);
```

The variable names are the same on every page: `config` (a `FathomConfig`), `fathom`
(a `FathomHost`), `environment` (an `FathomEnvironment`), `core` (an `IFathomTargetNode`), `channel`
(an `ISnmpChannel`), `mib` (an `SnmpMib`), `monitor` (an `FathomMonitor`), `plane` (an `FathomDataPlane`),
`sample` (an `SnmpVariableSample`). A page that builds a second one of anything gives it a name of its own.

## Next

[1. Read a device](01-read-a-device.md).
