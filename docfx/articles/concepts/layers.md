# One engine, cheap clients, one graph

Fathom is built the way .NET's own clients are. One engine per process owns everything expensive, as one
`SocketsHttpHandler` does behind every `HttpClient`. Channels and module clients are cheap views minted from it, as typed
`HttpClient`s and gRPC clients are. A container composes them from one configuration graph. Everything that watches an
estate as a tree is a service on top, never underneath.

```mermaid
flowchart TB
    subgraph Environment["Fathom.Snmp.Environment"]
        CTX["FathomContext · AddFathom()"] --> TREE["the tree: environments, scopes, targets"]
        TREE --> PLANE["monitors · the data plane · watches · policies · sinks"]
    end
    subgraph Hosting["Fathom.Snmp.Hosting"]
        ADD["AddSnmp() · AddClient&lt;T&gt;()"] --> GRAPH["FathomConfiguration: the one graph"]
        GRAPH --> KEYED["keyed ISnmpChannel and module clients, by device name"]
    end
    subgraph Core["Fathom.Snmp.Core"]
        ENGINE["SnmpEngine: sockets · engine ID · v3 peers · a pipeline per target"] --> CH["ISnmpChannel, a cheap view"]
        CH --> CLIENT["AcmeFanMib.Client, a view over a channel"]
        CH --> DEC["decorators: WithMib · AsReadOnly · WithinSubtree · yours"]
    end
    subgraph Wire["Fathom.Snmp.Wire"]
        VAL["Oid · SnmpValue · Varbind · SnmpTarget · UsmUser · codecs"]
    end
    Environment --> Hosting --> Core --> Wire
```

## One engine

An `SnmpEngine` is the SNMP entity RFC 3411 describes. It holds the sockets every channel shares, this side's one
engine ID, what is known of each v3 peer (its engine ID, boots and time), and each target's resilience pipeline. A
process has one. Notification senders, and receivers that have no identity of their own, speak under its engine
ID, so a trap and a GET from one process name the same entity.

## Cheap clients

A channel is a view the engine mints for one target. It holds no socket of its own, so making one costs an object, and
two channels to one device share its breaker. A module client (`IfMib.Client`, or your own compiled `AcmeFanMib.Client`)
is a view over a channel: its module's objects become methods, and it owns nothing. Behaviour is added by wrapping a
channel in another (`AsReadOnly()`, `WithinSubtree(...)`, a decorator you write), the way a `DelegatingHandler` wraps a
handler.

## One graph

`FathomConfiguration` is the one description of what exists: devices, environments, MIBs, agents, receivers, watches,
policies, sinks. A YAML or JSON file, `appsettings.json`, LDAP or code all bind to it, and every face reads it the same
way. `AddSnmp()` composes the engine, the factory and a keyed channel and client for each declared device from it.
`AddFathom()` adds the tree from the same graph, and a keyed client then reads over the tree's own channel.

## Use the lowest layer that does the job

| You need | Reference | Start with |
| --- | --- | --- |
| SNMP values, encoding, no network | `Fathom.Snmp.Wire` | [Values and targets](../parts/01-values-and-targets.md) |
| to talk to devices from your own code | `Fathom.Snmp.Core` | [An engine and a channel](../parts/02-engine-and-channel.md) |
| devices injected by name in an app | `Fathom.Snmp.Hosting` | [AddSnmp and keyed clients](../parts/05-add-snmp.md) |
| an estate watched as one tree | `Fathom.Snmp.Environment` | [Read a device](../tutorial/01-read-a-device.md) |

Each package references only the ones below it, and a test holds that, so a lower layer never depends on a higher one.

## See also

- [Tutorial: build with the parts](../parts/index.md): climb the layers in six steps.
- [The components](components.md): every piece alone, then composed.
- [The model](model.md): the words the tree uses.
