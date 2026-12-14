---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomScope.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomScope

## SYNOPSIS

Write a scope into the configuration: a named group of targets under an environment, and the words every target beneath it inherits.

## SYNTAX

```
Add-FathomScope [-Environment] <string> [-Path] <string> [-Community <string>] [-Version <SnmpVersion>]
 [-User <string>] [-Timeout <timespan>] [-Retries <int>] [-Interval <timespan>] [-Watches <string[]>]
 [-Policies <string[]>] [-Discover <string>] [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomScope writes the scope that -Path names under the environment -Environment names, and hands the configuration on. The environment is made on the way when the configuration does not have it yet.

The cmdlet accepts a path of several segments (`dc-a/rack-4`; `\` and `:` separate segments too) and writes a scope inside a scope for it, but the context does not compose one: Set-FathomContext refuses a configuration in which a scope holds scopes. To group targets more finely than a scope, give them a tag (Add-SnmpTarget -Tags) and select on it with a policy (Add-FathomPolicy -When).

The scope holds the same words an environment does — community, version, v3 user, timeout, retries, interval — and the targets beneath inherit them, the nearest level's word taking precedence. -Watches and -Policies assign entries of the configuration's `Watches:` and `Policies:` sections, by name, to every target beneath; the names must be declared in the configuration (Add-FathomWatch, Add-FathomPolicy) by the time it becomes the context, or Set-FathomContext refuses it naming the one that is missing. -Discover makes the scope find its targets instead of listing them.

The cmdlet writes; it never removes. When the scope already exists, only the words given on this call are written, and the names in -Watches and -Policies are added to the ones it has.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-FathomScope -Environment lab -Path dc-a -Timeout 1s | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Scopes:
        dc-a:
          Timeout: 00:00:01
```

A scope `dc-a` under `lab`; the environment is made along the way.

### EXAMPLE 2
```powershell
$configuration = New-FathomConfiguration |
    Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1 |
    Add-FathomScope -Environment lab -Path dc-a |
    Add-FathomScope -Environment lab -Path dc-b -Timeout 1s -Retries 3
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-1 -Address 127.0.0.1:1161 | Out-Null
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-b -Name core-2 -Address 127.0.0.1:1162 | Out-Null
Set-FathomContext -Properties $configuration
(Get-FathomContext).Environments.Targets | Sort-Object -Property Name | ForEach-Object { $_.Target } | Format-Table Name, EndPoint, Timeout, Retries
Get-ChildItem -Path Fathom:\lab -Name
```

```Output
Name   EndPoint        Timeout  Retries
----   --------        -------  -------
core-1 127.0.0.1:1161 00:00:02       1
core-2 127.0.0.1:1162 00:00:01       3

dc-a
dc-b
```

Two scopes: core-2, under `dc-b`, takes that scope's timeout and retries, while core-1, under `dc-a`, keeps the environment's; the scopes are the folders under the environment on the `Fathom:` drive.

### EXAMPLE 3
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration | Add-FathomScope -Environment lab -Path dc-a/rack-4 -Timeout 1s
Set-FathomContext -Properties $configuration
```

```Output
Set-FathomContext: the Fathom configuration is not usable:
  • Fathom:Environments:lab:Scopes:dc-a:Scopes:rack-4: a scope cannot hold scopes; an environment holds sites and a site holds targets. Group finer than a site with a tag (Tags: { rack: b12 }) or a policy, which select a target wherever it sits.
```

A path of two segments writes a scope inside a scope, which the context refuses.

### EXAMPLE 4
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration | Add-FathomScope -Environment lab -Path dc-a -Watches system
Set-FathomContext -Properties $configuration
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1


Set-FathomContext: the Fathom configuration is not usable:
  • Fathom:Environments:lab:Scopes:dc-a:Watches: names watch 'system', which the configuration does not declare
```

A scope that assigns a Watches entry the configuration does not declare is refused when the configuration becomes the context, and the previous context stays.

