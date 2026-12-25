---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpLink.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpLink

## SYNOPSIS

The cables between the devices of a scope: every device's neighbours joined to the scope's own devices.

## SYNTAX

```
Get-SnmpLink [[-Scope] <string>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpLink reads every device of a scope — its own chassis id (`lldpLocChassisId`) and its LLDP neighbours — and emits one SnmpLink for each neighbour whose chassis id another device of the same scope claims. A device that hears no one by LLDP is asked for its CDP neighbours, which are matched by the name the other device gives itself: A (the port it was heard on), B (the port at the other end) and Source (`lldp` or `cdp`). A cable heard from both ends is one link. A neighbour that no device of the scope claims is not a link here; Get-SnmpNeighbor still lists it. A device that does not answer, or has neither LLDP nor CDP, contributes no links and the rest still do.

-Scope is a path in the config's tree: an environment (`lab`), a scope beneath it (`lab/dc-a`), or a target (`lab/dc-a/core-1`), which on its own has no other device to be cabled to. The whole config when not given.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-SnmpLink
```

```Output
A              B               Source
-              -               ------
core-1:Gi1/0/1 core-2:Gi1/0/24 lldp
```

The lab's one cable, heard from both switches and listed once.

### EXAMPLE 2
```powershell
Get-SnmpLink -Scope lab/dc-a | ForEach-Object -MemberName ToString
```

```Output
core-1:Gi1/0/1 <-> core-2:Gi1/0/24
```

The links of one scope, each as one line of text.

### EXAMPLE 3
```powershell
$link = Get-SnmpLink -Scope lab
$link.A, $link.B | Format-Table -Property Target, Port, Id, Description
```

```Output
Target Port Id       Description
------ ---- --       -----------
core-1    1 Gi1/0/1  uplink
core-2    0 Gi1/0/24
```

Each end is an SnmpPort; the far end's local port number is not in what LLDP tells, so it is 0.

### EXAMPLE 4
```powershell
@(Get-SnmpLink -Scope lab/dc-a/core-1).Count
```

```Output
0
```

A single target is a scope of one device, so it has no links of its own.

### EXAMPLE 5
```powershell
Get-SnmpLink -Scope dc-a
```

```Output
Get-SnmpLink: 'dc-a' is not an environment in the config; it declares lab
```

A path starts at an environment, and the error names the environments there are.

## PARAMETERS

### -Scope
Where to look for links: a path in the config's tree from an environment down — `lab`, `lab/dc-a`, `lab/dc-a/core-1` (either slash). The whole config when not given, or given as `*` or `/`.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: None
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

### None
This cmdlet takes no pipeline input.

## OUTPUTS

### Fathom.SnmpLink
A, B (each an SnmpPort: Target, Port, Id, Description), Source.

## NOTES

The SDK's side is `scope.LinksAsync()`, an extension on any IFathomScope.

## RELATED LINKS

[Get-SnmpNeighbor](Get-SnmpNeighbor.md)

[Find-SnmpDevice](Find-SnmpDevice.md)

[about_Fathom](about_Fathom.md)
