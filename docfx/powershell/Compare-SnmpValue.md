---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Compare-SnmpValue.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Compare-SnmpValue

## SYNOPSIS

Show what differs between two reads: one device across time, or two devices built alike.

## SYNTAX

```
Compare-SnmpValue [-ReferenceObject] <PSObject[]> [-DifferenceObject] <PSObject[]> [-ExcludeCounter] [-IncludeEqual] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Compare-SnmpValue takes two reads the way Compare-Object takes two sets of objects, with the same parameter names. It folds each side into one instant through the context's MIB, keyed by OID, and writes one row per object that differs. The SideIndicator says how: `<=` only the reference has the object, `=>` only the difference has it, `<>` both have it with different values.

Keyed by OID, the comparison works across time (a group read before and after a change) and across devices (two switches' `ifTable`, row by row at the same index). A side that holds several devices (`Get-SnmpValue -Target core-1, core-2`) is compared device by device: each target with the same target on the other side, and each row has a Target column saying which. A side is the samples a read wrote (Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable's cells) or a recording Import-SnmpSnapshot read, so a live device compares with the way it was recorded.

The values are the operator's, as a sample's Value shows them: an enumeration's label, a counter's number, a TimeTicks' duration. -ExcludeCounter leaves out Counter32 and Counter64 objects, so the rows are configuration drift rather than traffic.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$before = Invoke-SnmpWalk -Target core-1 -Subtree system
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 9' -Confirm:$false | Out-Null
Compare-SnmpValue $before (Invoke-SnmpWalk -Target core-1 -Subtree system)
```

```Output
Name                         Reference                SideIndicator Difference
----                         ---------                ------------- ----------
sysLocation.0                dc-a, rack 4             <>            dc-a, rack 9
```

One object was written, and one row says what it was and what it is.

### EXAMPLE 2
```powershell
Compare-SnmpValue (Invoke-SnmpWalk -Target core-1 -Subtree ifTable) (Invoke-SnmpWalk -Target core-2 -Subtree ifTable) -ExcludeCounter
```

```Output
Name                         Reference                SideIndicator Difference
----                         ---------                ------------- ----------
ifDescr.1                    Gi1/0/1                  <>            Gi1/0/24
ifDescr.2                    Gi1/0/2                  <>            Gi1/0/23
ifOperStatus.2               down                     <>            up
```

Two switches side by side, without the traffic: the port names differ, as they should, and so does the second port's state.

### EXAMPLE 3
```powershell
Export-SnmpSnapshot -Target core-1 -Subtree system -Path ./core-1.snmprec
Set-SnmpValue -Target core-1 -Object sysContact -Value 'ops@example.net' -Confirm:$false | Out-Null
Invoke-SnmpWalk -Target core-1 -Subtree system | Compare-SnmpValue (Import-SnmpSnapshot ./core-1.snmprec) -IncludeEqual | Select-Object -First 5
```

```Output
Name                         Reference                SideIndicator Difference
----                         ---------                ------------- ----------
sysDescr.0                   Fathom lab switch        ==            Fathom lab switch
sysObjectID.0                linux                    ==            linux
sysUpTimeInstance            3.04:05:06               ==            3.04:05:06
sysContact.0                 noc@example.net          <>            ops@example.net
sysName.0                    core-1                   ==            core-1
```

A recording is a side too: the device is compared with the way it was recorded, the live walk piped in as the difference. -IncludeEqual also writes the objects that still match, marked `==`, in tree order around the one that was written.

## PARAMETERS

### -ReferenceObject
The earlier read, or the device compared against: samples, or a variable set Import-SnmpSnapshot read.

```yaml
Type: PSObject[]
Parameter Sets: (All)
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -DifferenceObject
The later read, or the other device: samples, or a variable set. Samples piped in bind here.

```yaml
Type: PSObject[]
Parameter Sets: (All)
Aliases:

Required: True
Position: 1
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### -ExcludeCounter
Leave out Counter32 and Counter64 objects, so the rows are configuration drift, not traffic.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -IncludeEqual
Also write the objects both sides hold with the same value, marked `==`.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases:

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

### Fathom.SnmpVariableSample
A read's samples, bound to -DifferenceObject.

## OUTPUTS

### System.Management.Automation.PSObject
One row per object that differs: Name, Reference, Difference, SideIndicator and Oid.

## NOTES

The SDK's own comparison is SnmpVariableSet.Diff, which this folds each side into; the CLI has no counterpart yet.

## RELATED LINKS

[Invoke-SnmpWalk](Invoke-SnmpWalk.md)

[Import-SnmpSnapshot](Import-SnmpSnapshot.md)

[Export-SnmpSnapshot](Export-SnmpSnapshot.md)
