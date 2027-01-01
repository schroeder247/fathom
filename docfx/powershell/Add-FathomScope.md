---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomScope.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomScope

## SYNOPSIS

Put a scope in the config: a site, a rack, a group of devices that share words.

## SYNTAX

```
Add-FathomScope [-Environment] <String> [-Path] <String> [-Community <String>] [-Version <SnmpVersion>] [-User <String>] [-Timeout <TimeSpan>] [-Retries <Int32>]
 [-Interval <TimeSpan>] [-Variables <Object[]>] [-Policies <String[]>]
 [-Discover <String>] [-Networks <String[]>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomScope puts a scope in an environment, at the path -Path names, making the levels on the way. A scope says the same words an environment does, narrower: each one it says is in force for everything beneath it, and a word it does not say is inherited. -Discover names a service the scope discovers targets from.

A scope the config already has is an error: Set-FathomScope changes it. Each noun cmdlet writes the config in place: the whole pipeline is one change, validated as the config would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$config` stays the same object. A config read from a file holds the change over the file until Save-FathomConfig writes it there. It hands back the item as the config now holds it, credentials withheld, with its Name and its Config, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomScope -Environment lab -Path dc-a/rack-4 -Timeout 1s | Format-List -Property Name, Environment, Path, Timeout
Get-FathomScope -Environment lab | Format-Table -Property Path, Timeout
```

```Output
Name        : rack-4
Environment : lab
Path        : dc-a/rack-4
Timeout     : 00:00:01


Path        Timeout
----        -------
dc-a
dc-a/rack-4 00:00:01
```

A rack beneath the lab's data centre, with a timeout of its own; Get-FathomScope lists every level.

### EXAMPLE 2
```powershell
Add-FathomScope -Environment lab -Path dc-b -Retries 3 | Out-Null
Add-SnmpTarget -Name core-3 -Address 127.0.0.1:1161 -Environment lab -Scope dc-b | Out-Null
(Get-FathomConfig).Environments.Targets['core-3'].Target | Format-List -Property Name, Timeout, Retries
```

```Output
Name    : core-3
Timeout : 00:00:02
Retries : 3
```

A target in the new scope takes its retries and the environment's timeout.

### EXAMPLE 3
```powershell
Add-FathomScope -Environment lab -Path edge -Discover 10.40.0.0/30 | Out-Null
Get-FathomConfig -Effective | Where-Object -Property Source -EQ 'set in place' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
```

```Output
Environments:lab:Scopes:dc-a:Scopes:rack-4:Timeout = 00:00:01
Environments:lab:Scopes:dc-b:Retries = 3
Environments:lab:Scopes:dc-b:Targets:core-3:Address = 127.0.0.1:1161
Environments:lab:Scopes:edge:Discover:Service = 10.40.0.0/30
```

A scope that discovers its targets from a network.

## PARAMETERS

### -Environment
The environment the scope is in.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Path
The scope's path under the environment: `dc-a`, `dc-a/rack-4`. A scope a file keys by path (`london/bldg-a`) is found under that key; a level not there yet is made.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 1
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Community
The community string, for v1 and v2c, as a SecureString or text. Never bound from a piped item, which withholds it.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Version
Which protocol version: V1, V2c or V3.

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
The SNMPv3 user, by the name Add-SnmpUser gave it.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Timeout
How long to wait for an answer: `2s`, `500ms`, a bare number of seconds.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Retries
How many times to ask again.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Interval
How often to poll, for a variable that names no cadence of its own.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Variables
What to pull here and beneath: an object name or OID (`sysUpTime`, `ifTable`), one variable each, or a hashtable of a variable's keys (`@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '30s' }`).

```yaml
Type: Object[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Policies
The policies assigned here, by name or as the items Add-FathomPolicy handed back: in force for everything beneath. A policy no level assigns is in force nowhere.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Discover
A service to discover targets from: a network (`10.40.0.0/22`), a neighbour source (`lldp://core-1` for what is cabled to core-1, `arp://core-1` for every machine in its ARP table), a hostname. A network is scanned: every address becomes a target, and each read or poll over the scope asks them all, the empty ones too. The machines an ARP table names are asked the same way, whether or not they speak SNMP.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Networks
The networks a -Discover source may discover into, in CIDR notation. A neighbour source must name at least one.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Config
The config to work in: one New-FathomConfig made, or any other FathomHost. The session's config when not given. An item a noun cmdlet handed back carries its Config, and binds it by name.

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
Environment and Path, by property name.

## OUTPUTS

### Fathom.FathomScopeOptions
The scope as the config holds it, with its Name, Environment, Path and Config.

## RELATED LINKS

[Get-FathomScope](Get-FathomScope.md)

[Set-FathomScope](Set-FathomScope.md)

[Remove-FathomScope](Remove-FathomScope.md)

[Add-FathomEnvironment](Add-FathomEnvironment.md)

[Add-SnmpTarget](Add-SnmpTarget.md)
