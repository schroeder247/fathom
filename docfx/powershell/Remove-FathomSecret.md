---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Remove-FathomSecret.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Remove-FathomSecret

## SYNOPSIS

Remove a secret from the operating system's own store.

## SYNTAX

```
Remove-FathomSecret [-Name] <String> [-Config <FathomHost>] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Remove-FathomSecret deletes a secret for good, after asking; the question says when the config still refers to it. The store is one the config declares whose kind is the operating system's: `dpapi` on Windows, `keychain` on macOS, `secret-service` on Linux. A secret in any other store is written with that store's own tool.

The config is not changed. One that still refers to the secret does not start until it is saved again.

## EXAMPLES

### EXAMPLE 1
<!-- not run: it writes the store of whoever runs it -->
```powershell
Remove-FathomSecret -Name ops/old-switch -WhatIf
```

```Output
What if: Performing the operation "Remove the secret" on target "secret://ops/old-switch".
```

Without -WhatIf it asks first; `-Confirm:$false` removes without asking.

### EXAMPLE 2
```powershell
Add-FathomSecretStore -Name env -Kind environment | Out-Null
Remove-FathomSecret -Name env/lab -ErrorAction SilentlyContinue -ErrorVariable refused
$refused[0].Exception.Message
```

```Output
'environment' is not a store of the operating system's; those are dpapi, keychain, secret-service, and any other is written with its own tool
```

A secret in a store of another kind is removed with that store's own tool.

## PARAMETERS

### -Name
Where the secret is kept: `store/name`, or the whole reference, `secret://store/name`. An item Get-FathomSecret handed back binds it by property name.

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

[Get-FathomSecret](Get-FathomSecret.md)

[Set-FathomSecret](Set-FathomSecret.md)

[Remove-FathomSecretStore](Remove-FathomSecretStore.md)
