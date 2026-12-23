---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomSink.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomSink

## SYNOPSIS

Put a sink in the context: where the samples the watches feed it go.

## SYNTAX

```
Add-FathomSink [-Name] <String> [[-Kind] <String>] [-Where <String>] [-Buffer <Int32>]
 [-Settings <Hashtable>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomSink puts a sink in the context: a kind of destination the host registered, configured by that kind's own -Settings. A sink is fed only by the watches that name it; one no watch feeds is a warning, not an error. The PowerShell module's host registers `log`: each sample it takes is a log record at the sink's Level, which reaches the shell's streams.

A sink the context already has is an error: Set-FathomSink changes it. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSink -Name audit -Kind log -Settings @{ Level = 'Warning' } | Out-Null
Add-FathomWatch -Name names -Where 'Object.Name == "sysName.0"' -Sinks audit | Out-Null
Get-FathomConfiguration -Effective | Where-Object -Property Source -EQ 'set in place' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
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
The kind of destination, by the name the host registered it under (`log` in the PowerShell module). Required for a new sink.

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
The kind's own words, as a hashtable; every value is written as text.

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

### Fathom.FathomSinkOptions
The sink as the context holds it, with its Name and Context.

## RELATED LINKS

[Get-FathomSink](Get-FathomSink.md)

[Set-FathomSink](Set-FathomSink.md)

[Remove-FathomSink](Remove-FathomSink.md)

[Add-FathomWatch](Add-FathomWatch.md)
