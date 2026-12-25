<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 12. Build a config in the shell

**The config is written a noun at a time.** Every section of the config has its noun (an environment, a
scope, a target, a user, a watch, a policy, a sink) and the same four verbs: `Get` lists them, `Add` puts one
in, `Set` changes one, `Remove` takes one out. Each writes the running config in place, so what you add is
polled, watched and enforced as soon as the command returns. Targets can come from anything that has a name and
an address: an API, a CSV, a CMDB. When it looks right, `Save-FathomConfig` writes it to a file.

## Prerequisites

- The lab is running, as in [step 0](00-install-and-lab-agent.md).
- [Step 9](09-config-files.md) (the config as a file) and [step 10](10-watch-continuously.md) (variables,
  watches and the plane).

## Start from nothing

`New-FathomConfig` with no file is an empty config; piped to `Set-FathomConfig`, it is the session's:

```powershell
New-FathomConfig | Set-FathomConfig
(Get-FathomConfig).Environments.Targets.Count
```

```Output
0
```

## Write it a noun at a time

The policy comes first, because a level can only assign a policy the config has. The environment carries the
words every target inherits and assigns the policy, which tags the devices that say they implement LLDP-MIB; the
scope says what every target in it pulls; a sink logs the ports that are down, and a watch over the samples
carries a rule and feeds it.

```powershell
$portDown = @{ When = 'Value == 2'; Level = 'Warning'; Message = 'port is down' }
Add-FathomPolicy -Name lldp -When 'Implements("LLDP-MIB")' -Effect Append -Add @{ Tags = @{ lldp = 'yes' } } | Out-Null
Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1 -Policies lldp | Out-Null
Add-FathomScope -Environment lab -Path dc-a -Variables ifOperStatus -Interval 1s | Out-Null
Add-FathomSink -Name down -Kind log -Where 'Value == 2' | Out-Null
Add-FathomWatch -Name ports -Sinks down -Rules $portDown | Out-Null
Get-FathomScope | Format-Table -Property Environment, Path, Interval
```

```Output
Environment Path Interval
----------- ---- --------
lab         dc-a 00:00:01


WARNING: Fathom:Policies:lldp: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Sinks:down: no watch feeds it, so it receives nothing; name it under Sinks: on the watch whose samples it is for
```

A duration is written the way you say it (`2s`, `1s`, `5m`, `1h`). A noun the config already has is an error
for `Add` (use `Set`), and one it does not have is an error for `Set`. Each cmdlet's parameters are on its
reference page: [Add-FathomEnvironment](../../powershell/Add-FathomEnvironment.md),
[Add-FathomScope](../../powershell/Add-FathomScope.md), [Add-FathomWatch](../../powershell/Add-FathomWatch.md),
[Add-FathomPolicy](../../powershell/Add-FathomPolicy.md),
[Add-FathomSink](../../powershell/Add-FathomSink.md). Until the environment assigns the policy and the watch
feeds the sink, each says once that it is in force nowhere.

A scope may hold scopes: `-Path dc-a/rack-4` puts the scope `rack-4` inside `dc-a`, and the targets beneath it
take the nearest level's words.

## Targets from wherever they are

`Add-SnmpTarget` binds by property name, with aliases for the names inventories use (`Hostname`,
`ComputerName`, `IPAddress`, `primary_ip4`, …). Here the devices arrive as JSON in the shape an inventory API
returns them:

```powershell
$devices = '[{ "hostname": "core-1", "primary_ip4": "127.0.0.1:1161", "role": "core" }, { "hostname": "core-2", "primary_ip4": "127.0.0.1:1162", "role": "core" }]' | ConvertFrom-Json
$devices | Where-Object -Property role -EQ -Value core | Add-SnmpTarget -Environment lab -Scope dc-a -Tags @{ role = 'core' } | Out-Null
Get-SnmpTarget | Format-Table -Property Name, Scope, Address
```

```Output
Name   Scope Address
----   ----- -------
core-1 dc-a  127.0.0.1:1161
core-2 dc-a  127.0.0.1:1162
```

