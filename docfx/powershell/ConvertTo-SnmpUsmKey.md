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

RFC 3414 §2.6 expands an SNMPv3 passphrase to a key before any engine is involved. That key authenticates as the user against every engine, and it is not the words somebody typed and may have typed elsewhere too, so it is what a secret store should hold. ConvertTo-SnmpUsmKey computes it, offline: it sends nothing and needs no context.

It emits one object per passphrase: Auth and AuthKey, the key as hex, and, when -Priv names a privacy protocol, Priv and PrivKey. A key is a passphrase's equal, so the screen never shows one: the view says which keys there are and how long, and the object holds them for the file or vault they go to (`$key.AuthKey`, `Select-Object AuthKey, PrivKey`). The names are the ones a user in the configuration's `Security:` section takes (`AuthKey`, `PrivKey`), and the directory's `fathomAuthKey` holds the same hex, so no passphrase is written anywhere. The privacy key is expanded under the authentication protocol's hash, as RFC 3414 specifies; the privacy protocol only says how long the localized key must be.

A passphrase is a secure string, never text on the command line, where the shell's history and a transcript keep what was typed: take it with `Read-Host -AsSecureString` or from a vault. The examples below build theirs from text only so that they run unattended.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
$key = ConvertTo-SnmpUsmKey -Passphrase $passphrase
$key
$key.AuthKey
```

```Output
Auth         Priv     Keys
----         ----     ----
HmacSha256            AuthKey (32 bytes, withheld)
C053D90769E3867D14A70DE15F69BC2E500F77F5CEDC2CD8B32A8FB1B60A4DC6
```

The authentication key for a passphrase, under HMAC-SHA-256 when no protocol is named: withheld from the screen, and read from the object.

### EXAMPLE 2
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
$privacy = ConvertTo-SecureString -String 'priv-pass' -AsPlainText -Force
ConvertTo-SnmpUsmKey -Passphrase $passphrase -Auth HmacSha1 -Priv Aes128 -PrivPassphrase $privacy | Format-List
```

```Output
Auth : HmacSha1
Priv : Aes128
Keys : AuthKey (20 bytes, withheld), PrivKey (20 bytes, withheld)
```

An authentication key and a privacy key, each from its own passphrase.

### EXAMPLE 3
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
[pscustomobject]@{ Passphrase = $passphrase; Auth = 'HmacMd5' }, [pscustomobject]@{ Passphrase = $passphrase; Auth = 'HmacSha384' } | ConvertTo-SnmpUsmKey | Format-List
```

```Output
Auth : HmacMd5
Priv :
Keys : AuthKey (16 bytes, withheld)

Auth : HmacSha384
Priv :
Keys : AuthKey (48 bytes, withheld)
```

Rows from the pipeline bind by property name: the same passphrase gives a different key under each hash.

### EXAMPLE 4
```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
$key = ConvertTo-SnmpUsmKey -Passphrase $passphrase -Auth HmacSha256 -Priv Aes128
$user = @{ Name = 'monitor'; Auth = [string]$key.Auth; AuthKey = $key.AuthKey; Priv = [string]$key.Priv; PrivKey = $key.PrivKey }
Set-FathomContext -Security @{ Users = @($user) }
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./with-user.yaml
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

The keys as a user in the context's `Security:` section, with no passphrase in the configuration; written to a file, the keys are redacted like any other credential.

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
The authentication protocol whose hash expands the passphrase, by net-snmp's name or the enumeration's: `MD5` (`HmacMd5`), `SHA` (`HmacSha1`), `SHA-256` (`HmacSha256`), `SHA-384` (`HmacSha384`) or `SHA-512` (`HmacSha512`), in any case. `None` is refused.

```yaml
Type: AuthProtocol
Parameter Sets: (All)
Aliases:
Accepted values: None, HmacMd5, HmacSha1, HmacSha256, HmacSha384, HmacSha512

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

### System.String
The passphrase.

### System.Management.Automation.PSObject
A row with a Passphrase property, and optionally Auth, Priv and PrivPassphrase.

## OUTPUTS

### Fathom.SnmpUsmKey
A PSObject: Auth, AuthKey, and with -Priv, Priv and PrivKey. The keys are uppercase hex, on the object and never in its view.

## NOTES

The key is the credential: anyone who holds it authenticates as the user. Keep it where a password would be kept.

## RELATED LINKS

[Set-FathomContext](Set-FathomContext.md)

[Test-SnmpTarget](Test-SnmpTarget.md)

[about_Fathom](about_Fathom.md)
