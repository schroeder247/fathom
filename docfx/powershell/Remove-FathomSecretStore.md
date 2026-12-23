---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Remove-FathomSecretStore.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Remove-FathomSecretStore

## SYNOPSIS

Take a secret store out of the config.

## SYNTAX

```
Remove-FathomSecretStore [-Name] <String> [-Config <FathomHost>] [-WhatIf] [-Confirm]
 [<CommonParameters>]
```

## DESCRIPTION

Remove-FathomSecretStore takes a store out of the config. The secrets in it are untouched. A store something still refers to is refused, naming each key that does: change those first. Each noun cmdlet writes the config in place: the whole pipeline is one change, validated as the config would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$config` stays the same object. A config read from a file holds the change over the file until Save-FathomConfig writes it there.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSecretStore -Name ops -Kind environment | Out-Null
Remove-FathomSecretStore -Name ops
@(Get-FathomSecretStore).Count
```

```Output
0
```

Nothing referred to the store, so it goes.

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

[Add-FathomSecretStore](Add-FathomSecretStore.md)

[Get-FathomSecretStore](Get-FathomSecretStore.md)

[Set-FathomSecretStore](Set-FathomSecretStore.md)
