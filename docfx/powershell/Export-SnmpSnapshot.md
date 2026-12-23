---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Export-SnmpSnapshot.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Export-SnmpSnapshot

## SYNOPSIS

Record what a device answers as a `.snmprec` file, which `fathom serve`, snmpsim and LibreNMS play back.

## SYNTAX

```
Export-SnmpSnapshot [-Target] <Object> [-Path] <String> [-Subtree <String>] [-Community <String>]
 [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-WhatIf] [-Confirm] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Export-SnmpSnapshot walks -Subtree on the device (everything beneath `internet`, `1.3.6.1`, when not given) and writes
what it answered to -Path in snmpsim's `.snmprec` format: one variable a line, `OID|TAG|VALUE`, the tag the value's
BER type number, an `x` after it when the value is hex. A recording is a fixture: Import-SnmpSnapshot reads it back as
the variables it holds, and `fathom serve` answers as the device did, as do snmpsim and LibreNMS's test suite, which
keep their devices in the same format. The walk shows its progress; -WhatIf says what would be recorded and walks
nothing. Like Export-Csv, it writes the file and nothing to the pipeline; -Verbose says how many objects it recorded. A folder that
does not exist is an error (`PathNotFound`) before the device is asked anything.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-SnmpSnapshot -Target core-1 -Path ./core-1.snmprec -Subtree ifDescr
Get-Content ./core-1.snmprec
```

```Output
1.3.6.1.2.1.2.2.1.2.1|4|Gi1/0/1
1.3.6.1.2.1.2.2.1.2.2|4|Gi1/0/2
```

The interfaces' names, as core-1 answered them; a value that is not text would be written as hex, with a tag such as `4x`.

### EXAMPLE 2
```powershell
Export-SnmpSnapshot -Target core-2 -Path ./core-2.snmprec -WhatIf
```

```Output
What if: Performing the operation "Record what core-2 answers beneath 1.3.6.1" on target "./core-2.snmprec".
```

What would be recorded, and where; nothing is walked or written.

## PARAMETERS

### -Retries
How many times a request is sent again after the first goes unanswered; 2 when not given, so a target that stays silent costs three timeouts. `-Retries 0` asks once. Beside a name in the context it overrides the configuration's retries for this call. A `Retries` column in piped rows binds to it.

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
The device: a target's name in the context, or its path when more than one has the name (`lab/core-1`), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a node of the context's tree, an SnmpNeighbor, or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete.

```yaml
Type: Object
Parameter Sets: (All)
Aliases: ComputerName, Address, Name

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### -Path
The `.snmprec` file to write; a relative path is taken from the current location, and a file already there is replaced.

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

### -Subtree
The subtree to record: a MIB name or a dotted OID; names tab-complete. Everything beneath `internet` (`1.3.6.1`) when not given.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 1.3.6.1
Accept pipeline input: False
Accept wildcard characters: False
```

### -Community
The community string, for an address given inline (`public` when not given); beside a name in the context it overrides the configuration's community for this recording.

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
How long one exchange of the walk may take: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the context it overrides the configuration's timeout for this call.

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
The protocol version for the walk: `V1`, `V2c` or `V3`. v2c when not given for an address; beside a name it overrides the configuration. A `Version` column in piped rows binds to it.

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
For SNMPv3: the name of a user the context declares (`Add-SnmpUser`). Naming one implies `-Version V3`; passphrases never travel as parameters. An unknown name is an error that lists the users the context knows.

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

### -WhatIf
Say what would be recorded, and where, instead of walking.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: wi

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Confirm
Ask before recording.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: cf

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Context
The context to work in: one New-FathomContext made, or any other FathomContext. The session's context when not given. An item that carries a Context property binds it by name.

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

### System.String
A target's name or address.

### Fathom.Snmp.SnmpTarget
A target.

### Fathom.IFathomTargetNode
A node of the context's tree.

## OUTPUTS

### None
The recording is written to -Path.

## NOTES

The SDK's side is `channel.GetSubtreeAsync(subtree, mib)` and then `set.SaveSnmprec(path)` (`SnmpRecording`); the CLI's is `fathom snapshot <target> --out <file>`.

## RELATED LINKS

[Import-SnmpSnapshot](Import-SnmpSnapshot.md)

[Invoke-SnmpWalk](Invoke-SnmpWalk.md)

[about_Fathom](about_Fathom.md)
