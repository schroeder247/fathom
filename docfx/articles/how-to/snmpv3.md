# Use SNMPv3

With the User-based Security Model (USM), an authenticated user has keys localized to the authoritative
engine. With the Transport Security Model (TSM), TLS or DTLS authenticates the peers using certificates.
Fathom supports both models as a manager and as an agent. For the message sequence, see
[SNMP on the wire](../concepts/wire-and-protocol.md#3-follow-an-snmpv3-request).

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `fathom`, `factory`, `mib`;
`values`, the `SnmpVariableSet` an agent serves, built in [Serve an agent §1](serve-an-agent.md#1-serve-a-set); plus
`using System.Net;`.

- **Minimum:** as a client, one `SnmpTarget` carrying a `UsmUser` and `factory.Create(target)`; as an
  agent, a `UdpSnmpListener` with a `UsmEngine`.
- **Fits into:** the config's `Security: Users:` section, where a target names its user (§2), and the
  user stores of [Manage credentials at scale](credentials-at-scale.md).

## 1. Read with authPriv

<!-- snippet: snmpv3-read -->
```csharp
UsmUser user = UsmUsers.Define("ops", u => u
    .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
    .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

await using ISnmpChannel channel = factory.Create(new SnmpTarget
{
    Name = "vault-1",
    EndPoint = IPEndPoint.Parse("10.0.0.5:161"),
    Version = SnmpVersion.V3,
    User = user,
});

SnmpVariableSet read = await channel.GetVariablesAsync(["sysName"]);
Console.WriteLine(read.Get<string>("sysName"));
```

Output:

```text
vault-1
```

For this user, the channel discovers the agent's engine ID and localizes the keys (RFC 3414 §2.6).
It learns boots and time from an authenticated Report or response and can resynchronize after a time-window error. The security level follows the
user: auth and priv set is authPriv, auth alone is authNoPriv, neither is noAuthNoPriv.

| Protocol | Values |
| --- | --- |
| `AuthProtocol` | `HmacMd5`, `HmacSha1`, `HmacSha224`, `HmacSha256`, `HmacSha384`, `HmacSha512` |
| `PrivProtocol` | `Des`, `Aes128`, `Aes192`, `Aes256`, `Aes192Reeder`, `Aes256Reeder` |

## 2. Name the user in the config

The credential lives once, at the root; a target names it. Bind the passphrases from a secret source, not
from the file — see [Run as a service](run-as-a-service.md#3-secrets-as-files).

# [C#](#tab/csharp)

<!-- snippet: snmpv3-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .AddUser("ops", AuthProtocol.HmacSha256, "auth-pass-1234", PrivProtocol.Aes128, "priv-pass-1234")
    .Environment("lab", lab => lab
        .Scope("secure", secure => secure
            .Target("vault-1", "10.0.0.5", vault => vault.WithVersion(SnmpVersion.V3).WithUser("ops"))));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: snmpv3-configuration -->
```yaml
Fathom:
  Security:
    Users:
      - Name: ops
        Auth: HmacSha256
        AuthPassword: auth-pass-1234
        Priv: Aes128
        PrivPassword: priv-pass-1234
  Environments:
    lab:
      Scopes:
        secure:
          Targets:
            vault-1: { Address: 10.0.0.5, Version: V3, User: ops }
```

---

`WithUser("ops")` on the scope or the environment instead (`User: ops`), and every device beneath is v3 as ops. The
passphrases are `[Secret]`-classified, so the framework's redaction renders them as `***` in every log line.

## 3. Persist the engine identity

For a given `snmpEngineID`, increase `snmpEngineBoots` each time the agent restarts. During a single
run many valid messages share the same boots value. Managers also check engine time.
Call `SnmpEngineIdentity.FromFile` once at startup and share the resulting identity.

Many devices do not, and the Fathom client copes with them: when an agent answers with a signed
`usmStatsNotInTimeWindows` Report whose clock is behind what the client has already seen — the same or lower
boots, a clock back near zero — the client forgets that engine and discovers it again from nothing, once per
request, and logs warning 1110 saying the agent's clock went backwards (a restart without kept boots, or a
replayed Report). Nothing is taken from that Report itself; the clock is learned afresh from the signed
exchange that follows, and a signed *answer* behind the window is still refused as a replay. Other managers
may stay locked out of such an agent until they restart, so persist the identity anyway.

<!-- snippet: snmpv3-engine-identity -->
```csharp
SnmpEngineIdentity identity = SnmpEngineIdentity.FromFile("/var/lib/fathom/engine.state", enterpriseNumber: 32473);
Console.WriteLine(identity);
```

Output:

```text
80007ED905952799E7307432DE930A61749869D753 boots=8
```

`SnmpEngineIdentity.Create(enterpriseNumber)` mints a fresh RFC 3411 §5 engine id for a process that
never restarts, such as a test.

## 4. Serve v3

<!-- snippet: snmpv3-serve -->
```csharp
await using var listener = new UdpSnmpListener(
    new SnmpAgent(values),
    new IPEndPoint(IPAddress.Any, 161),
    usm: new UsmEngine(identity.EngineId.ToArray(), [user], engineBoots: identity.Boots));
```

The listener answers v1 and v2c through the agent's community as before, and v3 through the engine. A
request under an unknown engine id, an unknown user, a level the user lacks, a wrong key, a stale time window
or a payload that does not decrypt draws the RFC 3414 §3.2 Report naming the `usmStats` counter — the
time-window one signed, so a manager re-synchronises its clock from it — and the engine's `Stats` counts
each, while the listener logs it as warning 1603 with the source and the counter's name (engine discovery, the
protocol's first step, is not a refusal and is not logged). A user is served only at the level it was provisioned for: an authPriv user asking at authNoPriv (or
noAuthNoPriv) is refused with `authorizationError` and no data, never answered in the clear.

A user may read whatever the agent serves, and may **not write** unless it is granted: name it among the
agent's write users — `new SnmpAgent(values, writeUsers: ["ops"])`, net-snmp's `rwuser` — or map it to a
VACM group with a write view (§5), which then decides. Any other user's SET is answered `authorizationError`
and changes nothing. `new SnmpAgent(values)` with no community
accepts any community, so an agent meant to be v3-only wraps it in a `Vacm` that maps users and no
communities.

## 5. Map users to what they may see

A v3 user is a principal to VACM like a community is: `vacm.AddUser("ops", "admins")` — see
[Control access](access-control.md#2-map-v3-users-the-same-way).

## 6. Send and receive v3 notifications

For a USM trap the sender is authoritative. For an inform the receiver is authoritative, so the
sender uses the receiver's engine ID and clock ([RFC 3414 §1.5.1](https://www.rfc-editor.org/rfc/rfc3414.html#section-1.5.1)).
`V3SnmpNotificationSender` sends either form. It takes the same `SnmpNotifications.Trap` / `Inform` builder as the
v2c sender. A `UsmEngine` beside a `UdpSnmpNotificationReceiver` receives both: traps under each sender's
engine (the keys derived for the engine ID the trap names), informs under the receiver's own, acknowledged
with a v3 Response — see [Send and receive traps and informs](traps-and-informs.md#6-send-and-receive-under-snmpv3).

## 7. Use TLS instead of USM keys

SNMP over TLS (RFC 6353) authenticates both ends with certificates and encrypts with TLS, under the Transport
Security Model (RFC 5591): no USM user, key localization or USM discovery. Context discovery is described below. The agent names each client by
its certificate, through a map whose rules are fingerprints, and access control sees that name under security
model 4 at `authPriv`:

<!-- snippet: snmpv3-tls-serve -->
```csharp
await using var listener = new TlsSnmpListener(
    new SnmpAgent(values).WithVacm(new Vacm()
        .AddPrincipal(TsmCodec.SecurityModel, "ops", "admins")
        .AddView("all", "1.3.6.1")
        .Grant("admins", readView: "all")),
    new IPEndPoint(IPAddress.Any, SnmpTls.AgentPort),
    agentCertificate,
    new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(managerCertificate), SnmpTlsMapping.Specified, "ops"));
```

A rule can name a CA instead of a certificate, and then every certificate that chains to it is named by its
subjectAltName or CommonName (`SnmpTlsMapping.SanDnsName`, `SanAny`, `CommonName`…). The CA's fingerprint pins it as
the trust anchor, so a private CA need not be trusted by the whole host: the client sends it in its chain, or the map
holds it in `Anchors` (`new SnmpTlsCertificateMap { Anchors = { labCa } }`). A client no rule names, or whose
certificate is expired or not yet valid, is refused in the handshake.

The manager reads through the ordinary channel: a `TlsSnmpExchange` keeps one TLS session per agent, and a
`TsmCodec` writes the v3 messages. `SnmpTls.Expect` pins the agent's certificate by its fingerprint. When the agent
maps managers by the CA that issued them, as net-snmp's `certSecName … --ca` does, pass the issuing CA certificates as
`chain:` so they are sent with the manager's own. On Windows the operating system runs the handshake and sends only
the CA certificates it finds in the Windows certificate stores, so there add them to the intermediate store, or have
the agent hold the CA in `Anchors`:

<!-- snippet: snmpv3-tls-read -->
```csharp
await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(
    managerCertificate,
    SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(agentCertificate))));
await using var channel = new SnmpChannel(
    new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.10"), SnmpTls.AgentPort), Version = SnmpVersion.V3 },
    exchange,
    new TsmCodec());
SnmpVariableSet system = await channel.GetVariablesAsync(["sysDescr.0", "sysUpTime.0"]);
```

With many agents, say per target how each session is opened in an `SnmpTlsTargetMap`. It is RFC 6353's
`snmpTlstmParamsTable` and `snmpTlstmAddrTable`: the certificate to present, and either the agent's pinned fingerprint
or the identity its validated certificate must carry (`*` for any):

<!-- snippet: snmpv3-tls-targets -->
```csharp
var tls = new SnmpTlsTargetMap([managerCertificate])
    .Add("core-1", new SnmpTlsTarget(ServerFingerprint: SnmpTlsCertificateMap.FingerprintOf(agentCertificate)))
    .Add("core-2", new SnmpTlsTarget(ServerIdentity: "core-2.example.net"));
await using var exchange = new TlsSnmpExchange(tls.Options(agents));
```

`tls.ToVarbinds()` serves both tables, and `tls.ServeOn(agent)` serves them writable, so a manager pins an agent or
changes the certificate presented to it with a SET.

### Discover the agent's engine

A TSM manager has no USM discovery, so before its first request the channel asks the agent for its engine as
RFC 5343 says: one GET of `snmpEngineID.0` under `localEngineID`, "the engine that receives this". The `TsmCodec`
names the engine it learned from then on (`codec.ContextEngineId`); net-snmp answers nothing else that names
`localEngineID`. An agent that serves no `snmpEngineID` keeps being addressed by `localEngineID`. Give the codec an
engine (`new TsmCodec(contextEngineId: id)`) to skip the discovery, for example to name an engine behind a proxy, and
read `snmpEngineID.0` yourself with `ContextEngineIdAsync`. The agent answers the snmpEngine group once it knows its
identity:

<!-- snippet: snmpv3-context-engine -->
```csharp
await using var listener = new TlsSnmpListener(
    new SnmpAgent(values).WithEngine(identity),
    new IPEndPoint(IPAddress.Any, SnmpTls.AgentPort),
    agentCertificate,
    managers);

byte[]? engineId = await channel.ContextEngineIdAsync();
```

A `UsmEngine` answers the group itself, so a v3 channel can discover any USM agent's context engine the same way.
The answer is `null` when the agent does not serve `snmpEngineID`.

## 8. Send and receive notifications over TLS

Traps and informs ride TLS the same way, on port 10162 (`SnmpTls.NotificationPort`). The sender is the ordinary
`SnmpNotificationSender` over a `TlsSnmpExchange` and a `TsmCodec`; an inform is acknowledged on the session it went
out on, so a reliable transport needs no retransmissions (`Retries = 0`):

<!-- snippet: snmpv3-tls-notify -->
```csharp
await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(
    agentCertificate,
    SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(managerCertificate))));
var sender = new SnmpNotificationSender(
    exchange,
    new TsmCodec(),
    RandomRequestIds.Shared,
    new SnmpTarget { Name = "nms", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), SnmpTls.NotificationPort), Version = SnmpVersion.V3, Retries = 0 });
bool acknowledged = await sender.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync();
```

A `TlsSnmpNotificationReceiver` admits each sender by its certificate, through the same map an agent uses, and is the
stream of what arrives, as the UDP receiver is. It acknowledges an inform once it is buffered; under a `Wait` policy
a full buffer holds that sender's session, so TCP carries the back-pressure instead of an inform being lost:

<!-- snippet: snmpv3-tls-receive -->
```csharp
await using var receiver = new TlsSnmpNotificationReceiver(
    new IPEndPoint(IPAddress.Any, SnmpTls.NotificationPort),
    managerCertificate,
    new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(agentCertificate), SnmpTlsMapping.CommonName));
await foreach (SnmpNotification notification in receiver)
    Console.WriteLine($"{notification.Source}: {notification.TrapOid}");
```

### Over DTLS

DTLS is the same transport over UDP (RFC 6353 §5), for agents that speak only datagrams. .NET has no DTLS, so it
lives in its own package, `Fathom.Snmp.Dtls`, built on BouncyCastle: the core SDK keeps no dependency, and only an
application that references the package takes one. `DtlsSnmpListener` and `DtlsSnmpExchange` take the same
certificates, map and client options as their TLS twins, so moving from TLS to DTLS changes one word on each side:

<!-- snippet: snmpv3-dtls -->
```csharp
await using var listener = new DtlsSnmpListener(
    new SnmpAgent(values).WithVacm(new Vacm()
        .AddPrincipal(TsmCodec.SecurityModel, "ops", "admins")
        .AddView("all", "1.3.6.1")
        .Grant("admins", readView: "all")),
    new IPEndPoint(IPAddress.Any, SnmpTls.AgentPort),
    agentCertificate,
    new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(managerCertificate), SnmpTlsMapping.Specified, "ops"));

await using var exchange = new DtlsSnmpExchange(_ => SnmpTls.Client(
    managerCertificate,
    SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(agentCertificate))));
await using var channel = new SnmpChannel(
    new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.10"), SnmpTls.AgentPort), Version = SnmpVersion.V3 },
    exchange,
    new TsmCodec());
SnmpVariableSet system = await channel.GetVariablesAsync(["sysDescr.0", "sysUpTime.0"]);
```

The listener answers a new client with a cookie before it spends a handshake on it (RFC 6347 §4.2.1), and closes a
session left idle for five minutes; the exchange opens a fresh one on the next request. Notifications go over DTLS the same way:
a `DtlsSnmpNotificationReceiver` admits senders by the same map, and the ordinary sender sends through a
`DtlsSnmpExchange`. A datagram's loss stays a loss over DTLS, so an inform keeps its retries:

<!-- snippet: snmpv3-dtls-notify -->
```csharp
await using var receiver = new DtlsSnmpNotificationReceiver(
    new IPEndPoint(IPAddress.Any, SnmpTls.NotificationPort),
    managerCertificate,
    new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(agentCertificate), SnmpTlsMapping.CommonName));

await using var exchange = new DtlsSnmpExchange(_ => SnmpTls.Client(
    agentCertificate,
    SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(managerCertificate))));
var sender = new SnmpNotificationSender(
    exchange,
    new TsmCodec(),
    RandomRequestIds.Shared,
    new SnmpTarget { Name = "nms", EndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), SnmpTls.NotificationPort), Version = SnmpVersion.V3 });
bool acknowledged = await sender.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync();
```

### Count the sessions

Every TLS and DTLS listener and exchange counts its sessions as SNMP-TLS-TM-MIB's `snmpTlstmSession` group does, in
its `Statistics`. A client counts the sessions it opened, closed and failed to open, and the agents it did not trust:
a certificate that validates but is not the pinned one is `snmpTlstmSessionUnknownServerCertificate`, and one that
does not validate is `snmpTlstmSessionInvalidServerCertificates`. A server counts the sessions it accepted and saw
end, and the clients its map named no one. `Statistics.ToVarbinds()` is the group as an agent serves it.
The certificate map serves itself the same way: `map.ToVarbinds()` is `snmpTlstmCertToTSNTable`, a row per rule in
the order they are tried, read-only. `map.ServeOn(agent)` serves it writable instead: the rules become the agent's rows,
and the map reads them from then on, so a manager's SET of the table decides who the next session is. A fingerprint
must use SHA-256, SHA-384 or SHA-512. Replace SHA-1 pins before upgrading.
[The current transport rules](https://www.rfc-editor.org/rfc/rfc9456.html#section-2) require TLS or DTLS 1.2 or later.
For client certificates validated through a CA, set `SnmpTlsCertificateMap.RevocationMode` to match your deployment.
It defaults to `NoCheck`. A direct leaf pin compares the certificate fingerprint.

When applying a VACM notify view to a TLS or DTLS sender, grant the configured target name access under
security model 4 at `authPriv`. The incoming certificate map controls the identity of a connecting client.

## 9. Change a user's keys over SNMP

A v3 channel changes its user's keys on the agent with one SET of `usmUserTable`'s key-change columns
(RFC 3414 §5), so neither new key crosses the wire. The replacement keeps the user's name and protocols. After a successful change, open a channel with the new user.

Use the `user` from step 1. This standalone example uses the default UDP engine directly because
`ChangeKeysAsync` belongs to `V3SnmpChannel`. A channel from the DI factory normally has decorators
around it. Creating a separate engine here does not inherit a host's transport settings or guards.

<!-- snippet: snmpv3-change-keys -->
```csharp
await using var engine = new SnmpEngine();
await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget
{
    Name = "vault-1",
    EndPoint = IPEndPoint.Parse("10.0.0.5:161"),
    Version = SnmpVersion.V3,
    User = user,
});
UsmUser rotated = UsmUsers.Define("ops", u => u
    .WithAuth(AuthProtocol.HmacSha256, "auth-pass-5678")
    .WithPriv(PrivProtocol.Aes128, "priv-pass-5678"));
if (channel is not V3SnmpChannel v3)
    throw new InvalidOperationException("Key changes require an SNMPv3 USM channel.");
await v3.ChangeKeysAsync(rotated);
```

To change another user's keys, pass that user, with its keys in force, as the second argument. The agent's access
control decides whether you may.

A `UsmEngine` takes a user's change of its own keys. The new keys hold for the life of the engine, or until its
store hands back new users. A change made over SNMP is not written back to the store.

## Next steps

- [Manage credentials at scale](credentials-at-scale.md)
- [Control access (VACM)](access-control.md)
- [Serve an agent](serve-an-agent.md)
