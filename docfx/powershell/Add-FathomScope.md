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
 [-User <string>] [-Timeout <timespan>] [-Retries <int>] [-Interval <timespan>] [-Variables <Object[]>]
 [-Policies <string[]>] [-Discover <string>] [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomScope writes the scope that -Path names under the environment -Environment names, and hands the configuration on. The environment is made on the way when the configuration does not have it yet.

The cmdlet accepts a path of several segments (`dc-a/rack-4`; `\` and `:` separate segments too) and writes a scope inside a scope for it: the targets beneath take the nearest level's words. To group targets across scopes, give them a tag (Add-SnmpTarget -Tags) and select on it with a policy (Add-FathomPolicy -When).

The scope holds the same words an environment does — community, version, v3 user, timeout, retries, interval — and the targets beneath inherit them, the nearest level's word taking precedence. -Variables says what the targets beneath pull: each object (a MIB name or OID; a whole table such as `ifTable` too) is a variable of the scope, polled at the scope's interval, and adds to what the levels above pull. -Policies assigns entries of the configuration's `Policies:` section, by name, to every target beneath; the names must be declared in the configuration (Add-FathomPolicy) by the time it becomes the context, or Set-FathomContext refuses it naming the one that is missing. -Discover makes the scope find its targets instead of listing them.

The cmdlet writes; it never removes. When the scope already exists, only the words given on this call are written, and the objects in -Variables and the names in -Policies are added to the ones it has.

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
Get-ChildItem -Path Fathom:\lab\dc-a -Name
```

```Output
rack-4
core-1
```

A path of two segments writes a scope inside a scope, and the context composes it as a folder under `dc-a` on the `Fathom:` drive, beside the target `dc-a` already held.

### EXAMPLE 4
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration | Add-FathomScope -Environment lab -Path dc-a -Policies lldp-capable
Set-FathomContext -Properties $configuration
Get-SnmpValue -Target core-1 -Object sysName | Format-Table Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1


Set-FathomContext: the Fathom configuration is not usable:
  • Fathom:Environments:lab:Scopes:dc-a:Policies: names policy 'lldp-capable', which the configuration does not declare
```

A scope that assigns a policy the configuration does not declare is refused when the configuration becomes the context, and the previous context stays.

### EXAMPLE 5
```powershell
$configuration = New-FathomConfiguration |
    Add-FathomScope -Environment lab -Path dc-a -Variables sysName -Interval 30s |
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
          Interval: 00:00:30
          Variables:
          - Name: sysName
            Objects:
            - sysName
        edge:
          Community: public
          Discover:
            Service: 10.40.0.0/30
            Community: public
```

A scope whose targets pull sysName every 30 seconds, and a scope that discovers its targets by sweeping a network; the community given on the same call goes to the discovery too.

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
The scope's name under the environment: `dc-a`. Writing a scope the configuration already has adds to it. A path of several segments (`dc-a/rack-4`; `/`, `\` and `:` all separate segments) is written as a scope inside a scope.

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
How often the targets beneath are polled, for the variables that do not state their own: seconds (`30`), a number with a unit (`30s`, `5m`), or a timespan.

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

### -Variables
What the targets beneath pull: MIB names (`sysUpTime`, `IF-MIB::ifInOctets`), whole tables or subtrees (`ifTable`), or dotted OIDs, one variable each, named after the object. A hashtable is one variable by its own keys, as the file's `Variables:` entry says it: `@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' }`; a key a variable does not have is refused by its name. Names tab-complete from the context's MIB. Added to the variables the scope already has.

```yaml
Type: Object[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Policies
Names of entries in the configuration's `Policies:` section to put in force at this scope. Added to the names the scope already has. A policy assigned nowhere is in force nowhere.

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
Where the scope's targets come from when it does not list them: a network in CIDR notation to sweep (`10.40.0.0/22`), a hostname, or a neighbour's cables (`lldp://core-1`). Written as the scope's `Discover:` section, with the -Community, -Version and -User of the same call.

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
The networks a -Discover source may discover into, in CIDR notation (`10.0.0.0/8`); `0.0.0.0/0` and `::/0` together are every address there is (membership is per family, so `0.0.0.0/0` alone leaves out an IPv6-only neighbour). A discovered address in none of them does not become a target. A neighbour source (`lldp://`) must name at least one, and a configuration that names none is refused when it binds: every other source states its own extent — a sweep is a prefix, a hostname is one device — so a neighbour's cables are the one source that has to say what they reach.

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
