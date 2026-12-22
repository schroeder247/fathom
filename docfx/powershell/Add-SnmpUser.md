---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-SnmpUser.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-SnmpUser

## SYNOPSIS

Put an SNMPv3 user in the context: the entry a level's -User names.

## SYNTAX

### Name (Default)
```
Add-SnmpUser [-Name] <String> [-Auth <AuthProtocol>] [-AuthPassword <SecureString>] [-AuthKey <SecureString>]
 [-Priv <PrivProtocol>] [-PrivPassword <SecureString>] [-PrivKey <SecureString>] [-Context <FathomContext>]
 [<CommonParameters>]
```

### Credential
```
Add-SnmpUser -Credential <PSCredential> [-Auth <AuthProtocol>] [-Priv <PrivProtocol>] [-PrivPassword <SecureString>]
 [-PrivKey <SecureString>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-SnmpUser puts a user in the context's `Security:Users`, for a level's or a read's -User to name. Every secret is a SecureString, or the name and authentication passphrase together as a PSCredential, so none is typed where the shell's history, a transcript or script-block logging would keep it. A reference to one in a secret store (`secret://ops/core-routers/auth`, Add-FathomSecretStore) is not a secret and is given as text.

A user the context already has is an error: Set-SnmpUser says it again. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
$priv = ConvertTo-SecureString -String 'priv-passphrase-1' -AsPlainText -Force
Add-SnmpUser -Name ops -Auth SHA-256 -AuthPassword $auth -Priv AES -PrivPassword $priv | Format-Table -Property Name, Auth, Priv, AuthPassword
```

```Output
Name       Auth   Priv AuthPassword
----       ----   ---- ------------
ops  HmacSha256 Aes128 ***
```

A user with authentication and privacy; the item withholds its passphrases.

### EXAMPLE 2
```powershell
$auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
$priv = ConvertTo-SecureString -String 'priv-passphrase-1' -AsPlainText -Force
Add-SnmpUser -Name ops -Auth HmacSha256 -AuthPassword $auth -Priv Aes128 -PrivPassword $priv | Out-Null
Set-FathomEnvironment -Name lab -Version V3 -User ops | Out-Null
Get-FathomConfiguration -Effective | Where-Object -Property Source -EQ 'set in place' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
```

```Output
Environments:lab:User = ops
Environments:lab:Version = V3
Security:Users:0:Auth = HmacSha256
Security:Users:0:AuthPassword = ***
Security:Users:0:Name = ops
Security:Users:0:Priv = Aes128
Security:Users:0:PrivPassword = ***

Add-SnmpUser: the context already has a user 'ops'; Set-SnmpUser changes it, Remove-SnmpUser takes it out
```

The lab's targets now speak v3 as that user.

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
The user as the context holds it, its secrets withheld.

## RELATED LINKS

[Get-SnmpUser](Get-SnmpUser.md)

[Set-SnmpUser](Set-SnmpUser.md)

[Remove-SnmpUser](Remove-SnmpUser.md)

[ConvertTo-SnmpUsmKey](ConvertTo-SnmpUsmKey.md)
