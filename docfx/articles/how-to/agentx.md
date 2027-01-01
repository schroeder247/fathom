# Extend an agent with AgentX

AgentX (RFC 2741) is how one agent serves objects that live in other processes: a *master* owns the SNMP port, and
*subagents* — a UPS daemon, a RAID controller's agent, net-snmp itself with `snmpd -X` — connect to it, register the
subtrees they answer for, and are asked for those objects whenever a manager is. `Fathom.Snmp.AgentX` is both sides:
any Fathom agent can be the master that snmpd's subagents register with, and any Fathom agent can be served into
another master as a subagent.

## Prerequisites

The `Fathom.Snmp.AgentX` package, `using Fathom;`, `using Fathom.Snmp;` and
`using Microsoft.Extensions.DependencyInjection;`. An agent to extend, as [Serve an agent](serve-an-agent.md) builds one
— here a `SnmpVariableSet values`, the `services` of a host, and that host's `IServiceProvider` once it is built.

- **Minimum:** `new SnmpAgentXMaster(options)`, started, and `master.Extend(agent)` handed to a listener.
- **Fits into:** the generic host — `AddAgentXMaster` on the agent's builder, or `AddSnmpAgentX` reading `Fathom:AgentX`;
  the master and the subagents start and stop with the host, closing their sessions on the way out.

## 1. Make an agent the master

Add the master to the agent that owns the SNMP port. Subagents connect where snmpd's master listens by default —
the Unix socket `/var/agentx/master` (loopback TCP 705 on Windows) — so a subagent written for snmpd finds it with no
config of its own:

<!-- snippet: agentx-master -->
```csharp
services.AddSnmpAgent("main", _ => new SnmpAgent(values), agent => agent.Bind = "0.0.0.0:161")
    .RequireCommunity("public")
    .AddAgentXMaster();                         // subagents connect at unix:/var/agentx/master, where snmpd's would
```

Every subtree a subagent registers becomes part of `main`'s tree. A request is split by who is authoritative for each
object — the most specific registration containing it, then the lowest priority value (RFC 2741 §7.1.4.1), and `main`'s
own objects wherever no subagent registered — and answered as one response. A walk crosses from `main`'s objects into
a subagent's and back; a GETBULK asks each subagent for as much of a column as it holds; a SET is tested, committed and,
if any part fails, undone across every part.

**Access control is `main`'s, everywhere.** The master is applied beneath the agent's own words — its communities, its
write grants, `AddVacm` — whatever order they were registered in, so a subagent's objects are read and written by exactly
the principals that may read and write `main`'s. AgentX itself carries no principal, and a subagent never learns who
asked.

The same master from the config file, beside the agent it extends — `Master` with no `Agent` extends the only
agent declared:

```yaml
Fathom:
  Agents:
    main: { Bind: 0.0.0.0:161, Serves: captures/main.json, Community: public }
  AgentX:
    Master: { Agent: main }     # Listen defaults to unix:/var/agentx/master, as snmpd's does
```

<!-- snippet: agentx-from-the-file -->
```csharp
services.AddSnmpAgentX();                       // Fathom:AgentX, from the same configuration as the rest of Fathom
```

## 2. Choose where subagents connect

Addresses are net-snmp's `agentXSocket` words: `unix:/path` (or the bare path) and `tcp:host:port`:

<!-- snippet: agentx-listen -->
```csharp
agent.AddAgentXMaster(master =>
{
    master.Listen.Add("unix:/run/fathom/agentx");
    master.Listen.Add("tcp:localhost:705");
    master.SocketPermissions = "0660";          // who may open the socket is who may register subtrees
    master.Timeout = TimeSpan.FromSeconds(3);   // agentxDefaultTimeout, when a subagent asks for none
});
```

AgentX authenticates no one (RFC 2741 §9): anything that can open the socket may register a subtree and answer for it.
The master accepts only a Unix socket, whose file permissions decide who connects, or loopback. To serve a subagent on
another host, terminate a mutually authenticated tunnel beside the master and connect its local end to loopback. A
socket file left by a master that died is replaced; one a live master — snmpd, say — is listening on is not, and the
start fails saying so.

## 3. See the subagents

The master is a service in the host's container. Its sessions and registrations are what the AgentX MIB (RFC 2742)
describes:

<!-- snippet: agentx-sessions -->
```csharp
SnmpAgentXMaster master = services.GetRequiredService<SnmpAgentXMaster>();
foreach (SnmpAgentXSession session in master.Sessions)
    Console.WriteLine($"session {session.Id} '{session.Description}' ({session.ObjectId}): "
        + $"{master.Registrations.Count(region => region.Session == session.Id)} region(s)");
```

Output, with net-snmp's `snmpd -X` attached:

```text
session 1 'Net-SNMP AgentX sub-agent' (1.3.6.1.4.1.8072.3.2.10): 393 region(s)
```

A manager sees the same through the agent: the master serves the AgentX MIB (`1.3.6.1.2.1.74`) in the default context —
`agentxSessionTable`, `agentxRegistrationTable`, `agentxConnectionTable` — and, wherever a subagent advertised
capabilities, sysORTable and sysORLastChange built from them. Setting a session's `agentxSessionAdminStatus` to
`down(2)` closes it (`reasonByManager`); the subagent's regions go back to whoever is authoritative beneath them.

## 4. React to the subagents' notifications

A subagent's notification is the master's event — a stream to react to with LINQ:

<!-- snippet: agentx-notifications -->
```csharp
SnmpAgentXMaster master = services.GetRequiredService<SnmpAgentXMaster>();
await foreach (SnmpNotification trap in master.ReadNotificationsAsync(stopping))
    Console.WriteLine($"{trap.TrapOid} with {trap.Varbinds.Count} binding(s)");
```

