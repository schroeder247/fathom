---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomSecretStore.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomSecretStore

## SYNOPSIS

Put a secret store in the context: where the secrets the configuration refers to are kept.

## SYNTAX

```
Add-FathomSecretStore [-Name] <String> [[-Kind] <String>] [-Settings <Hashtable>] [-Refresh <TimeSpan>]
 [-Allow <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomSecretStore names a place secrets are kept. Anywhere the configuration takes a secret, a community or a user's passphrase or key, it then takes a reference to one instead, `secret://store/path`: `-Community secret://ops/lab`, `-AuthPassword secret://ops/core-routers/auth`. The configuration holds the reference, which is what Get-FathomConfiguration shows and Save-FathomContext writes, and the secret is read from the store when a target, a user or an agent is made from it. A secret that is not there refuses the change, naming the key and the store.

The `powershell` kind reads with `Get-Secret`, so any vault Microsoft.PowerShell.SecretManagement has registered holds the configuration's secrets, unlocked as the session has it.

A store the context already has is an error: Set-FathomSecretStore changes it. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$folder = Join-Path -Path ([System.IO.Path]::GetTempPath()) -ChildPath 'fathom-secrets'
$null = New-Item -Path $folder -ItemType Directory -Force
Set-Content -Path (Join-Path -Path $folder -ChildPath 'lab') -Value 'public'
Add-FathomSecretStore -Name ops -Kind files -Settings @{ Path = $folder } | Out-Null
Add-FathomEnvironment -Name vaulted -Community secret://ops/lab | Out-Null
Add-SnmpTarget -Environment vaulted -Name edge-1 -Address 127.0.0.1:1161 | Out-Null
(Get-FathomEnvironment -Name vaulted).Community
Get-SnmpValue -Target edge-1 -Object sysName.0 | Select-Object -ExpandProperty Value
```

```Output
secret://ops/lab
core-1
```

The environment's community is in the store: the configuration shows where, and the target is read with it.

## PARAMETERS

### -Name
The store's name: its key under `Secrets:`, and what a reference says first.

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

### -Kind
The kind of store: `powershell`, whatever `Get-Secret` reads in the session; `files`, a directory of one file per secret; `environment`, the process's variables; or one the host registered. Required for a new store.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Settings
The kind's own words, as a hashtable: `Vault` for `powershell` (the default vault when not given), `Path` for `files`, `Prefix` for `environment`. Where the store is, never how to sign in to it: a value that is itself a reference is refused.

```yaml
Type: Hashtable
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Refresh
How often the store is read again while the context runs (`5m`), so a secret that changed there reaches what uses it. When not given it is read again only when the configuration refers to a secret not read yet. A `powershell` store is read again outside the session, where a locked vault refuses rather than asks.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Allow
The only secrets the configuration may read from the store, as paths with wildcards (`core-routers/*` for one level, `snmp/**` for everything beneath). Every one when not given.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### None

## OUTPUTS

### Fathom.FathomSecretStoreOptions
The store as the context holds it, with its Name and Context.

## RELATED LINKS

[Get-FathomSecretStore](Get-FathomSecretStore.md)

[Set-FathomSecretStore](Set-FathomSecretStore.md)

[Remove-FathomSecretStore](Remove-FathomSecretStore.md)

[Add-SnmpUser](Add-SnmpUser.md)