`Import-Csv -Path devices.csv | Add-SnmpTarget …` reads a spreadsheet the same way. With no list at all, the network is
one: `Find-SnmpDevice -Network 10.0.0.0/24 | Add-SnmpTarget -Environment lab -Scope dc-a` asks every address its name
and adds the devices that answer ([Find-SnmpDevice](../../powershell/Find-SnmpDevice.md)). That
[scans the network](../reference/network-requirements.md#what-scans-a-network), so run it only on one you are responsible
for. With the devices in, `Set-SnmpIdentitySchedule` asks each what it is, which is what the policy selects on:

```powershell
Set-SnmpIdentitySchedule | Format-Table -Property Every, Hops
```

```Output
Every Hops
----- ----
         1
```

## It is running already

Nothing needs starting: the tree composed as each noun went in, the plane polls what the scope pulls, the sink
is fed, and the devices are being identified. The policy's tag appears once a device has said what it implements,
so the loop waits for it:

```powershell
$config = Get-FathomConfig
$deadline = (Get-Date).AddSeconds(5)
while (($config.Environments.Targets.Target | Where-Object -FilterScript { -not $_.Tags['lldp'] }) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$role = @{ Name = 'role'; Expression = { $_.Tags['role'] } }
$lldp = @{ Name = 'lldp'; Expression = { $_.Tags['lldp'] } }
$config.Environments.Targets.Target | Format-Table -Property Name, EndPoint, Timeout, $role, $lldp
Watch-SnmpValue -First 1 -Where 'Value == 2' -WarningAction SilentlyContinue | Format-Table -Property Target, Object, Value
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

Each target has the environment's timeout, the row's `role` tag and the policy's `lldp` tag. The watch's rule
fires on every down port it sees, and each firing is a warning of the cmdlet that is running: at the prompt,
`WARNING: port is down: lab/dc-a/core-1 ifOperStatus.2 = 2 at …` beside the samples.
`-WarningAction SilentlyContinue` keeps them out of this one table.

## Change it, take it out

`Set` changes the words given and leaves the rest; `Remove` takes a noun out, with what it held and every
mention of it: the watch no longer names the sink. An item
one cmdlet hands back pipes into the next by its name:

```powershell
Get-SnmpTarget -Name core-2 | Set-SnmpTarget -Timeout 5s | Format-Table -Property Name, Timeout
Get-FathomSink -Name down | Remove-FathomSink
(Get-FathomWatch -Name ports).Sinks.Count
```

```Output
Name   Timeout
----   -------
core-2 00:00:05

0
```

## Keep it, share it

`Save-FathomConfig -Path` writes the config to a file, credentials included, so the file is a working
config; `Export-FathomConfig` writes it with every credential as `***`, so the file can be
committed and shared:

```powershell
Export-FathomConfig -Path ./shared.yaml
Get-Content -Path ./shared.yaml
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
      Community: '***'
      Timeout: 00:00:02
      Retries: 1
      Policies:
      - lldp
      Scopes:
        dc-a:
          Interval: 00:00:01
          Variables:
          - Name: ifOperStatus
            Objects:
            - ifOperStatus
          Targets:
            core-1:
              Address: 127.0.0.1:1161
              Tags:
                role: core
            core-2:
              Address: 127.0.0.1:1162
              Timeout: 00:00:05
              Tags:
                role: core
  Watches:
    ports:
      Rules:
      - When: Value == 2
        Level: Warning
        Message: port is down
```

## Open it again

A saved file is the whole config: `Set-FathomConfig -Path` makes it the session's and follows it, and
`New-FathomConfig` reads it into a second config beside the session's.

```powershell
Save-FathomConfig -Path ./fathom.yaml
$copy = New-FathomConfig -Path ./fathom.yaml
Get-FathomPolicy -Config $copy | Format-Table -Property Name, Effect
Get-SnmpValue -Config $copy -Target core-2 -Object sysName | Format-Table -Property Target, Object, Value
```

```Output
Name Effect
---- ------
lldp Append


Target Object    Value
------ ------    -----
core-2 sysName.0 core-2
```

## Next steps

- [The config file](../reference/config-file.md): every key the nouns write.
- Reference: [Add-SnmpTarget](../../powershell/Add-SnmpTarget.md) ·
  [Save-FathomConfig](../../powershell/Save-FathomConfig.md) ·
  [Export-FathomConfig](../../powershell/Export-FathomConfig.md) ·
  [New-FathomConfig](../../powershell/New-FathomConfig.md)
