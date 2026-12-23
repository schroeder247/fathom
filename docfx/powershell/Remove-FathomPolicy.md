---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Remove-FathomPolicy.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Remove-FathomPolicy

## SYNOPSIS

Take a policy, and every assignment of it, out of the config.

## SYNTAX

```
Remove-FathomPolicy [-Name] <String> [-Config <FathomHost>] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Remove-FathomPolicy takes a policy out of the config, and out of every level that assigns it or is exempt from it, so what is left still validates. Each noun cmdlet writes the config in place: the whole pipeline is one change, validated as the config would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$config` stays the same object. A config read from a file holds the change over the file until Save-FathomConfig writes it there.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomPolicy -Name off -When 'Name == "core-2"' -Effect Deny | Out-Null
Set-FathomEnvironment -Name lab -Policies off | Out-Null
Remove-FathomPolicy -Name off
(Get-FathomEnvironment -Name lab).Policies.Count
(Get-FathomConfig).Environments.Targets.Name
```

```Output
0
core-1
core-2

WARNING: Fathom:Policies:off: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

The policy goes, with the lab's assignment of it, and core-2 is back. Until the lab assigned it, the policy said once that it was in force nowhere.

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

[Get-FathomPolicy](Get-FathomPolicy.md)

[Add-FathomPolicy](Add-FathomPolicy.md)

[Set-FathomPolicy](Set-FathomPolicy.md)
