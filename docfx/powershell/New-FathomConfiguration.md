---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/New-FathomConfiguration.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# New-FathomConfiguration

## SYNOPSIS

Start a configuration: an empty one, or one made from a hashtable, a context or another configuration.

## SYNTAX

```
New-FathomConfiguration [[-Properties] <IConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

New-FathomConfiguration emits a FathomConfiguration — the configuration, the same object a YAML or JSON file binds to and the SDK's fluent chain writes. It is the head of a builder pipeline: Add-FathomEnvironment, Add-FathomScope, Add-FathomWatch, Add-FathomPolicy and Add-FathomSink each take the configuration from the pipeline, write their part of it and hand it on, and Add-SnmpTarget writes devices into it from rows. At the end of the pipeline the configuration goes to Set-FathomContext -Properties to become the runspace's context, or to Export-FathomConfiguration to become a file.

With no -Properties the configuration is empty. With -Properties it starts from what it is given: a hashtable in the configuration's shape (`@{ Environments = @{ lab = @{ ... } } }`), the current context (`Get-FathomContext | New-FathomConfiguration`, the context's configuration as a writable copy), or another FathomConfiguration. Whatever the form, it passes through the one flattening every configuration goes through and is bound afresh, so the result is always a new object: writing it never changes the context or the configuration it came from. A section that holds no words is dropped on the way, so an environment declared with no words and no scopes does not survive the copy.

The sections Fathom's packages read, `Store` and `AgentX`, are members of the object too, though the shell loads neither package: each reads as the hashtable a file's section is, and is written whole (`$configuration.Store = @{ BatchSize = 500 }`, or `$null` to take it away). What is read is a copy, so a change to it is refused rather than lost; Get-FathomConfiguration -AsHashtable gives the whole configuration as a hashtable to edit, and New-FathomConfiguration makes the object again.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration
```

```Output
Environments : (none)
Watches      : (none)
Policies     : (none)
Users        : (none)
Channels     : (none)
Receivers    : (none)
Agents       : (none)
Sinks        : (none)
Mibs         : (none)
Identify     : (none)
Logging      : (default)
Api          : (none)
Store        : (none)
AgentX       : (none)
```

An empty configuration: every section the configuration has, none of them written yet.

### EXAMPLE 2
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration
$configuration.Environments['lab'].Scopes['dc-a'].Targets | Format-Table Name, Address
```

```Output
Name   Address
----   -------
core-1 127.0.0.1:1161
core-2 127.0.0.1:1162
```

The context's own configuration, as a copy to write: the lab's two switches under the scope `dc-a`.

### EXAMPLE 3
```powershell
$properties = @{
    Environments = @{
        lab = @{
            Community = 'public'
            Scopes    = @{ 'dc-a' = @{ Targets = @(@{ Name = 'core-1'; Address = '127.0.0.1:1161' }) } }
        }
    }
}
$configuration = New-FathomConfiguration -Properties $properties
$configuration | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
```

A hashtable in the configuration's shape, bound and written to a file; Export-FathomConfiguration writes the community as `***` unless it is given -IncludeSecret.

### EXAMPLE 4
```powershell
$configuration = New-FathomConfiguration |
    Add-FathomEnvironment -Name lab -Community public -Timeout 2s |
    Add-FathomScope -Environment lab -Path dc-a |
    Add-FathomWatch -Name system -Objects sysName, sysUpTime -Interval 30s
'core-1,127.0.0.1:1161', 'core-2,127.0.0.1:1162' |
    ConvertFrom-Csv -Header Name, Address |
    Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Watches system |
    Out-Null
Set-FathomContext -Properties $configuration
Get-SnmpValue -Target core-2 -Object sysName, sysLocation
```

```Output
Target             Object                       Value
------             ------                       -----
core-2             sysName                      core-2
core-2             sysLocation                  dc-a, rack 5
```

The whole builder: an environment, a scope, a Watches entry and two targets written down the pipeline, made the context, and read by name.

### EXAMPLE 5
```powershell
$configuration | Export-FathomConfiguration -Path ./fathom.yaml -IncludeSecret
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:02
      Community: public
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
            Watches:
            - system
          - Address: 127.0.0.1:1162
            Name: core-2
            Watches:
            - system
  Watches:
    system:
      Objects:
      - sysName
      - sysUpTime
      Interval: 00:00:30
```

The configuration the builder wrote, as the file says it: Set-FathomContext -Path ./fathom.yaml makes the same context. Written with -IncludeSecret, the file keeps the community and works as it stands.

### EXAMPLE 6
```powershell
$configuration = New-FathomConfiguration
$configuration.Store = @{ BatchSize = 500; Retention = '30d' }
$configuration.Store.BatchSize
$configuration.Store.Retention
```

```Output
500
30.00:00:00
```

The store's section, written on the object whole and read back from it: an export, or a context made from the object, carries it to the store.

## PARAMETERS

### -Properties
What the configuration starts from: a hashtable in the configuration's shape (the keys of a `Fathom:` section — `Environments`, `Watches`, `Policies`, `Sinks` and the rest), a FathomContext (`Get-FathomContext`), a FathomConfiguration, or any IConfiguration. A duration written with its unit inside the hashtable (`Interval = '30s'`) binds as that duration. When not given, the configuration is empty.

```yaml
Type: IConfiguration
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.Collections.Hashtable
A configuration in the configuration's shape.

### Fathom.FathomContext
The context, whose configuration is copied.

### Fathom.FathomConfiguration
A configuration, copied.

## OUTPUTS

### Fathom.FathomConfiguration
The configuration, ready for the Add- cmdlets, Set-FathomContext -Properties or Export-FathomConfiguration.

## NOTES

The configuration holds credentials as they were written. Export-FathomConfiguration writes them as `***` unless it is given -IncludeSecret; Set-FathomContext -Properties takes them as they are.

## RELATED LINKS

[Add-FathomEnvironment](Add-FathomEnvironment.md)

[Add-FathomScope](Add-FathomScope.md)

[Add-SnmpTarget](Add-SnmpTarget.md)

[Add-FathomWatch](Add-FathomWatch.md)

[Add-FathomPolicy](Add-FathomPolicy.md)

[Add-FathomSink](Add-FathomSink.md)

[Set-FathomContext](Set-FathomContext.md)

[Get-FathomContext](Get-FathomContext.md)

[about_Fathom](about_Fathom.md)
