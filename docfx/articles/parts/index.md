# Tutorial: build with the parts

Six steps for the C# developer who wants to see what the host is made of. The [first tutorial](../tutorial/index.md)
starts at the front door, a config and a host, and opens the parts last. This one starts at the bottom and
climbs: values, then an engine and a channel, then typed clients, decorators, a container, and finally the
environment on top. Each step uses only the package its layer ships in, so you can stop at the layer your program needs.

## The layers

```mermaid
flowchart BT
    W["Fathom.Snmp.Wire (Step 1)"] --> C["Fathom.Snmp.Core (Steps 2–4)"]
    C --> H["Fathom.Snmp.Hosting (Step 5)"]
    H --> E["Fathom.Snmp.Environment (Step 6)"]
```

| Package | What it holds | You reach for it when |
| --- | --- | --- |
| `Fathom.Snmp.Wire` | values: `Oid`, `SnmpValue`, `Varbind`, `SnmpTarget`, `UsmUser`, the codecs | you handle SNMP data with no socket |
| `Fathom.Snmp.Core` | the parts: `SnmpEngine`, `ISnmpChannel`, decorators, the MIB and typed module clients, agents and notifications | you talk to devices directly |
| `Fathom.Snmp.Hosting` | `AddSnmp()`: the config graph, keyed channels and clients, hosted agents and receivers | an application injects devices by name |
| `Fathom.Snmp.Environment` | `AddFathom()` and `FathomHost`: the tree, monitors, the plane, watches, policies, sinks | you monitor an environment as one tree |

Each layer references only the ones above it in this table, and a test holds it so. `Fathom.Snmp.Environment` brings
the other three with it, so one package reference is enough for everything.

## What you will build

| Step | You will | The idea |
| --- | --- | --- |
| [1. Values and targets](01-values-and-targets.md) | make an OID, a value and a target with no network | values are data |
| [2. An engine and a channel](02-engine-and-channel.md) | read a device through one engine and a cheap channel | one engine, many channels |
| [3. Typed clients](03-typed-clients.md) | read a MIB module as methods | a client is a view over a channel |
| [4. Decorators](04-decorators.md) | confine a channel, refuse writes, write your own wrapper | behaviour is a wrapper |
| [5. AddSnmp and keyed clients](05-add-snmp.md) | let a container compose the same parts from a config | devices by name |
| [6. Lift into an environment](06-lift-into-an-environment.md) | group the same devices into a tree with `AddFathom()` | the environment is a service on top |

## Setup

Step 1 runs without a network. Steps 2–6 use the three devices from the
[first tutorial's setup](../tutorial/index.md#setup) on `127.0.0.1` ports 17161–17163.
Run that setup in a separate console project referencing `Fathom.Snmp.Core`. Copy its using
directives and Setup block, then append `Console.ReadLine();` to keep the listeners running.
Press Enter when you finish the tutorial.

In the client project, use a console template with implicit usings enabled. Keep the steps 1–4
statements together, adding the indicated references and using directives as you go. Put any
class declarations after the last statement in `Program.cs`. Start with a fresh `Program.cs`
for each of steps 5 and 6. The examples also compile in `samples/Snippets/Parts`.

## Next

[1. Values and targets](01-values-and-targets.md).
