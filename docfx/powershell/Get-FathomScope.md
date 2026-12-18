---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomScope.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomScope

## SYNOPSIS

The scopes the context holds.

## SYNTAX

```
Get-FathomScope [[-Environment] <String>] [[-Path] <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomScope lists the scopes the context holds, at every depth, as the context now has them: each with its Name, its Environment, its Path from the environment and its Context. Pipe one into Set-FathomScope or Remove-FathomScope.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-FathomScope | Format-Table -Property Environment, Path, Name
```

```Output
Environment Path Name
----------- ---- ----
lab         dc-a dc-a
```

Every scope, at every depth, with the path that names it.

### EXAMPLE 2
```powershell
Add-FathomScope -Environment lab -Path dc-a/rack-4 -Timeout 1s | Out-Null
Get-FathomScope -Environment lab -Path 'dc-a/*' | Format-Table -Property Path, Timeout
```

```Output
Path        Timeout
----        -------
dc-a/rack-4 00:00:01
```

A pattern over the paths: what is beneath dc-a.

## PARAMETERS

### -Environment
Only the scopes in this environment.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Path
The paths or patterns (`dc-a`, `dc-a/*`). Every scope when not given.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: 1
Default value: None
Accept pipeline input: False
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

### Fathom.FathomScopeOptions

## RELATED LINKS

[Add-FathomScope](Add-FathomScope.md)

[Set-FathomScope](Set-FathomScope.md)

[Remove-FathomScope](Remove-FathomScope.md)
