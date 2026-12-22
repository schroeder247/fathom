---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomSecretStore.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomSecretStore

## SYNOPSIS

Change a secret store the context names.

## SYNTAX

```
Set-FathomSecretStore [-Name] <String> [[-Kind] <String>] [-Settings <Hashtable>] [-Refresh <TimeSpan>]
 [-Allow <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Set-FathomSecretStore says the words given on a store the context has; a word not given is left as it was, and -Settings or -Allow given is the whole of it. A store that moves to another place gives everything that refers to it the secrets that are there. A store the context does not have is an error.

Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSecretStore -Name ops -Kind environment | Out-Null
Set-FathomSecretStore -Name ops -Settings @{ Prefix = 'SNMP_' } -Refresh 5m | Format-List -Property Name, Kind, Settings, Refresh
```

```Output
Name     : ops
Kind     : environment
Settings : {[Prefix, SNMP_]}
Refresh  : 00:05:00
```

The store now reads the variables that start with `SNMP_`, again every five minutes.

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

### -Kind
The kind of store: `powershell`, whatever `Get-Secret` reads in the session; `files`, a directory of one file per secret; `environment`, the process's variables; or one the host registered.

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

### System.String
A name, by property name.

## OUTPUTS

### Fathom.FathomSecretStoreOptions

## RELATED LINKS

[Add-FathomSecretStore](Add-FathomSecretStore.md)

[Get-FathomSecretStore](Get-FathomSecretStore.md)

[Remove-FathomSecretStore](Remove-FathomSecretStore.md)
