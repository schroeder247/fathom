---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomEnvironment.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomEnvironment

## SYNOPSIS

Change an environment's words, leaving the ones not given as they are.

## SYNTAX

```
Set-FathomEnvironment [-Name] <String> [-Community <String>] [-Version <SnmpVersion>] [-User <String>] [-Timeout <TimeSpan>] [-Retries <Int32>]
 [-Interval <TimeSpan>] [-Variables <Object[]>] [-Policies <String[]>] [-Bind <String>]
 [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Set-FathomEnvironment says the words given on an environment the context has, over what it said; a word not given is left as it was. A list given (-Variables, -Policies) is the environment's whole list. An environment the context does not have is an error: Add-FathomEnvironment puts one in.

Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomEnvironment -Name lab -Timeout 5s | Format-List -Property Name, Timeout, Retries
```

```Output
Name    : lab
Timeout : 00:00:05
Retries : 1
```

The timeout changes; the retries the lab's file says stay.

### EXAMPLE 2
```powershell
Set-FathomEnvironment -Name lab -Variables sysName, sysUpTime -Interval 1s | Out-Null
Get-FathomConfiguration -Effective | Where-Object -Property Source -EQ 'set in place' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
```

```Output
Environments:lab:Interval = 00:00:01
Environments:lab:Timeout = 00:00:05
Environments:lab:Variables:0:Name = sysName
Environments:lab:Variables:0:Objects:0 = sysName
Environments:lab:Variables:1:Name = sysUpTime
Environments:lab:Variables:1:Objects:0 = sysUpTime
```

What every target in the lab pulls, and how often: two variables, written in place over the file.

## PARAMETERS

### -Name
The environment's name: its key under `Environments:`.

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

### -Bind
The address the environment's own sockets bind to, for an address space of its own: its `Exchange` section, with the SDK's defaults for the rest. Not given: left as it was.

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

### -Context
The context to work in: one New-FathomContext made, or any other FathomContext. The session's context when not given. An item a noun cmdlet handed back carries its Context, and binds it by name.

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
A name, by property name.

## OUTPUTS

### Fathom.FathomEnvironmentOptions
The environment as the context holds it.

## RELATED LINKS

[Get-FathomEnvironment](Get-FathomEnvironment.md)

[Add-FathomEnvironment](Add-FathomEnvironment.md)

[Remove-FathomEnvironment](Remove-FathomEnvironment.md)
