<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Tutorial: build a monitored environment

Nine steps, each adding one idea, from reading one value off one device to a service that keeps history.
Every step runs on loopback against devices Fathom serves itself; the same code runs against a real
environment by changing addresses. Every step's code is compiled in `samples/Snippets/Tutorial`, one file per
step, and its output is from a run against the devices below. The complete programs that do the same things
end to end are `samples/Tour`, `samples/Cookbook`, `samples/Configured` and `samples/Service`, each with a README
that says what it runs and how to run it.

## What you will build

| Step | You will | The idea |
| --- | --- | --- |
| [1. Read one value](01-read-one-value.md) | read `sysName.0` off one device by OID | a channel over the shared exchange |
| [2. Read by name](02-read-by-name.md) | read by MIB name; import a vendor module | the MIB corpus, names both ways |
| [3. Walk a subtree and read a table](03-walk-and-tables.md) | walk `ifTable`, shape it into rows, bind a row type, diff two snapshots | a walk is a stream; a table is rows |
| [4. The environment](04-the-environment.md) | describe three devices as one configuration and read them with one verb | the tree, the cascade |
| [5. Watch the environment](05-watch.md) | poll on a plan, query the stream with LINQ, read the status | monitors, the plane, rules |
| [6. Serve and proxy](06-serve-and-proxy.md) | serve a set as an agent; serve the plane as twins; replay history | the other side of the same engine |
| [7. Export a template](07-export-a-template.md) | export a plan for Zabbix and a set for Prometheus | a plan is data |
| [8. Configure from a file](08-configure-from-a-file.md) | bind the same configuration from YAML; follow it live; discover targets | the configuration is the tree |
| [9. Keep history](09-keep-history.md) | keep the stream in a database and read it back | the store is a sink |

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

[1. Read one value](01-read-one-value.md).
