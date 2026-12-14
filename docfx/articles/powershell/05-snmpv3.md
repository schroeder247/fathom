<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 5. SNMPv3

SNMPv3 replaces the community with a **user**: a name, an authentication protocol and passphrase, and
optionally a privacy protocol and passphrase. In Fathom a user is a word in the configuration's `Security`
section, and a target names it — so a v3 target is a target in the context, never an address with
credentials on the call.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`.
- The lab's switches speak v1 and v2c only, so this step serves a v3 agent of its own from the prompt,
  with the SDK types the module already loaded.

## The three security levels

| Level | User has | On the wire |
| --- | --- | --- |
| noAuthNoPriv | a name | plain, like v2c with a name instead of a community |
| authNoPriv | `Auth` + `AuthPassword` | every message signed; a forged or replayed one is dropped |
| authPriv | both passphrases | signed and encrypted |

Privacy without authentication is not a level RFC 3414 has, and the configuration refuses a user shaped that way.

## Serve a v3 agent

The SDK serves v3 through a `UsmEngine` — an engine identity and the users it knows — handed to the
listener. This one serves core-1's `system` group again to the user `operator`, authPriv only — a request at a
lower level is refused with `authorizationError`, never answered in the clear — on any free
loopback port:

```powershell
$user = [Fathom.Snmp.UsmUser]@{ UserName = 'operator'; Auth = 'HmacSha256'; AuthPassword = 'auth-pass-2026'; Priv = 'Aes128'; PrivPassword = 'priv-pass-2026' }
$engine = [Fathom.UsmEngine]::new([Fathom.Snmp.SnmpEngineIdentity]::Create(99999), [Fathom.Snmp.InMemoryUsmUserStore]::new([Fathom.Snmp.UsmUser[]]@($user)), $null, $null)
$values = [Fathom.SnmpVariableSet]::From([Fathom.SnmpVariableSample[]]@(Invoke-SnmpWalk -Target core-1 -Subtree system), (Get-FathomContext).Mib, $null)
$bind = [System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback, 0)
$listener = [Fathom.UdpSnmpListener]::new([Fathom.SnmpAgent]::new($values, $null), $bind, $null, $null, $null, $engine)
$values.Count
```

```Output
17
```

Seventeen objects, read from core-1 over v2c and served again under v3. `99999` is the enterprise number the
engine id is minted under; it is assigned to nobody, which is right for a lab and wrong for a device of your
own. `$listener.EndPoint` is where it answers.

## A first authenticated read

The user goes in `Security.Users`, written into the context in place beside the lab's two switches. The
context's configuration, written out with `Export-FathomConfiguration`, is the YAML a file says for it — the
passphrases as `***`, unless `-IncludeSecret` asks for them. A passphrase is a secure string, so it is never
text in the shell's history or a transcript: at a prompt it comes from `Read-Host -AsSecureString` or a vault,
and this page builds its own from text only so that it runs unattended:

```powershell
$auth = ConvertTo-SecureString -String 'auth-pass-2026' -AsPlainText -Force
$priv = ConvertTo-SecureString -String 'priv-pass-2026' -AsPlainText -Force
Set-FathomContext -Security @{ Users = @( @{ Name = 'operator'; Auth = 'HmacSha256'; AuthPassword = $auth; Priv = 'Aes128'; PrivPassword = $priv } ) }
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Security:
    Users:
    - Name: operator
      Auth: HmacSha256
      AuthPassword: '***'
      Priv: Aes128
      PrivPassword: '***'
  Environments:
    lab:
      Timeout: 00:00:02
      Retries: 1
      Community: '***'
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
```

The target says `Version = 'V3'` and names the user — in a file, `Version: V3` and `User: operator` on its row.
Here it is the agent just served, at whatever port it bound:

```powershell
$targets = @(
    @{ Name = 'core-1'; Address = '127.0.0.1:1161' }
    @{ Name = 'core-2'; Address = '127.0.0.1:1162' }
    @{ Name = 'core-1-v3'; Address = $listener.EndPoint.ToString(); Version = 'V3'; User = 'operator' }
)
Set-FathomContext -Environments @{ lab = @{ Community = 'public'; Timeout = '2s'; Retries = 1; Scopes = @{ 'dc-a' = @{ Targets = $targets } } } }
Get-SnmpValue -Target core-1-v3 -Object sysName, sysLocation
```

```Output
Target             Object                       Value
------             ------                       -----
core-1-v3          sysName.0                    core-1
core-1-v3          sysLocation.0                dc-a, rack 4
```

The agent answers with core-1's values, because those are what it serves. The first exchange discovered the
engine (its id, boots and time) and the rest were signed and encrypted; `core-1` beside it is still v2c. The credential is sealed in every view:

```powershell
(Get-FathomContext).Environments.Targets['core-1-v3'].Target.User | Format-List
```

```Output
UserName     : operator
Auth         : HmacSha256
AuthPassword : ***
Priv         : Aes128
PrivPassword : ***
ContextName  :
EngineId     :
AuthKey      :
PrivKey      :
```

## Reading is not writing

The agent serves `operator` for reading only: a v3 user writes when the agent names it a write user, the way
net-snmp's `rwuser` does, and this one was given none. A SET is refused with `authorizationError`, and the
value is left as it was:

```powershell
Set-SnmpValue -Target core-1-v3 -Object sysLocation -Value 'dc-b' -Confirm:$false -ErrorVariable denied -ErrorAction SilentlyContinue
$denied.Exception.Message
Get-SnmpValue -Target core-1-v3 -Object sysLocation
```

```Output
agent returned error-status 16 (authorizationError) at index 0

