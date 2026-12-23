---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpMibNode.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpMibNode

## SYNOPSIS

What the MIB says about one object, or every node beneath a branch.

## SYNTAX

### ByName (Default)
```
Get-SnmpMibNode [-Name] <String> [-Context <FathomContext>] [<CommonParameters>]
```

### Subtree
```
Get-SnmpMibNode -Subtree <String> [-Context <FathomContext>] [<CommonParameters>]
```

### Module
```
Get-SnmpMibNode -Module <String> [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpMibNode looks an object up in the context's MIB — by descriptor (`ifInOctets`) or by dotted OID — and emits the MibNode that defines it: Name, Oid, Module (the module or modules that define it, comma-separated), Kind (Node, Scalar, Table, Row, Column, Notification, ModuleIdentity, ObjectIdentity, ObjectGroup, NotificationGroup, ModuleCompliance or AgentCapabilities), Syntax (the base SMI type), SyntaxName (the textual convention, when the corpus records one), Access, DisplayHint, Units, Description, Enumeration (the named numbers of an enumerated INTEGER), Index (a row's INDEX clause) and Augments. With -Subtree it emits every node beneath a branch, the branch first, in tree order; with -Module every node a module defines, in OID order. No device is involved. The default view is Name, Oid, Kind, Syntax (the textual convention when known, else the base type) and Access; Format-List shows the whole definition, its Units, DisplayHint, Enumeration and Description included. Description is the DESCRIPTION clause of a module Import-SnmpMib read, as one paragraph; the compiled-in standard set carries none until its modules are imported.

A name or a module no loaded MIB defines is an error record naming it, not an empty result. Import-SnmpMib adds modules; the standard set is compiled in. The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
Get-SnmpMibNode -Name ifInOctets
```

```Output
Name                       Oid                        Kind       Syntax           Access
----                       ---                        ----       ------           ------
ifInOctets                 1.3.6.1.2.1.2.2.1.10       Column     Counter32        ReadOnly
```

One column in the default view: its OID, its kind, its type and its access.

### EXAMPLE 2

```powershell
$status = Get-SnmpMibNode -Name ifOperStatus
$status | Format-List -Property Name, Module, Kind, Syntax, Access
$status.Enumeration | Format-Table -Property Name, Value
```

```Output
Name   : ifOperStatus
Module : IF-MIB,RFC1213-MIB
Kind   : Column
Syntax : Integer
Access : ReadOnly


Name           Value
----           -----
up                 1
down               2
testing            3
unknown            4
dormant            5
notPresent         6
lowerLayerDown     7
```

The same lookup as a list, then the named numbers of the enumerated INTEGER that a table row shows as labels.

### EXAMPLE 3

```powershell
Get-SnmpMibNode -Subtree system
```

```Output
Name                       Oid                        Kind       Syntax           Access
----                       ---                        ----       ------           ------
system                     1.3.6.1.2.1.1              Node                        NotAccessible
sysDescr                   1.3.6.1.2.1.1.1            Scalar     DisplayString    ReadOnly
sysObjectID                1.3.6.1.2.1.1.2            Scalar     ObjectIdentifier ReadOnly
sysUpTime                  1.3.6.1.2.1.1.3            Scalar     TimeTicks        ReadOnly
sysUpTimeInstance          1.3.6.1.2.1.1.3.0          Node                        NotAccessible
sysContact                 1.3.6.1.2.1.1.4            Scalar     DisplayString    ReadWrite
sysName                    1.3.6.1.2.1.1.5            Scalar     DisplayString    ReadWrite
sysLocation                1.3.6.1.2.1.1.6            Scalar     DisplayString    ReadWrite
sysServices                1.3.6.1.2.1.1.7            Scalar     Integer          ReadOnly
sysORLastChange            1.3.6.1.2.1.1.8            Scalar     TimeStamp        ReadOnly
sysORTable                 1.3.6.1.2.1.1.9            Table                       NotAccessible
sysOREntry                 1.3.6.1.2.1.1.9.1          Row                         NotAccessible
sysORIndex                 1.3.6.1.2.1.1.9.1.1        Column     Integer          NotAccessible
sysORID                    1.3.6.1.2.1.1.9.1.2        Column     ObjectIdentifier ReadOnly
sysORDescr                 1.3.6.1.2.1.1.9.1.3        Column     DisplayString    ReadOnly
sysORUpTime                1.3.6.1.2.1.1.9.1.4        Column     TimeStamp        ReadOnly
```

