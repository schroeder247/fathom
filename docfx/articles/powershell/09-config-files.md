<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 9. Configuration files

The **configuration** you have been writing with `Set-FathomContext` keys is the same configuration a file holds, and
the same one a service runs. `Set-FathomContext -Path` reads a YAML or JSON file with a `Fathom` root,
makes it the runspace's **context**, and follows it: save the file, and the tree follows.

## Prerequisites

- The lab is running and the prompt is at the repository root, as in [step 0](00-install-and-lab-agent.md):
  two switches, `core-1` on `127.0.0.1:1161` and `core-2` on `127.0.0.1:1162`, community `public`.
- [Step 3](03-targets-and-sessions.md): what a context, an environment, a scope and a target are.

## The lab's own file

`samples/Lab/lab.yaml` is a configuration file: one environment, `lab`, with the words every target beneath it
inherits, one scope, `dc-a`, and the two switches. Setting it as the context is one line:

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, EndPoint, Timeout, Retries
```

```Output
Name   EndPoint        Timeout  Retries
----   --------        -------  -------
core-1 127.0.0.1:1161 00:00:02       1
core-2 127.0.0.1:1162 00:00:02       1
```

The same context needs no file. The cmdlets of [step 12](12-build-a-configuration.md) build it a verb at a time —
the environment with the words its targets inherit, then the two switches, each in the scope `dc-a` (`-Scope`
makes it on first use) — and `Set-FathomContext -Properties` takes what they built:

```powershell
$configuration = New-FathomConfiguration | Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-1 -Address 127.0.0.1:1161 | Out-Null
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-2 -Address 127.0.0.1:1162 | Out-Null
Set-FathomContext -Properties $configuration
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, EndPoint, Timeout, Retries
```

```Output
Name   EndPoint        Timeout  Retries
----   --------        -------  -------
core-1 127.0.0.1:1161 00:00:02       1
core-2 127.0.0.1:1162 00:00:02       1
```

`Export-FathomConfiguration` writes what they built as the YAML the lab's file says — its comments aside, and with
the community as it is because `-IncludeSecret` asks for it ([below](#write-the-configuration-you-have)):

```powershell
Export-FathomConfiguration -Path ./fathom.yaml -Configuration $configuration -IncludeSecret
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:02
      Retries: 1
      Community: public
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
```

Every section a file can hold — `Environments`, `Watches`, `Policies`, `Channels`, `Receivers`, `Security`,
`Mibs`, `Agents`, `Logging`, `Exchange`, `Identify`, `Sinks`, `Api` — and every word in them is on the
[configuration file](../reference/config-file.md) page. A service reads the same tree from its
`appsettings.json` under the same `Fathom` root.

## A file of your own

JSON says the same tree with braces. This file declares `core-1` alone, with a watch:

```powershell
$json = @'
{
  "Fathom": {
    "Environments": {
      "lab": {
        "Community": "public",
        "Interval": "00:00:30",
        "Timeout": "00:00:02",
        "Scopes": {
          "dc-a": {
            "Targets": [
              { "Name": "core-1", "Address": "127.0.0.1:1161" }
            ]
          }
        }
      }
    },
    "Watches": { "system": { "Objects": [ "sysName", "sysUpTime" ] } }
  }
}
'@
Set-Content -Path ./fathom.json -Value $json
Set-FathomContext -Path ./fathom.json
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
```

## The context reads like configuration

```powershell
$ctx = Get-FathomContext
$ctx['Environments:lab:Interval']
$ctx['Environments:lab:Scopes:dc-a:Targets:0:Name']
$ctx.GetSection('Watches').GetChildren().Key
$ctx.Options.Environments['lab'].Interval.TotalSeconds
```

```Output
00:00:30
core-1
system
30
```

By key path, by section, or bound and validated as `Options`: the context *is* an `IConfiguration` of the
configuration, which is why a file, a hashtable and the keys of `Set-FathomContext` all make the same thing.

## The file is followed

Save a change and the tree has it, the context object unchanged. Here the file gains `core-2` and a shorter
interval; the reload takes a moment, so the loop waits for it:

```powershell
$json = $json -replace '"Interval": "00:00:30"', '"Interval": "00:00:10"'
$json = $json -replace '\{ "Name": "core-1", "Address": "127.0.0.1:1161" \}', '{ "Name": "core-1", "Address": "127.0.0.1:1161" }, { "Name": "core-2", "Address": "127.0.0.1:1162" }'
Set-Content -Path ./fathom.json -Value $json
$deadline = (Get-Date).AddSeconds(10)
while ($ctx.Environments.Targets.Count -lt 2 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
$ctx['Environments:lab:Interval']
$ctx.Environments.Targets.Name
[object]::ReferenceEquals($ctx, (Get-FathomContext))
Get-SnmpValue -Target core-2 -Object sysName
```

```Output
00:00:10
core-1
core-2
True

Target             Object                       Value
------             ------                       -----
core-2             sysName.0                    core-2
```

A target added is read at once and polled at the plane's next tick; an interval changed is the next tick's.
Keys written in place with `Set-FathomContext -Logging …` layer over the file until the next full configuration:
named entries are added beside the file's, and a list a key gives — a scope's `Targets`, the `Security`
section's `Users` — is the whole list at that place, the file's items there hidden rather than merged into it.

A save that does not validate — `Interval: banana`, a key the configuration does not have — is not taken: the last
good configuration stays live, every read and poll carries on, `$ctx.ConfigurationError` holds the reason naming the key,
`Get-FathomContext` repeats it as a warning, and the host logs it (event 1027). Fix the file and the next save is
taken. A file deleted, unreadable or left without a `Fathom:` root is treated the same way — a lost configuration, not
an order to drop every target — so its targets keep polling until a configuration is saved there again; to empty the
context, give `Set-FathomContext` a new configuration.

## Write the configuration you have

A context built at the prompt goes back out as a file with
[Export-FathomConfiguration](../../powershell/Export-FathomConfiguration.md): YAML or JSON by the file's extension, the
community written as `***` unless `-IncludeSecret` is given.

```powershell
Set-FathomContext -Watches @{ ports = @{ Objects = @('ifOperStatus') } }
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./running.yaml
Get-Content -Path ./running.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Interval: 00:00:10
      Timeout: 00:00:02
      Community: '***'
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
  Watches:
    ports:
      Objects:
      - ifOperStatus
    system:
      Objects:
      - sysName
      - sysUpTime
```

The file is the configuration as it now stands: the JSON file's environment as it was last saved, and a
`Watches` section holding both the file's `system` entry and the key's `ports`, since a key written over a
followed file layers over it rather than replacing the file's section. With `-IncludeSecret` it is a working configuration that `Set-FathomContext -Path` reads back into the
same tree; without it, it describes the configuration and keeps the credential out of the file.

## The same configuration in code

The C# side makes the same tree with `FathomContext.From(options)`, `FathomContext.From(configuration)` or
`AddFathom()` on a host ([Configure from a file](../tutorial/08-configure-from-a-file.md)), and a service that
runs it is [Run as a service](../how-to/run-as-a-service.md). What you wrote at the prompt is what it runs.

## Next steps

- [10. Watch continuously](10-watch-continuously.md): the `Watches` section, polled.
- Reference: [Set-FathomContext](../../powershell/Set-FathomContext.md) ·
  [Export-FathomConfiguration](../../powershell/Export-FathomConfiguration.md) ·
  [Configuration file](../reference/config-file.md)
