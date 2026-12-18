---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Remove-FathomSink.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Remove-FathomSink

## SYNOPSIS

Take a sink, and every watch's mention of it, out of the context.

## SYNTAX

```
Remove-FathomSink [-Name] <String> [-Context <FathomContext>] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Remove-FathomSink takes a sink out of the context, and out of every watch that feeds it. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSink -Name audit -Kind log | Out-Null
Add-FathomWatch -Name names -Where 'Object.Name == "sysName.0"' -Sinks audit | Out-Null
Remove-FathomSink -Name audit
(Get-FathomWatch -Name names).Sinks.Count
```

```Output
0

WARNING: Fathom:Sinks:audit: no watch feeds it, so it receives nothing; name it under Sinks: on the watch whose samples it is for
```

The sink goes, and the watch no longer names it.

## PARAMETERS

### -Name
The name. An item Get- handed back binds it by property name.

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

### -Confirm
Prompts you for confirmation before running the cmdlet.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: cf

Required: False
Position: Named
Default value: False
Accept pipeline input: False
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
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
A name, by property name.

## OUTPUTS

### None

## RELATED LINKS

[Get-FathomSink](Get-FathomSink.md)

[Add-FathomSink](Add-FathomSink.md)

[Set-FathomSink](Set-FathomSink.md)
