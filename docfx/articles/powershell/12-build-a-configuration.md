<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 12. Build a configuration in the shell

**The module is a builder.** The configuration the SDK, the file and the CLI share can be written a verb at a
time, down the pipeline, and its targets can come from anything that has a name and an address: an API, a
CSV, a CMDB. What you build is the same object `Set-FathomContext` makes the context and
`Export-FathomConfiguration` writes to a file.

## Prerequisites

- The lab is running, as in [step 0](00-install-and-lab-agent.md).
- [Step 9](09-config-files.md) (the configuration as a file) and [step 10](10-watch-continuously.md) (the
  `Watches` section and the plane).

## Write it a verb at a time

Each verb writes one part of the configuration and hands the configuration on. The environment carries the words
every target inherits; the scope assigns a watch to every target beneath it; a policy tags the devices that
say they implement LLDP-MIB; a sink logs the samples of ports that are down; and `Set-SnmpIdentify` asks
every device what it is when the context starts, which is what the policy selects on.

```powershell
$portDown = @{ When = 'Value.ToInt64() == 2'; Level = 'Warning'; Message = 'port is down' }
$configuration = New-FathomConfiguration |
    Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1 |
    Add-FathomWatch -Name ports -Objects ifOperStatus -Interval 1s -Rules $portDown |
    Add-FathomScope -Environment lab -Path dc-a -Watches ports |
    Add-FathomPolicy -Name lldp -When 'Implements("LLDP-MIB")' -Effect Append -Add @{ Tags = @{ lldp = 'yes' } } |
    Add-FathomSink -Name down -Kind log -Where 'Value.ToInt64() == 2' |
    Set-SnmpIdentify
```

A duration is written the way you say it (`2s`, `1s`, `5m`, `1h`). Each verb's parameters, and what it does
when the configuration already has the name, are on its reference page: [Add-FathomEnvironment](../../powershell/Add-FathomEnvironment.md),
[Add-FathomWatch](../../powershell/Add-FathomWatch.md), [Add-FathomScope](../../powershell/Add-FathomScope.md),
[Add-FathomPolicy](../../powershell/Add-FathomPolicy.md), [Add-FathomSink](../../powershell/Add-FathomSink.md),
[Set-SnmpIdentify](../../powershell/Set-SnmpIdentify.md).

A scope cannot hold scopes: to group targets more finely, tag them and select on the tag with a policy.

## Targets from wherever they are

`Add-SnmpTarget` takes the configuration through `-Configuration` and the devices from the pipeline, binding by
property name with aliases for the names inventories use (`Hostname`, `ComputerName`, `IPAddress`,
`primary_ip4`, …). Here the devices arrive as JSON in the shape an inventory API returns them:

```powershell
$devices = '[{ "hostname": "core-1", "primary_ip4": "127.0.0.1:1161", "role": "core" }, { "hostname": "core-2", "primary_ip4": "127.0.0.1:1162", "role": "core" }]' | ConvertFrom-Json
$devices | Where-Object -Property role -EQ -Value core | Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Tags @{ role = 'core' } | Out-Null
$configuration.Environments['lab'].Scopes['dc-a'].Targets | Format-Table -Property Name, Address, Tags
```

```Output
Name   Address         Tags
----   -------         ----
core-1 127.0.0.1:1161 {[role, core]}
core-2 127.0.0.1:1162 {[role, core]}
```

`Import-Csv -Path devices.csv | Add-SnmpTarget …` reads a spreadsheet the same way.

## Keep it, share it

The configuration goes to a file with `Export-FathomConfiguration`; without `-IncludeSecret` the community is
written as `***`, so the file can be committed and shared without the credential:

```powershell
$configuration | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Identify:
    Hops: 1
  Policies:
    lldp:
      When: Implements("LLDP-MIB")
      Effect: Append
      Add:
        Tags:
          lldp: yes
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
            Tags:
              role: core
          - Address: 127.0.0.1:1162
            Name: core-2
            Tags:
              role: core
          Watches:
          - ports
  Watches:
    ports:
      Objects:
      - ifOperStatus
      Interval: 00:00:01
      Rules:
      - When: Value.ToInt64() == 2
        Level: Warning
        Message: port is down
  Sinks:
    down:
      Kind: log
      Where: Value.ToInt64() == 2
```

## Start it

`Set-FathomContext -Properties` takes the built configuration: the tree composes, the plane starts, the sink is
fed, and the devices are identified. The policy's tag appears once a device has said what it implements,
so the loop waits for it:

```powershell
Set-FathomContext -Properties $configuration
$ctx = Get-FathomContext
$deadline = (Get-Date).AddSeconds(5)
while (($ctx.Environments.Targets.Target | Where-Object -FilterScript { -not $_.Tags['lldp'] }) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$role = @{ Name = 'role'; Expression = { $_.Tags['role'] } }
$lldp = @{ Name = 'lldp'; Expression = { $_.Tags['lldp'] } }
$ctx.Environments.Targets.Target | Format-Table -Property Name, EndPoint, Timeout, $role, $lldp
Watch-SnmpValue -First 1 -Where 'Value.ToInt64() == 2' -WarningAction SilentlyContinue | Format-Table -Property Target, Object, Value
```

```Output
Name   EndPoint        Timeout  role lldp
----   --------        -------  ---- ----
core-1 127.0.0.1:1161 00:00:02 core yes
core-2 127.0.0.1:1162 00:00:02 core yes


Target Object         Value
------ ------         -----
core-1 ifOperStatus.2 down
```

Each target has the environment's timeout, the row's `role` tag and the policy's `lldp` tag; the plane polls
the scope's watch. Its rule fires on every down port it polls, and each firing is a warning of the cmdlet that
is running — at the prompt, `WARNING: port is down: lab/dc-a/core-1 ifOperStatus.2 = 2 at …` beside the
samples. `-WarningAction SilentlyContinue` keeps them out of this one table.

## Open it again

A file written with `-IncludeSecret` is a working configuration: `Import-FathomConfiguration` reads it back as a
configuration to build on, and `Set-FathomContext -Path` makes it the context and follows it.

```powershell
$configuration | Export-FathomConfiguration -Path ./fathom.yaml -IncludeSecret
$copy = Import-FathomConfiguration -Path ./fathom.yaml
$copy.Watches.Keys
$copy.Policies.Keys
Set-FathomContext -Path ./fathom.yaml
Get-SnmpValue -Target core-2 -Object sysName
```

```Output
ports
lldp

Target             Object                       Value
------             ------                       -----
core-2             sysName.0                    core-2
```

## Next steps

- [13. Explore the drive](13-explore-the-drive.md): the context as `Fathom:\`.
- [The configuration file](../reference/config-file.md): every key the verbs write.
- Reference: [New-FathomConfiguration](../../powershell/New-FathomConfiguration.md) ·
  [Add-SnmpTarget](../../powershell/Add-SnmpTarget.md) ·
  [Export-FathomConfiguration](../../powershell/Export-FathomConfiguration.md) ·
  [Import-FathomConfiguration](../../powershell/Import-FathomConfiguration.md)
