---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomEnvironment.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomEnvironment

## SYNOPSIS

Put an environment in the context: an address space, and the words everything in it inherits.

## SYNTAX

```
Add-FathomEnvironment [-Name] <String> [-Community <String>] [-Version <SnmpVersion>] [-User <String>] [-Timeout <TimeSpan>] [-Retries <Int32>]
 [-Interval <TimeSpan>] [-Variables <Object[]>] [-Policies <String[]>] [-Bind <String>]
 [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomEnvironment puts the environment `Environments:<Name>` in the context. The words it says (community, version, v3 user, timeout, retries, interval) are the environment's, and every scope and target in it inherits them unless a nearer level says otherwise. -Variables says what every target in it pulls, and -Policies assigns policies, by name, to everything in it.

An environment the context already has is an error: Set-FathomEnvironment changes it. A configuration has no empty sections, so an environment that says nothing yet is not held until it has words, scopes or targets, and the cmdlet warns so. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomEnvironment -Name staging -Community public -Timeout 3s | Format-List -Property Name, Timeout
Get-FathomConfiguration -Effective | Where-Object -Property Source -EQ 'set in place' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
```

```Output
Name    : staging
Timeout : 00:00:03

Environments:staging:Community = ***
Environments:staging:Timeout = 00:00:03
```

A second environment beside the lab: what it says is written in place, over the lab's file.

### EXAMPLE 2
```powershell
Add-FathomEnvironment -Name edge -Bind 127.0.0.1 -Timeout 1s | Out-Null
(Get-FathomEnvironment -Name edge).Exchange | Format-List -Property Bind, Sockets
```

```Output
Bind    : 127.0.0.1
Sockets : 2
```

-Bind gives the environment sockets of its own: its `Exchange` section, with the SDK's defaults for the rest.

### EXAMPLE 3
```powershell
Add-FathomEnvironment -Name lab -Timeout 5s -ErrorAction SilentlyContinue -ErrorVariable refused
$refused[0].Exception.Message
```

```Output
the context already has an environment 'lab'; Set-FathomEnvironment changes it, Remove-FathomEnvironment takes it out
```

The lab is there already, so Add refuses it and says which verb changes it.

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

### -Bind
The address the environment's own sockets bind to, for an address space of its own: its `Exchange` section, with the SDK's defaults for the rest.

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
The environment as the context holds it, with its Name and Context.

## RELATED LINKS

[Get-FathomEnvironment](Get-FathomEnvironment.md)

[Set-FathomEnvironment](Set-FathomEnvironment.md)

[Remove-FathomEnvironment](Remove-FathomEnvironment.md)

[Add-FathomScope](Add-FathomScope.md)

[Add-SnmpTarget](Add-SnmpTarget.md)
