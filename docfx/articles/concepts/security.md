# Security

SNMP has three versions with two security models, an access-control model that sits above both, and an
identity an agent must keep across restarts. This page explains the concepts; the code lives in
[Use SNMPv3](../how-to/snmpv3.md), [Control access](../how-to/access-control.md) and
[Manage credentials at scale](../how-to/credentials-at-scale.md).

## Where this sits

```mermaid
flowchart LR
    T["SnmpTarget: Community or UsmUser"] -->|"v1/v2c · v3 USM"| A["ISnmpAgent"]
    ID["SnmpEngineIdentity · UsmEngine"] -->|"new UdpSnmpListener(agent, usm:)"| A
    V["Vacm"] -->|"WithVacm · AddSnmpAgent"| A
    SEC["ProtectedSecret · [Secret]"] -->|"seals"| T
```

Security wraps rungs 2, 3 and 10 of [The components](components.md#10-isnmplistener-an-agent).

## Communities (v1 and v2c)

A **community** is a shared string sent in the clear on every message; it is the only credential v1 and
v2c have. RFC 3584 makes it the *security name* for both versions, which is why one `Vacm.AddCommunity`
mapping admits a v1 and a v2c request alike. In Fathom a community is `SnmpTarget.Community`, a
`ProtectedSecret` (below) with the default `"public"`.

Two facts shape how failures look: an agent that rejects a community usually answers with **silence**, so a
wrong community is indistinguishable from an unreachable host (an `SnmpUnreachableException`, not an error status); and a
GETBULK reply to a spoofed source is an amplification vector, so Fathom's agent caps every unauthenticated reply (a
community's, and a v3 noAuthNoPriv one whatever `msgMaxSize` it claims) at one MTU and byte-budgets every response.

## USM (v3)

The User-based Security Model authenticates and optionally encrypts each message for a named **user**. A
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

What the SDK does for a v3 target, so that you do not: **engine discovery** (a first empty request learns
the agent's engine ID and clock), **key localization** (a passphrase becomes a key bound to that engine,
`Kul = H(Ku ‖ engineID ‖ Ku)`), and the **timeliness window** (an authenticated message whose engine boots
or time is more than 150 seconds off is refused — replay protection, in both directions). Localized keys
are cached per `(endpoint, user)`, never per endpoint alone, so one user's keys never serve another. A
failed authentication surfaces as `SnmpAuthenticationException` naming the USM counter the agent reported.

## Engine identity, and why it must persist

An authoritative engine — any agent Fathom serves, and any inform receiver — has an `SnmpEngineIdentity`:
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
and the engine and every trap sender built on one identity tell it. `enterprise` is your
IANA Private Enterprise Number. The configuration has no key for it: an identity is passed where a v3 agent or
sender is built, and the container's sender factory mints an ephemeral one when none is composed.

## VACM: who may see what

View-based Access Control (RFC 3415) sits above both security models and answers the same question for a
community and a USM user: which objects may this principal read, and which may it write. The model:

1. A **security name** — a community, or a USM user name — maps to a **group** (`AddCommunity`, `AddUser`).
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

VACM is `Vacm` (the declarative configuration) applied by the `VacmAgent` decorator — `agent.WithVacm(vacm)`
by hand, `AddSnmpAgent("core", _ => agent).AddVacm(vacm => …)` through DI, on that one agent's builder. The configuration freezes when serving starts; changing it afterwards
throws. The notify view is declared and readable (`AccessFor(group).Notify`) but not yet enforced on the
sending path; that and what else Fathom does not implement of RFC 3415 (context matching, view-family masks)
is listed in [RFC conformance](../reference/rfc-conformance.md).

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
the configuration, a key-per-file directory (systemd's `LoadCredential` mounts one at `$CREDENTIALS_DIRECTORY`) or
an environment variable, under the same key the file would use. Or it is an **`enc.v1.` token** produced by
`FathomSecretProtector` (PBKDF2-SHA256 + AES-256-GCM; a wrong passphrase fails the GCM tag, never returns
garbage). `AddFathomSecretProtection` composes the passphrase, and then a token reads as the secret it holds
wherever a secret may be written: a community at any level, in a policy or on an agent, and a v3 user's
passphrases and keys. A token nothing composed can read is refused **at start**, naming the key, and never used as
if it were the secret. The configuration keeps the token, so an export carries what the file says.

Where an agent's users come from is a pluggable store, `IUsmUserStore`: inline (`UsmUsers.Inline`), a
directory of credential files (`UsmUsers.FromDirectory`), systemd credentials (`UsmUsers.FromSystemdCredentials`),
a keyring (`UsmUsers.FromKeyring`), and `Cached(ttl)` over any of them. The sample store persists samples
only; a `SampleRecord` has no community and no passphrase.

## Next

- [Use SNMPv3](../how-to/snmpv3.md) — a v3 target and a v3 agent.
- [Control access (VACM)](../how-to/access-control.md) — views, groups and predicates in code.
- [Manage credentials at scale](../how-to/credentials-at-scale.md) — stores, files and encrypted exports.
