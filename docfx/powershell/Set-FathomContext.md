---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomContext.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomContext

## SYNOPSIS

Realise a configuration as the runspace's context, or write keys into the current one in place.

## SYNTAX

### Configuration (Default)
```
Set-FathomContext [[-Properties] <IConfiguration>] [-PassThru] [-Exchange <IDictionary>] [-Logging <IDictionary>]
 [-Security <IDictionary>] [-Mibs <IDictionary>] [-Identify <IDictionary>] [-Policies <IDictionary>]
 [-Environments <IDictionary>] [-Channels <IDictionary>] [-Receivers <IDictionary>] [-Agents <IDictionary>]
 [-Watches <IDictionary>] [-Sinks <IDictionary>] [-Api <IDictionary>] [<CommonParameters>]
```

### File
```
Set-FathomContext -Path <String> [-PassThru] [-Exchange <IDictionary>] [-Logging <IDictionary>]
 [-Security <IDictionary>] [-Mibs <IDictionary>] [-Identify <IDictionary>] [-Policies <IDictionary>]
 [-Environments <IDictionary>] [-Channels <IDictionary>] [-Receivers <IDictionary>] [-Agents <IDictionary>]
 [-Watches <IDictionary>] [-Sinks <IDictionary>] [-Api <IDictionary>] [<CommonParameters>]
```

### Json
```
Set-FathomContext -Json <String> [-PassThru] [-Exchange <IDictionary>] [-Logging <IDictionary>]
 [-Security <IDictionary>] [-Mibs <IDictionary>] [-Identify <IDictionary>] [-Policies <IDictionary>]
 [-Environments <IDictionary>] [-Channels <IDictionary>] [-Receivers <IDictionary>] [-Agents <IDictionary>]
 [-Watches <IDictionary>] [-Sinks <IDictionary>] [-Api <IDictionary>] [<CommonParameters>]
```

## DESCRIPTION

