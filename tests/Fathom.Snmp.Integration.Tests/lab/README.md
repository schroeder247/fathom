<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# The labs

Two labs, opt-in, both real: a podman network of net-snmp agents and a Zabbix stack for the SNMP facts, and
a directory for `Fathom.Snmp.Ldap`. What a served twin cannot prove, a real agent does.

## The SNMP lab — `compose.yaml`, profile `lab`

The repository's [`compose.yaml`](../../../compose.yaml) defines the lab and the workspace the facts run in, on one
network (10.99.7.0/24):

| | |
|---|---|
| `workspace` | .2: the dev container (`.devcontainer/`): the .NET SDK, PowerShell, net-snmp's tools |
| `agent-01`…`agent-06` | net-snmp agents at .101–.106 (`agent/`): v2c `public`, v3 user `zbxmon` (SHA/AES) |
| `legacy` | .121: v3 users `legacy` (MD5/DES) and `sha256user` (SHA-256/AES) |
| `zabbix-web` / `-server` / `-db` | Zabbix 7.4 at .10:8080 (the API), .11, .12 |
| `snmp-generator` | runs once: Prometheus's generator over the golden module, with the IETF MIBs in `mibs/` |
| `snmp-exporter` | .20:9116, serving what the generator built |

```sh
docker compose --profile lab up -d --build
docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh
docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh --filter-class '*Zabbix*'
docker compose --profile lab down
```

`podman compose` takes the same arguments (it needs `docker-compose` or `podman-compose` on the PATH). In the dev
container, `test.sh` runs directly: the workspace is already on the lab's network. **That is the point of running
the facts there rather than on the host**: the agents are reachable at their own addresses on every engine --
rootless Podman, a VM on macOS or Windows, native Docker on Linux -- so the subnet sweep and the trap facts stay
real. A port-mapped lab would reduce them to localhost. The nightly `Lab` workflow, and every release, run exactly
the commands above.

`test.sh` waits for the first agent and for a Zabbix login that works, creates the Zabbix host the round-trip links
to when it is missing, then runs every fact pinned at 26, once on each release line the libraries target (.NET 10 and
.NET 11, each on its own runtime): the `AgentContract` against the in-process twins and against
these agents, the lab-only facts, and net-snmp's own tools against an agent Fathom serves (`NetSnmpToolsLabTests`:
every version, every USM protocol pair, each SMI type at the edge of its range, walks, SET and the refusals by name).
A skipped fact fails the run.

### The Zabbix round-trip's fixture

`ZabbixLabTests` exports a plan as a template, imports it through the API as an administrator would, links it
to a **pre-existing** Zabbix host, and compares what Zabbix polls against what Fathom reads on the same agent.
Everything it creates it deletes; the host it links to is the one thing it expects to find and does not make.

`runner/run.sh` creates that host (`lab-fw-edge-06`, SNMP interface on the last agent) when it is missing.
If it is missing anyway, the fact **skips and says so** rather than failing with "Sequence contains no elements".

The host name and the agent must agree: `FATHOM_LAB_ZABBIX_HOST` names the host, its SNMP interface must be
one of `FATHOM_LAB_AGENTS`, and the test finds Fathom's matching target by that address's position in the
list (`10.99.7.106` → `agent-06`).


## The directory labs

### `openldap` — proves the attribute map

The default. A rootless container whose stock schema names things its own way, which is the case
`LdapAttributeMap` exists for: a device is an `ipHost`, its address is `ipHostNumber`, its tags are `l`.

```sh
podman run -d --name fathom-ldap -p 3890:389 \
  -e LDAP_ORGANISATION=Acme -e LDAP_DOMAIN=acme.local -e LDAP_ADMIN_PASSWORD=fathom \
  docker.io/osixia/openldap:1.5.0
ldapadd -x -H ldap://127.0.0.1:3890 -D cn=admin,dc=acme,dc=local -w fathom -f estate.ldif
```

`estate.ldif` is 66 entries: five OUs and sixty-one devices, sized so a 25-entry page turns three times.

### `fathom` — proves the shipped schema and the shipped defaults agree

An AD LDS instance carrying `src/Fathom.Snmp.Ldap/schema/fathom-adlds.ldif`, seeded with the same estate written
in Fathom's own vocabulary — `fathomDevice` and `fathomScope` as auxiliary classes, `fathomAddress`,
`fathomTag`, `fathomCommunity`. **`Configure` sets no attribute map at all for this one**, and the absence is
the assertion: nothing else can catch a schema file whose attribute names have drifted from the options that
read them.

It caught one the first time it ran. `fathom-adlds.ldif` carried its `schemaUpdateNow` only at the *end* of
the file, after the `classSchema` entries that name the new attributes — so every class failed with "Error in
attribute conversion operation" and only the twenty attributes imported. A schema that had shipped since the
package existed had never been imported into a real directory. The file now refreshes the cache between the
attributes and the classes.

### What is standing on `LAB-SRV01`

