---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomSink.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomSink

## SYNOPSIS

Change a sink: the words given, over what it said.

## SYNTAX

```
Set-FathomSink [-Name] <String> [[-Kind] <String>] [-Where <String>] [-Buffer <Int32>]
 [-Settings <Hashtable>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Set-FathomSink says the words given on a sink the config has; a word not given is left as it was, and -Settings given is the whole set. A sink the config does not have is an error.

Each noun cmdlet writes the config in place: the whole pipeline is one change, validated as the config would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$config` stays the same object. A config read from a file holds the change over the file until Save-FathomConfig writes it there. It hands back the item as the config now holds it, credentials withheld, with its Name and its Config, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSink -Name audit -Kind log | Out-Null
Set-FathomSink -Name audit -Settings @{ Level = 'Error' } | Format-List -Property Name, Kind, Settings
```

```Output
Name     : audit
Kind     : log
Settings : {[Level, Error]}


WARNING: Fathom:Sinks:audit: no watch feeds it, so it receives nothing; name it under Sinks: on the watch whose samples it is for
```

The sink now logs at Error.

## PARAMETERS

### -Name
The sink's name: its key under `Sinks:`, and what a watch's -Sinks names.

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
The kind of destination, by the name the host registered it under (`log`, `file` and `webhook` in the PowerShell module). Not given: left as it was.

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

### -Where
Which of the samples the watches feed it the sink takes, as a condition over a sample. Every one when not given. Not given: left as it was.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Buffer
How many samples may wait for the sink while it is busy: 1,048,576 when not given. A full buffer gives its oldest sample up to the newest, and says so; the polls never wait.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Settings
The kind's own words, as a hashtable; every value is written as text. `@{ Url = 'secret://vault/chat-webhook' }` for a webhook, `@{ Path = 'history-{date}.jsonl' }` for a file. Given, they are the whole set.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### None

## OUTPUTS

### Fathom.FathomSinkOptions
The sink as the config holds it.

## RELATED LINKS

[Get-FathomSink](Get-FathomSink.md)

[Add-FathomSink](Add-FathomSink.md)

[Remove-FathomSink](Remove-FathomSink.md)