A runspace has one context (the SDK's FathomContext): the configuration, realised. Its environments of scopes and targets, the plane its `Watches:` section declares, its receivers, agents and channel profiles, its MIB. Set-FathomContext is how the configuration gets there.

Given a configuration, it becomes the runspace's context, started, and the previous context ends its polls and is disposed. The configuration is a hashtable through -Properties (the whole tree at once, the same tree a file holds), a configuration object from New-FathomConfiguration or Import-FathomConfiguration, a context through the pipeline, or a file through -Path: YAML or JSON with a `Fathom:` root, INI, a key-per-file directory, or a PowerShell data file (`.psd1`) holding the hashtable -Properties takes. A file is followed: save it, and the context's tree follows, the context object unchanged. A save that does not validate, or a file deleted or left without a `Fathom:` root, is not taken: the last good configuration stays live, `$ctx.ConfigurationError` names the reason (and the key), Get-FathomContext writes it as a warning, and the next good save is taken. A configuration that cannot start — a MIB module or directory that is not there, a v3 user nothing declares — ends the command with that reason, and the previous context stays the runspace's context, untouched.

Given only keys (-Environments, -Watches, -Security and the rest are the configuration's own top-level sections, offered by tab completion), the *current* context is written in place: the keys go into its configuration, validated as the configuration would then stand, and everything bound to it follows. `$ctx = Get-FathomContext; Set-FathomContext -Watches @{ ... }` leaves `$ctx` the same object, now with a plane. A key replaces that whole section and leaves the other sections as they were — on a context made from a hashtable or a configuration: the users a -Security key gives are the users, and nothing of the ones before stays. On a context that follows a file (-Path), a key is layered over the file instead: its named entries (an environment, a watch, a channel profile) are added to the file's section, and the file's own entries stay (see [step 9 of the guide](../articles/powershell/09-config-files.md)). A list is never layered item by item, because its items have no names to layer by: the list a key gives (a scope's Targets, Security's Users) is the whole list at that place, and the file's items there are hidden, so one item can never take another's words — or its credentials. Keys given beside a configuration apply to the new context the same way; a configuration piped in brings its own sections, so only the keys named on the command line are applied to it. A key the configuration does not have, or a value its validation refuses, is refused naming the key, and nothing changes.

The key parameters are dynamic: they are read from the shape the SDK generated for the configuration, so a section added to the configuration is a parameter, with completion, on the next build. Each takes a hashtable for its section; an interval inside one is written `'00:00:30'` or with its unit (`'30s'`, `'5m'`), as about_Fathom describes.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
```

The lab's own configuration, read from its file: from here on `core-1` and `core-2` are names every device cmdlet accepts.

### EXAMPLE 2
```powershell
$configuration = New-FathomConfiguration | Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-1 -Address 127.0.0.1:1161 | Out-Null
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-2 -Address 127.0.0.1:1162 | Out-Null
$configuration | Export-FathomConfiguration -Path ./fathom.yaml -IncludeSecret
Get-Content -Path ./fathom.yaml
Set-FathomContext -Properties $configuration
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:02
      Retries: 1
      Community: public
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2

Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
```

The same context without the file: the configuration's verbs write the lab's configuration, whose YAML is the tree `samples/Lab/lab.yaml` holds, and -Properties makes it the context.

### EXAMPLE 3
```powershell
Set-FathomContext -Watches @{ system = @{ Objects = @('sysName'); Interval = '1s' } }
(Get-FathomContext).Options.Watches.Keys
(Get-FathomContext).Environments.Targets.Name
```

```Output
system
core-1
core-2
```

A key alone writes the current context in place: the Watches section is added, the environments are as they were, and the plane starts.

### EXAMPLE 4
```powershell
$configuration = @{
    Environments = @{
        lab = @{
            Community = 'public'
            Timeout   = '2s'
            Scopes    = @{
                'dc-a' = @{
                    Targets = @(
                        @{ Name = 'core-1'; Address = '127.0.0.1:1161' }
                        @{ Name = 'core-2'; Address = '127.0.0.1:1162' }
                    )
                }
            }
        }
    }
    Watches      = @{ ports = @{ Objects = @('ifOperStatus'); Interval = '30s' } }
}
Set-FathomContext -Properties $configuration
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, EndPoint, Version, Community, Timeout, Retries
```

```Output
Name   EndPoint        Version Community Timeout  Retries
----   --------        ------- --------- -------  -------
core-1 127.0.0.1:1161     V2c ***       00:00:02       2
core-2 127.0.0.1:1162     V2c ***       00:00:02       2
```

The whole tree as a hashtable: a scope holding two targets, and a watch. It is a new configuration, so the context is a new one; the community renders as `***`.

### EXAMPLE 5
```powershell
Copy-Item -Path ./samples/Lab/lab.yaml -Destination ./fathom.yaml
Set-FathomContext -Path ./fathom.yaml
$ctx = Get-FathomContext
(Get-Content -Path ./fathom.yaml -Raw) -replace 'Timeout: 00:00:02', 'Timeout: 00:00:04' | Set-Content -Path ./fathom.yaml
$deadline = (Get-Date).AddSeconds(10)
while ($ctx['Environments:lab:Timeout'] -ne '00:00:04' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
$ctx['Environments:lab:Timeout']
[object]::ReferenceEquals($ctx, (Get-FathomContext))
```

```Output
00:00:04
True
```

A file is followed: the file is saved with a new timeout, and the same context reads it.

### EXAMPLE 6
```powershell
Set-FathomContext -Watches @{ system = @{ Objcets = 'sysName' } }
Set-FathomContext -Environments @{ lab = @{ Breaker = @{ FailureRatio = 1.5 } } }
```

```Output
Set-FathomContext: 'ErrorOnUnknownConfiguration' was set on the provided BinderOptions, but the following properties were not found on the instance of Fathom.FathomWatchOptions: 'Objcets'
Set-FathomContext: the Fathom configuration is not usable:
  • Fathom:Environments:lab:Breaker: FailureRatio: The field FathomBreakerOptions.FailureRatio must be between 0 and 1.
```

A typo in a key, and a value out of range, are each refused at Set-FathomContext, naming the key; the context is as it was.

### EXAMPLE 7
```powershell
Get-FathomContext | Set-FathomContext -Logging @{ Level = 'Warning' } -PassThru | ForEach-Object -Process { $_['Logging:Level']; $_.Environments.Targets.Name }
```

```Output
Warning
core-1
core-2
```

A context piped in is a configuration to build on: the new context starts from the current configuration with the keys applied, and -PassThru writes it to the pipeline.

### EXAMPLE 8
```powershell
Import-FathomConfiguration -Path ./samples/Lab/lab.yaml | Add-FathomWatch -Name system -Objects sysUpTime -Interval 1s | Set-FathomContext
Watch-SnmpValue -First 2 | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysUpTime                    3.04:05:06.00
core-2             sysUpTime                    3.04:05:06.00
```

A configuration object from the builder verbs, piped in: the file read, a watch added, and the context its plane reads from.

### EXAMPLE 9
```powershell
$json = @{ Environments = @{ lab = @{ Community = 'public'; Targets = @(@{ Name = 'core-2'; Address = '127.0.0.1:1162' }) } } } | ConvertTo-Json -Depth 8
Set-FathomContext -Json $json
Get-SnmpValue -Target core-2 -Object sysName | ForEach-Object -Process { [string]$_.Value }
```

```Output
core-2
```

JSON text sets the context as a file or a hashtable does: one more way into the same configuration.

## PARAMETERS

### -Properties
The configuration: a hashtable with every key of the `Fathom:` section (sections as nested hashtables, lists as arrays), a configuration object (FathomConfiguration, from New-FathomConfiguration, Import-FathomConfiguration or the builder verbs), or a context to build on. Values the shell wrapped are unwrapped on the way, and an interval written with its unit (`'30s'`) binds as that interval.

```yaml
Type: IConfiguration
Parameter Sets: Configuration
Aliases:

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### -Path
A file with a `Fathom:` root in any format .NET's configuration reads: YAML (`.yaml`, `.yml`), JSON, INI (`.ini`), or a key-per-file directory; or a PowerShell data file (`.psd1`) holding the hashtable -Properties takes, parsed and never run. Over it, as a host lays its own: the file's environment overlay beside it (`fathom.Production.yaml`), `Fathom__…` environment variables, and the credentials directory CREDENTIALS_DIRECTORY names. Every file is followed with the framework's own reload, so a save reaches the tree without a restart. From the pipeline it binds a file's FullName or PSPath.

```yaml
Type: String
Parameter Sets: File
Aliases: PSPath, FullName

Required: True
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Json
The configuration as JSON text: its own shape, as `Get-FathomConfiguration -AsHashtable | ConvertTo-Json` writes it, or a whole file's text with its `Fathom` root. It is read by the framework's JSON provider, once.

```yaml
Type: String
Parameter Sets: Json
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -PassThru
Also write the context to the pipeline. Without it the cmdlet writes nothing; Get-FathomContext returns the same object.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Exchange
The configuration's Exchange section, as a hashtable of its own keys: the socket set every channel shares, sized once when the sockets open. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Logging
The configuration's Logging section, as a hashtable of its own keys: the levels and the wire's trace buffer for the whole context, which an environment, scope or target may override. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Security
The configuration's Security section, as a hashtable of its own keys: the SNMPv3 USM users (Users) a target's User names, each with its protocols and its passphrases or keys. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Mibs
The configuration's Mibs section, as a hashtable of its own keys: the MIB directories, module files and compiled assemblies names resolve against, and whether MIB text is compiled. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Identify
The configuration's Identify section, as a hashtable of its own keys: when the tree asks its devices what they are, and how many LLDP hops it follows. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Policies
The configuration's Policies section, as a hashtable of keyed by policy name: what must hold wherever a node matches a policy or names it. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Environments
The configuration's Environments section, as a hashtable of keyed by environment name: the tree, an address space with its scopes and targets and how they are reached. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Channels
The configuration's Channels section, as a hashtable of keyed by channel name: named ways to reach a device, made on demand and never polled. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Receivers
The configuration's Receivers section, as a hashtable of keyed by receiver name: where traps and informs arrive. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Agents
The configuration's Agents section, as a hashtable of keyed by agent name: the agents this process serves. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Watches
The configuration's Watches section, as a hashtable of keyed by watch name: what to collect and how often, in force wherever a node assigns it. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Sinks
The configuration's Sinks section, as a hashtable of keyed by sink name: where the data goes. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Api
The configuration's Api section, as a hashtable of its own keys: where the context is served over HTTP. Given alone it writes the current context in place, replacing the section (over a followed file it layers by name, and a list is always whole); given beside -Properties or -Path it applies to the new context. The configuration reference of the documentation site says what the section holds.

```yaml
Type: IDictionary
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

### Fathom.FathomContext
A context to build on.

### Fathom.FathomConfiguration
A configuration object.

### System.Collections.Hashtable
The configuration.

## OUTPUTS

### Fathom.FathomContext
With -PassThru: the context that is now the runspace's.

## NOTES

A configuration can name an agent in its Agents section, say where it binds, and with `Serves` name a variable set saved as JSON (`SnmpVariableSet.ToJson`) for it to answer from; anything richer is supplied in code (`AddSnmpAgent`).

The configuration's Identify section is acted on when a context starts: a configuration that carries it identifies its targets, while `-Identify` written in place records the section without starting a pass (see Set-SnmpIdentify).

## RELATED LINKS

[Get-FathomContext](Get-FathomContext.md)

[Import-FathomConfiguration](Import-FathomConfiguration.md)

[Set-SnmpIdentify](Set-SnmpIdentify.md)

[about_Fathom](about_Fathom.md)
