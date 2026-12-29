# Security

Fathom supports community-based v1 and v2c and two models for v3, USM and TSM.
Access control determines what each principal may do. The code lives in [Use SNMPv3](../how-to/snmpv3.md), [Control access](../how-to/access-control.md) and
[Manage credentials at scale](../how-to/credentials-at-scale.md).

## Where this sits

```mermaid
flowchart LR
    T["Target credentials or transport certificates"] -->|"v1/v2c · v3 USM · v3 TSM"| A["ISnmpAgent"]
    ID["SnmpEngineIdentity · UsmEngine"] -->|"new UdpSnmpListener(agent, usm:)"| A
    TLS["SnmpTlsCertificateMap · TlsSnmpListener"] -->|"TSM (model 4)"| A
    V["Vacm"] -->|"WithVacm · AddSnmpAgent"| A
    SEC["ProtectedSecret · [Secret]"] -->|"seals"| T
```

Security wraps rungs 2, 3 and 10 of [The components](components.md#10-isnmplistener-an-agent).

## Communities (v1 and v2c)

A **community** is a shared string sent in the clear on every message; it is the only credential v1 and
v2c have. Fathom uses the community itself as the security name for both versions, so one `Vacm.AddCommunity`
mapping admits a v1 and a v2c request alike. In Fathom a community is `SnmpTarget.Community`, a
`ProtectedSecret` (below) with the default `"public"`.

Rejecting a community can leave the manager waiting for a reply until timeout. A timeout alone
cannot identify the cause. Fathom limits community and unauthenticated USM replies to 1,472 bytes
to limit the size of replies sent before the sender has been authenticated.

## USM (v3)

The User-based Security Model supports unauthenticated, authenticated and encrypted traffic for a named **user**. A
`UsmUser` is `UserName`, `Auth` + `AuthPassword`, `Priv` + `PrivPassword`, and a `ContextName`. The
protocols the code supports:

| `AuthProtocol` | RFC | | `PrivProtocol` | RFC |
| --- | --- | --- | --- | --- |
| `None` | | | `None` | |
| `HmacMd5` | 3414 | | `Des` | 3414 (CBC-DES) |
| `HmacSha1` | 3414 | | `Aes128` | 3826 |
| `HmacSha224` | 7860 | | `Aes192`, `Aes256` | draft-blumenthal-aes-usm-04 key extension |
| `HmacSha256` | 7860 | | `Aes192Reeder`, `Aes256Reeder` | the Reeder key extension (Cisco-class devices) |
| `HmacSha384` | 7860 | | | |
| `HmacSha512` | 7860 | | | |

The BCL ships no SHA-224, so `HmacSha224` is the one hash Fathom computes itself, held to the published test
vectors. AES-192 and AES-256 are not in an RFC; two
key-extension dialects exist in the field, and both are offered because a wrong dialect authenticates and
then fails to decrypt.

The three **security levels** (`SnmpSecurityLevel`) follow from what a user carries: `NoAuthNoPriv`,
`AuthNoPriv`, `AuthPriv`. Privacy requires authentication; `UsmUser.Validate` refuses a user whose
combination RFC 3414 does not have.

For an authenticated USM request, discovery can supply the engine ID. Fathom localizes keys to
that ID and caches state by endpoint and user. It learns the clock from **authenticated** messages.
The authoritative engine checks the boots count and a 150-second time window. A manager can learn a
newer clock from an authenticated reply. See [USM processing](https://www.rfc-editor.org/rfc/rfc3414.html#section-3.2).
A credential-related Report may produce `SnmpAuthenticationException`. With no usable reply the
request can time out.

## Engine identity, and why it must persist

The authoritative USM engine is the receiver for commands and informs, and the sender for traps. Its `SnmpEngineIdentity` holds
its **snmpEngineID** (RFC 3411 §5) and its **snmpEngineBoots** counter (RFC 3414 §2.2). Both must survive a
restart:

- The engine ID keys every manager's localized credentials. An agent that mints a new ID per process
  invalidates every manager's keys and forces rediscovery; two agents sharing an ID share key material.
- Boots is not bookkeeping. Replay protection is derived from (boots, time), and an engine's clock
  legitimately runs backwards exactly once — at a reboot. Incrementing boots is the only way to say so. An
  agent that restarts with the same boots value looks, to a correct manager, exactly like a replayed
  capture, and that manager locks it out.

`SnmpEngineIdentity.FromFile(path, enterprise)` is the production form: read the identity, increment
boots, write it back, once per process start; `FromFile(path, engineId)` keeps the count the same way for an
ID assigned elsewhere, which is what a configured `EngineId` does. `SnmpEngineIdentity.Create(enterprise)`
mints an ephemeral one (fine in a lab, wrong in production), and `FromEngineId` adopts an ID whose count you
keep yourself. The identity carries the engine's clock too: `Time` is snmpEngineTime, counted from the start,
and the engine and every trap sender built on one identity tell it. `enterprise` is your IANA Private Enterprise Number. In config, `Agents:` and `Receivers:` both expose
`EngineId`, `EngineIdFile`, and `Enterprise`; an identity can also be passed where a v3 agent or sender is built, and
the container's sender factory mints an ephemeral one when none is composed.

## TSM over TLS and DTLS (v3)

The **Transport Security Model** (RFC 5591, `securityModel = 4`, `TsmCodec`) delegates message authentication and
encryption to a secure transport instead of USM keys:

- **TLS over TCP** (RFC 6353, ports 10161/10162): `TlsSnmpExchange`, `TlsSnmpListener`, and
  `TlsSnmpNotificationReceiver` over .NET's `SslStream`.
- **DTLS 1.2 over UDP** (RFC 6353 §5, RFC 6347, ports 10161/10162): `DtlsSnmpExchange`, `DtlsSnmpListener`, and
  `DtlsSnmpNotificationReceiver` in the optional `Fathom.Snmp.Dtls` package on BouncyCastle. (DTLS 1.3 / RFC 9147 is
  not yet supported.)

Peers present X.509 certificates mapped to VACM security names through `SnmpTlsCertificateMap`
(`snmpTlstmCertToTSNTable`: specified, SAN `rfc822`/`DNS`/`IP`/`any`, or `CommonName`), and outgoing targets are
pinned or matched via `SnmpTlsTargetMap` (`snmpTlstmParamsTable`, `snmpTlstmAddrTable`). Context engine ID discovery
uses RFC 5343 `localEngineID` (`0x8000000006`). See [Use SNMPv3](../how-to/snmpv3.md).

## Choosing a security model

| Model | Use when | Protection | Credential lifecycle | Default ports |
| --- | --- | --- | --- | --- |
| **v1 / v2c (Community)** | legacy devices or isolated lab networks only | none: community and data travel in clear text | shared string (`Community`) | UDP/TCP 161, UDP 162 |
| **v3 USM (RFC 3414 / 7860)** | modern managed devices without PKI | choose `AuthPriv` for authentication and privacy, using SHA-2 and AES where supported | passphrases or `Ku` keys + persisted `snmpEngineBoots` | UDP/TCP 161, UDP 162 |
| **v3 TSM over TLS / DTLS (RFC 5591 / 6353)** | certificate-based PKI deployments | mutual X.509 authentication and transport encryption, with TLS versions governed by host policy | X.509 certs + `SnmpTlsCertificateMap` / `SnmpTlsTargetMap` | TCP/UDP 10161, 10162 |

## VACM: who may see what

View-based Access Control (RFC 3415) applies to all of these models and answers the same question for a
community, a USM user, and a TSM certificate principal: which objects may this principal read, and which may it write.
The model:

1. A **security name** — a community, a USM user name, or a TSM certificate identity — maps to a **group**
   (`AddCommunity`, `AddUser`, `AddPrincipal`).
2. A **view** is a named set of OID subtree rules, each included or excluded (`AddView`, `Exclude`). An
   OID is in view per the **longest** subtree that prefixes it; where two rules name the same subtree, the
   exclusion wins, so declaration order never decides access. If no rule matches, it is excluded.
3. A group is **granted** its read view, write view and notify view (`Grant(group, readView:, writeView:,
   notifyView:)`) — RFC 3415 §2.5's three; an unset view denies that access.

Enforcement happens **in the traversal**: a GETNEXT or GETBULK skips out-of-view objects and continues, so
a confined walk returns fewer rows rather than stopping at the wall. A write outside the view answers
`noAccess` at the offending binding's index. A group with no view of the kind a request needs — no read view
for a read, no write view for a write — is refused whole with `authorizationError`, index 0 (RFC 3413 §3.2;
`noSuchName` to a v1 manager): the objects are there, and this principal has no right to them. A request from a principal in **no group is dropped without a
response** — `authorizationError` is deliberately never emitted, so an agent is not an oracle for guessing
communities. The view also admits **predicates** (`AddView("writables", mib, node => node.Access ==
SmiAccess.ReadWrite)`) — a Fathom extension above RFC 3415 for selections a subtree cannot express; the
longest matching subtree rule still wins wherever one matches.

VACM is `Vacm` (the declarative config) applied by the `VacmAgent` decorator — `agent.WithVacm(vacm)`
by hand, `AddSnmpAgent("core", _ => agent).AddVacm(vacm => …)` through DI, on that one agent's builder. The config freezes
when serving starts; changing it afterwards throws. Context matching (`context`, `contextMatch`, `noSuchContext`),
security model and security level selection, view-family masks, and outgoing notify-view enforcement
(`sender.WithVacm(vacm)`) are implemented; what Fathom does not implement of RFC 3415 (serving the `vacm*` MIB tables
and RFC 3584 community-to-context mapping) is listed in [RFC conformance](../reference/rfc-conformance.md).

## Gates on the agent

Independent of VACM, an agent decides with what the listener tells it. Every request reaches `ISnmpAgent.HandleAsync`
with an `SnmpRequestContext`: the `SecurityModel`, the `SecurityName` (community or user), the `SecurityLevel`
the message actually carried, the `ContextName` and the `Source` endpoint. `SnmpNetworkCommunities` is the
shipped gate on the source: it wraps an agent and admits a community only from the network it is declared
for (the `Communities` map of an `Agents:` entry). A gate of your own is the same shape, an `ISnmpAgent`
around another that answers `null` to drop, registered outermost
([Channels and decorators](channels-and-decorators.md#the-agent-side-follows-the-same-rule)).

Without a VACM, `SnmpAgent` itself grants reading and writing separately: `community` reads (anyone when it
is `null`), `writeCommunity` writes, every USM user the engine serves reads, and only the users named in
`writeUsers` write — net-snmp's `rocommunity`/`rwcommunity` and `rouser`/`rwuser`. A SET from anyone else
is answered `authorizationError` and changes nothing. A VACM write view, when there is one, decides instead.
A configured agent that serves v3 (`EngineId` or `EngineIdFile`) with no `Community`/`Communities` declared closes
v1/v2c community access automatically (`SnmpCommunitiesClosed`), and `SecurityLevel` sets the minimum accepted level. Requiring authentication also excludes community requests.

## Secrets: `[Secret]` and `ProtectedSecret`

The SDK knows which of its own fields are secrets. `[Secret]` marks a model property — `SnmpTarget.Community`,
`UsmUser.AuthPassword`, `UsmUser.PrivPassword`, and the matching keys of the config-file model — and
`FathomSecrets` discovers the marks once by reflection, so redaction, encryption and auditing read the mark
rather than keeping a list. A new secret field is covered by adding the attribute, not by a second edit.

In memory a secret is a **`ProtectedSecret`**: AES-GCM ciphertext under a per-process key, never a plaintext
field, so a heap dump yields ciphertext. A string assigns implicitly (`Community = "public"` reads naturally);
there is deliberately no implicit conversion back — `Reveal()` produces the plaintext transiently at the
moment of use, `ToString()` is redacted, and equality compares a keyed fingerprint so two secrets of the same
value are equal (a `UsmUser` still keys a cache) while the plaintext stays sealed.

At rest a secret is one of three things. It is a **reference**, `secret://store/path`, to a store the
[`Secrets`](../reference/config-file.md#secrets) section names: a directory of files, the environment, or a vault. Or it
is **not in the file** — the configuration providers that already exist lay it over
the config, a key-per-file directory (systemd's `LoadCredential` mounts one at `$CREDENTIALS_DIRECTORY`) or
an environment variable, under the same key the file would use. Or it is an **`enc.v1.` token** produced by
`FathomSecretProtector` (PBKDF2-SHA256 + AES-256-GCM; a wrong passphrase fails the GCM tag, never returns
garbage). `AddFathomSecretProtection` composes the passphrase, and then a token reads as the secret it holds
wherever a secret may be written: a community at any level, in a policy or on an agent, and a v3 user's
passphrases and keys. A token nothing composed can read is refused **at start**, naming the key, and never used as
if it were the secret. The config keeps the token, so an export carries what the file says.

Where an agent's users come from is a pluggable store, `IUsmUserStore`: inline (`UsmUsers.Inline`), a
directory of credential files (`UsmUsers.FromDirectory`), systemd credentials (`UsmUsers.FromSystemdCredentials`),
a keyring (`UsmUsers.FromKeyring`), and `Cached(ttl)` over any of them. The sample store persists samples
only; a `SampleRecord` has no community and no passphrase.

## Next

- [SNMP on the wire](wire-and-protocol.md) — ASN.1 BER, SMIv2, discovery flows, and wire error mapping.
- [Use SNMPv3](../how-to/snmpv3.md) — a v3 target and a v3 agent.
- [Control access (VACM)](../how-to/access-control.md) — views, groups and predicates in code.
- [Manage credentials at scale](../how-to/credentials-at-scale.md) — stores, files and encrypted exports.