The system group, the branch itself first: which objects are writable, which are structural, and the textual convention each scalar is declared with.

### EXAMPLE 4

```powershell
(Get-SnmpMibNode -Name lldpRemEntry).Index
```

```Output
Name                Implied
----                -------
lldpRemTimeMark       False
lldpRemLocalPortNum   False
lldpRemIndex          False
```

A row's INDEX clause, in order: lldpRemTable's rows are indexed by a time mark, the local port number and a remote index, which is the `0.1.1` suffix the lab's LLDP rows carry.

### EXAMPLE 5

```powershell
Get-SnmpMibNode -Module SNMPv2-MIB | Where-Object -Property Access -EQ -Value ReadWrite
```

```Output
Name                       Oid                        Kind       Syntax           Access
----                       ---                        ----       ------           ------
sysContact                 1.3.6.1.2.1.1.4            Scalar     DisplayString    ReadWrite
sysName                    1.3.6.1.2.1.1.5            Scalar     DisplayString    ReadWrite
sysLocation                1.3.6.1.2.1.1.6            Scalar     DisplayString    ReadWrite
snmpEnableAuthenTraps      1.3.6.1.2.1.11.30          Scalar     Integer          ReadWrite
snmpSetSerialNo            1.3.6.1.6.3.1.1.6.1        Scalar     TestAndIncr      ReadWrite
```

Every object SNMPv2-MIB defines that an agent may let you write, wherever in the tree the module put it.

### EXAMPLE 6

```powershell
'1.3.6.1.2.1.1.5', 'lldpRemSysName' | Get-SnmpMibNode
```

```Output
Name                       Oid                        Kind       Syntax           Access
----                       ---                        ----       ------           ------
sysName                    1.3.6.1.2.1.1.5            Scalar     DisplayString    ReadWrite
lldpRemSysName             1.0.8802.1.1.2.1.4.1.1.9   Column     SnmpAdminString  ReadOnly
```

A dotted OID and a name piped in together; each resolves to the node that defines it.

### EXAMPLE 7

```powershell
Get-SnmpMibNode -Name thereIsNoSuchObject
Get-SnmpMibNode -Module NO-SUCH-MIB
```

```Output
Get-SnmpMibNode: no loaded MIB defines 'thereIsNoSuchObject'; load the module that does, or write the OID
Get-SnmpMibNode: no loaded module is called 'NO-SUCH-MIB'; the corpus holds 105 module(s)
```

An unknown name, and an unknown module, are each an error record naming what was not found.

## PARAMETERS

### -Name
The descriptor or dotted OID to look up. Tab-completes from the context's MIB; strings pipe in, and so does any object with a Name or Oid property.

```yaml
Type: String
Parameter Sets: ByName
Aliases: Oid

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### -Subtree
A branch to list instead of one object: a descriptor or dotted OID, and every node beneath it, the branch first, in tree order. Tab-completes from the context's MIB. A name the MIB does not resolve is not an error here: the branch falls back to the root, and every node of the MIB is emitted.

```yaml
Type: String
Parameter Sets: Subtree
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Module

The module to list: `IF-MIB`, `SNMPv2-MIB`. Every node it defines, in OID order; a name no loaded module has is an error record that says how many modules the corpus holds.

This is the axis the OID tree cannot answer. A module's objects are scattered across the tree rather than
gathered under one arc, and the tree's upper levels — `iso`, `org`, `dod`, `internet` — carry no information
at all, which is why the MIB is browsed by name and by module rather than navigated.

Tab-completes over the loaded modules; the tooltip says how many objects each defines.

```yaml
Type: String
Parameter Sets: Module
Aliases:

Required: True
Position: Named
Default value: None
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
A descriptor or a dotted OID.

### Fathom.SnmpVariableSample
A sample a read returned: the object it is of.

### Fathom.MibNode
A node.

## OUTPUTS

### Fathom.MibNode
One node; every node beneath the branch with -Subtree; every node the module defines with -Module.

## RELATED LINKS

[Resolve-SnmpName](Resolve-SnmpName.md)

[Import-SnmpMib](Import-SnmpMib.md)

[about_Fathom](about_Fathom.md)
