---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Find-SnmpDevice.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Find-SnmpDevice

## SYNOPSIS

Find devices: scan a network, asking every address its name, or follow the cables from the devices the config has.

## SYNTAX

### Hops (Default)
```
Find-SnmpDevice [[-Hops] <int>] [-Config <FathomHost>] [<CommonParameters>]
```

### Network
```
Find-SnmpDevice -Network <String[]> [-Community <String>] [-User <String>] [-Timeout <TimeSpan>] [-Retries <Int32>]
 [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

With -Network, Find-SnmpDevice asks every address of a network (`10.0.0.0/24`) for its name and emits the ones that answer, each by the name a config would give it: the host part of its sysName, or its address when it has none or another device has that name. It waits 1 second for an address and asks once more, 128 at a time, so a /24 with nobody in it takes about 4 seconds. An address nobody answers at is left out without an error: most of a network is empty, and a device that keeps another community is as silent. What it emits binds to Add-SnmpTarget, which puts the devices in the config; Save-FathomConfig writes them to its file.

-Network is a network scan: every address is sent a request with the community in it, the empty ones too. Scan only networks you are responsible for. about_Fathom lists everything that scans.

Without -Network, it explores the config's tree. Each pass identifies every device (as Get-SnmpIdentity does), then, for every scope whose config says `Discover: lldp://core-1` (or `lldp://*`, every device already in that scope), reads the seed's LLDP neighbours and makes the first management address each one reports a discovered target of that scope, and the tree composes again. With `Discover: arp://core-1` it is the seed's ARP table instead: every machine core-1 has talked to becomes a target, whether or not it speaks SNMP, and -Hops above 1 then asks each of them too. -Hops passes reach that many hops out; the exploration stops early when a pass learns nothing new. It emits the SnmpTarget of every device the tree did not hold before, so a second call that finds nothing new emits nothing.

A discovered target is named by its address and reached on the standard port, 161 (or the Discover's channel port), with the scope's community, version and timeout. A neighbour the tree already holds is recognised and not added again: by the system name LLDP reports, when a target has that name, by the address and port it would be read at, or by the chassis or the addresses the target says are its own. A seed that names no target in its environment explores nothing and says so in a warning naming it. `Networks` keeps an exploration inside the address space it belongs to, and a neighbour source without it is refused when the config binds; a policy's `Deny` over `In(...)` decides what a target may be asked, which is a different question. A config that names no `lldp://` or `arp://` seed is only identified.

The config can follow the cables on its own when the host starts (`Set-SnmpIdentitySchedule -Hops`, `Identify:` in the config); this cmdlet is the same exploration, on demand.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Find-SnmpDevice
(Get-FathomConfig).Environments.Targets['core-1'].Target.Identity.ToString()
```

```Output
linux (netSnmp): IF-MIB, IP-MIB, LLDP-MIB
```

The lab's config names no lldp:// seed, so nothing new is found, but every device has been identified.

### EXAMPLE 2
```powershell
Set-FathomScope -Environment lab -Path dc-a -Discover 'lldp://core-1' -Networks '127.0.0.0/8' | Out-Null
Find-SnmpDevice
(Get-SnmpTarget -Environment lab -Scope dc-a).Name
```

```Output
core-1
core-2
```

With core-1 as a seed, the neighbour it hears is core-2 — LLDP reports that system name — which the config already declares on its own port, so nothing new is found and the scope holds the two devices it did.

### EXAMPLE 3
```powershell
Set-FathomScope -Environment lab -Path dc-a -Discover 'lldp://nosuch' -Networks '127.0.0.0/8' | Out-Null
Find-SnmpDevice
```

```Output
WARNING: 'lldp://nosuch' names no target in lab, so it explores nothing; the environment holds core-1, core-2
```

A seed that names no target explores nothing, and the warning names it and the targets the environment does hold.

### EXAMPLE 4
```powershell
Find-SnmpDevice -Hops 0
```

```Output
Find-SnmpDevice: Cannot validate argument on parameter 'Hops'. The 0 argument is less than the minimum allowed range of 1. Supply an argument that is greater than or equal to 1 and then try the command again.
```

At least one hop is needed, and at most sixteen: the shell refuses anything else before the cmdlet runs.

### EXAMPLE 5
```powershell
Find-SnmpDevice -Network 127.0.0.1:1161, 127.0.0.1:1162 | Format-Table -Property Name, Address
```

```Output
Name   Address
----   -------
core-1 127.0.0.1:1161
core-2 127.0.0.1:1162
```

The two devices of the lab, by the names they give themselves. Both are on one address, so each is asked at its port; on a network of your own it is `-Network 10.0.0.0/24`.

### EXAMPLE 6
```powershell
Find-SnmpDevice -Network 127.0.0.1:1161 | Add-SnmpTarget -Environment branch | Out-Null
(Get-SnmpTarget -Environment branch).Address
```

```Output
127.0.0.1:1161
```

What a sweep finds goes into the config as it is; `Save-FathomConfig` writes it to the file.

## PARAMETERS

### -Hops
How many hops out to follow from each lldp:// or arp:// seed: one pass per hop, each identifying every device and then reading the seeds' neighbours. 1 to 16; 1 when not given.

```yaml
Type: Int32
Parameter Sets: Hops
Aliases:

Required: False
Position: 0
Default value: 1
Accept pipeline input: False
Accept wildcard characters: False
```

### -Network
The networks to scan, asking every address (`10.0.0.0/24`, IPv4 and no wider than a /16), or addresses (`host`, `host:port`).

```yaml
Type: String[]
Parameter Sets: Network
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### -Community
The community to ask with; `public` when not given.

```yaml
Type: String
Parameter Sets: Network
Aliases:

Required: False
Position: Named
Default value: public
Accept pipeline input: False
Accept wildcard characters: False
```

### -User
For SNMPv3: a user the config declares (Add-SnmpUser), to ask as.

```yaml
Type: String
Parameter Sets: Network
Aliases: UserName

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Timeout
How long to wait for each address: seconds (`2`), or with a unit (`500ms`, `2s`).

```yaml
Type: TimeSpan
Parameter Sets: Network
Aliases:

Required: False
Position: Named
Default value: 1s
Accept pipeline input: False
Accept wildcard characters: False
```

### -Retries
How many times an address that did not answer is asked again. `0` asks once.

```yaml
Type: Int32
Parameter Sets: Network
Aliases:

Required: False
Position: Named
Default value: 1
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
Networks and addresses, for -Network.

## OUTPUTS

### Fathom.Snmp.SnmpTarget
Each target the exploration added to the tree.

### Fathom.SnmpFoundDevice
With -Network, each device that answered: Name, Address, SysName, UpTime, RoundTrip.

## NOTES

The SDK's side is `$config.Environments.ExploreAsync(hops)`, which returns how many devices the tree holds afterwards. The sweep is `SnmpSweep.SweepAsync`, and `fathom config add 10.0.0.0/24` sweeps and saves in one command. A device that does not answer while being identified or read for neighbours is logged, not written as an error.

## RELATED LINKS

[Add-SnmpTarget](Add-SnmpTarget.md)

[Get-SnmpIdentity](Get-SnmpIdentity.md)

[about_Fathom](about_Fathom.md)
