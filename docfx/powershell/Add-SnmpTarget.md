---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-SnmpTarget.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-SnmpTarget

## SYNOPSIS

Put a device in the context, from anything that has a name and an address.

## SYNTAX

```
Add-SnmpTarget [-Name] <String> [[-Address] <String>] [-Environment <String>] [-Scope <String>] [-Tags <Object>]
 [-Community <String>] [-Version <SnmpVersion>] [-User <String>] [-Timeout <TimeSpan>] [-Retries <Int32>]
 [-Interval <TimeSpan>] [-Variables <Object[]>] [-Policies <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-SnmpTarget puts a target in an environment (-Environment), or in a scope beneath it (-Scope). It binds by property name, so a CSV row, an API's record or a CMDB export pipes in through its own field names; the aliases of -Name and -Address cover the common ones. A target says the same words a scope does, and inherits the ones it does not.

A target the context already has in that level is an error: Set-SnmpTarget changes it. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-SnmpTarget -Name edge-1 -Address 127.0.0.1:1161 -Environment lab | Out-Null
Get-SnmpValue -Target edge-1 -Object sysName | Format-Table -Property Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
edge-1 sysName.0 core-1
```

A target directly in the environment, read by its name at once.

### EXAMPLE 2
```powershell
@'
hostname,primary_ip4,site
edge-2,127.0.0.1:1161/24,dc-b
edge-3,127.0.0.1:1162/24,dc-b
'@ | ConvertFrom-Csv | Add-SnmpTarget -Environment lab -Scope dc-b -Tags role=edge | Format-Table -Property Name, Scope, Address
```

```Output
Name   Scope Address
----   ----- -------
edge-2 dc-b  127.0.0.1:1161
edge-3 dc-b  127.0.0.1:1162
```

Rows from an inventory export: the hostname and address columns bind by their own names, and the prefix length is dropped.

### EXAMPLE 3
```powershell
Add-SnmpTarget -Name core-1 -Environment lab -Scope dc-a -ErrorAction SilentlyContinue -ErrorVariable refused
$refused[0].Exception.Message
```

```Output
the context already has a target 'core-1'; Set-SnmpTarget changes it, Remove-SnmpTarget takes it out
```

The lab has core-1 already; Set-SnmpTarget changes it.

## PARAMETERS

### -Name
The target's name: its key, and its address when it states none. Bound by property name from anything with a name: `Hostname`, `DisplayName`, `ComputerName` and `Device` are its aliases.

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
Where the device is: `host`, `host:port`, `[::1]:161`. A prefix length an API adds (`10.0.0.1/24`) is dropped. The name, when not given.

```yaml
Type: String
Parameter Sets: (All)
Aliases: IPAddress, Ip, Host, PrimaryIp, primary_ip4, ManagementAddress

Required: False
Position: 1
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Environment
The environment the target is in. Required.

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

### -Scope
The scope's path under the environment, when the target is not directly in it.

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
Labels a policy or a watch selects on: `@{ role = 'core' }`, or `role=core`, `poe`.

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

### -Community
The community string, for v1 and v2c, as a SecureString or text. Never bound from a piped item, which withholds it.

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
Which protocol version: V1, V2c or V3.

```yaml
Type: SnmpVersion
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -User
The SNMPv3 user, by the name Add-SnmpUser gave it.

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

### -Timeout
How long to wait for an answer: `2s`, `500ms`, a bare number of seconds.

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
How many times to ask again.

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
How often to poll, for a variable that names no cadence of its own.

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
What to pull here and beneath: an object name or OID (`sysUpTime`, `ifTable`), one variable each, or a hashtable of a variable's keys (`@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '30s' }`).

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
The policies assigned here, by name or as the items Add-FathomPolicy handed back: in force for everything beneath. A policy no level assigns is in force nowhere.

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

### -Context
The context to work in: one New-FathomContext made, or any other FathomContext. The session's context when not given. An item a noun cmdlet handed back carries its Context, and binds it by name.

```yaml
Type: FathomContext
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The session's context
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.Management.Automation.PSObject
Anything with a name and an address, by property name.

## OUTPUTS

### Fathom.SnmpTargetOptions
The target as the context holds it, with its Name, Environment, Scope and Context.

## RELATED LINKS

[Get-SnmpTarget](Get-SnmpTarget.md)

[Set-SnmpTarget](Set-SnmpTarget.md)

[Remove-SnmpTarget](Remove-SnmpTarget.md)

[Add-FathomScope](Add-FathomScope.md)

[Get-SnmpValue](Get-SnmpValue.md)
