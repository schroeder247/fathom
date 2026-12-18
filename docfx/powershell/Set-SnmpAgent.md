---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-SnmpAgent.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-SnmpAgent

## SYNOPSIS

Change an agent: the words given, over what it said.

## SYNTAX

```
Set-SnmpAgent [-Name] <String> [-Bind <String>] [-Serves <String>] [-SecurityLevel <SnmpSecurityLevel>] [-WriteUsers <String[]>] [-Community <String>] [-WriteCommunity <String>] [-EngineIdFile <String>] [-EngineId <String>] [-Concurrency <Int32>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Set-SnmpAgent changes the words of an agent in the context, and leaves the rest as they were; a list given (-WriteUsers) is the whole list. The context binds the agent again on its new words at once, so a changed -Bind or a new write user is in force when the command returns. Bound again on port 0, it takes a new free port: the item it writes says which.

A name the context does not hold is an error; Add-SnmpAgent puts one in.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-SnmpSnapshot -Target core-1 -Subtree system -Path ./core-1.snmprec
$agent = Add-SnmpAgent -Name replay -Bind 127.0.0.1:0 -Serves ./core-1.snmprec
Set-SnmpValue -Target $agent.EndPoint.ToString() -Object sysLocation -Value 'bench' -Confirm:$false -ErrorAction SilentlyContinue -ErrorVariable denied
$denied.Exception.Message
$agent = Set-SnmpAgent -Name replay -WriteCommunity lab-rw
Set-SnmpValue -Target $agent.EndPoint.ToString() -Community lab-rw -Object sysLocation -Value 'bench' -Confirm:$false | Format-Table -Property Object, Value
```

```Output
agent returned error-status 16 (authorizationError) at index 0

Object        Value
------        -----
sysLocation.0 bench
```

An agent with no write community refuses the SET; given one, it is bound again and the same write goes through.

## PARAMETERS

### -Name
The agent's name.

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

### -Bind
Where it listens: `host`, `host:port`, `[::]:161`; port 0 takes any free port, and the item's EndPoint says which. Port 161 when only a host is given.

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

### -Serves
What it serves: a recording in snmpsim's `.snmprec` format, as Export-SnmpSnapshot writes one, or a variable set saved as JSON. A relative path is taken from the current location and kept whole.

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

### -SecurityLevel
The least level it answers at. `AuthPriv` serves only signed and encrypted v3 requests and silences v1 and v2c; a v3 request below it is answered authorizationError. Every level when not given.

```yaml
Type: SnmpSecurityLevel
Parameter Sets: (All)
Aliases:
Accepted values: NoAuthNoPriv, AuthNoPriv, AuthPriv

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -WriteUsers
The USM users whose writes it applies, by name (Add-SnmpUser), as net-snmp's `rwuser`; every other user only reads. A list given is the whole list.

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

### -Community
The community that may read it; anyone when not given. Never bound from a piped item.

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

### -WriteCommunity
The community that may write it, and read it, as net-snmp's `rwcommunity`.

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

### -EngineIdFile
Where its engine identity is minted once and kept, with the count of its starts that v3's replay protection rests on. Serving v3 needs this or -EngineId.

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

### -EngineId
A fixed engine identity, as hex (`0x80001f88...`), instead of one minted in -EngineIdFile.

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

### -Concurrency
How many requests it may handle at once: 1 to 4096; the processor count when not given.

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
An agent's name, from the Name property of a piped object.

## OUTPUTS

### Fathom.SnmpAgentOptions
The agent as the context holds it, its communities withheld, with its Name, the EndPoint it answers at, and the Context it lives in.

## RELATED LINKS

[Add-SnmpAgent](Add-SnmpAgent.md)

[Get-SnmpAgent](Get-SnmpAgent.md)

[Remove-SnmpAgent](Remove-SnmpAgent.md)
