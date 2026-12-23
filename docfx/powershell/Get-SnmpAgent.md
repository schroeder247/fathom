---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpAgent.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpAgent

## SYNOPSIS

List the agents the config serves, and where each answers.

## SYNTAX

```
Get-SnmpAgent [[-Name] <String[]>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpAgent lists the agents in the config's `Agents` section: each one's words as the config holds them, its communities withheld, and the EndPoint it answers at now. An agent that cannot bind (its port taken, its recording unreadable) is listed with no EndPoint and with Refused saying why. Names take wildcards.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-SnmpRecording -Target core-1 -Subtree system -Path ./core-1.snmprec
Add-SnmpAgent -Name replay-a -Bind 127.0.0.1:0 -Serves ./core-1.snmprec | Out-Null
Add-SnmpAgent -Name replay-b -Bind 127.0.0.1:0 -Serves ./core-1.snmprec -SecurityLevel AuthNoPriv | Out-Null
Get-SnmpAgent -Name replay-* | Format-Table -Property Name, Bind, SecurityLevel
(Get-SnmpAgent -Name replay-a).EndPoint.Port -gt 0
```

```Output
Name     Bind        SecurityLevel
----     ----        -------------
replay-a 127.0.0.1:0
replay-b 127.0.0.1:0 AuthNoPriv

True
```

Two agents serving the same recording; each has a free port of its own, which its EndPoint says.

## PARAMETERS

### -Name
The names or patterns (`lab-*`); every agent when not given.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: True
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
An agent's name, from the Name property of a piped object.

## OUTPUTS

### Fathom.SnmpAgentOptions
The agent as the config holds it, its communities withheld, with its Name, the EndPoint it answers at, and the Config it lives in.

## RELATED LINKS

[Add-SnmpAgent](Add-SnmpAgent.md)

[Set-SnmpAgent](Set-SnmpAgent.md)

[Remove-SnmpAgent](Remove-SnmpAgent.md)
