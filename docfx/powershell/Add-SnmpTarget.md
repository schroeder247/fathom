---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-SnmpTarget.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-SnmpTarget

## SYNOPSIS

Write targets into the configuration, from anything that has a name and an address: parameters, a CSV row, an API's records.

## SYNTAX

```
Add-SnmpTarget [-Name] <string> [-Address] <string> -Configuration <FathomConfiguration> -Environment <string>
 [-Scope <string>] [-Community <string>] [-Version <SnmpVersion>] [-User <string>] [-Tags <Object>]
 [-Variables <Object[]>] [-Policies <string[]>] [<CommonParameters>]
```

## DESCRIPTION

Add-SnmpTarget appends one target to the configuration for each input — a device, by name and address — under the environment -Environment names, or under the scope -Scope names within it. The environment and the scope are made on the way when the configuration does not have them yet. When every input has been written, the cmdlet emits the configuration once.

Unlike the other builder cmdlets, Add-SnmpTarget takes the configuration through -Configuration, not from the pipeline: its pipeline is the devices. Name and Address bind from each piped object by property name, and their aliases cover the field names CMDBs, IP address management systems and APIs commonly use — `Hostname`, `DisplayName`, `ComputerName` or `Device` for the name; `IPAddress`, `Ip`, `Host`, `PrimaryIp`, `primary_ip4` or `ManagementAddress` for the address — so `Import-Csv`, `ConvertFrom-Json` or `Invoke-RestMethod` output feeds it without renaming. An address that carries a prefix length (`10.0.0.1/24`, as IP address management systems hand it over) is written without it. Community, Version, User and Tags bind from piped objects too.

A target written with no words of its own inherits its scope's and environment's. The cmdlet appends and does not look for a target of the same name already in the configuration, so check before writing a name twice.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$configuration = New-FathomConfiguration
Add-SnmpTarget -Configuration $configuration -Environment lab -Name core-1 -Address 127.0.0.1:1161 | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Targets:
        core-1:
          Address: 127.0.0.1:1161
```

One target, directly under the environment `lab`, which is made along the way.

### EXAMPLE 2
```powershell
$configuration = New-FathomConfiguration | Add-FathomEnvironment -Name lab -Community public
@'
hostname,primary_ip4,site
core-1,127.0.0.1:1161/24,dc-a
core-2,127.0.0.1:1162/24,dc-a
'@ | ConvertFrom-Csv | Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Tags role=core | Out-Null
Set-FathomContext -Properties $configuration
(Get-FathomContext).Environments.Targets | Get-SnmpValue -Object sysName | Sort-Object -Property Target | Format-Table Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
core-2 sysName.0 core-2
```

Rows with an IP address management system's field names (`hostname`, `primary_ip4`) bind through the aliases, the prefix length is dropped, and the context reads both switches.

### EXAMPLE 3
```powershell
$configuration = New-FathomConfiguration
Add-SnmpTarget -Configuration $configuration -Environment lab -Name core-1 -Address 127.0.0.1:1161 -Tags ([ordered]@{ role = 'core'; rack = '4' }) | Out-Null
Add-SnmpTarget -Configuration $configuration -Environment lab -Name core-2 -Address 127.0.0.1:1162 -Tags 'role=core', 'poe' | Out-Null
$configuration | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Targets:
        core-1:
          Address: 127.0.0.1:1161
          Tags:
            role: core
            rack: "4"
        core-2:
          Address: 127.0.0.1:1162
          Tags:
            role: core
            poe: ""
```

Tags as a hashtable or as `key=value` text, written as the target's `Tags:` map; a word with no `=` is a tag with an empty value.

### EXAMPLE 4
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration | Add-FathomScope -Environment lab -Path dc-a -Interval 1s
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-1b -Address 127.0.0.1:1161 -Community public -Version V1 -Variables sysName, sysUpTime | Out-Null
Set-FathomContext -Properties $configuration
Start-Sleep -Seconds 3
(Get-FathomContext).Plane.Current | Sort-Object -Property Target, Object | Format-Table Target, Object, Value
```

```Output
Target  Object            Value
------  ------            -----
core-1b sysName.0         core-1
core-1b sysUpTimeInstance 3.04:05:06
```

A second name for core-1's address, with words and variables of its own: only core-1b pulls anything, so it is the only target the plane polls.

## PARAMETERS

### -Configuration
The configuration to write. Required, and not taken from the pipeline, whose objects are the devices; the same configuration is emitted once every input is written.

```yaml
Type: FathomConfiguration
Parameter Sets: (All)
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Environment
The environment the targets are written under. Made in the configuration when it does not have it.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Scope
The scope under the environment the targets are written under; directly under the environment when not given. Made in the configuration when it does not have it.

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

### -Name
The target's name, and its key in the level's Targets: one name per level, so adding a name the level holds replaces that row. What Get-SnmpValue -Target and the other device cmdlets resolve once the configuration is the context. Binds from a piped object's Name property or one of the aliases.

```yaml
Type: String
Parameter Sets: (All)
Aliases: Hostname, DisplayName, ComputerName, Device

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Address
Where the device is: `host`, `host:port`, `10.0.0.1`, `[::1]:161`. A prefix length (`10.0.0.1/24`) is dropped, and an address the same as the name is left unsaid, since the key is the address then. Binds from a piped object's Address property or one of the aliases.

```yaml
Type: String
Parameter Sets: (All)
Aliases: IPAddress, Ip, Host, PrimaryIp, primary_ip4, ManagementAddress

Required: True
Position: 1
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Community
The target's own community string, for v1 and v2c, over the one its scope or environment gives. Export-FathomConfiguration writes it as `***` unless it is given -IncludeSecret.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Version
The target's own protocol version: `V1`, `V2c` or `V3`, over the one its scope or environment gives.

```yaml
Type: SnmpVersion
Parameter Sets: (All)
Aliases:
Accepted values: V1, V2c, V3

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -User
For SNMPv3: the name of a user the configuration's `Security` section declares, for this target. Passphrases are never parameters.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Tags
Labels on the target, which a policy's condition can select on (`Tag("role") == "core"`): a hashtable (`@{ role = 'core'; site = 'dc-a' }`), `key=value` text, or several of them (`'role=core', 'poe'`); a word with no `=` is a tag with an empty value.

```yaml
Type: Object
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Variables
What these targets pull: MIB names (`sysUpTime`, `IF-MIB::ifInOctets`), whole tables or subtrees (`ifTable`), or dotted OIDs, one variable each, named after the object and added to what the levels above pull. A hashtable is one variable by its own keys, as the file's `Variables:` entry says it: `@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' }`; a key a variable does not have is refused by its name. Names tab-complete from the context's MIB.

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
Names of entries in the configuration's `Policies:` section to put in force at these targets. A policy assigned nowhere is in force nowhere.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.Management.Automation.PSObject
Any object with a name and an address property: a CSV row, a JSON record, a `[pscustomobject]`.

## OUTPUTS

### Fathom.FathomConfiguration
The configuration, once, after every input is written.

## NOTES

Add-SnmpTarget does not check for a target of the same name already in the configuration, and Set-FathomContext does not refuse a configuration that declares a name twice.

## RELATED LINKS

[New-FathomConfiguration](New-FathomConfiguration.md)

[Add-FathomEnvironment](Add-FathomEnvironment.md)

[Add-FathomScope](Add-FathomScope.md)

[Add-FathomWatch](Add-FathomWatch.md)

[Add-FathomPolicy](Add-FathomPolicy.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
