---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomSink.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomSink

## SYNOPSIS

Put a sink in the config: where the samples the watches feed it go.

## SYNTAX

```
Add-FathomSink [-Name] <String> [[-Kind] <String>] [-Where <String>] [-Buffer <Int32>]
 [-Settings <Hashtable>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomSink puts a sink in the config: a kind of destination the host registered, configured by that kind's own -Settings. A sink is fed only by the watches that name it; one no watch feeds is a warning, not an error. The PowerShell module's host registers three kinds. `log` makes each sample a log record at the sink's Level, which reaches the shell's streams. `file` writes each as a line of JSON to its Path, where `{date}` is the day. `webhook` posts each alert the watches' -Rules raise and clear to its Url.

A sink the config already has is an error: Set-FathomSink changes it. Each noun cmdlet writes the config in place: the whole pipeline is one change, validated as the config would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$config` stays the same object. A config read from a file holds the change over the file until Save-FathomConfig writes it there. It hands back the item as the config now holds it, credentials withheld, with its Name and its Config, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSink -Name audit -Kind log -Settings @{ Level = 'Warning' } | Out-Null
Add-FathomWatch -Name names -Where 'Object.Name == "sysName.0"' -Sinks audit | Out-Null
Get-FathomConfig -Effective | Where-Object -Property Source -EQ 'set in place' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
```

```Output
Sinks:audit:Kind = log
Sinks:audit:Settings:Level = Warning
Watches:names:Sinks:0 = audit
Watches:names:Where = Object.Name == "sysName.0"

WARNING: Fathom:Sinks:audit: no watch feeds it, so it receives nothing; name it under Sinks: on the watch whose samples it is for
```

A sink, and the watch that feeds it.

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
The kind of destination, by the name the host registered it under (`log`, `file` and `webhook` in the PowerShell module). Required for a new sink.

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
Which of the samples the watches feed it the sink takes, as a condition over a sample. Every one when not given.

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
The kind's own words, as a hashtable; every value is written as text. `@{ Url = 'secret://vault/chat-webhook' }` for a webhook, `@{ Path = 'history-{date}.jsonl' }` for a file. `@{ Url = 'secret://vault/chat-webhook' }` for a webhook, `@{ Path = 'history-{date}.jsonl' }` for a file.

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
The sink as the config holds it, with its Name and Config.

## RELATED LINKS

[Get-FathomSink](Get-FathomSink.md)

[Set-FathomSink](Set-FathomSink.md)

[Remove-FathomSink](Remove-FathomSink.md)

[Add-FathomWatch](Add-FathomWatch.md)
