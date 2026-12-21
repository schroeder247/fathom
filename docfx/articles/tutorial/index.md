# Tutorial: build a monitored environment

Ten steps that start where a program starts: a configuration, a context, and a device read by name. Each step adds
one idea on top, from one device to a whole environment that is watched, served, exported and kept; the last step
opens the layer underneath, for when you build on it directly. Every step runs on loopback against devices Fathom
serves itself, and the same code runs against a real environment by changing addresses. Every step's code is compiled
in `samples/Snippets/Tutorial`, one file per step, and its output is from a run against the devices below. The complete
programs that do the same things end to end are `samples/Tour`, `samples/Cookbook`, `samples/Configured` and
`samples/Service`, each with a README that says what it runs and how to run it. A C# developer who would rather start
from the parts and climb is served by the second track, [Tutorial: build with the parts](../parts/index.md).

## What you will build

| Step | You will | The idea |
| --- | --- | --- |
| [1. Read a device](01-read-a-device.md) | name a device in a configuration and read it by name, then typed | the context is the front door |
| [2. The environment](02-the-environment.md) | describe three devices as one configuration and read them with one verb | the tree, the cascade |
| [3. Your MIBs](03-your-mibs.md) | configure a vendor's MIB, read its objects by name, compile it into C# types | the MIB is the vocabulary |
| [4. Walk a subtree and read a table](04-walk-and-tables.md) | walk `ifTable`, read it as rows, typed rows and your own row type, diff two snapshots | a walk is a stream; a table is rows |
| [5. Watch the environment](05-watch.md) | poll on a plan, query the stream with LINQ, read the status | monitors, the plane, rules |
| [6. Configure from a file](06-configure-from-a-file.md) | bind the same configuration from YAML; follow it live; discover targets | the configuration is the tree |
| [7. Serve and proxy](07-serve-and-proxy.md) | serve a set as an agent; serve the plane as twins; replay history | the other side of the same engine |
| [8. Export a template](08-export-a-template.md) | export a plan for Zabbix and a set for Prometheus | a plan is data |
| [9. Keep history](09-keep-history.md) | keep the stream in a database and read it back | the store is a sink |
| [10. Channels by hand](10-channels-by-hand.md) | build an exchange, a target and a channel yourself; read by OID | the layer under the context |

## Setup

Every step starts from the same three devices, served in-process by a `Program.cs` that opens with
`using System.Net; using Fathom; using Fathom.Snmp;`:

<!-- snippet: tutorial-index-setup -->
```csharp
static ISnmpListener Serve(string name, int port, int interfaces)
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
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.8.{i}"), SnmpValue.Integer(1)));
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.10.{i}"), SnmpValue.Counter32((uint)(1000 * i + port))));
    }
    return SnmpVariableSet.From(varbinds, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, port), community: "public");
}

await using ISnmpListener core1 = Serve("core-1", 17161, interfaces: 2);
await using ISnmpListener core2 = Serve("core-2", 17162, interfaces: 3);
await using ISnmpListener edge1 = Serve("edge-1", 17163, interfaces: 1);
```

The variable names are the same on every page: `configuration` (a `FathomConfiguration`), `context`
(a `FathomContext`), `environment` (an `FathomEnvironment`), `core` (an `IFathomTargetNode`), `channel`
(an `ISnmpChannel`), `mib` (an `SnmpMib`), `monitor` (an `FathomMonitor`), `plane` (an `FathomDataPlane`),
`sample` (an `SnmpVariableSample`).

## Next

[1. Read a device](01-read-a-device.md).