### EXAMPLE 5
```powershell
$configuration = New-FathomConfiguration |
    Add-FathomWatch -Name system -Objects sysName -Interval 30s |
    Add-FathomScope -Environment lab -Path dc-a -Watches system |
    Add-FathomScope -Environment lab -Path edge -Community public -Discover 10.40.0.0/30
$configuration | Export-FathomConfiguration -Path ./fathom.yaml -IncludeSecret
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Scopes:
        dc-a:
          Watches:
          - system
        edge:
          Community: public
          Discover:
            Service: 10.40.0.0/30
            Community: public
  Watches:
    system:
      Objects:
      - sysName
      Interval: 00:00:30
```

A scope that assigns the `system` entry to every target beneath it, and a scope that discovers its targets by sweeping a network; the community given on the same call goes to the discovery too.

## PARAMETERS

### -Environment
The environment the scope is under. Made in the configuration when it does not have it.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Path
The scope's name under the environment: `dc-a`. Writing a scope the configuration already has adds to it. A path of several segments (`dc-a/rack-4`; `/`, `\` and `:` all separate segments) is written as a scope inside a scope, which Set-FathomContext refuses.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Community
The community string every v1 and v2c target beneath inherits, and the one -Discover probes with when given on the same call. Export-FathomConfiguration writes it as `***` unless it is given -IncludeSecret.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Version
The protocol version every target beneath inherits: `V1`, `V2c` or `V3`; also the version -Discover probes with when given on the same call.

```yaml
Type: SnmpVersion
Parameter Sets: (All)
Aliases:
Accepted values: V1, V2c, V3

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -User
For SNMPv3: the name of a user the configuration's `Security` section declares, inherited by every target beneath, and used by -Discover when given on the same call.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Timeout
How long one exchange with a target beneath may take: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`).

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Retries
How many times a target beneath asks again after a timeout.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Interval
How often the targets beneath are polled, for the Watches entries assigned to them that do not state their own: seconds (`30`), a number with a unit (`30s`, `5m`), or a timespan.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Watches
Names of entries in the configuration's `Watches:` section to assign to every target beneath. Added to the names the scope already has.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Policies
Names of entries in the configuration's `Policies:` section to put in force at this scope. Added to the names the scope already has. A policy assigned nowhere is in force everywhere.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Discover
Where the scope's targets come from when it does not list them: a network in CIDR notation to sweep (`10.40.0.0/22`), a hostname, a neighbour's cables (`lldp://core-1`), or the routers a seed routes with (`ospf://core-1`, `bgp://core-1`, `isis://core-1`). Written as the scope's `Discover:` section, with the -Community, -Version and -User of the same call.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Networks
The networks a -Discover source may discover into, in CIDR notation (`10.0.0.0/8`); `0.0.0.0/0` and `::/0` together are every address there is (membership is per family, so `0.0.0.0/0` alone leaves out an IPv6-only neighbour). A discovered address in none of them does not become a target. A neighbour source (`lldp://`, `ospf://`, `bgp://`, `isis://`) must name at least one, and a configuration that names none is refused when it binds: every other source states its own extent — a sweep is a prefix, a hostname is one device — so a neighbour's cables or routing are the one source that has to say what they reach.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Configuration
The configuration to write, usually from the pipeline (New-FathomConfiguration or another Add- cmdlet). A new, empty configuration when none is given.

```yaml
Type: FathomConfiguration
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: A new, empty configuration
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### Fathom.FathomConfiguration
The configuration to write.

## OUTPUTS

### Fathom.FathomConfiguration
The same configuration, written.

## RELATED LINKS

[New-FathomConfiguration](New-FathomConfiguration.md)

[Add-FathomEnvironment](Add-FathomEnvironment.md)

[Add-SnmpTarget](Add-SnmpTarget.md)

[Add-FathomWatch](Add-FathomWatch.md)

[Add-FathomPolicy](Add-FathomPolicy.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
