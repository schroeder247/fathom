---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-SnmpUser.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-SnmpUser

## SYNOPSIS

Write an SNMPv3 user into the configuration, with every secret held as a secure string.

## SYNTAX

### Name (Default)
```
Add-SnmpUser [-Name] <string> [-Auth <AuthProtocol>] [-AuthPassword <securestring>] [-AuthKey <securestring>]
 [-Priv <PrivProtocol>] [-PrivPassword <securestring>] [-PrivKey <securestring>]
 [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

### Credential
```
Add-SnmpUser -Credential <pscredential> [-Auth <AuthProtocol>] [-Priv <PrivProtocol>]
 [-PrivPassword <securestring>] [-PrivKey <securestring>] [-Configuration <FathomConfiguration>]
 [<CommonParameters>]
```

## DESCRIPTION

Add-SnmpUser writes a user into the `Security:Users` section of the configuration it is given and hands the configuration on. A v3 target names the user (`User: ops` on its row, or `-User ops` on a read), and the user says how it authenticates: a name alone is noAuthNoPriv, -Auth with a passphrase or a key is authNoPriv, and -Priv with its own is authPriv. Privacy without authentication is not a level RFC 3414 has, and the configuration refuses a user shaped that way when it is set.

Every secret is a secure string, never text on the command line, where the shell's history, a transcript and script-block logging keep what was typed: take one with `Read-Host -AsSecureString`, from `Get-Credential`, or from a vault. -Credential is the user's name and authentication passphrase in one object. The examples below build their secure strings from text only so that they run unattended.

A key in place of a passphrase (-AuthKey, -PrivKey, the hex ConvertTo-SnmpUsmKey derives) keeps the passphrase out of the configuration altogether. Writing a name the configuration already has replaces that user whole.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$auth = ConvertTo-SecureString -String 'auth-pass-2026' -AsPlainText -Force
New-FathomConfiguration | Add-SnmpUser -Name operator -Auth HmacSha256 -AuthPassword $auth | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Security:
    Users:
    - Name: operator
      Auth: HmacSha256
      AuthPassword: '***'
      Priv: None
```

An authNoPriv user. Written to a file, its passphrase is redacted like any other credential; `Export-FathomConfiguration -IncludeSecret` writes it.

### EXAMPLE 2
```powershell
$credential = [pscredential]::new('operator', (ConvertTo-SecureString -String 'auth-pass-2026' -AsPlainText -Force))
$privacy = ConvertTo-SecureString -String 'priv-pass-2026' -AsPlainText -Force
$configuration = New-FathomConfiguration | Add-SnmpUser -Credential $credential -Auth HmacSha256 -Priv Aes128 -PrivPassword $privacy
$configuration.Security.Users | Format-List -Property Name, Auth, Priv
```

```Output
Name : operator
Auth : HmacSha256
Priv : Aes128
```

An authPriv user from a credential, which carries the name and the authentication passphrase together, as `Get-Credential -UserName operator` hands one over at a prompt.

### EXAMPLE 3
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass-2026' -AsPlainText -Force
$key = ConvertTo-SnmpUsmKey -Passphrase $passphrase -Auth HmacSha256
$authKey = ConvertTo-SecureString -String $key.AuthKey -AsPlainText -Force
Get-FathomContext | New-FathomConfiguration | Add-SnmpUser -Name monitor -Auth HmacSha256 -AuthKey $authKey | Set-FathomContext
(Get-FathomContext).Options.Security.Users | Format-List -Property Name, Auth, AuthPassword, AuthKey
```

```Output
Name         : monitor
Auth         : HmacSha256
AuthPassword :
AuthKey      : ***
```

A user that carries its key and no passphrase, added to the session's context beside what it already holds.

## PARAMETERS

### -Auth
The authentication protocol, by net-snmp's name or the enumeration's: `MD5` (`HmacMd5`), `SHA` (`HmacSha1`), `SHA-224` (`HmacSha224`), `SHA-256` (`HmacSha256`), `SHA-384` (`HmacSha384`) or `SHA-512` (`HmacSha512`), in any case. `None`, the default, is noAuthNoPriv.

```yaml
Type: AuthProtocol
Parameter Sets: (All)
Aliases:
Accepted values: None, HmacMd5, HmacSha1, HmacSha256, HmacSha384, HmacSha512

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -AuthKey
The authentication key as hex, in place of the passphrase: what ConvertTo-SnmpUsmKey derives, held as a secure string.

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

### -AuthPassword
The authentication passphrase, at least eight characters (RFC 3414 §11.2), as a secure string.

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

### -Configuration
The configuration to write into; a new one when not given. It binds from the pipeline, so the builder verbs chain.

```yaml
Type: FathomConfiguration
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### -Credential
The user's name and authentication passphrase as one credential, in place of -Name and -AuthPassword.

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

### -Name
The USM user name. A name the configuration already has is replaced whole.

```yaml
Type: String
Parameter Sets: Name
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Priv
The privacy protocol, by net-snmp's name or the enumeration's: `DES` (`Des`), `AES` (`Aes128`), `AES-192` (`Aes192`), `AES-256` (`Aes256`), `AES-192C` (`Aes192Reeder`) or `AES-256C` (`Aes256Reeder`), in any case. `None`, the default, is no privacy.

```yaml
Type: PrivProtocol
Parameter Sets: (All)
Aliases:
Accepted values: None, Des, Aes128, Aes192, Aes256, Aes192Reeder, Aes256Reeder

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -PrivKey
The privacy key as hex, in place of the privacy passphrase, as a secure string.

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

### -PrivPassword
The privacy passphrase, as a secure string.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### Fathom.FathomConfiguration
The configuration to write into.

## OUTPUTS

### Fathom.FathomConfiguration
The configuration, with the user written.

## NOTES

## RELATED LINKS

[New-FathomConfiguration](New-FathomConfiguration.md)

[ConvertTo-SnmpUsmKey](ConvertTo-SnmpUsmKey.md)

[Set-FathomContext](Set-FathomContext.md)

[Get-SnmpValue](Get-SnmpValue.md)
