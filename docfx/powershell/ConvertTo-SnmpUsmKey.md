---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/ConvertTo-SnmpUsmKey.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# ConvertTo-SnmpUsmKey

## SYNOPSIS

The key a USM passphrase expands to, so a secret store holds the key instead of the words.

## SYNTAX

```
ConvertTo-SnmpUsmKey [-Passphrase] <SecureString> [[-Auth] <AuthProtocol>] [-Priv <PrivProtocol>]
 [-PrivPassphrase <SecureString>] [<CommonParameters>]
```

## DESCRIPTION

RFC 3414 §2.6 expands an SNMPv3 passphrase to a key before any engine is involved. That key authenticates as the user against every engine, and it is not the words somebody typed and may have typed elsewhere too, so it is what a secret store should hold. ConvertTo-SnmpUsmKey computes it, offline: it sends nothing and needs no config.

It emits one object per passphrase: Auth and AuthKey, the key as hex, and, when -Priv names a privacy protocol, Priv and PrivKey. The names are the ones a user in the config's `Security:` section takes (`AuthKey`, `PrivKey`), and the directory's `fathomAuthKey` holds the same hex, so no passphrase is written anywhere. The privacy key is expanded under the authentication protocol's hash, as RFC 3414 specifies; the privacy protocol only says how long the localized key must be.

A passphrase shorter than the eight octets RFC 3414 §11.2 asks for is refused (`PassphraseTooShort`). It is a secure string, never text on the command line, where the shell's history and a transcript keep what was typed: take it with `Read-Host -AsSecureString` or from a vault. The examples below build theirs from text only so that they run unattended.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
ConvertTo-SnmpUsmKey -Passphrase $passphrase
```

```Output
      Auth AuthKey
      ---- -------
HmacSha256 C053D90769E3867D14A70DE15F69BC2E500F77F5CEDC2CD8B32A8FB1B60A4DC6
```

The authentication key for a passphrase, under HMAC-SHA-256 when no protocol is named.

### EXAMPLE 2
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
$privacy = ConvertTo-SecureString -String 'priv-pass' -AsPlainText -Force
ConvertTo-SnmpUsmKey -Passphrase $passphrase -Auth HmacSha1 -Priv Aes128 -PrivPassphrase $privacy | Format-List
```

```Output
Auth    : HmacSha1
AuthKey : A41CC3E62D2E6C725FBD4A3CBD3E02D81DDB3916
Priv    : Aes128
PrivKey : FF5E085A0EA62531C893B91E7341EE760C10C5F6
```

An authentication key and a privacy key, each from its own passphrase.

### EXAMPLE 3
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
[pscustomobject]@{ Passphrase = $passphrase; Auth = 'HmacMd5' }, [pscustomobject]@{ Passphrase = $passphrase; Auth = 'HmacSha384' } | ConvertTo-SnmpUsmKey | Format-List
```

```Output
Auth    : HmacMd5
AuthKey : 2745D1907FDD0B07994B39D40CEFCC8F

Auth    : HmacSha384
AuthKey : C4161562E923745D03F406E7515C1537B2AC196081E0F21848BC552A9287421B8DF7E0257799A2D8D448C101D80A68DF
```

Rows from the pipeline bind by property name: the same passphrase gives a different key under each hash.

### EXAMPLE 4
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
$key = ConvertTo-SnmpUsmKey -Passphrase $passphrase -Auth HmacSha256 -Priv Aes128
$authKey = ConvertTo-SecureString -String $key.AuthKey -AsPlainText -Force
$privKey = ConvertTo-SecureString -String $key.PrivKey -AsPlainText -Force
Add-SnmpUser -Name monitor -Auth $key.Auth -AuthKey $authKey -Priv $key.Priv -PrivKey $privKey | Out-Null
(Get-FathomConfig).Options | Export-FathomConfig -Path ./with-user.yaml
Get-Content -Path ./with-user.yaml | Select-Object -First 8
```

```Output
Fathom:
  Security:
    Users:
    - Name: monitor
      Auth: HmacSha256
      AuthKey: '***'
      Priv: Aes128
      PrivKey: '***'
```

The keys as a user in the config's `Security:` section, with no passphrase in the config; written to a file, the keys are redacted like any other credential.

### EXAMPLE 5
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
ConvertTo-SnmpUsmKey -Passphrase $passphrase -Auth None
```

```Output
ConvertTo-SnmpUsmKey: noAuthNoPriv has no key to derive (Parameter 'protocol')
```

noAuthNoPriv has no key to derive, so `-Auth None` is refused.

## PARAMETERS

### -Passphrase
The authentication passphrase, as a secure string. From the pipeline it binds a secure string or a row's `Passphrase` property.

```yaml
Type: SecureString
Parameter Sets: (All)
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### -Auth
The authentication protocol whose hash expands the passphrase, by net-snmp's name or the enumeration's: `MD5` (`HmacMd5`), `SHA` (`HmacSha1`), `SHA-224` (`HmacSha224`), `SHA-256` (`HmacSha256`), `SHA-384` (`HmacSha384`) or `SHA-512` (`HmacSha512`), in any case. `None` is refused.

```yaml
Type: AuthProtocol
Parameter Sets: (All)
Aliases:
Accepted values: None, HmacMd5, HmacSha1, HmacSha224, HmacSha256, HmacSha384, HmacSha512

Required: False
Position: 1
Default value: HmacSha256
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Priv
The privacy protocol, when a privacy key is wanted too, by net-snmp's name or the enumeration's: `DES` (`Des`), `AES` (`Aes128`), `AES-192` (`Aes192`), `AES-256` (`Aes256`), `AES-192C` (`Aes192Reeder`) or `AES-256C` (`Aes256Reeder`), in any case. With `None`, the default, only the authentication key is emitted.

```yaml
Type: PrivProtocol
Parameter Sets: (All)
Aliases:
Accepted values: None, Des, Aes128, Aes192, Aes256, Aes192Reeder, Aes256Reeder

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -PrivPassphrase
The privacy passphrase, as a secure string. When not given, the authentication passphrase expands the privacy key too, as most deployments use one passphrase for both.

```yaml
Type: SecureString
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.Security.SecureString
The authentication passphrase.

### System.Management.Automation.PSObject
A row with a Passphrase property, and optionally Auth, Priv and PrivPassphrase.

## OUTPUTS

### Fathom.SnmpUsmKey
A PSObject: Auth, AuthKey, and with -Priv, Priv and PrivKey. The keys are uppercase hex.

## NOTES

The key is the credential: anyone who holds it authenticates as the user. Keep it where a password would be kept.

## RELATED LINKS

[Set-FathomConfig](Set-FathomConfig.md)

[Test-SnmpTarget](Test-SnmpTarget.md)

[about_Fathom](about_Fathom.md)
