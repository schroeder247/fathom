---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-SnmpUser.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-SnmpUser

## SYNOPSIS

Say an SNMPv3 user again, whole.

## SYNTAX

### Name (Default)
```
Set-SnmpUser [-Name] <String> [-Auth <AuthProtocol>] [-AuthPassword <SecureString>] [-AuthKey <SecureString>]
 [-Priv <PrivProtocol>] [-PrivPassword <SecureString>] [-PrivKey <SecureString>] [-Context <FathomContext>]
 [<CommonParameters>]
```

### Credential
```
Set-SnmpUser -Credential <PSCredential> [-Auth <AuthProtocol>] [-Priv <PrivProtocol>] [-PrivPassword <SecureString>]
 [-PrivKey <SecureString>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Set-SnmpUser says a user the context has again, whole: its protocols and secrets are what is given now, since a passphrase left over from before would be a credential nobody can see. A user the context does not have is an error.

Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
$priv = ConvertTo-SecureString -String 'priv-passphrase-1' -AsPlainText -Force
Add-SnmpUser -Name ops -Auth SHA -AuthPassword $auth | Out-Null
Set-SnmpUser -Name ops -Auth SHA-256 -AuthPassword $auth -Priv AES -PrivPassword $priv | Format-Table -Property Name, Auth, Priv
```

```Output
Name       Auth   Priv
----       ----   ----
ops  HmacSha256 Aes128
```

The user now authenticates with SHA-256 and has privacy.

## PARAMETERS

### -Name
The USM user name (RFC 3414): a key, compared octet for octet.

```yaml
Type: String
Parameter Sets: Name
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Credential
The user's name and authentication passphrase as one credential (Get-Credential).

```yaml
Type: PSCredential
Parameter Sets: Credential
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Auth
The authentication protocol, by the enumeration's name (`HmacSha256`) or as snmpd.conf says it (`SHA`, `SHA-256`, `MD5`). None (noAuthNoPriv) when not given.

```yaml
Type: AuthProtocol
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -AuthPassword
The authentication passphrase. Refused without -Auth, which says what uses it.

```yaml
Type: SecureString
Parameter Sets: Name
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -AuthKey
The authentication key as hex (ConvertTo-SnmpUsmKey), instead of the passphrase.

```yaml
Type: SecureString
Parameter Sets: Name
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Priv
The privacy protocol (`Aes128`, `AES`, `DES`). None (authNoPriv) when not given.

```yaml
Type: PrivProtocol
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -PrivPassword
The privacy passphrase. Refused without -Priv, which says what uses it.

```yaml
Type: SecureString
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -PrivKey
The privacy key as hex, instead of the passphrase.

```yaml
Type: SecureString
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

### Fathom.SnmpUserOptions
The user as the context holds it.

## RELATED LINKS

[Get-SnmpUser](Get-SnmpUser.md)

[Add-SnmpUser](Add-SnmpUser.md)

[Remove-SnmpUser](Remove-SnmpUser.md)
