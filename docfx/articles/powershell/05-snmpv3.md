<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 5. SNMPv3

SNMPv3 replaces the community with a **user**: a name, an authentication protocol and passphrase, and
optionally a privacy protocol and passphrase. In Fathom a user is a word in the configuration's `Security`
section, and a target names it — so a v3 target is a target in the context, never an address with
credentials on the call.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`.
- The lab's switches speak v1 and v2c only, so this step serves a v3 agent of its own from the prompt, from
  a recording of core-1.

## The three security levels

| Level | User has | On the wire |
| --- | --- | --- |
| noAuthNoPriv | a name | plain, like v2c with a name instead of a community |
| authNoPriv | `Auth` + `AuthPassword` | every message signed; a forged or replayed one is dropped |
| authPriv | both passphrases | signed and encrypted |

Privacy without authentication is not a level RFC 3414 has, and the configuration refuses a user shaped that way.

## The user

`Add-SnmpUser` puts a user in the context's `Security.Users`, in place beside the lab's two switches; the
agent below serves it, and the target after that reads as it. A passphrase is a secure string, so it is never
text in the shell's history or a transcript: at a prompt it comes from `Read-Host -AsSecureString` or a vault,
and this page builds its own from text only so that it runs unattended:

```powershell
$auth = ConvertTo-SecureString -String 'auth-pass-2026' -AsPlainText -Force
$priv = ConvertTo-SecureString -String 'priv-pass-2026' -AsPlainText -Force
Add-SnmpUser -Name operator -Auth HmacSha256 -AuthPassword $auth -Priv Aes128 -PrivPassword $priv | Format-List -Property Name, Auth, AuthPassword, Priv, PrivPassword
```

```Output
Name         : operator
Auth         : HmacSha256
AuthPassword : ***
Priv         : Aes128
PrivPassword : ***
```

## Serve a v3 agent

An agent is a section of the context too. `Add-SnmpAgent` puts one in and it serves from then on: what it
serves is a recording (here core-1's `system` group, read over v2c), `-Bind` is where it listens (port 0 takes
any free one), and `-EngineIdFile` is where its engine identity is minted once and kept, with the count of its
starts that v3's replay protection rests on. `-SecurityLevel AuthPriv` is the least it answers at: signed and
encrypted v3 only, with v1 and v2c silenced:

```powershell
Export-SnmpSnapshot -Target core-1 -Subtree system -Path ./core-1.snmprec
Add-SnmpAgent -Name lab-v3 -Bind 127.0.0.1:0 -Serves ./core-1.snmprec -EngineIdFile ./lab-v3.engine -SecurityLevel AuthPriv | Format-List -Property Name, Bind, Serves, SecurityLevel, EngineIdFile
```

```Output
Name          : lab-v3
Bind          : 127.0.0.1:0
Serves        : ./core-1.snmprec
SecurityLevel : AuthPriv
EngineIdFile  : ./lab-v3.engine
```

Its identity is minted under the enterprise number 99999, which is assigned to nobody: right for a lab, wrong
for a device of your own (`Enterprise` says yours). In a file these are the words of an entry under `Agents:`;
the item also carries the `EndPoint` the agent answers at, which `Get-SnmpAgent` hands back whenever it is asked.

## A first authenticated read

The target says `-Version V3` and names the user — in a file, `Version: V3` and `User: operator` on its row.
Here it is the agent just served, at whatever port it bound:

```powershell
$agent = Get-SnmpAgent -Name lab-v3
Add-SnmpTarget -Name core-1-v3 -Address $agent.EndPoint.ToString() -Environment lab -Scope dc-a -Version V3 -User operator | Out-Null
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

An agent that should take writes from `operator` names it: `Set-SnmpAgent -Name lab-v3 -WriteUsers operator`
binds the agent again on its new words. The same request then writes:

```powershell
Set-SnmpAgent -Name lab-v3 -WriteUsers operator | Out-Null
$agent = Get-SnmpAgent -Name lab-v3
Set-SnmpTarget -Name core-1-v3 -Address $agent.EndPoint.ToString() | Out-Null
Set-SnmpValue -Target core-1-v3 -Object sysLocation -Value 'dc-b' -Confirm:$false | Format-Table -Property Target, Object, Value
```

```Output
Target    Object        Value
------    ------        -----
core-1-v3 sysLocation.0 dc-b
```

It is bound again on a new free port, so the target follows it there. A recording serves what was recorded,
and a write is kept for as long as the agent runs.

## Supported protocols

`Auth`: `HmacMd5`, `HmacSha1`, `HmacSha256`, `HmacSha384`, `HmacSha512`. `Priv`: `Des`, `Aes128`,
`Aes192`, `Aes256`. Prefer SHA-2 and AES; MD5 and DES are there for devices that have nothing newer. A user
can carry keys instead of passphrases (`AuthKey`, `PrivKey`), so no passphrase is written anywhere:
[ConvertTo-SnmpUsmKey](../../powershell/ConvertTo-SnmpUsmKey.md). A user is [Add-SnmpUser](../../powershell/Add-SnmpUser.md), and
[Set-SnmpUser](../../powershell/Set-SnmpUser.md) changes one.

## When authentication fails

A known user with the wrong passphrase is answered with a `usmStatsWrongDigests` report — RFC 3414 has the
engine say that the digest did not verify — so it reads as a refused credential, not a dead agent. The agent
serves the session context's users, so the wrong passphrase goes in a second context, made beside it with
`New-FathomContext` and named with `-Context`, the way a manager elsewhere would hold its own:

```powershell
$other = New-FathomContext
$wrong = ConvertTo-SecureString -String 'wrong-pass-2026' -AsPlainText -Force
Add-SnmpUser -Context $other -Name operator -Auth HmacSha256 -AuthPassword $wrong -Priv Aes128 -PrivPassword $priv | Out-Null
Add-FathomEnvironment -Context $other -Name lab -Timeout 1s | Out-Null
Add-SnmpTarget -Context $other -Name core-1-v3 -Address $agent.EndPoint.ToString() -Environment lab -Version V3 -User operator | Out-Null
Get-SnmpValue -Context $other -Target core-1-v3 -Object sysName -Timeout 1s -ErrorVariable failed -ErrorAction SilentlyContinue
$failed.CategoryInfo.Category
$failed.Exception.GetType().Name
```

```Output
SecurityError
SnmpAuthenticationException
```

A user the engine does not know is a `usmStatsUnknownUserNames` report, which arrives as the SDK's
`SnmpAuthenticationException` too:

```powershell
Add-SnmpUser -Context $other -Name nobody -Auth HmacSha256 -AuthPassword $wrong | Out-Null
Set-SnmpTarget -Context $other -Name core-1-v3 -User nobody | Out-Null
Get-SnmpValue -Context $other -Target core-1-v3 -Object sysName -Timeout 1s -ErrorVariable refused -ErrorAction SilentlyContinue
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

Take the agent out, which closes its socket, and point the session at the lab's own configuration again:

```powershell
Remove-SnmpAgent -Name lab-v3 -Confirm:$false -WarningAction SilentlyContinue
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

## Next steps

- [6. Traps and informs](06-traps.md)
- Reference: [Set-FathomContext](../../powershell/Set-FathomContext.md); the `Security` section: [Configuration file](../reference/config-file.md)
- The same in C#: [SNMPv3](../how-to/snmpv3.md) · [Credentials at scale](../how-to/credentials-at-scale.md)
