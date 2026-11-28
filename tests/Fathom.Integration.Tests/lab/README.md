# The labs

Two labs, opt-in, both real: a podman network of net-snmp agents and a Zabbix stack for the SNMP facts, and
a directory for `Fathom.Ldap`. What a served twin cannot prove, a real agent does.

## The SNMP lab — `run-lab.sh`

A rootless podman network (10.99.7.0/24): six net-snmp agents at .101–.106, a Zabbix stack behind a load
balancer at .10:8080. The host's own namespace cannot reach it, so the script runs the test host *inside* the
namespace with `podman unshare --rootless-netns` and sets `FATHOM_LAB=1`.

```sh
./tests/Fathom.Integration.Tests/lab/run-lab.sh
```

### The Zabbix round-trip needs a fixture that is not code

`ZabbixLabTests` exports a plan as a template, imports it through the API as an administrator would, links it
to a **pre-existing** Zabbix host, and compares what Zabbix polls against what Fathom reads on the same agent.
Everything it creates it deletes; the host it links to is the one thing it expects to find and does not make.

If that host is missing the fact now **skips and says so**. It used to fail with "Sequence contains no
elements", which named neither the host nor the lab — found by running the lab, not by reading the code.

To recreate it (the group `Lab SNMP` already exists in the standing lab):

```sh
podman unshare --rootless-netns sh -c '
API=http://10.99.7.10:8080/api_jsonrpc.php
call() { curl -s -X POST -H "Content-Type: application/json-rpc" ${TOKEN:+-H "Authorization: Bearer $TOKEN"} -d "$1" $API; }
TOKEN=$(call "{\"jsonrpc\":\"2.0\",\"method\":\"user.login\",\"params\":{\"username\":\"Admin\",\"password\":\"zabbix\"},\"id\":1}" | sed -n "s/.*\"result\":\"\([^\"]*\)\".*/\1/p")
call "{\"jsonrpc\":\"2.0\",\"method\":\"host.create\",\"params\":{
  \"host\":\"lab-fw-edge-06\",
  \"groups\":[{\"groupid\":\"22\"}],
  \"interfaces\":[{\"type\":2,\"main\":1,\"useip\":1,\"ip\":\"10.99.7.106\",\"dns\":\"\",\"port\":\"161\",
    \"details\":{\"version\":2,\"community\":\"public\",\"bulk\":1}}]
},\"id\":3}"'
```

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

An AD LDS instance carrying `src/Fathom.Ldap/schema/fathom-adlds.ldif`, seeded with the same estate written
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
./tests/Fathom.Integration.Tests/lab/run-lab.sh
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
