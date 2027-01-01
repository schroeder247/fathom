---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Watch-SnmpValue.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Watch-SnmpValue

## SYNOPSIS

Values as they are read, live, until stopped: a device's objects at an interval you give, or everything the config's variables pull.

## SYNTAX

### Plane (Default)
```
Watch-SnmpValue [[-Where] <String>] [-Watch <String>] [-First <Int32>] [-Config <FathomHost>] [<CommonParameters>]
```

### Target
```
Watch-SnmpValue -Target <String> [-Object] <String[]> [-Interval <TimeSpan>] [-Community <String>] [-Where <String>]
 [-First <Int32>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

With -Target, Watch-SnmpValue reads the objects you name from a device, a scope or an address, now and at every -Interval, with nothing written in the config first. A device that does not answer is a sample whose Failure says so, and the watch goes on until it is back.

Without -Target, Watch-SnmpValue reads the config's plane: the one observation of everything the config's variables pull, started with the config and shared by every reader. It emits each SnmpVariableSample as it arrives (Target, Object, Value, At, and the Scope and Environment it came from) and keeps going until it is stopped: Ctrl+C, -First, or a downstream `Select-Object -First`. It sends no request of its own; what is polled, and how often, is what the variables say (`Variables:` on an environment, scope or target).

-Watch reads one of the config's watches instead of the whole plane: only the samples that watch lets through. -Where filters the samples with a predicate over the sample, a scriptblock (`{ $_.Target -eq 'core-1' }`, `{ $_.Value -eq 'down' }`, `{ $_.Object.Name -like 'ifOper*' }`) or the same predicate as the config stores it (`'Target == "core-1"'`), compiled once and applied in the plane, before a sample reaches the pipeline. A scriptblock says what the grammar can: members of `$_` and their methods, -eq -ne -gt -ge -lt -le, -like with `word*`, `*word` or `*word*`, -in and -contains, -and -or -not, literals, and your variables, read once when the cmdlet runs; anything else is refused naming the part. A value compared with a word is compared by its label (`{ $_.Value -eq 'down' }`). Text compares as the shell compares it: -eq, -ne, -like and -in ignore case, and -ceq, -cne, -clike and -cin tell case apart. Piping to Where-Object is the shell's own way and needs none of this; -Where filters before the shell sees a sample.

While it waits for the next sample, Watch-SnmpValue writes what the config logs to its own streams as it arrives: a watch's rule (`Rules = @( @{ When = ...; Level = 'Warning'; Message = ... } )`) that becomes true is a warning record, and another when it is over, a `log` sink's sample at Information an information record, a poll that failed a warning. What the config's Logging section filters out is not written; about_Fathom (WHAT THE CONFIG LOGS) has the whole mapping.

A config that pulls nothing has no plane, and Watch-SnmpValue says so. Give a level a variable first: -Variables on Add- or Set-FathomEnvironment, Add- or Set-FathomScope, or Add- or Set-SnmpTarget, or `Variables:` in the file.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomEnvironment -Name lab -Interval 1s -Variables sysName | Out-Null
Watch-SnmpValue -First 2 | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-2             sysName.0                    core-2
```

A variable written into the lab's environment, then the first two samples the plane produces, one from each switch (sorted, since which arrives first varies).

### EXAMPLE 2
```powershell
Set-FathomEnvironment -Name lab -Interval 1s -Variables ifOperStatus | Out-Null
Watch-SnmpValue -Where { $_.Value -eq 'down' } -First 1 | Format-Table -Property Target, Object, Value
```

```Output
Target Object         Value
------ ------         -----
core-1 ifOperStatus.2 down
```

Only the samples that match: a port whose ifOperStatus is down. The scriptblock is stored as `string.Equals(Text, "down", StringComparison.OrdinalIgnoreCase)`, the value by its label; `{ $_.Value -eq 2 }` says the same by number.

### EXAMPLE 3
```powershell
(Get-FathomConfig).Options.Environments['lab'].Variables.Objects
Watch-SnmpValue -Where { $_.Target -eq 'core-2' -and $_.Object.Name -eq 'ifOperStatus.2' } -First 1 | ForEach-Object -Process { '{0} {1} is {2}' -f $_.Target, $_.Object.Name, $_.Value }
```

```Output
ifOperStatus
core-2 ifOperStatus.2 is up
```

A list written in place is the whole list at that place, so the lab now pulls ifOperStatus alone; the predicate picks one object on one switch.

### EXAMPLE 4
```powershell
$rule = @{ When = { $_.Value -eq 'down' }; Level = 'Warning'; Message = 'port 2 is down' }
Add-FathomWatch -Name ports -Where { $_.Object.Name -eq 'ifOperStatus.2' } -Rules $rule | Out-Null
$samples = Watch-SnmpValue -Watch ports -Where { $_.Target -eq 'core-1' } -First 3 -WarningVariable fired -WarningAction SilentlyContinue
$fired[0].Message
```

```Output
port 2 is down: lab/dc-a/core-1 ifOperStatus.2 = 2 at 2026-12-23T14:23:05.3928299+00:00
```

