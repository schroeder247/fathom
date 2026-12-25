---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Test-SnmpTarget.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Test-SnmpTarget

## SYNOPSIS

Is it there, and is it an agent: a ping, then one read.

## SYNTAX

```
Test-SnmpTarget [-Target] <Object> [-ThrottleLimit <int>] [-Community <string>] [-Timeout <timespan>] [-Retries <int>]
 [-Version <SnmpVersion>] [-User <string>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Test-SnmpTarget answers the first two questions about a device: a ping for the host (Reachable, PingRoundTrip), then one read of `sysName.0` through the config's channel factory for the agent (Answers, RoundTrip, SysName, UpTime). It emits one SnmpTargetProbe per target and never fails: a device that does not answer is the answer, carried in Answers = False and Error, so a probe over many targets reports each and keeps going. A device that answers sysUpTime with something that is no time has UpTime empty and the reason in Error.

The read speaks exactly as the config would — the same resolution, the same words, the same sockets — so a probe that answers means the config's polls will. Several targets piped in are probed side by side, at most -ThrottleLimit at once, and each probe names its Target, so sort when the order matters.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Test-SnmpTarget -Target core-1 | Format-List -Property Target, EndPoint, Reachable, Answers, SysName, UpTime, Error
```

```Output
Target    : core-1
EndPoint  : 127.0.0.1:1161
Reachable : True
Answers   : True
SysName   : core-1
UpTime    : 3.04:05:06
Error     :
```

core-1 is reachable and answering, and says what it calls itself and how long it has been up; the round trips are left out here because they differ run to run.

### EXAMPLE 2
```powershell
$probe = Test-SnmpTarget -Target core-2
[string]$probe.SysName
$probe.Answers -and $probe.UpTime -gt [timespan]::FromDays(1)
```

```Output
core-2
True
```

The probe's fields are typed: SysName is text and UpTime a timespan, so a script can test them directly.

### EXAMPLE 3
```powershell
Test-SnmpTarget -Target 127.0.0.1:1 -Timeout 1s | Format-List -Property Target, Reachable, Answers, Error
```

```Output
Target    : 127.0.0.1:1
Reachable : True
Answers   : False
Error     : '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A host that is up with nothing listening: the probe says so and does not fail.

### EXAMPLE 4
```powershell
(Get-FathomConfig).Environments | Test-SnmpTarget | Sort-Object -Property Target | Format-Table -Property Target, Reachable, Answers, SysName, Error
```

```Output
Target Reachable Answers SysName Error
------ --------- ------- ------- -----
core-1      True    True core-1
core-2      True    True core-2
```

Every target of the config, one line each, probed side by side and sorted by name.

### EXAMPLE 5
```powershell
Test-SnmpTarget -Target core-1 -Community private -Timeout 1s | Format-List -Property Target, Answers, Error
```

```Output
Target  : core-1
Answers : False
Error   : '127.0.0.1:1161' did not answer within 2s (2 attempts of 1s)
```

A wrong community is answered with silence, as the standard requires, so it reads like a dead agent; -Community and -Timeout beside a name override the config for this probe only.

### EXAMPLE 6
```powershell
Set-Content -Path ./hosts.csv -Value 'Name,Address', 'edge-1,127.0.0.1:1162', 'edge-9,127.0.0.1:1'
Import-Csv -Path ./hosts.csv | Test-SnmpTarget -Timeout 1s | Where-Object -Property Answers -Not | Format-Table -Property Target, Answers, Error
```

```Output
Target Answers Error
------ ------- -----
edge-9   False '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

Rows of a spreadsheet, each named by its Name column and reached at its Address: the hosts that do not answer are the list to chase.

## PARAMETERS

### -Retries
How many times a request is sent again after the first goes unanswered; 2 when not given, so a target that stays silent costs three timeouts. `-Retries 0` asks once. Beside a name in the config it overrides the config's retries for this call. A `Retries` column in piped rows binds to it.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 2
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Target
The device: a target's name in the config, or its path when more than one has the name (`lab/core-1`), several by a scope's path or a wildcard (`lab/dc-a`, `core-*`, `*` for all), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a node of the config's tree, an SnmpNeighbor, or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete.

```yaml
Type: Object
Parameter Sets: (All)
Aliases: ComputerName, Address, Name

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: True
```

### -Community
The community string, for an address given inline (`public` when not given); beside a name in the config it overrides the config's community for this probe.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: public
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Timeout
How long one exchange may take: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the config it overrides the config's timeout for this call.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases: TimeoutSeconds

Required: False
Position: Named
Default value: 00:00:05
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Version
The protocol version for this call: `V1`, `V2c` or `V3`. v2c when not given for an address; beside a name it overrides the config. A `Version` column in piped rows binds to it.

```yaml
Type: SnmpVersion
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -User
For SNMPv3: the name of a user the config declares (`Add-SnmpUser`). Naming one implies `-Version V3`; passphrases never travel as parameters. An unknown name is an error that lists the users the config knows.

```yaml
Type: String
Parameter Sets: (All)
Aliases: UserName

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -ThrottleLimit
How many targets to probe at once when several are piped in: 1 to 1024, 32 when not given. Two or more are probed side by side, and each probe says which target it came from.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 32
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

### System.String
A target's name or address.

### Fathom.Snmp.SnmpTarget
A target.

### Fathom.IFathomTargetNode
A node of the config's tree.

### Fathom.SnmpNeighbor
A neighbour another device heard: the device at the other end of the cable.

## OUTPUTS

### Fathom.SnmpTargetProbe
Target, EndPoint, Reachable, PingRoundTrip, Answers, RoundTrip, SysName, UpTime, Error.

## NOTES

The SDK's side is `SnmpProbe.ProbeAsync(target, factory)`, which returns the same SnmpTargetProbe. A ping that is not permitted, or a host that drops pings, reads as Reachable = False while the agent may still answer.

## RELATED LINKS

[Get-SnmpValue](Get-SnmpValue.md)

[Get-FathomConfig](Get-FathomConfig.md)

[about_Fathom](about_Fathom.md)
