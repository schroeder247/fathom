<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# The estate, from a directory

**A directory information tree is already the hierarchy Fathom composes over.** An organisation's OU tree
says which site a switch is in, which customer owns it and who may read it — so `Fathom.Snmp.Ldap` does not map a
directory onto the configuration, it *reads the configuration out of the directory*. The distinguished name is the
path, the attributes are the words, and group membership is the assignment.

<!-- snippet: directory-estate -->
```csharp
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Configuration
    .AddFathomDirectory(ldap =>                    // the estate: environments, scopes, devices — the organisation's
    {
        ldap.Server = "adlds.example";             // or ldaps://adlds.example:636
        ldap.BaseDn = "OU=Fathom,DC=acme,DC=local";
    })
    .AddYamlFile("fathom.yaml")                      // the ask: watches, policies — the monitoring team's
    .AddCommandLine(args);                         // and on the fly

// Later wins, so this reads: the directory is the base, the file refines it, an argument settles it.
// Put the directory LAST instead and it overrides the file — which is what a site wants when the
// directory is authoritative for everything. Both are legitimate; the order is the decision.

builder.Services.AddFathom(builder.Configuration);
```

Both are layers of one configuration, merged by the framework. Neither has to know about the other.

## The tree is the tree

```
OU=Fathom,DC=acme,DC=local              the base
└── OU=acme                             an environment
    └── OU=east                         a site
        └── OU=dc-a                     deeper than a site: folded
            └── CN=core-1               a device
```

becomes the configuration you would otherwise write:

# [C#](#tab/csharp)

<!-- snippet: directory-tree -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("acme", acme => acme
        .Scope("east", east => east
            .Target("core-1", "10.40.0.1", core1 => core1.WithTags("ou=dc-a"))));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: directory-tree -->
```yaml
Fathom:
  Environments:
    acme:
      Scopes:
        east:
          Targets:
            - { Name: core-1, Address: 10.40.0.1, Tags: { ou: dc-a } }
```

---

The first relative name under the base is an environment and the second is a site; an entry that carries an
address is a device in that site. The configuration holds one level of sites, so an OU deeper than a site is not
a level of it: its words and assignments are **folded** onto every device beneath it — the OUs from just
under the site down to the device, nearest last, so the nearest word still wins exactly as a deeper level
would have — and the OUs between the site and the device become the device's `ou` label (`dc-a`, or
`floor2/switches` two OUs down), which a policy or a filter selects on: `Tag("ou") == "dc-a"`. A device directly under the base sits
in an environment named for the base itself.

## Attributes are the words

An OU's attributes are the words everything beneath it inherits — the cascade the tree already has, said
where the organisation says it. A device's own word beats them.

| Word | Default attribute | Where it may be said |
| --- | --- | --- |
| Name | `fathomName`, else the `cn` | a device |
| Address | `fathomAddress`, `ipHostNumber`, `dNSHostName` | a device |
| Community | `fathomCommunity` | a level or a device |
| Version | `fathomSnmpVersion` (`V1`, `2c`, `3` — however it is spelled) | a level or a device |
| USM user | `fathomUsmUserName` | a level or a device |
| Interval | `fathomInterval` (`30s`, `5m`, `00:00:30`) | a level or a device |
| Timeout, Retries | `fathomTimeout`, `fathomRetries` | a level or a device |
| Tags | `fathomTag`, one per value: `role=core`, or a bare `poe` | a level or a device |
| Watches, Policies | `fathomWatch`, `fathomPolicy`, by name, one per value | a level or a device |

Every name is a default. `ldap.Attributes.Address` is a list, so `ldap.Attributes.Address.Insert(0, "managementIp")`
teaches it your spelling without touching anything else.

## Groups are the assignment

A directory already records who belongs to what. A group whose name starts with one of Fathom's prefixes
assigns the rest of its name to every member:

| Group | What it assigns |
| --- | --- |
| `fathom-watch-ports` | the `ports` watch |
| `fathom-policy-v3-only` | the `v3-only` policy |
| `fathom-tag-critical` | the label `critical` |

