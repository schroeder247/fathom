# Tutorial: build with the parts

Six steps for the C# developer who wants to see what the context is made of. The [first tutorial](../tutorial/index.md)
starts at the front door, a configuration and a context, and opens the parts last. This one starts at the bottom and
climbs: values, then an engine and a channel, then typed clients, decorators, a container, and finally the
environment on top. Each step uses only the package its layer ships in, so you can stop at the layer your program needs.

## The layers

| Package | What it holds | You reach for it when |
| --- | --- | --- |
| `Fathom.Snmp.Wire` | values: `Oid`, `SnmpValue`, `Varbind`, `SnmpTarget`, `UsmUser`, the codecs | you handle SNMP data with no socket |
| `Fathom.Snmp.Core` | the parts: `SnmpEngine`, `ISnmpChannel`, decorators, the MIB and typed module clients, agents and notifications | you talk to devices directly |
| `Fathom.Snmp.Hosting` | `AddSnmp()`: the configuration graph, keyed channels and clients, hosted agents and receivers | an application injects devices by name |
| `Fathom.Snmp.Environment` | `AddFathom()` and `FathomContext`: the tree, monitors, the plane, watches, policies, sinks | you watch an estate as one tree |

Each layer references only the ones above it in this table, and a test holds it so. `Fathom.Snmp.Environment` brings
the other three with it, so one package reference is enough for everything.

## What you will build

| Step | You will | The idea |
| --- | --- | --- |
| [1. Values and targets](01-values-and-targets.md) | make an OID, a value and a target with no network | values are data |
| [2. An engine and a channel](02-engine-and-channel.md) | read a device through one engine and a cheap channel | one engine, many channels |
| [3. Typed clients](03-typed-clients.md) | read a MIB module as methods | a client is a view over a channel |
| [4. Decorators](04-decorators.md) | confine a channel, refuse writes, write your own wrapper | behaviour is a wrapper |
| [5. AddSnmp and keyed clients](05-add-snmp.md) | let a container compose the same parts from a configuration | devices by name |
| [6. Lift into an environment](06-lift-into-an-environment.md) | group the same devices into a tree with `AddFathom()` | the environment is a service on top |

## Setup

The three devices from the first tutorial's [Setup](../tutorial/index.md#setup), served on `127.0.0.1:17161` to
`17163`. Every step's code is compiled in `samples/Snippets/Parts`, one file per step, and its output is from a run
against those devices.

## Next

[1. Values and targets](01-values-and-targets.md).
