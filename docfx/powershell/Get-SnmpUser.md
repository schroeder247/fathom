---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpUser.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpUser

## SYNOPSIS

The SNMPv3 users the context holds.

## SYNTAX

```
Get-SnmpUser [[-Name] <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpUser lists the SNMPv3 users the context holds, every one or those whose names match -Name (wildcards allowed), as the context now has them: credentials withheld, each with its Name and its Context. Pipe one into Set-SnmpUser or Remove-SnmpUser to change it.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
$priv = ConvertTo-SecureString -String 'priv-passphrase-1' -AsPlainText -Force
Add-SnmpUser -Name ops -Auth SHA -AuthPassword $auth | Out-Null
Add-SnmpUser -Name audit -Auth SHA-256 -AuthPassword $auth -Priv AES -PrivPassword $priv | Out-Null
Get-SnmpUser | Format-Table -Property Name, Auth, Priv, AuthPassword
```

```Output
Name        Auth   Priv AuthPassword
----        ----   ---- ------------
ops     HmacSha1   None ***
audit HmacSha256 Aes128 ***
```

Both users, their passphrases withheld.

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

### Fathom.SnmpUserOptions

## RELATED LINKS

[Add-SnmpUser](Add-SnmpUser.md)

[Set-SnmpUser](Set-SnmpUser.md)

[Remove-SnmpUser](Remove-SnmpUser.md)
