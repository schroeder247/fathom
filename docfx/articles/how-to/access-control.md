# Control access (VACM)

Decide who may see and change what on an agent you serve. RFC 3415 is three mappings — a principal (a
community or a v3 user) to a group, a view naming a set of objects, and a grant giving a group its read,
write and notify views — and `Vacm` is those three as verbs.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `factory`, `mib`, and the set
the agent serves:

<!-- snippet: access-control-values -->
```csharp
SnmpVariableSet values = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),   // sysName.0
    new Varbind(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(2)),                          // ifNumber.0
], mib);
```

- **Minimum:** `new Vacm()` chained onto `new SnmpAgent(values).WithVacm(vacm).Serve()`.
- **Fits into:** an agent the configuration names — `AddSnmpAgent("name", _ => agent).AddVacm(vacm => …)`, whose
  view names resolve through the container's MIB — see
  [Serve an agent](serve-an-agent.md#4-serve-from-the-configuration).

## 1. Give two communities two different views

<!-- snippet: access-control-two-communities -->
```csharp
Vacm vacm = new Vacm()
    .AddCommunity("public", "readers")
    .AddCommunity("secret", "admins")
    .AddView("systemOnly", "1.3.6.1.2.1.1")
    .AddView("all", "1.3.6.1")
    .Grant("readers", readView: "systemOnly")
    .Grant("admins", readView: "all", writeView: "all");

await using ISnmpListener listener = new SnmpAgent(values).WithVacm(vacm).Serve();

ISnmpChannel asPublic = factory.Create(new SnmpTarget { Name = "public", EndPoint = listener.EndPoint, Community = "public" });
ISnmpChannel asAdmin = factory.Create(new SnmpTarget { Name = "admin", EndPoint = listener.EndPoint, Community = "secret" });

Console.WriteLine((await asAdmin.GetVariablesAsync(["ifNumber"])).Get<int>("ifNumber"));
Console.WriteLine(await asPublic.WalkAsync("1.3.6.1.2.1").CountAsync());
```

Output:

```text
2
1
```

`public` walks mib-2 and sees one object, `sysName.0`: the walk is confined to its view, so it skips what it
may not see rather than stopping at it. A community `Vacm` does not map at all is dropped, exactly as a wrong
community is.

## 2. Map v3 users the same way

A v3 principal is the USM user name; `AddUser` maps it to a group, and the grant is the same:

<!-- snippet: access-control-users -->
```csharp
vacm.AddUser("ops", "admins");
```

## 3. Shape a view: subtrees, carve-outs, predicates

A view is a set of subtrees included and excluded, or a predicate over the OID when a subtree cannot say it:

<!-- snippet: access-control-views -->
```csharp
new Vacm()
    .AddView("noSecrets", view => view.Include("1.3.6.1.2.1").Exclude("1.3.6.1.2.1.1.4"))   // mib-2 without sysContact
    .AddView("counters", oid => mib.Describe(oid).Contains("Octets", StringComparison.Ordinal))
    .Exclude("noSecrets", "1.3.6.1.2.1.1.6");                                                // a carve-out added later
```

A subtree is an `SnmpObjectReference`, so a name works where an OID does when the `Vacm` can resolve it:
`vacm.ResolveSubtreesWith(name => mib.Reference(name).Oid)`.

A mask leaves arcs of a subtree as wildcards, one bit per arc with the most significant bit first, as
net-snmp's `view … included .1.3.6.1.2.1.2.2.1.0.3 ff:a0` does. Here the cleared bit is the column arc, so the
view holds every column of one interface's row:

<!-- snippet: access-control-masks -->
```csharp
new Vacm().AddView("port3", view => view.Include("1.3.6.1.2.1.2.2.1.0.3", [0xFF, 0xA0]));     // every ifEntry column, interface 3
```

## 4. Grant by context, security model and level

A group can hold several grants, and each request is served by the one that fits it best: a grant for its
own security model before one for any model, an exact context before a prefix, a longer prefix before a
shorter one, and a higher level before a lower one. A grant asks for a least level, so a write view granted at
`AuthPriv` is never held by a request that was not encrypted:

<!-- snippet: access-control-contexts -->
```csharp
new Vacm()
    .AddUser("ops", "admins")
    .AddView("all", "1.3.6.1")
    .AddContext("tenant-a", "tenant-b")
    .Grant("admins", readView: "all")                                                         // the default context, any level
    .Grant("admins", readView: "all", writeView: "all", securityLevel: SnmpSecurityLevel.AuthPriv)
    .Grant("admins", readView: "all", context: "tenant-", contextMatch: VacmContextMatch.Prefix, securityModel: 3);
```

The agent serves the default context, every context an exact grant names, and those `AddContext` declares. A v3
request in any other context is counted in `vacm.UnknownContexts` and answered with a Report naming
`snmpUnknownContexts`, as RFC 3413 says.

## 5. Freeze the configuration deliberately

A `Vacm` is built up and then used; the first request freezes it. `MakeReadOnly()` freezes it on purpose, and
`IsReadOnly` says whether it has been. A later `AddView` on a frozen `Vacm` is an `InvalidOperationException`,
not a rule that half-applies.

## 6. What a refusal looks like

| Request | Outside the view | Why |
| --- | --- | --- |
| GET | `noSuchObject` for that varbind | RFC 3416 §4.2.1: the object does not exist for this principal |
| GETNEXT, GETBULK | the walk continues past it | RFC 3415 §3.2 places the view inside the traversal |
| SET | error-status `noAccess`, the varbind's index | RFC 3416 §4.2.5 phase 1 |
| any, from a group no grant fits | error-status `authorizationError`, index 0 | RFC 3413 §3.2(5) |
| any, in a context the agent does not serve | a Report of `snmpUnknownContexts` (v3) | RFC 3415 §3.2 `noSuchContext` |
| any, from an unmapped principal | silence | the same as a wrong community |

A v1 manager cannot decode `noSuchObject`, so the agent answers a denied v1 GET with `noSuchName` and the
binding's index, as RFC 3584 §4.3 maps it.

## 7. The notify view

`Grant(group, notifyView:)` decides what a notification target may be told. `WithVacm` on a sender, or on a
collection of senders, applies it: a notification goes to a target only when its trap OID and every varbind lie
in the notify view the target's principal holds, judged by the target's community (v1, v2c) or USM user (v3) at
the level its keys give. A notification the view does not hold is not sent, and the send answers `false`:

<!-- snippet: access-control-notify -->
```csharp
Vacm vacm = new Vacm()
    .AddCommunity("traps", "nms")
    .AddView("events", "1.3.6.1.6.3.1.1.5", "1.3.6.1.2.1.2")                                   // the standard traps, the interfaces
    .Grant("nms", notifyView: "events");
bool sent = await sender.WithVacm(vacm).Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync();   // false: withheld or unacknowledged
```

## Next steps

- [Serve an agent](serve-an-agent.md)
- [Use SNMPv3](snmpv3.md)
- [Write safely](write-safely.md) — the client's view of a refused SET
