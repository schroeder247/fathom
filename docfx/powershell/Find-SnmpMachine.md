---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Find-SnmpMachine.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Find-SnmpMachine

## SYNOPSIS

Which switch and port a machine is on, by its MAC or IP address.

## SYNTAX

```
Find-SnmpMachine [-Address] <string> [[-Scope] <string>] [-Path] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Find-SnmpMachine looks for a machine among the switches of a scope and emits one SnmpMachine for the port it is on: Target (the switch), Port, Alias (the port's description), Vlan, Mac, Address and Neighbor (who LLDP hears on that port, a phone or a switch the config does not have, when the machine is behind one).

An IP address is looked up in the ARP tables first, so a router or a layer 3 switch the machine talks through has to be in the scope; a MAC address needs only the switches. The MAC is then on a port of every switch its traffic crosses. A port whose LLDP neighbour has it too is on the way and is left out, and where LLDP does not say, the port with the fewest machines behind it is taken for the nearest. -Path shows the ports on the way as well, each with IsHere false.

Each device is asked for the one address by index and not for its whole tables, in BRIDGE-MIB and Q-BRIDGE-MIB. A Cisco IOS switch keeps one table a VLAN, and is asked in each of its VLANs: with `community@vlan`, or in SNMPv3 the context `vlan-<n>`, which the switch has to allow.

A device that does not answer is a warning, because the machine may be behind it. A machine in no table is an error that says how far the search got. A switch forgets a machine that has been silent for a few minutes, so ping it first if it is quiet.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Find-SnmpMachine -Address 10.40.0.9
```

```Output
Target          Port           Vlan  Mac               Address         Here  Neighbor        Alias
------          ----           ----  ---               -------         ----  --------        -----
core-2          Gi1/0/23             00:1A:2B:00:00:09 10.40.0.9       True
```

The machine at 10.40.0.9 is on core-2, port Gi1/0/23. The lab's switches keep no table by VLAN, so Vlan is empty.

### EXAMPLE 2
```powershell
Find-SnmpMachine -Address 001a.2b00.0009 -Path | Format-Table -Property Target, Port, Neighbor, IsHere
```

```Output
Target Port     Neighbor IsHere
------ ----     -------- ------
core-2 Gi1/0/23            True
core-1 Gi1/0/1  core-2    False
```

By MAC address, as Cisco writes it, with the port on the way: core-1 has the machine on its uplink to core-2.

### EXAMPLE 3
```powershell
Find-SnmpMachine -Address 10.40.0.77
```

```Output
Find-SnmpMachine: '10.40.0.77' is in no ARP table here
```

An address no device has heard of is a non-terminating error.

## PARAMETERS

### -Address
The machine: its MAC address, however it is written (`a4:5e:60:01:00:0c`, `a45e.6001.000c`), or its IP address.

```yaml
Type: String
Parameter Sets: (All)
Aliases: Mac, PhysicalAddress, IPAddress

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### -Path
The ports on the way to the machine too; IsHere says which one it is on.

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

### -Scope
The devices to ask: a path in the config's tree, an environment (`lab`) or a scope beneath it (`lab/dc-a`).

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 1
Default value: The whole config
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
A MAC or an IP address, by value or by property name: an entry of Get-SnmpArpEntry pipes in.

## OUTPUTS

### Fathom.SnmpMachine
Target, Index, Port, Alias, Vlan, Mac, Address, Neighbor, IsHere.

## NOTES

The SDK's side is `scope.LocateAsync(machine, channels)`, an extension on any IFathomScope. At the CLI it is `fathom find`.

## RELATED LINKS

[Get-SnmpArpEntry](Get-SnmpArpEntry.md)

[Get-SnmpPort](Get-SnmpPort.md)

[Get-SnmpNeighbor](Get-SnmpNeighbor.md)

[Get-SnmpLink](Get-SnmpLink.md)

[about_Fathom](about_Fathom.md)