To send them on to managers as traps, as net-snmp's `trap2sink` does, name targets (`Fathom:Targets`) in
`NotificationTargets`: `AgentX: { Master: { NotificationTargets: [ nms ] } }`.

### Write through a subagent

The master applies the request's write view. A Fathom subagent needs an `ISnmpStagingAgent`
to accept a SET. An adapter without staging support can still serve reads and returns
`notWritable` for writes.

1. `TestSet` validates and stages the bindings. Readers continue to see the old values.
2. `CommitSet` publishes the staged change only if the values it was checked against are unchanged. A poll that updates other objects does not block it.
3. If a participant fails, `UndoSet` can restore affected cells. A conflicting later write
   to one of those cells can cause `undoFailed`.
4. `CleanupSet` releases transaction state.

A single twin publishes its revision atomically. A reader can see one participant commit before
another in a distributed SET. See [AgentX processing](https://www.rfc-editor.org/rfc/rfc2741.html#section-7.2.4).

## 5. Serve an agent into another master

The other way round: Fathom as the subagent of an snmpd that already owns port 161. The subagent registers its subtrees,
answers requests within those registrations, reconnects when the master restarts, and
registers again:

<!-- snippet: agentx-subagent -->
```csharp
services.AddSnmpAgentXSubagent("ups", _ => new SnmpAgent(ups), subagent =>
{
    subagent.Subtrees.Add("1.3.6.1.2.1.33");    // upsMIB; a name the MIB knows works as well
    subagent.Description = "the UPS, through Fathom";
});
```

A capture needs no code — the subagent serves a variable set saved with `set.ToJson()`:

```yaml
Fathom:
  AgentX:
    Subagents:
      ups:
        Master: unix:/var/agentx/master     # snmpd's default; loopback TCP is also accepted
        Serves: captures/ups.json
        Subtrees: [ upsMIB ]
        Priority: 127                       # the lower value wins between registrations of one subtree
```

The master must be local: use a Unix socket or loopback TCP. AgentX does not define transport authentication or server
identity verification, so the subagent refuses off-host plain TCP instead of treating a remote peer as a trusted master.

A subagent is an `ISnmpNotificationSender` whose destination is its master, so its traps reach the master's managers:

<!-- snippet: agentx-subagent-trap -->
```csharp
SnmpAgentXSubagent ups = services.GetRequiredKeyedService<SnmpAgentXSubagent>("ups");
bool accepted = await ups.Trap(Oid.Parse("1.3.6.1.2.1.33.2.0.1"))             // upsTrapOnBattery
    .Add(Oid.Parse("1.3.6.1.2.1.33.1.2.3.0"), SnmpValue.Integer(42))           // upsEstimatedMinutesRemaining
    .SendAsync();
```

`accepted` is `true` when the master took the notification, and `false` while the subagent has no session with it.

## 6. Without a host

The master is a hosted service, and runs without one too — started, then extending the agent a listener serves:

<!-- snippet: agentx-by-hand -->
```csharp
using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { "tcp:127.0.0.1:705" } });
await master.StartAsync(CancellationToken.None);
await using ISnmpListener agent = master.Extend(new SnmpAgent(values)).Serve(new IPEndPoint(IPAddress.Loopback, 161));
```

## From the command line

`fathom serve <recording> --agentx-master` serves a recording as a master, and `fathom serve <recording> --subagent-of
unix:/var/agentx/master --subtree <oid>` serves one into snmpd: [The command line](cli.md#serve-it-with-agentx). The
service host (`samples/Service`) reads `Fathom:AgentX` from its `appsettings.json`, so a master or a subagent there is
config alone.

## When it does not work

The master logs under `Fathom.AgentX.Master` and each subagent under `Fathom.AgentX.Subagent.<name>`, in the 18xx block
of [Diagnostics](../reference/diagnostics.md): a subagent that does not answer within its timeout is 1809, and the third
in a row closes its session (1810); a registration another session already holds at that priority is 1805 on the master
and 1851 on the subagent; a subagent that cannot reach its master is 1852, and it keeps trying. The meter
`Fathom.Snmp.AgentX` counts the same: sessions and registrations, the PDUs sent to subagents, how long each took, the
ones that timed out (`SnmpAgentXTelemetryNames`); its spans say which subagent a slow request waited on. A readiness probe reads it too: `AddSnmpAgentX` registers the health check `fathom-agentx`,
`Unhealthy` when the master is not listening and `Degraded` while a subagent has no session with its master or the master
refused a subtree — the host's start does not wait for a master, so this is where the wait shows. A subagent's
reconnection backoff is a Polly pipeline named `fathom.agentx.<name>`, on the host's logging and meter as the channels'
pipelines are.

## A changed config is followed

`Fathom:AgentX` is followed like the rest of the config, with no restart. A subagent the config stops naming is stopped,
one it starts naming is started, and one whose words changed closes its session and opens the next from them. The
master applies changed limits and timeouts from the next connection or session, opens an address `Listen` starts naming
and closes one it stops naming, and keeps the sessions it has (event 1820). Words that cannot be taken, such as an
address already in use, leave that part as it was and say so (1821). A master added to or removed from a running host,
and a change of the `Agent` it extends, take effect at the next start: a master is built into its agent when the agent is
composed.

## Next steps

- [Serve an agent](serve-an-agent.md) — the agent the master extends
- [Control access (VACM)](access-control.md) — who reads and writes the subagents' objects
- [RFC conformance](../reference/rfc-conformance.md) — what of RFC 2741 and RFC 2742 is implemented
