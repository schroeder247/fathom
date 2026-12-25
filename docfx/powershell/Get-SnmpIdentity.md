---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpIdentity.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpIdentity

## SYNOPSIS

What a device is, or what every device in the config is: vendor, model, version and serial number, and the modules it implements.

## SYNTAX

### All (Default)
```
Get-SnmpIdentity [-Config <FathomHost>] [<CommonParameters>]
```

### One
```
Get-SnmpIdentity [[-Target] <string>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpIdentity asks a device what it is — its chassis in ENTITY-MIB, `sysObjectID`, `sysDescr` and the `sysORTable` — and emits one object per device: Target; Vendor, Model, Version and Serial, as the chassis is labelled; Enterprise (the number in the sysObjectID); Modules (the MIB modules the device lists in its sysORTable), Description (its sysDescr) and ObjectId (the sysObjectID, dotted).

Without -Target it asks every target of the config's tree, side by side, and composes the tree again with the answers: each target's Identity, Vendor and Model are filled in, so a policy that selects on `Implements("LLDP-MIB")` or `Vendor == "cisco"` selects on what the device said. A device that does not answer is listed with empty fields and composed as declared. With -Target it asks that one device and leaves the tree as it is.

A device without ENTITY-MIB has no Serial, its Vendor and Model are what the MIB makes of its sysObjectID, and its Version is the one its sysDescr says, if it says one.

-Target is a target's name in the config, not an address: identity is something the tree remembers about its own targets. A name the config does not know (`TargetNotFound`) and a named device that does not answer each write a non-terminating error, so a piped list of names carries on past them.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-SnmpIdentity
```

```Output
Target      : core-1
Vendor      : netSnmp
Model       : linux
Version     :
Serial      :
Enterprise  : 8072
Modules     : {IF-MIB, IP-MIB, LLDP-MIB}
Description : Fathom lab switch
ObjectId    : 1.3.6.1.4.1.8072.3.2.10

Target      : core-2
Vendor      : netSnmp
Model       : linux
Version     :
Serial      :
Enterprise  : 8072
Modules     : {IF-MIB, IP-MIB, LLDP-MIB}
Description : Fathom lab switch
ObjectId    : 1.3.6.1.4.1.8072.3.2.10
```

Both lab switches, each with the modules its sysORTable lists and the vendor and model its sysObjectID names. The lab has no ENTITY-MIB, so it gives no version or serial number.

### EXAMPLE 2
```powershell
Get-SnmpIdentity -Target core-1 | Select-Object -ExpandProperty Modules
```

```Output
IF-MIB
IP-MIB
LLDP-MIB
```

One device's modules as plain strings, ready for `-contains 'LLDP-MIB'`.

### EXAMPLE 3
```powershell
Set-FathomConfig -Path ./samples/Lab/lab.yaml
Get-SnmpIdentity -Target core-1 | Out-Null
(Get-FathomConfig).Environments.Targets['core-1'].Target | Format-List -Property Name, Vendor, Model, Identity
Get-SnmpIdentity | Out-Null
(Get-FathomConfig).Environments.Targets['core-1'].Target | Format-List -Property Name, Vendor, Model, Identity
```

```Output
Name     : core-1
Vendor   :
Model    :
Identity :


Name     : core-1
Vendor   : netSnmp
Model    : linux
Identity : linux (netSnmp): IF-MIB, IP-MIB, LLDP-MIB
```

In a fresh config, asking one device leaves its target as declared; asking them all writes what each said onto its target.

### EXAMPLE 4
```powershell
'core-2', 'core-1' | Get-SnmpIdentity | Format-Table -Property Target, Vendor, Model, Enterprise
```

```Output
Target Vendor  Model Enterprise
------ ------  ----- ----------
core-2 netSnmp linux       8072
core-1 netSnmp linux       8072
```

Names piped in are asked one at a time, in the order they arrive.

### EXAMPLE 5
```powershell
(Get-FathomConfig).Environments.Targets.Target | Get-SnmpIdentity | Format-Table -Property Target, Description, ObjectId
```

```Output
Target Description       ObjectId
------ -----------       --------
core-1 Fathom lab switch 1.3.6.1.4.1.8072.3.2.10
core-2 Fathom lab switch 1.3.6.1.4.1.8072.3.2.10
```

The config's SnmpTarget objects bind to -Target by their Name property.

### EXAMPLE 6
```powershell
Get-SnmpIdentity -Target 127.0.0.1:1161
```

```Output
Get-SnmpIdentity: '127.0.0.1:1161' is not a target in the config
```

An address is not a name in the config, so it is refused even though a lab switch answers there.

## PARAMETERS

### -Target
The device to ask, by its name in the config (`core-1`); every target of the config when not given. Names tab-complete. A string piped in, or the Target or Name property of a piped object, binds here; an address is not accepted.

```yaml
Type: String
Parameter Sets: One
Aliases: Name

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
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
A target's name in the config.

## OUTPUTS

### System.Management.Automation.PSObject
One per device, with the type name Fathom.SnmpIdentityView: Target, Model, Vendor, Enterprise, Modules, Description, ObjectId.

## NOTES

The SDK's side is `$config.Environments.IdentifyAsync()` (every device, and the tree composes again) and `node.IdentifyAsync(mib)` (one device), which return an SnmpDeviceIdentity. A target node piped in binds its Target property, an SnmpTarget, as text, which does not name it; pipe the targets themselves (`(Get-FathomConfig).Environments.Targets.Target`) or their names.

## RELATED LINKS

[Find-SnmpDevice](Find-SnmpDevice.md)

[Get-SnmpNeighbor](Get-SnmpNeighbor.md)

[Get-FathomConfig](Get-FathomConfig.md)

[about_Fathom](about_Fathom.md)
