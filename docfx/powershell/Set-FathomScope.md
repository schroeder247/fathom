---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomScope.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomScope

## SYNOPSIS

Change a scope's words, leaving the ones not given as they are.

## SYNTAX

```
Set-FathomScope [-Environment] <String> [-Path] <String> [-Community <String>] [-Version <SnmpVersion>] [-User <String>] [-Timeout <TimeSpan>] [-Retries <Int32>]
 [-Interval <TimeSpan>] [-Variables <Object[]>] [-Policies <String[]>]
 [-Discover <String>] [-Networks <String[]>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Set-FathomScope says the words given on a scope the config has, over what it said; a word not given is left as it was, and a list given is the scope's whole list. A scope the config does not have is an error.

Each noun cmdlet writes the config in place: the whole pipeline is one change, validated as the config would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$config` stays the same object. A config read from a file holds the change over the file until Save-FathomConfig writes it there. It hands back the item as the config now holds it, credentials withheld, with its Name and its Config, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomScope -Environment lab -Path dc-a -Timeout 1s | Out-Null
(Get-FathomConfig).Environments.Targets.Target | Format-Table -Property Name, Timeout, Retries
```

```Output
Name   Timeout  Retries
----   -------  -------
core-1 00:00:01       1
core-2 00:00:01       1
```

Both targets in dc-a now wait a second; their retries are still the environment's.

### EXAMPLE 2
```powershell
Get-FathomScope -Environment lab -Path dc-a | Set-FathomScope -Variables sysUpTime | Out-Null
Get-FathomConfig -Effective | Where-Object -Property Source -EQ 'set in place' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
```

```Output
Environments:lab:Scopes:dc-a:Timeout = 00:00:01
Environments:lab:Scopes:dc-a:Variables:0:Name = sysUpTime
Environments:lab:Scopes:dc-a:Variables:0:Objects:0 = sysUpTime
```

A scope Get-FathomScope handed back pipes in by its Environment and Path.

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
The community string, for v1 and v2c, as a SecureString or text. Not given: left as it was. Never bound from a piped item, which withholds it.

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
Which protocol version: V1, V2c or V3. Not given: left as it was.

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
The SNMPv3 user, by the name Add-SnmpUser gave it. Not given: left as it was.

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
How long to wait for an answer: `2s`, `500ms`, a bare number of seconds. Not given: left as it was.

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
How many times to ask again. Not given: left as it was.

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
How often to poll, for a variable that names no cadence of its own. Not given: left as it was.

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
What to pull here and beneath: an object name or OID (`sysUpTime`, `ifTable`), one variable each, or a hashtable of a variable's keys (`@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '30s' }`). Given, it is the whole list.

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
The policies assigned here, by name or as the items Add-FathomPolicy handed back: in force for everything beneath. A policy no level assigns is in force nowhere. Given, it is the whole list.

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
The scope as the config holds it.

## RELATED LINKS

[Get-FathomScope](Get-FathomScope.md)

[Add-FathomScope](Add-FathomScope.md)

[Remove-FathomScope](Remove-FathomScope.md)