Target             Object                       Value
------             ------                       -----
core-1-v3          sysLocation.0                dc-a, rack 4
```

An agent that should take writes from `operator` says so where it is made —
`[Fathom.SnmpAgent]::new($values, $null, $null, [string[]]@('operator'))` — or stands behind a VACM that
grants the user a write view.

## Supported protocols

`Auth`: `HmacMd5`, `HmacSha1`, `HmacSha256`, `HmacSha384`, `HmacSha512`. `Priv`: `Des`, `Aes128`,
`Aes192`, `Aes256`. Prefer SHA-2 and AES; MD5 and DES are there for devices that have nothing newer. A user
can carry keys instead of passphrases (`AuthKey`, `PrivKey`), so no passphrase is written anywhere:
[ConvertTo-SnmpUsmKey](../../powershell/ConvertTo-SnmpUsmKey.md). In a configuration built a verb at a time, a
user is [Add-SnmpUser](../../powershell/Add-SnmpUser.md).

## When authentication fails

A known user with the wrong passphrase is answered with a `usmStatsWrongDigests` report — RFC 3414 has the
engine say that the digest did not verify — so it reads as a refused credential, not a dead agent:

```powershell
$wrong = ConvertTo-SecureString -String 'wrong-pass-2026' -AsPlainText -Force
Set-FathomContext -Security @{ Users = @( @{ Name = 'operator'; Auth = 'HmacSha256'; AuthPassword = $wrong; Priv = 'Aes128'; PrivPassword = $priv } ) }
Get-SnmpValue -Target core-1-v3 -Object sysName -Timeout 1s -ErrorVariable failed -ErrorAction SilentlyContinue
$failed.CategoryInfo.Category
$failed.Exception.GetType().Name
```

```Output
SecurityError
SnmpAuthenticationException
```

A user the engine does not know is a `usmStatsUnknownUserNames` report, which arrives as the SDK's
`SnmpAuthenticationException`. The user and the target that names it are written in one call, so the configuration
is never in between: written one after the other, the tree could not follow the first write (the target would
name a user no section declares) and the context would say so as a warning.

```powershell
$targets[2].User = 'nobody'
Set-FathomContext -Security @{ Users = @( @{ Name = 'nobody' } ) } -Environments @{ lab = @{ Community = 'public'; Timeout = '2s'; Retries = 1; Scopes = @{ 'dc-a' = @{ Targets = $targets } } } }
Get-SnmpValue -Target core-1-v3 -Object sysName -Timeout 1s -ErrorVariable refused -ErrorAction SilentlyContinue
$refused.CategoryInfo.Category
$refused.Exception.GetType().Name
```

```Output
SecurityError
SnmpAuthenticationException
```

The categories are the ones [about_Fathom](../../powershell/about_Fathom.md) lists for every device cmdlet:
`ConnectionError` when nothing answered, `SecurityError` when the engine refused the credential.

## Clean up

Stop the agent, and point the session at the lab's own configuration again:

```powershell
$listener.Dispose()
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

## Next steps

- [6. Traps and informs](06-traps.md)
- Reference: [Set-FathomContext](../../powershell/Set-FathomContext.md); the `Security` section: [Configuration file](../reference/config-file.md)
- The same in C#: [SNMPv3](../how-to/snmpv3.md) · [Credentials at scale](../how-to/credentials-at-scale.md)
