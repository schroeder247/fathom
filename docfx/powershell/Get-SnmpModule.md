---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpModule.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpModule

## SYNOPSIS

Read a whole MIB module from a device into its compiled object, its tables keyed by their typed INDEX.

## SYNTAX

```
Get-SnmpModule [-Target] <Object> [-Module] <String> [-ThrottleLimit <Int32>] [-Community <String>]
 [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpModule reads every object a MIB module defines from a device — one GET for the module's scalars and one walk per table — into the module's compiled `Snapshot`, the object the SDK's `GetAsync<TSnapshot>` returns in C#: every scalar a typed property, every table a dictionary of its compiled rows keyed by their typed INDEX, in index order. From there it is plain objects: `$m.IfTable[3].IfDescr` is a property read, never a request.

A module is compiled when the SDK ships it typed (SNMPv2-MIB, IF-MIB, IP-MIB, LLDP-MIB, BRIDGE-MIB, ENTITY-MIB, HOST-RESOURCES-MIB) or Import-SnmpMib compiled it. A module has no generic shape — Invoke-SnmpWalk is the explorer for a subtree — so a module the MIB knows only by name is refused with the error `MibModuleNotCompiled`, saying to import its file, and a name no loaded module has is refused with `UnknownMibModule`.

The snapshot carries the Target it came from; several targets piped in are read side by side, at most -ThrottleLimit at once. Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
$module = Get-SnmpModule -Target core-1 -Module IF-MIB
$module.IfTable[1].IfDescr
$module.IfTable.Count
```

```Output
Gi1/0/1
2
```

IF-MIB read whole from core-1: its interface table keyed by ifIndex.

### EXAMPLE 2

```powershell
(Get-SnmpModule -Target core-1 -Module SNMPv2-MIB) | Format-List -Property Target, SysName, SysDescr, SysUpTime
```

```Output
Target    : core-1
SysName   : core-1
SysDescr  : Fathom lab switch
SysUpTime : 3.04:05:06
```

SNMPv2-MIB's scalars as typed properties of one object: sysUpTime is a TimeSpan.

### EXAMPLE 3

```powershell
Get-SnmpModule -Target core-1 -Module TCP-MIB
```

```Output
Get-SnmpModule: 'TCP-MIB' is in the MIB by name, but not compiled to types; import its .mib file with Import-SnmpMib to compile it (compiled: BRIDGE-MIB, ENTITY-MIB, HOST-RESOURCES-MIB, IF-MIB, IP-MIB, LLDP-MIB, SNMPv2-MIB)
```

TCP-MIB is in the shipped MIB by name but not compiled to types, so it is refused rather than answered with an empty object.

## PARAMETERS

### -Retries
How many times a request is sent again after the first goes unanswered; 2 when not given, so a target that stays silent costs three timeouts. `-Retries 0` asks once. Beside a name in the config it overrides the config's retries for this call. A `Retries` column in piped rows binds to it.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 2
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Target
The device: a target's name in the config (`core-1`), or its path when more than one has the name (`lab/core-1`), several by a scope's path or a wildcard (`lab/dc-a`, `core-*`, `*` for all), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a target node of the config's tree (`(Get-FathomConfig).Environments` pipes in every one), a neighbour from Get-SnmpNeighbor (the target it names when the config has it, else its management address), or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete, with the address and version as the tooltip.

```yaml
Type: Object
Parameter Sets: (All)
Aliases: ComputerName, Address, Name

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: True
```

### -Module
The module, by the name it declares: `IF-MIB`, `SNMPv2-MIB`, or a vendor module Import-SnmpMib compiled. Tab-completes from the config's MIB.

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
The community string, for an address given inline (`public` when not given); beside a name in the config it overrides the config's community for this call.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: public
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Timeout
How long one exchange may take: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the config it overrides the config's timeout for this call. `-TimeoutSeconds` is its alias, so older scripts still bind.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases: TimeoutSeconds

Required: False
Position: Named
Default value: 00:00:05
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Version
The protocol version for this call: `V1`, `V2c` or `V3`. v2c when not given for an address; beside a name it overrides the config. A `Version` column in piped rows binds to it.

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
For SNMPv3: the name of a user the config declares (`Add-SnmpUser`). Naming one implies `-Version V3`; passphrases never travel as parameters. An unknown name is an error that lists the users the config knows.

```yaml
Type: String
Parameter Sets: (All)
Aliases: UserName

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -ThrottleLimit
How many targets to read at once when several are piped in: 1 to 1024, 32 when not given. One target is streamed straight to the pipeline; two or more are read side by side, and each answer says which target it came from.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 32
Accept pipeline input: False
Accept wildcard characters: False
```

### -Config
The config to work in: one New-FathomConfig made, or any other FathomHost. The session's config when not given. An item that carries a Config property binds it by name.

```yaml
Type: FathomHost
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The session's config
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
A target's name or address.

### Fathom.Snmp.SnmpTarget
A target.

### Fathom.IFathomTargetNode
A target node of the config's tree.

### Fathom.SnmpNeighbor
A neighbour heard over LLDP, from Get-SnmpNeighbor.

### System.Management.Automation.PSObject
A row from Import-Csv, ConvertFrom-Json or `[pscustomobject]`; its Community, Timeout, Version and User columns bind to those parameters.

## OUTPUTS

### Fathom.Mibs.IfMib+Snapshot (and every compiled module's Snapshot)
One compiled snapshot per target, with a Target property.

## RELATED LINKS

[Get-SnmpTable](Get-SnmpTable.md)

[Import-SnmpMib](Import-SnmpMib.md)

[about_Fathom](about_Fathom.md)