| | |
|---|---|
| instance | `fathom` (service `ADAM_fathom`), LDAP **50010**, LDAPS 50011 |
| partition | `DC=acme,DC=local` |
| schema | base + `MS-AdamSchemaW2K8.ldf` + `MS-User.ldf` + `MS-InetOrgPerson.ldf` + `fathom-adlds.ldif` |
| estate | 66 entries under `OU=Fathom,DC=acme,DC=local` |
| bind identity | `CN=fathom-reader,DC=acme,DC=local` (`user` + `msDS-BindableObject`) |

The other two AD LDS instances on that host (`netintent` on 50000, `schematest` on 50200) belong to other
work and are untouched.

### How you reach it: an integrated bind, and what Linux needs for one

**AD LDS refuses a simple bind by a Windows principal.** Every authenticated simple bind returns
`invalidCredentials` whatever the password — verified against the two unrelated instances on the same host as
well, so it is AD LDS's rule and not this instance's configuration. Anonymous connects and then cannot read.
`Negotiate` is the way in, and it is the way in for `netintent` and `schematest` too.

That is also the right answer rather than a workaround: with `Authentication = Integrated` the operator's own
Kerberos identity is what the directory's ACL is evaluated against, so who may read which credential is an AD
question with no shared secret anywhere. It is what `LdapAuthentication.Integrated` — the **default** — means.

A `BindDn` forces the bind to Simple whatever `Authentication` says, so an integrated bind is asked for by
leaving it unset. In the tests, `FATHOM_LDAP_BIND=` (explicitly empty) is that.

On Linux three things have to be true, and all three are easy to get wrong silently:

| | Symptom when missing |
|---|---|
| **`cyrus-sasl-gssapi`** installed (`/usr/lib/sasl2/libgssapiv2.so`) | `LdapException: An unknown authentication error occurred.` Kerberos is fine, the ticket is fine, SASL simply has no GSSAPI mechanism to offer. `libsasl` alone does **not** include it. |
| a **ticket** for a principal the directory knows | the same error |
| a server name that **resolves** and matches an SPN | `LdapException: The LDAP server is unavailable.` — the connection, not the bind |

```sh
sudo pacman -S cyrus-sasl-gssapi        # Debian/Ubuntu: libsasl2-modules-gssapi-mit

# A realm config of one's own; no root, and nothing on this machine changes.
cat > /tmp/krb5.conf <<'CONF'
[libdefaults]
    default_realm = LAB.LOCAL
    dns_lookup_realm = false
    dns_lookup_kdc = false
    rdns = false
[realms]
    LAB.LOCAL = { kdc = 192.168.1.122 }
[domain_realm]
    .lab.local = LAB.LOCAL
    lab.local = LAB.LOCAL
CONF
export KRB5_CONFIG=/tmp/krb5.conf KRB5CCNAME=FILE:/tmp/krb5cc
kinit Administrator@LAB.LOCAL
kvno ldap/LAB-SRV01@LAB.LOCAL          # proves the SPN before blaming the client

export FATHOM_LDAP_SCHEMA=fathom
export FATHOM_LDAP_SERVER=LAB-SRV01:50010
export FATHOM_LDAP_BASE='ou=Fathom,dc=acme,dc=local'
export FATHOM_LDAP_BIND=                # empty: bind as me
docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh
```

`LAB-SRV01` is the name to use: the short one resolves from the workstation and `ldap/LAB-SRV01` is a
registered SPN; `LAB-SRV01.lab.local` is *not* resolvable there, and an IP literal has no SPN at all.

> **A wrong turn worth recording.** This was first diagnosed as "the DC requires LDAP signing, so we need
> TLS", and `ADAMDisableSSLEnforcementForSimpleBind` was set on the instance and a server certificate
> hunted for. Both were unnecessary. The tell was never looked at: the two *working* AD LDS instances on the
> same host have that value unset and are reached by Negotiate. Comparing against something that already
> works beats reasoning about the thing that does not. The registry value has been removed.

### Rebuilding the AD LDS instance from nothing

`adaminstall.exe` and `adamuninstall.exe` are wizards; `adaminstall /answer:` runs headless, the uninstaller
does not — it blocks waiting for a desktop, so removing an instance needs a console on the host. Create with:

```
[ADAMInstall]
InstallType=Unique
InstanceName=fathom
LocalLDAPPortToListenOn=50010
LocalSSLPortToListenOn=50011
NewApplicationPartitionToCreate=dc=acme,dc=local
DataFilesPath=C:\Program Files\Microsoft ADAM\fathom\data
LogFilesPath=C:\Program Files\Microsoft ADAM\fathom\data
ServiceAccount=NT AUTHORITY\NetworkService
Administrator=LAB\Administrator
ImportLDIFFiles="MS-AdamSchemaW2K8.ldf" "MS-User.ldf" "MS-InetOrgPerson.ldf"
```

**`ImportLDIFFiles` matters and cannot be made up afterwards.** Without it the instance's `user` class never
gains `msDS-BindableObject`, so `unicodePwd` and `msDS-UserAccountDisabled` are illegal on it and no account
in the partition can be bound as. Importing the same LDF later adds the attributes and does *not* repair the
class; attaching `msDS-BindableObject` to the object by hand does work, and is what the standing account uses.
