---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomEnvironment.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomEnvironment

## SYNOPSIS

Write an environment into the configuration: an address space, and the words every scope and target beneath it inherits.

## SYNTAX

```
Add-FathomEnvironment [-Name] <string> [-Community <string>] [-Version <SnmpVersion>] [-User <string>]
 [-Timeout <timespan>] [-Retries <int>] [-Interval <timespan>] [-Bind <string>] [-Variables <Object[]>]
 [-Policies <string[]>] [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomEnvironment writes the entry `Environments:<Name>` into the configuration it is given and hands the configuration on. The words it writes — community, version, v3 user, timeout, retries, interval — are the environment's, and every scope and target beneath it inherits them unless a nearer level says otherwise. -Bind gives the environment sockets of its own, bound to that address. -Variables says what every target in the environment pulls, one variable per object, and -Policies assigns entries of the configuration's `Policies:` section, by name, to everything in it; a policy no level assigns is in force nowhere.

The cmdlet writes; it never removes. When the configuration already declares the environment, only the words given on this call are written and the rest stay as they were, so a second call adds to the first; the objects in -Variables and the names in -Policies are added to the ones it has. A word not given is not written at all, so the level above (or the SDK's default) decides it.

With no configuration on the pipeline and no -Configuration, the cmdlet starts from a new, empty one. An environment with no words, no scopes and no targets is not written when the configuration becomes a file or is copied.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-FathomEnvironment -Name lab -Community public | Export-FathomConfiguration -Path ./fathom.yaml -IncludeSecret
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: public
```

An environment named `lab` with the community its targets inherit, written to a file with the community as it is.

### EXAMPLE 2
```powershell
$configuration = New-FathomConfiguration |
    Add-FathomEnvironment -Name lab -Community public -Version V2c -Timeout 2s -Retries 1 -Interval 1m |
    Add-FathomEnvironment -Name lab -Timeout 5
$configuration | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Version: V2c
      Community: '***'
      Timeout: 00:00:05
      Retries: 1
      Interval: 00:01:00
```

Every reach word; the second call writes only the timeout (a bare number is seconds), and the community is written as `***` because -IncludeSecret was not given.

### EXAMPLE 3
```powershell
$configuration = New-FathomConfiguration | Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1
Add-SnmpTarget -Configuration $configuration -Environment lab -Name core-1 -Address 127.0.0.1:1161 | Out-Null
Set-FathomContext -Properties $configuration
(Get-FathomContext).Environments.Targets['core-1'].Target | Format-List Name, EndPoint, Version, Timeout, Retries
Get-SnmpValue -Target core-1 -Object sysName | Format-Table Target, Object, Value
```

```Output
Name     : core-1
EndPoint : 127.0.0.1:1161
Version  : V2c
Timeout  : 00:00:02
Retries  : 1


Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
```

A target written with no words of its own takes the environment's: the context composes it with the timeout and retries above, and the read goes out with the environment's community.

### EXAMPLE 4
```powershell
New-FathomConfiguration | Add-FathomEnvironment -Name lab -Bind 127.0.0.1 | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Exchange:
        Sockets: 2
        Queue: 1024
        ReceiveBuffer: 4194304
        Bind: 127.0.0.1
```

-Bind writes the environment's own `Exchange` section, with the SDK's defaults for the rest of it.

## PARAMETERS

### -Name
The environment's name: the key under `Environments:` in the configuration, and the first folder under `Fathom:\` once the configuration is the context. Writing a name the configuration already has adds to that environment.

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

### -Community
The community string every v1 and v2c target beneath inherits. Export-FathomConfiguration writes it as `***` unless it is given -IncludeSecret.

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
The protocol version every target beneath inherits: `V1`, `V2c` or `V3`. Not written when not given, which leaves it to the SDK (v2c).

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
For SNMPv3: the name of a user the configuration's `Security` section declares, which every target beneath inherits. Passphrases are never parameters.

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

### -Bind
The local address the environment's own sockets bind to, for an environment that is an address space of its own. Written as `Exchange: Bind:` under the environment, beside the SDK's defaults for the other exchange words.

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

### -Variables
What every target in the environment pulls: MIB names (`sysUpTime`, `IF-MIB::ifInOctets`), whole tables or subtrees (`ifTable`), or dotted OIDs, one variable each, named after the object and polled at the environment's interval. A hashtable is one variable by its own keys, as the file's `Variables:` entry says it: `@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' }`; a key a variable does not have is refused by its name. Names tab-complete from the context's MIB. Added to the variables the environment already has.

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
Names of entries in the configuration's `Policies:` section to assign to everything in the environment. The names must be declared (Add-FathomPolicy) by the time the configuration becomes the context. Added to the names the environment already has.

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

[Add-FathomScope](Add-FathomScope.md)

[Add-SnmpTarget](Add-SnmpTarget.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
