---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-SnmpValue.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-SnmpValue

## SYNOPSIS

Write one object by its MIB syntax or a batch of typed bindings with -WhatIf and -Confirm.

## SYNTAX

### Device (Default)

```
Set-SnmpValue [-Target] <Object> [-Object] <String> [-Value] <String> [-Type <SmiType>] [-Community <String>]
 [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-WhatIf] [-Confirm] [-Config <FathomHost>] [<CommonParameters>]
```

### Batch

```
Set-SnmpValue [-Target] <Object> -Bindings <IDictionary> [-Community <String>] [-Timeout <TimeSpan>]
 [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-WhatIf] [-Confirm] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Use -Bindings for one atomic SET per target, for example a serial and a change or a row and its required columns. Each pipeline record is independent. The response echoes the submitted bindings. A TestAndIncr response can contain 5 while the device has advanced to 6. Use Get-SnmpValue for a later observation.

Set-SnmpValue sends one SetRequest for the object -Object names, carrying -Value converted to the base type of the object's MIB syntax — an INTEGER for `ifAdminStatus.1`, an OCTET STRING for `sysLocation`, a Counter32, Gauge32, TimeTicks, IpAddress or OBJECT IDENTIFIER from its text — and emits the sample the agent answered with. An enumerated INTEGER takes its label (`down`) or its number (`2`), an OBJECT IDENTIFIER a name the MIB resolves (`hrStorageRam`) or its dotted form, and an empty string clears a DisplayString: text the object cannot take is refused before anything is sent — for an enumeration, naming the labels it can — and that ends the command. An OCTET STRING whose convention renders it takes the text in that form: a MAC as `00:1A:2B:3C:4D:5E`, a DateAndTime as `2026-9-14,13:30:0.0,+2:0`. An object no loaded MIB defines has no syntax to type the value by, so -Type says what it is (`-Type Integer`), as snmpset's type letter does; without it, such a write is refused before anything is sent.

A write changes a production device, so it asks first, even when `$ConfirmPreference` has not been lowered: the cmdlet's impact is High. -WhatIf describes the write instead of doing it; -Confirm:$false does it without asking. Targets piped in are written one after another, each asked about in turn.

An agent that refuses a write answers an error-status, which arrives as the SDK's SnmpErrorException naming it (notWritable, wrongType, …) — a non-terminating error, like a target that does not answer. The examples below change the lab's core-1 and core-2 for the rest of this page, in the order they appear. Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 6' -WhatIf
Get-SnmpValue -Target core-1 -Object sysLocation
```

```Output
What if: Performing the operation "Set SNMP value" on target "core-1 sysLocation.0".

Target             Object                       Value
------             ------                       -----
core-1             sysLocation.0                dc-a, rack 4
```

The rehearsal: -WhatIf describes the write on the host instead of sending it, so the read that follows still finds rack 4.

### EXAMPLE 2

```powershell
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 6' -Confirm:$false
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysLocation.0                dc-a, rack 6
```

The write itself: the sample is the agent's SET response on core-1.

### EXAMPLE 3

```powershell
$written = Set-SnmpValue -Target core-1 -Object ifAdminStatus.2 -Value 2 -Confirm:$false
$written.Raw.Type
$written.Value
[long]$written.Raw
Get-SnmpTable -Target core-1 -Table ifTable | Format-Table -Property IfIndex, ifDescr, ifAdminStatus, ifOperStatus
```

```Output
Integer
down
2

IfIndex IfDescr IfAdminStatus IfOperStatus
------- ------- ------------- ------------
      1 Gi1/0/1            Up           Up
      2 Gi1/0/2          Down         Down
```

The text `2` travelled as an INTEGER because the MIB says ifAdminStatus is one, and the table now shows core-1's second port administratively down.

### EXAMPLE 4

```powershell
(Get-FathomConfig).Environments | Set-SnmpValue -Object sysContact -Value 'netops@example.net' -Confirm:$false | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysContact.0                 netops@example.net
core-2             sysContact.0                 netops@example.net
```

Every target of the config's tree piped in, each written in turn, the answers sorted by the Target each sample carries.

### EXAMPLE 5

