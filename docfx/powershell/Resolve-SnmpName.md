---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Resolve-SnmpName.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Resolve-SnmpName

## SYNOPSIS

A name to its OID, or an OID to the name it means.

## SYNTAX

```
Resolve-SnmpName [-Name] <String> [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Resolve-SnmpName translates through the context's MIB, both ways and with no device. A descriptor (`sysName`), an instance name (`sysName.0`, `ifDescr.1`) or a module-qualified name (`IF-MIB::ifDescr.2`) gives its dotted OID; a dotted OID gives the name the MIB knows it by, with its instance (`sysName.0`). An OID beneath no node the MIB defines is named by its nearest defined ancestor with the rest of the arcs after it (`enterprises.99999.7.1`), so the answer always says how much of it the MIB knows.

Names pipe in. A name no loaded MIB defines is an error record naming it, so a list of names resolves the ones it can and reports the rest. Import-SnmpMib adds modules, and with them names. The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
Resolve-SnmpName -Name sysName
```

```Output
1.3.6.1.2.1.1.5
```

A descriptor gives the OID of the object it names.

### EXAMPLE 2

```powershell
Resolve-SnmpName -Name 1.3.6.1.2.1.1.5.0
Resolve-SnmpName -Name 1.0.8802.1.1.2.1.4.1.1.9.0.1.1
```

```Output
sysName.0
lldpRemSysName.0.1.1
```

Dotted OIDs give the names the MIB knows them by, with the instance after the name: core-1's LLDP neighbour row is `0.1.1`.

### EXAMPLE 3

```powershell
'sysName.0', 'IF-MIB::ifDescr.2', 'noSuchObjectName' | Resolve-SnmpName
```

```Output
1.3.6.1.2.1.1.5.0
1.3.6.1.2.1.2.2.1.2.2

Resolve-SnmpName: no loaded MIB defines 'noSuchObjectName'; load the module that does, or write the OID
```

Instance and module-qualified names pipe in; the unknown one is an error record naming it, and the rest resolve.

### EXAMPLE 4

```powershell
Resolve-SnmpName -Name 1.3.6.1.6.3.1.1.5.3
Resolve-SnmpName -Name 1.3.6.1.4.1.99999.7.1
```

```Output
linkDown
enterprises.99999.7.1
```

A notification's identity is named like any other node, and an OID beneath nothing the MIB defines keeps its nearest named ancestor.

### EXAMPLE 5

```powershell
Invoke-SnmpWalk -Target core-1 -Subtree ifOperStatus | ForEach-Object { '{0} = {1}' -f $_.Object.Oid.Text, (Resolve-SnmpName -Name $_.Object.Oid.Text) }
```

```Output
1.3.6.1.2.1.2.2.1.8.1 = ifOperStatus.1
1.3.6.1.2.1.2.2.1.8.2 = ifOperStatus.2
```

The OIDs a walk returns, named back: the same translation each sample's Object already carries.

## PARAMETERS

### -Name
A descriptor, an instance name (`sysName.0`), a module-qualified name (`IF-MIB::ifDescr.2`), or a dotted OID. Tab-completes from the context's MIB; strings pipe in, and so does any object with a Name property.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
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
A name or a dotted OID.

### Fathom.SnmpVariableSample
A sample a read returned: the object it is of.

### Fathom.MibNode
A node.

## OUTPUTS

### System.String
The OID, or the name with its instance.

## RELATED LINKS

[Get-SnmpMibNode](Get-SnmpMibNode.md)

[Import-SnmpMib](Import-SnmpMib.md)

[about_Fathom](about_Fathom.md)
