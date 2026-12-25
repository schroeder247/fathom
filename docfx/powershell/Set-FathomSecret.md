---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomSecret.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomSecret

## SYNOPSIS

Save a secret in the operating system's own store.

## SYNTAX

```
Set-FathomSecret [-Name] <String> [-Secret] <SecureString> [-Config <FathomHost>] [-WhatIf] [-Confirm]
 [<CommonParameters>]
```

## DESCRIPTION

Set-FathomSecret saves a secret under the name a config refers to it by, in place of the one that was there. The store is one the config declares whose kind is the operating system's: `dpapi` on Windows, `keychain` on macOS, `secret-service` on Linux. A secret in any other store is written with that store's own tool.

The secret is asked for, unseen, when -Secret is not given. It is never taken as text: what is typed at a prompt stays in the shell's history. A secret the store's `Allow` keeps from the config is refused, as is one that is empty, more than one line, or itself a reference.

A config that is running reads the new secret at the store's next `Refresh`, or when it next starts.

Who can read it afterwards is the operating system's to say. On macOS the item trusts the program that saved it, which here is `pwsh`: any script it runs can read the item unasked, and any other program is asked about. Save it with `fathom secret set` for the command line to read, or from the service's own program for a service.

## EXAMPLES

### EXAMPLE 1
<!-- not run: it writes the store of whoever runs it -->
```powershell
Add-FathomSecretStore -Name ops -Kind keychain | Out-Null
Set-FathomSecret -Name ops/core-routers/auth
```

```Output
Name                           Kind     Saved Used
----                           ----     ----- ----
secret://ops/core-routers/auth keychain True  False
```

The shell asks for the secret and shows none of it. The config can now say `secret://ops/core-routers/auth` where a passphrase goes.

### EXAMPLE 2
<!-- not run: it writes the store of whoever runs it -->
```powershell
Set-FathomSecret -Name ops/core-routers/auth -Secret (Get-Credential -UserName ops)
```

The password of a credential is the secret.

### EXAMPLE 3
```powershell
Add-FathomSecretStore -Name env -Kind environment | Out-Null
$typed = [securestring]::new(); 'example'.ToCharArray() | ForEach-Object { $typed.AppendChar($_) }
Set-FathomSecret -Name env/lab -Secret $typed -ErrorAction SilentlyContinue -ErrorVariable refused
$refused[0].Exception.Message
```

```Output
'environment' is not a store of the operating system's; those are dpapi, keychain, secret-service, and any other is written with its own tool
```

Only the operating system's own stores are written.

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

### -Secret
The secret, as a SecureString or a PSCredential, whose password it is. The shell asks for it when it is not given. Text is refused.

```yaml
Type: SecureString
Parameter Sets: (All)
Aliases: Password

Required: True
Position: 1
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

### Fathom.FathomSecretEntry

## RELATED LINKS

[Get-FathomSecret](Get-FathomSecret.md)

[Remove-FathomSecret](Remove-FathomSecret.md)

[Add-FathomSecretStore](Add-FathomSecretStore.md)
