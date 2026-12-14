<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 3. Targets and the context

Steps 1 and 2 read `core-1` and `core-2` by name. The names come from the session's **context** — the SDK's
`FathomContext`: a **configuration** realised as **environments** of scopes and targets, with the MIB names
resolve against. This step looks inside it, writes it, and edits it while it runs. The runspace is the
session; the context is its root, and there is exactly one.

> [!WARNING]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided as is,
> without warranty; use it at your own risk. Run these steps against the lab, not a production device.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`.

## The targets the configuration declares

Each target node of the tree holds its `Target`: the record of where and how that device is reached.

```powershell
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, EndPoint, Version, Community, Timeout, Retries
```

```Output
Name   EndPoint        Version Community Timeout  Retries
----   --------        ------- --------- -------  -------
core-1 127.0.0.1:1161     V2c ***       00:00:02       1
core-2 127.0.0.1:1162     V2c ***       00:00:02       1
```

`lab.yaml` says `Community`, `Timeout` and `Retries` once, on the environment `lab`, and both targets have
them: words **cascade** from an environment to its scopes to its targets. The community renders sealed. The
SDK decides what is a secret, and `***` is what every view shows; only a deliberate `Reveal()` yields it:

```powershell
(Get-FathomContext).Environments.Targets['core-1'].Target.Community.Reveal()
```

```Output
public
```

## The tree

`Environments` is the root of the tree: every environment beneath it, then their scopes, then the target
nodes. Each level is reached by name.

```powershell
$env = (Get-FathomContext).Environments.Scopes['lab']
$env.Name
$env.Scopes.Name
$env.Scopes['dc-a'].Count
$env.Targets['core-2'].Path
$env.Targets['core-2'].Circuit
```

```Output
lab
dc-a
2
lab.dc-a.core-2
None
```

`Path` is where the node sits, `environment.scope.target`. `Circuit` is the breaker's state on that target's
wire — `None` until the configuration declares a `Breaker`, then `Closed`, `Open` or `HalfOpen` as the device
answers or stops answering.

## Read across the tree

A scope is its targets, so any level of the tree pipes into a read, and each sample carries the name of the
target it came from. The targets are read side by side and answer in whatever order they finish, so sort when
the order matters:

```powershell
$env.Scopes['dc-a'] | Get-SnmpValue -Object sysUpTime | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysUpTimeInstance            3.04:05:06.00
core-2             sysUpTimeInstance            3.04:05:06.00
```

## Write the configuration

`Set-FathomContext` writes the configuration. `-Path` reads a file, as in step 0; `-Properties` takes the whole
tree as a hashtable — the same tree the file holds. Here the environment says the timeout, the scope says the
retries, and `core-2` says its own of both:

```powershell
$properties = @{
    Environments = @{
        lab = @{
            Community = 'public'
            Timeout   = '00:00:03'
            Scopes    = @{
                'dc-a' = @{
                    Retries = 2
                    Targets = @(
                        @{ Name = 'core-1'; Address = '127.0.0.1:1161' }
                        @{ Name = 'core-2'; Address = '127.0.0.1:1162'; Channel = @{ Timeout = '00:00:01'; Retries = 0 } }
                    )
                }
            }
        }
    }
}
Set-FathomContext -Properties $properties
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, Timeout, Retries
```

```Output
Name   Timeout  Retries
----   -------  -------
core-1 00:00:03       2
core-2 00:00:01       0
```

`core-1` got the environment's timeout and the scope's retries; `core-2` said its own, and the nearest word
wins. A target's row says the words of the conversation under `Channel`, since the row itself is the device. Inside a hashtable an interval is written as a literal (`'00:00:03'`); see
[about_Fathom](../../powershell/about_Fathom.md#intervals) for the forms a parameter takes.

The context's configuration is its `Options`, and `Export-FathomConfiguration` writes it as the YAML a file says
for the same tree — the community as `***`, unless `-IncludeSecret` asks for it:

```powershell
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:03
      Community: '***'
      Scopes:
        dc-a:
          Retries: 2
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
            Channel:
              Timeout: 00:00:01
              Retries: 0
```

Written with `-IncludeSecret`, the file is a working configuration: `Set-FathomContext -Path ./fathom.yaml` makes
the same context from it ([step 9](09-config-files.md)).

## Override a word for one call

A named target is what the configuration says it is. `-Community` and `-Timeout` given beside the name are the
operator's override for that call only:

```powershell
try { Get-SnmpValue -Target core-1 -Object sysName -Community private -Timeout 1s -ErrorAction Stop }
catch { $_.Exception.Message }
```

```Output
'127.0.0.1:1161' did not answer within 3s (3 attempts of 1s)
```

The lab answers `public` only, and a wrong community is silence.

## Edit the configuration while it runs

Keys given alone write the current context in place: nothing is disposed, and the tree follows. A key
replaces its whole section, so `-Environments` gives the whole environment — here with a third target,
`edge-1`, at an address where nothing answers:

```powershell
$ctx = Get-FathomContext
$properties.Environments.lab.Scopes['dc-a'].Targets += @{ Name = 'edge-1'; Address = '127.0.0.1:1'; Channel = @{ Timeout = '00:00:01'; Retries = 0 } }
Set-FathomContext -Environments $properties.Environments
[object]::ReferenceEquals($ctx, (Get-FathomContext))
$ctx.Environments.Targets.Name
```

```Output
True
core-1
core-2
edge-1
```

`$ctx` is the same object, and `edge-1` is in its tree at once. Reading across the tree now reaches a device
that does not answer: that one writes a non-terminating error and the others answer as before.

```powershell
$ctx.Environments | Get-SnmpValue -Object sysName | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-2             sysName.0                    core-2


Get-SnmpValue: '127.0.0.1:1' did not answer within 1s
```

To ask which targets answer without an error, pipe the tree into `Test-SnmpTarget`
([step 11](11-compare-and-test.md)). A key the configuration does not have is refused naming it, and nothing
changes:

```powershell
Set-FathomContext -Watches @{ system = @{ Objcets = 'sysName' } }
```

```Output
Set-FathomContext: 'ErrorOnUnknownConfiguration' was set on the provided BinderOptions, but the following properties were not found on the instance of Fathom.FathomWatchOptions: 'Objcets'
```

## Back to the lab's configuration

The next steps read the lab as `lab.yaml` declares it:

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
(Get-FathomContext).Environments.Targets.Name
```

```Output
core-1
core-2
```

## One context per runspace

The context, and everything it holds — the tree, the polls, the receivers, the sockets — belongs to the
runspace that asked for it. A job, a `ForEach-Object -Parallel` worker or a second hosted PowerShell has its
own, cannot see this one, and releases its own when it closes. The full rules are in
[about_Fathom](../../powershell/about_Fathom.md#one-context-per-runspace).

## Next steps

- [4. Write safely](04-write-safely.md)
- Reference: [Set-FathomContext](../../powershell/Set-FathomContext.md) · [Get-FathomContext](../../powershell/Get-FathomContext.md)
- The same tree in C#: [The environment](../tutorial/04-the-environment.md); the words: [Configuration file](../reference/config-file.md)
