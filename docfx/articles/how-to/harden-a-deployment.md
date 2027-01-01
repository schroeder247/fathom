# Harden a deployment

A checklist for running Fathom where the network is not yours alone. [Security](../concepts/security.md) explains the
models; this page is what to choose and what to turn on.

## Prerequisites

- A config that works in a lab.
- [Use SNMPv3](snmpv3.md) and [Manage credentials at scale](credentials-at-scale.md) for the steps this page points to.

## 1. Prefer SNMPv3 with authentication and privacy

A community is sent in clear text with every message, and so is every value read with it. Anyone on the path can read
both, and on a write community can change the device. Use v1 and v2c only on a management network you trust, with
read-only communities, and never across a network you do not control.

[A network scan](../reference/network-requirements.md#what-scans-a-network) sends the community to every address it asks,
whoever holds it, and `Discover: arp://…` sends it to every machine in a device's ARP table. List the devices rather than
discovering them, or discover with SNMPv3.

## 2. Choose current algorithms

Fathom implements every algorithm devices in the field speak, including old ones. Which to use:

| | Authentication | Privacy |
| --- | --- | --- |
| **Use** | `HmacSha256`, `HmacSha384`, `HmacSha512` (RFC 7860) | `Aes128` (RFC 3826); `Aes192` or `Aes256` where the device supports them |
| **Only for devices that offer nothing better** | `HmacSha1`, `HmacSha224` | |
| **Avoid** | `HmacMd5` | `Des` |
| **Never on an untrusted network** | `None` | `None` |

AES-192 and AES-256 are not in an RFC and come in two dialects (`Aes256` and `Aes256Reeder`). A wrong dialect
authenticates and then fails to decrypt, so confirm which one a vendor uses before rolling it out.

To refuse weaker traffic at an agent you serve, set its `SecurityLevel` to `AuthPriv`: it then answers only signed
and encrypted v3, and stays silent to v1 and v2c.

> [!NOTE]
> Fathom makes no FIPS 140 claim. Hashing and encryption use .NET's cryptography, which follows the operating
> system's, with one exception: .NET ships no SHA-224, so `HmacSha224` is computed in managed code.

## 3. Keep secrets out of files and logs

- Supply communities and passphrases from a secret source, not the config file: key-per-file (systemd
  `LoadCredential`, a Kubernetes secret volume) or environment variables. [Run as a service](run-as-a-service.md)
  shows both. On a machine a person signs in to, [the operating system's own store](keep-secrets-in-the-os-store.md) keeps them.
- Store localized keys rather than passphrases where you can (`ConvertTo-SnmpUsmKey`, `AuthKey` and `PrivKey`): a
  key cannot be reused as a password elsewhere.
- **Turn redaction on in an application host.** Every secret property is classified, and `AddFathom()` registers a
  redactor that erases them, but a library does not reconfigure its host's logging. Call
  `builder.Logging.EnableRedaction()` before `Build()`. The CLI and the PowerShell module do this themselves.
- `fathom config show` and `Export-FathomConfig` print `***` for secrets, so their output is safe to attach
  to a ticket.

## 4. Persist engine identity

Any agent you serve, and any receiver of informs, has an engine ID and a boots counter that must survive a restart.
An agent that comes back with the same boots value looks like a replayed capture, and correct managers lock it out.
Give each one a persisted identity as [Security](../concepts/security.md#engine-identity-and-why-it-must-persist)
describes, and never copy one identity to two processes.

## 5. Restrict what an agent answers

For an agent Fathom serves, grant by view rather than by community alone: [Control access (VACM)](access-control.md).
Give write access to a named group, on the subtree that needs it, at `AuthPriv`.

## 6. Lock the HTTP surface

If the host maps `MapFathom()`:

- it refuses to start without `AddAuthorization`, and its routes require an authorized caller;
  `Api: AllowAnonymous` exists for a lab and should not be set anywhere else;
- writing the config over HTTP is off unless enabled (`405`), so leave `Writable` unset unless you need it;
- a caller who may write still cannot have a held community sent to a new address (`403`), but can point an SNMPv3 device
  at one: v3 never sends a passphrase, yet whoever receives the request can guess at a weak one offline, so use long
  passphrases and give `Api: WritePolicy` only to people who may hold the credentials;
- terminate TLS in front of it as you would any internal API.

See [Serve the host over HTTP](serve-over-http.md).

## 7. Keep AgentX local

AgentX has no authentication: anything that can connect to a master can register subtrees and answer for them. Listen
on a Unix socket or loopback only. Fathom refuses a master listener reachable beyond the host; use a mutually
authenticated tunnel terminating locally when a subagent must run elsewhere.

## 8. Run with least privilege

- Run the service as its own unprivileged account.
- Polling needs no privilege. Binding 161 or 162 does: grant the one capability (`CAP_NET_BIND_SERVICE` on Linux)
  rather than running as root, or bind a high port and redirect.
- The service needs to read its config and secrets and, with a store, write its database; nothing else.

## 9. Verify what you install

Release artifacts carry a `SHA256SUMS.txt` and a build provenance attestation; the installers are not code-signed
yet. [Install](../get-started/install.md#verify-a-download) shows both checks. Third-party components and their
licences are listed in `THIRD-PARTY-NOTICES.md` at the repository root.

## Next steps

- [Network requirements](../reference/network-requirements.md).
- [Monitor Fathom](monitor-fathom.md), for the authentication-failure signals.
- Report a vulnerability as the repository's `SECURITY.md` describes.
