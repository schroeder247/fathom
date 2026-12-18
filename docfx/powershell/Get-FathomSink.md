---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomSink.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomSink

## SYNOPSIS

The sinks the context holds.

## SYNTAX

```
Get-FathomSink [[-Name] <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomSink lists the sinks the context holds, every one or those whose names match -Name (wildcards allowed), as the context now has them: credentials withheld, each with its Name and its Context. Pipe one into Set-FathomSink or Remove-FathomSink to change it.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSink -Name audit -Kind log | Out-Null
Get-FathomSink | Format-Table -Property Name, Kind, Where
```

```Output
Name  Kind Where
----  ---- -----
audit log


WARNING: Fathom:Sinks:audit: no watch feeds it, so it receives nothing; name it under Sinks: on the watch whose samples it is for
```

The one sink.

## PARAMETERS

### -Name
The names or patterns (`core-*`). Every one when not given.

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

### Fathom.FathomSinkOptions

## RELATED LINKS

[Add-FathomSink](Add-FathomSink.md)

[Set-FathomSink](Set-FathomSink.md)

[Remove-FathomSink](Remove-FathomSink.md)
