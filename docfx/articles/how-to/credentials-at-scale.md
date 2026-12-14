<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Manage credentials at scale

A community string or a v3 passphrase is written once, in one place, and named everywhere else. The place is
the configuration's `Security:` section for a manager, and an `IUsmUserStore` for an agent's engine; both keep
secrets out of source, out of logs and out of the environment block.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `context`; `values`, the
`SnmpVariableSet` an agent serves, built in [Serve an agent §1](serve-an-agent.md#1-serve-a-set); and `identity`, the
agent's `SnmpEngineIdentity` from [Use SNMPv3 §3](snmpv3.md#3-persist-the-engine-identity).

- **Minimum:** an `IUsmUserStore` handed to `new UsmEngine(identity, store)`.
- **Fits into:** the configuration's `Security: Users:` (which is itself a store, §2), the service's key-per-file
  secrets, and systemd credentials — see [Run as a service](run-as-a-service.md#3-secrets-as-files).

## 1. Say a community once

A community is a reach word, and reach cascades: the environment says it once, a scope narrows it, and the
exception says its own — the nearest word wins:

# [C#](#tab/csharp)

<!-- snippet: credentials-at-scale-community -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .WithCommunity("ops")                                               // said once, for everything beneath
        .Scope("dc-a", dc => dc
            .Target("core-1", "10.0.0.1")
            .Target("core-2", "10.0.0.2")
            .Target("legacy-1", "10.0.0.9", legacy => legacy.WithCommunity("public"))));   // the exception says its own
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: credentials-at-scale-community -->
```yaml
Fathom:
  Environments:
    lab:
      Community: ops                     # said once, for everything beneath
      Scopes:
        dc-a:
          Targets:
            - { Name: core-1, Address: 10.0.0.1 }
            - { Name: core-2, Address: 10.0.0.2 }
            - { Name: legacy-1, Address: 10.0.0.9, Community: public }   # the exception says its own
```

---

`SnmpTarget.Community` is a `ProtectedSecret`: it compares and reveals on request, and renders as
`***` everywhere else, so a target that ends up in a log line does not carry its community with it.

## 2. Source v3 users from a store

`IUsmUserStore` is one method, `GetUsers()`, and five implementations ship:

| Store | Made by | Reads from |
| --- | --- | --- |
| inline | `UsmUsers.Inline(b => b.AddUser("ops", u => u.WithAuth(...).WithPriv(...)))` | code |
| the configuration | `SnmpGraphUsmUserStore` | `Security: Users:`, live under reload |
| a directory | `UsmUsers.FromDirectory("/etc/fathom/users", prefix: "usm.")` | one file per user |
| systemd credentials | `UsmUsers.FromSystemdCredentials()` | `$CREDENTIALS_DIRECTORY`, decrypted for this unit only |
| the kernel keyring | `UsmUsers.FromKeyring()` | Linux keyrings, never on disk |

A directory store reads `usm.<name>` files in a small key-value form:

```text
# /etc/fathom/users/usm.ops
auth=HmacSha256
authPassword=auth-pass-1234
priv=Aes128
privPassword=priv-pass-1234
```

The keys are `auth`, `authPassword` or `authKey` (the key the passphrase means, as hex), `priv`, `privPassword` or
`privKey`, `context` and `engineId`. A file with any other key, or one that does not describe a user RFC 3414 has
— a protocol with nothing to derive a key from, privacy without authentication, a passphrase under eight octets —
is skipped and logged by name (event 1109), and the users beside it are served.

<!-- snippet: credentials-at-scale-directory -->
```csharp
IUsmUserStore users = UsmUsers.FromDirectory("/etc/fathom/users", prefix: "usm.").WithCache(TimeSpan.FromMinutes(5));
await using var listener = new UdpSnmpListener(new SnmpAgent(values), bind, usm: new UsmEngine(identity, users));
```

`WithCache(ttl)` is the decorator that makes a store that reads files or a keyring cheap to ask on every
request: it re-reads after the TTL, so a rotated file is picked up without a restart.

## 3. Rotate without a restart

For a manager, the configuration is the store: change a passphrase in the file the host watches, and the
environment composes itself again with the new user; channels minted after that carry it. For an agent, a
cached directory or keyring store re-reads on its TTL. Neither path restarts a socket.

## 4. Write your own store

<!-- snippet: credentials-at-scale-own-store -->
```csharp
public sealed class VaultUsmUserStore(VaultClient vault) : IUsmUserStore
{
    public IReadOnlyDictionary<string, UsmUser> GetUsers() => vault.Read("snmp/users")
        .ToDictionary(entry => entry.Name, entry => UsmUsers.Define(entry.Name, u => u.WithAuth(entry.Auth, entry.AuthPassword).WithPriv(entry.Priv, entry.PrivPassword)));
}
```

Wrap it in `.WithCache(...)` and it is as cheap as the built-in ones.

## 5. Know what is never persisted

Localized keys are derived in memory from the passphrase and the engine id and are never written anywhere.
The `[Secret]` classification on every passphrase and community property, and the framework's redaction, are
what keep them out of the log, including at Trace — see [Troubleshoot](troubleshoot.md#2-turn-on-the-log).

## Next steps

- [Use SNMPv3](snmpv3.md)
- [Run as a service](run-as-a-service.md)