A group of the organisation's own — `Domain Computers` — means nothing to Fathom and is ignored. The
prefixes are `ldap.Groups.WatchPrefix` and friends.

**The directory assigns; the configuration declares.** A group that names a watch no configuration declares is refused at
startup, naming the level it was assigned at — a mistake in the directory, said where it was made.

## Identities

A USM user is an entry of class `fathomUsmUser`: its name, its protocols, its passphrases. Two ways to use
them, and the second keeps passphrases out of the configuration altogether:

<!-- snippet: directory-identities -->
```csharp
// 1. Rendered into Security:Users:, as a JSON file would carry them.
builder.Configuration.AddFathomDirectory(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = "OU=Fathom,DC=acme,DC=local"; });

// 2. Read at use, by the engine, and never written into the configuration.
builder.Services.AddSnmpDirectoryUsers(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = "OU=Fathom,DC=acme,DC=local"; });
```

### One directory, described once

The estate is a *configuration source* and is built before the container exists, so the three consumers
cannot share a registration — they share the options object instead. Every one of them takes an
`LdapDirectoryOptions` as well as a lambda (`twin` is the `SnmpTwin` the agent serves, as in
[Serve and proxy](../tutorial/06-serve-and-proxy.md#replay-history-through-a-twin)):

<!-- snippet: directory-described-once -->
```csharp
var directory = new LdapDirectoryOptions
{
    Server = "adlds.example",
    BaseDn = "OU=Fathom,DC=acme,DC=local",
    // and the bind, the TLS mode, the CA, the attribute map — once
};

builder.Configuration.AddFathomDirectory(directory);
builder.Services.AddSnmpDirectoryUsers(directory);
builder.Services.AddSnmpAgent("sim", _ => new SnmpAgent(twin)).AddDirectoryVacm(directory);
```

Written out three times instead, the server, base DN, bind, TLS and certificate words drift apart — and the
one that drifts is the one that stops reading credentials.

The store returns the same credentials until the directory changes them, so nothing re-localises for
nothing, and a passphrase rotated in AD LDS reaches the next exchange without a restart.

**A device names a user; the directory says what that user is.** A configuration may carry no security section at all:

# [C#](#tab/csharp)

<!-- snippet: directory-user -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("acme", acme => acme.WithVersion(SnmpVersion.V3).WithUser("ops"));   // who to be
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: directory-user -->
```yaml
Fathom:
  Environments:
    acme: { Version: V3, User: ops }        # who to be
```

---

`ops` is looked up in the configuration first and in the store second, so a user the configuration declares wins — a
local override stays open — and every name it does not declare is answered by the directory. That is the
whole of it: the passphrase is never written into a configuration, an export, or a container image.

## Keys, not passphrases

A directory should not hold the words somebody typed. RFC 3414 §2.6 expands a passphrase into a key before
any engine is involved, and that key is what authenticates: it works against every engine, and it is not a
passphrase that may have been reused elsewhere. Store it in `fathomAuthKey` and `fathomPrivKey` and leave the
passphrase attributes empty.

```powershell
ConvertTo-SnmpUsmKey -Passphrase 'a long passphrase' -Auth HmacSha256 -Priv Aes128

Auth        AuthKey                                   Priv    PrivKey
----        -------                                   ----    -------
HmacSha256  9F8A…                                     Aes128  1C4B…
```

The configuration takes the same pair as `AuthKey` and `PrivKey` on a user, and `UsmCrypto.Ku(protocol, passphrase)`
computes it in code. A user carrying a key and a user carrying the passphrase it came from produce the same
localised credential, which is a test.

## Who may read what: VACM from groups

Authentication cannot be delegated to a directory, because USM proves possession of a key against *this*
engine and a community is checked against this engine's own copy. Authorisation is different: it is
membership, and membership is what a directory is for.

A group named `fathom-vacm-readers` is the VACM group `readers`. Its own attributes say what the group may
see, and a USM user joins it by the same back-link that assigns a watch to a device:

```ldif
dn: CN=fathom-vacm-readers,OU=Groups,OU=Fathom,DC=acme,DC=local
objectClass: groupOfNames
objectClass: fathomVacmGroup
fathomView: system
fathomView: ifTable
fathomViewExclude: ifPhysAddress
fathomCommunity: public
```

<!-- snippet: directory-vacm-from-groups -->
```csharp
builder.Services.AddSnmpAgent("sim", _ => new SnmpAgent(twin)).AddDirectoryVacm(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = "OU=Fathom,DC=acme,DC=local"; });
```

`fathomVacmWrite: TRUE` grants writes as well. Because VACM decides what each community may see, a
directory-driven agent has no use for network-scoped community lists: that coarser filter is subsumed.

## Agents, and the identities they verify against

An agent the configuration declares now builds its USM engine from whatever store the host registered, so
`AddSnmpDirectoryUsers` serves both ends: the poller authenticates with the directory's identity and the
agent verifies against it. Serving v3 needs a stable engine identity, so an agent says one:

# [C#](#tab/csharp)

<!-- snippet: directory-agent -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Agent("sim", sim => sim.WithBind("0.0.0.0:161").WithEngineId("80001F88046F7073"));   // or EngineIdFile, minted once and kept
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: directory-agent -->
```yaml
Fathom:
  Agents:
    sim: { Bind: 0.0.0.0:161, EngineId: "80001F88046F7073" }     # or EngineIdFile, minted once and kept
```

---

An identity minted afresh on each start makes every client rediscover and throw away every localised key,
which looks like intermittent authentication failure, so an agent with users and no identity is refused at
startup rather than left to misbehave.

## Confidentiality

The connection is StartTLS by default, and **a bind password over a cleartext socket is refused** where it
is configured rather than discovered on the wire. `Tls = LdapTls.Ldaps` for LDAPS, `LdapTls.None` with
`AllowCleartextPassword = true` only when the socket is already private.

**Whose certificate the server may present is yours to say, and the default says nothing** — the host's own
trust store decides, which is right for a directory with a publicly-chaining certificate and wrong for
almost every internal one. Three ways to say otherwise, in the order they are consulted:

| Say | With | For |
|---|---|---|
| this authority, and no other | `CaCertificateFile` | A directory behind a private CA. The file *replaces* the trust store for this connection, so the CA is named where the server is named rather than installed machine-wide. |
| any certificate at all | `AllowUntrustedServerCertificate` | A lab. It accepts anything, so the connection is private against a passive listener and against nothing else — the same shape, and the same warning, as `AllowCleartextPassword`. |
| this rule of mine | `ValidateServerCertificate` | A pinned thumbprint, a corporate chain policy. A configuration cannot carry a delegate, so this is the code-side seam and the two above are the configuration-side ones. |

Said in code, `ldap` is the `LdapDirectoryOptions` every `ldap => …` above is handed, or the shared `directory`:

<!-- snippet: directory-server-certificate -->
```csharp
ldap.Tls = LdapTls.Ldaps;
ldap.CaCertificateFile = "/etc/fathom/lab-ca.cer";      // or: ldap.AllowUntrustedServerCertificate = true;
```

The bind with no password anywhere is a client certificate, through SASL EXTERNAL: the TLS handshake proves
who Fathom is and the directory maps the certificate to an identity.

<!-- snippet: directory-client-certificate -->
```csharp
ldap.Authentication = LdapAuthentication.Certificate;
ldap.ClientCertificateFile = "/etc/fathom/fathom.pfx";
```

It is refused without TLS, since there would be nothing to prove the identity with. This path is implemented
and its configuration is tested, but it has not been exercised against a live certificate-mapping directory.

### An integrated bind on Linux

`Authentication = Integrated` is the default and the one to want: no secret is written anywhere, and the
directory's ACL is evaluated against the operator's own Kerberos identity. It is also **the only bind AD LDS
accepts for a Windows principal** — a simple bind as one returns `invalidCredentials` whatever the password.

A `BindDn` makes the bind Simple whatever `Authentication` says, so an integrated bind is asked for by
leaving `BindDn` unset.

On Linux the platform needs three things, and the failure for two of them is the same unhelpful message:

| Missing | What you see |
|---|---|
| the cyrus-sasl **GSSAPI mechanism** — `cyrus-sasl-gssapi` on Arch, `libsasl2-modules-gssapi-mit` on Debian | `An unknown authentication error occurred.` `libsasl` alone does not include it, and nothing says so. |
| a Kerberos **ticket** for a principal the directory knows | the same message |
| a server name that resolves **and** matches a registered SPN | `The LDAP server is unavailable.` — the connection failing, not the bind |

`kvno ldap/<server>@<REALM>` settles the last two before you start suspecting the client: if it returns a
`kvno`, Kerberos and the SPN are both fine and what is left is the SASL mechanism.

**The bind is the gate.** Fathom cannot ask a directory whether an SNMP credential is correct, because the
device is what checks it. What the directory decides is whether this identity may *have* the credential, and
that decision is the ACL on the attribute, enforced during the bind and read. With
`Authentication = Integrated` the operator's own Kerberos identity is what the ACL is evaluated against, so
who may poll which devices becomes an AD question with no shared secret in the configuration.

Mark the passphrase attributes confidential — `schema/fathom-adlds.ldif` sets `searchFlags: 128`, which in
AD LDS means a reader needs `CONTROL_ACCESS` as well as read. Grant it to the account Fathom binds as, and
to nobody else.

## Following the directory

`ldap.Refresh` (five minutes by default) reads the directory again. A change fires the configuration's
reload token and the tree composes over it exactly as a saved file's would; a read that changed nothing
fires nothing, so the estate does not churn because a server answered in another order. A directory that
stops answering leaves the estate standing and says so (event 1702) — but the *first* read throws, because
a configuration nobody could read is not an empty configuration.

## The schema

`src/Fathom.Snmp.Ldap/schema/fathom-adlds.ldif` defines the attributes and three classes. `fathomDevice` and
`fathomScope` are **auxiliary**: you attach Fathom's words to the objects your directory already has — a
`computer`, an `ipHost`, an `organizationalUnit` — rather than keeping a second copy of the estate.
Replace the placeholder OID arc with your own Private Enterprise Number before importing.

```
ldifde -i -f fathom-adlds.ldif -s localhost:389 -c CN=Configuration,DC=X "#configurationNamingContext"
```

AD LDS is the target this was written against; Active Directory and OpenLDAP are the same LDAPv3 surface, and
the attribute map is how you meet a directory that names things its own way.

## Trying it

AD LDS runs only on Windows, but the surface is LDAPv3 and any directory will do to see the shape. A
rootless container, seeded with `tests/Fathom.Snmp.Integration.Tests/lab/estate.ldif`:

```bash
podman run -d --name fathom-ldap -p 3890:389 -e LDAP_ORGANISATION=Acme -e LDAP_DOMAIN=acme.local \
  -e LDAP_ADMIN_PASSWORD=fathom docker.io/osixia/openldap:1.5.0
podman exec -i fathom-ldap ldapadd -x -D cn=admin,dc=acme,dc=local -w fathom < tests/Fathom.Snmp.Integration.Tests/lab/estate.ldif
FATHOM_LDAP_SERVER=127.0.0.1:3890 dotnet test tests/Fathom.Snmp.Integration.Tests --filter-class Fathom.Integration.Tests.DirectoryLabTests
```

Address it as `127.0.0.1`, not `localhost`: libldap resolves the name to `::1` first and a rootless port
publish answers on IPv4, which surfaces as "the LDAP server is unavailable". The estate it seeds uses
OpenLDAP's own schema — `ipHost`, `ipHostNumber`, `description`, `l` — which is the case the attribute map
exists for, and the test configures it in six lines.

## Next

- [The configuration file](config-file.md) — every key the directory renders into.
- [Where a fact is said](../concepts/where-a-fact-is-said.md) — why the estate, the ask and the enforcement are three layers.