```powershell
Set-SnmpValue -Target core-1 -Object sysDescr -Value 'renamed' -Confirm:$false -ErrorVariable refused -ErrorAction SilentlyContinue
$refused.Exception.GetType().Name
$refused.CategoryInfo.Category
$refused.Exception.Message
```

```Output
SnmpErrorException
InvalidOperation
agent returned error-status 17 (notWritable) at index 1 (1.3.6.1.2.1.1.1.0)
```

sysDescr is read-only, so the agent answers notWritable: a non-terminating SnmpErrorException in the InvalidOperation category, which the error variable keeps.

### EXAMPLE 6

```powershell
try { Set-SnmpValue -Target core-1 -Object ifAdminStatus.1 -Value sideways -Confirm:$false }
catch { $_.Exception.Message }
```

```Output
'sideways' is not a value of ifAdminStatus: give one of up(1), down(2), testing(3)
```

An enumerated INTEGER takes its label (`down`) or its number (`2`); a word its enumeration does not name is refused before anything is sent, and the message lists the labels it does.

### EXAMPLE 7

```powershell
Set-SnmpValue -Target 127.0.0.1:1 -Object sysName -Value 'core-9' -Timeout 1 -Confirm:$false -ErrorVariable failed -ErrorAction SilentlyContinue
'{0}: {1}' -f $failed.TargetObject, $failed.Exception.Message
```

```Output
127.0.0.1:1: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

Nothing listens on port 1: one non-terminating error whose TargetObject is the address and whose message names the timeout.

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
The device: a target's name in the config (`core-1`), or its path when more than one has the name (`lab/core-1`), several by a scope's path or a wildcard (`lab/dc-a`, `core-*`, `*` for all), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a target node of the config's tree (`(Get-FathomConfig).Environments` pipes in every one), or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete, with the address and version as the tooltip.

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

### -Bindings
A dictionary of object names and values sent in a single SET. Each object needs a definition in the loaded MIB. Use an ordered dictionary to choose binding order, for example `-Bindings ([ordered]@{sysName = 'edge-2'; sysLocation = 'rack 4'})`.

```yaml
Type: IDictionary
Parameter Sets: Batch
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Object
What to write: a scalar's name, which writes its one instance (`sysLocation` writes `sysLocation.0`, and a confirmation names that); a column's instance (`ifAdminStatus.1`); or a dotted OID. Tab-completes from the config's MIB.

```yaml
Type: String
Parameter Sets: Device
Aliases: Oid

Required: True
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Value
The value to write, as text, read the way the object's MIB reads it: an enumerated INTEGER's label (`down`) or number (`2`), an OBJECT IDENTIFIER's name or dotted form, otherwise converted to the base type of the object's MIB syntax. The empty string is a value: it clears a DisplayString.

```yaml
Type: String
Parameter Sets: Device
Aliases:

Required: True
Position: 2
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Type
What the value is, for an object no loaded MIB defines: `Integer`, `Gauge32` (Unsigned32 shares its tag), `Counter32`, `Counter64`, `TimeTicks`, `OctetString`, `IpAddress` or `ObjectIdentifier`, as snmpset's type letter says it. Not needed where the MIB defines the object, whose syntax types the value, and refused there if it differs. Without it, an object no MIB defines is refused before anything is sent.

```yaml
Type: SmiType
Parameter Sets: Device
Aliases:
Accepted values: Integer, Gauge32, Counter32, Counter64, TimeTicks, OctetString, IpAddress, ObjectIdentifier

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Community
The community string, for an address given inline (`public` when not given); beside a name in the config it overrides the config's community for this call. A write usually needs a community the agent permits to write.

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

### -WhatIf
Describe the write (`What if: Performing the operation "Set SNMP value" on target "core-1 sysLocation.0".`) instead of doing it.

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
Ask before writing. The cmdlet's impact is High, so it asks even without -Confirm unless `$ConfirmPreference` is None; `-Confirm:$false` writes without asking, which is what a script (and every example above) says.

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

### System.Management.Automation.PSObject
A row from Import-Csv, ConvertFrom-Json or `[pscustomobject]`; its Community, Timeout, Version and User columns bind to those parameters.

## OUTPUTS

### Fathom.SnmpVariableSample
The binding in the SET response.

## RELATED LINKS

[Get-SnmpValue](Get-SnmpValue.md)

[about_Fathom](about_Fathom.md)
