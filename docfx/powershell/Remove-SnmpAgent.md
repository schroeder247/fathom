---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Remove-SnmpAgent.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Remove-SnmpAgent

## SYNOPSIS

Take an agent out of the context: its socket closes.

## SYNTAX

```
Remove-SnmpAgent [-Name] <String> [-Context <FathomContext>] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Remove-SnmpAgent takes an agent out of the context's `Agents` section, and the context closes its socket at once: a request sent to it afterwards goes unanswered. It asks first at a $ConfirmPreference of Medium or lower; -Confirm:$false does not ask.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-SnmpSnapshot -Target core-1 -Subtree system -Path ./core-1.snmprec
$agent = Add-SnmpAgent -Name replay -Bind 127.0.0.1:0 -Serves ./core-1.snmprec
Remove-SnmpAgent -Name replay -Confirm:$false
Get-SnmpValue -Target $agent.EndPoint.ToString() -Object sysName -Timeout 500ms -Retries 0 -ErrorAction SilentlyContinue -ErrorVariable gone
$gone.CategoryInfo.Category
@(Get-SnmpAgent).Count
```

```Output
ConnectionError
0
```

The agent is gone from the context, and nothing answers where it listened.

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

### -WhatIf
Shows what would happen if the cmdlet runs. The cmdlet is not run.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: wi

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Confirm
Prompts you for confirmation before running the cmdlet.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: cf

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
An agent's name, from the Name property of a piped object.

## OUTPUTS

### None
It writes nothing.

## RELATED LINKS

[Add-SnmpAgent](Add-SnmpAgent.md)

[Get-SnmpAgent](Get-SnmpAgent.md)
