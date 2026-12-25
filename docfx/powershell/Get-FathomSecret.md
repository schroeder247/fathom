---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomSecret.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomSecret

## SYNOPSIS

List the secrets saved in the operating system's own stores, and the ones the config refers to.

## SYNTAX

```
Get-FathomSecret [[-Name] <String[]>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomSecret lists every secret in the stores the config declares whose kind is the operating system's, and every one the config refers to there. Saved says whether the store has it, Used whether the config refers to it: one that is used and not saved stops the config from starting, and one that is saved and not used may be left over.

It never says what a secret is, and reads none to list them. A store that cannot be read, a keychain that is locked say, is an error, and the others are still listed.

## EXAMPLES

### EXAMPLE 1
<!-- not run: it writes the store of whoever runs it -->
```powershell
Get-FathomSecret
```

```Output
Name                           Kind     Saved Used
----                           ----     ----- ----
secret://ops/core-routers/auth keychain True  True
secret://ops/old-switch        keychain True  False
```

Nothing refers to the second any more.

### EXAMPLE 2
<!-- not run: it writes the store of whoever runs it -->
```powershell
Get-FathomSecret | Where-Object { $_.Saved -and -not $_.Used } | Remove-FathomSecret
```

What nothing refers to is removed, asking for each.

### EXAMPLE 3
```powershell
Add-FathomSecretStore -Name env -Kind environment | Out-Null
Add-FathomEnvironment -Name branch -Community secret://env/PATH | Out-Null
@(Get-FathomSecret).Count
```

```Output
0
```

What is in a store of another kind is not listed.

## PARAMETERS

### -Name
The names or patterns, `ops/core-*`; every secret when not given.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String[]
Names, by property name.

## OUTPUTS

### Fathom.FathomSecretEntry

## RELATED LINKS

[Set-FathomSecret](Set-FathomSecret.md)

[Remove-FathomSecret](Remove-FathomSecret.md)

[Get-FathomSecretStore](Get-FathomSecretStore.md)