A rule on a watch, read through that watch. core-1's port 2 is down, so the rule says so at the first sample, and not again in this session while it stays down (`Repeat = '0s'` on the rule says it at every sample); it is a warning of Watch-SnmpValue, and at the prompt it shows as WARNING: beside the samples. Here it is collected with -WarningVariable instead: the rule's message, then where the sample came from, the object, the value and when.

### EXAMPLE 5
```powershell
Watch-SnmpValue -Where 'Name == "core-1"' -First 1
```

```Output
Watch-SnmpValue: 'Name == "core-1"' is not a predicate over a sample: No property or field 'Name' exists in type 'SnmpVariableSample' (Parameter 'predicate')
```

A predicate that does not compile over a sample is refused before anything is read, naming what it could not find. Text is the grammar as the config stores it, for whoever writes it directly.

### EXAMPLE 6
```powershell
Set-FathomConfig -Path ./samples/Lab/lab.yaml
Watch-SnmpValue -First 1
```

```Output
Watch-SnmpValue: the config pulls nothing: give a level or target a variable (-Variables, or Variables: in the config) before watching its values
```

The lab's config pulls nothing, so its config has no plane to read.

### EXAMPLE 7
```powershell
Set-FathomEnvironment -Name lab -Variables sysName -Interval 1s | Out-Null
Save-FathomConfig -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
Set-FathomConfig -Path ./fathom.yaml
Watch-SnmpValue -First 2 | Sort-Object -Property Target
```

```Output
Fathom:
  Environments:
    lab:
      Community: public
      Timeout: 00:00:02
      Retries: 1
      Interval: 00:00:01
      Variables:
      - Name: sysName
        Objects:
        - sysName
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162

Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-2             sysName.0                    core-2
```

The variable of Example 1 as a file says it: the lab's environment with a `Variables:` list, and the config that follows the file has a plane to read.

### EXAMPLE 8
```powershell
Watch-SnmpValue -Target core-1 -Object ifOperStatus -Interval 1s -First 2
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             ifOperStatus.1               up
core-1             ifOperStatus.2               down
```

A quick look at one device: both its ports, read every second until -First has been reached.

### EXAMPLE 9
```powershell
Watch-SnmpValue -Target 127.0.0.1:1161 -Object ifOperStatus, sysName -Where { $_.Value -eq 'down' } -Interval 1s -First 1 | ForEach-Object -Process { "$($_.Object.Name) is $($_.Value)" }
```

```Output
ifOperStatus.2 is down
```

An address the config does not know, several objects read together, and only the samples a predicate lets through.

## PARAMETERS

### -Target
What to watch without a word of it in the config: a target's name (`core-1`), a scope's path or a wildcard (`lab/dc-a`, `core-*`, `*`), or an address (`host`, `host:port`). Names tab-complete.

```yaml
Type: String
Parameter Sets: Target
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Object
The objects to read, by name or OID: scalars, instances, columns or tables (`sysUpTime`, `ifOperStatus.2`, `ifHCInOctets`). Tab-completes from the config's MIB.

```yaml
Type: String[]
Parameter Sets: Target
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Interval
How often to read them: seconds (`5`), or with a unit (`500ms`, `1m`).

```yaml
Type: TimeSpan
Parameter Sets: Target
Aliases:

Required: False
Position: Named
Default value: 5s
Accept pipeline input: False
Accept wildcard characters: False
```

### -Community
The community string, for an address given here. A name in the config is read with the config's words.

```yaml
Type: String
Parameter Sets: Target
Aliases:

Required: False
Position: Named
Default value: public
Accept pipeline input: False
Accept wildcard characters: False
```

### -Where
Which samples to emit, as a predicate over the sample: a scriptblock over `$_` (`{ $_.Target -eq 'core-1' -and $_.Value -gt 90 }`), written as the plane's grammar before it runs, or that grammar as text: the sample's members (`Target`, `Scope`, `Environment`, `Object.Name`, `Value`, `Text`, `At`, `Tag("role")`) and their methods, joined with `&&` and `||`. Every sample when not given.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 0 (named with -Target)
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Watch
The config's watch to read, by name (tab-completes from the config): only the samples its condition lets through. A name the config does not declare is refused, naming the watches it has. The whole plane when not given.

```yaml
Type: String
Parameter Sets: Plane
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -First
Stop after this many samples. When not given, the cmdlet emits samples until it is stopped.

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

### -Config
The config to work in: one New-FathomConfig made, or any other FathomHost. The session's config when not given. An item that carries a Config property binds it by name.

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

### Fathom.SnmpVariableSample
One sample per object per poll, as the plane produces it.

## NOTES

The plane is hot: a reader sees the samples produced after it attaches, not the ones before. The latest sample of every object is on the plane itself, `(Get-FathomConfig).Plane.Current`, and what the polls know about themselves is `(Get-FathomConfig).Status`.

## RELATED LINKS

[Set-FathomConfig](Set-FathomConfig.md)

[Get-FathomConfig](Get-FathomConfig.md)

[Get-SnmpValue](Get-SnmpValue.md)

[about_Fathom](about_Fathom.md)
