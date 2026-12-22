---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Save-FathomContext.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Save-FathomContext

## SYNOPSIS

Write the context's configuration to its file.

## SYNTAX

```
Save-FathomContext [[-Path] <String>] [-Context <FathomContext>] [-Force] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Save-FathomContext writes the context's configuration, credentials included, to the file the context was read from, or to -Path. Keys written in place (by Set-FathomContext, or by the context's own Set) go into the file, and the context reads the file again. After that, nothing is written over the file, so IsModified is False.

What another source lays over the file stays there: a secret from an environment variable or the credentials directory, or a word of fathom.Production.yaml, is not copied into the file, and where the file says that key too it keeps its own value. -Verbose names each key left out, and a file given by -Path, which is not read together with those sources, gets a warning that names them. Export-FathomConfiguration -IncludeSecret writes everything in force.

The file is replaced whole or not at all: a full disk or an interruption leaves the old one as it was. If somebody else saved the file meanwhile, their change is read first and kept beside yours. When both changed the same key, or the file as it stands does not validate, Save-FathomContext refuses and names what would be lost; -Force writes over it.

A context that was not read from a file asks for -Path rather than guess where to write. The extension of -Path says the format: .yaml, .yml, .json, .ini or .env.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomEnvironment -Name lab -Retries 3 | Out-Null
(Get-FathomContext).IsModified
Save-FathomContext
(Get-FathomContext).IsModified
(Get-Content -Path ./samples/Lab/lab.yaml) -match 'Retries'
```

```Output
True
False
      Retries: 3
```

A key written in place, then saved: the lab's file now says it, and nothing is left written over the file.

### EXAMPLE 2
```powershell
Save-FathomContext -Path ./copy.json
(Get-Content -Path ./copy.json -Raw | ConvertFrom-Json).Fathom.Environments.lab.Scopes.'dc-a'.Targets.PSObject.Properties.Name
```

```Output
core-1
core-2
```

A copy in another format. The context still follows the lab's file.

## PARAMETERS

### -Path
The file to write. The file the context follows when not given. Its extension says the format.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: The followed file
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

### -Force
Write over the followed file even when somebody else changed it in a way this context did not take. Their change is lost.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases:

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

### None

## OUTPUTS

### None

## RELATED LINKS

[New-FathomContext](New-FathomContext.md)

[Get-FathomContext](Get-FathomContext.md)

[Set-FathomContext](Set-FathomContext.md)
