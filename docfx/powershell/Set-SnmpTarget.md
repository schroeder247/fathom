---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-SnmpTarget.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-SnmpTarget

## SYNOPSIS

Change a target's words, wherever the tree holds it.

## SYNTAX

```
Set-SnmpTarget [-Name] <String> [[-Address] <String>] [-Environment <String>] [-Scope <String>] [-Tags <Object>]
 [-Community <String>] [-Version <SnmpVersion>] [-User <String>] [-Timeout <TimeSpan>] [-Retries <Int32>]
 [-Interval <TimeSpan>] [-Variables <Object[]>] [-Policies <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Set-SnmpTarget finds a target by name wherever the tree holds it (-Environment, when more than one environment has the name) and says the words given over what it said; a word not given is left as it was, and a list given is the target's whole list.

Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-SnmpTarget -Name core-2 -Timeout 1s -Tags role=core | Format-List -Property Name, Scope, Timeout, Tags
```

```Output
Name    : core-2
Scope   : dc-a
Timeout : 00:00:01
Tags    : {[role, core]}
```

One target's own timeout and tags, over what the levels above say.

### EXAMPLE 2
```powershell
Get-SnmpTarget -Name core-* | Set-SnmpTarget -Retries 3 | Format-Table -Property Name, Retries
```

```Output
Name   Retries
----   -------
core-1       3
core-2       3
```

Every target a pattern matches, piped in by name.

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
The environment the target is in. Needed only when more than one has a target by this name.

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
The scope's path under the environment, when the target is not directly in it. Ignored by Set: the target is found wherever the tree holds it.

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
Labels a policy or a watch selects on: `@{ role = 'core' }`, or `role=core`, `poe`. Given, they are the whole set.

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
The community string, for v1 and v2c, as a SecureString or text. Not given: left as it was. Never bound from a piped item, which withholds it.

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
Which protocol version: V1, V2c or V3. Not given: left as it was.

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
The SNMPv3 user, by the name Add-SnmpUser gave it. Not given: left as it was.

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
How long to wait for an answer: `2s`, `500ms`, a bare number of seconds. Not given: left as it was.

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
How many times to ask again. Not given: left as it was.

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
How often to poll, for a variable that names no cadence of its own. Not given: left as it was.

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
What to pull here and beneath: an object name or OID (`sysUpTime`, `ifTable`), one variable each, or a hashtable of a variable's keys (`@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '30s' }`). Given, it is the whole list.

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
The policies assigned here, by name or as the items Add-FathomPolicy handed back: in force for everything beneath. A policy no level assigns is in force nowhere. Given, it is the whole list.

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
A target Get-SnmpTarget handed back, or anything with a name.

## OUTPUTS

### Fathom.SnmpTargetOptions
The target as the context holds it.

## RELATED LINKS

[Get-SnmpTarget](Get-SnmpTarget.md)

[Add-SnmpTarget](Add-SnmpTarget.md)

[Remove-SnmpTarget](Remove-SnmpTarget.md)
