---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Export-SnmpTemplate.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Export-SnmpTemplate

## SYNOPSIS

Walk a device and export what it implements as a Zabbix or Prometheus template, or project a scope of the config as one.

## SYNTAX

### Device (Default)
```
Export-SnmpTemplate [-Target] <Object> [[-Format] <string>] [-Subtree <string>] [-TemplateName <string>]
 [-Community <string>] [-Timeout <timespan>] [-Retries <int>] [-Version <SnmpVersion>] [-User <string>] [-Config <FathomHost>] [<CommonParameters>]
```

### Scope
```
Export-SnmpTemplate [[-Format] <string>] -Scope <string> [-Subtree <string>] [-TemplateName <string>]
 [-Community <string>] [-Timeout <timespan>] [-Retries <int>] [-Version <SnmpVersion>] [-User <string>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

With -Target, Export-SnmpTemplate walks -Subtree on the device (the whole of mib-2 when not given), keeps what the device actually answered, and writes it in the format -Format names: a Zabbix template (YAML the Zabbix importer accepts — items for the scalars, a discovery rule with item prototypes for each table) or a Prometheus snmp_exporter generator module (the OIDs to walk, with an ifDescr lookup for tables indexed by ifIndex). A Zabbix template's name is -TemplateName, or the target's own name; a Prometheus module's is -TemplateName, a target's name in the config, or else the device's own `sysName.0` (`fathom` when the walk did not read it) — never the address it was read at.

With -Scope, it walks nothing: it projects a scope of the config's tree (`lab`, `lab/dc-a`, `*`) from its config. As Zabbix, that is a host group per scope, a host per target, a template per variable pulled there (named `<TemplateName> - <variable>`, `Fathom - <variable>` when not given, a variable without a name going by its first object — cut by what each pulls, as Zabbix's own templates are, so a host links one per concern and devices sharing a variable share its template) and a trigger for each watch rule, in the template whose items it is about; an observed policy armed at a device is a trigger in the template whose items it is about, and adds its name to that template's (`Fathom - storage - drowning`). Each host defines the macros its interface uses — `{$SNMP_COMMUNITY}` (placeholder `public`), or for a v3 host `{$SNMPV3_AUTHPASS}`/`{$SNMPV3_PRIVPASS}` beside its security name, level and protocols — and never carries the config's secret; as Prometheus, one module (named -TemplateName, or the scope's name) walking what the variables pull. -Subtree, -Community, -Timeout, -Version and -User have no effect on a scope.

Either way the template is one string, the same on every run for the same input; pipe it to Set-Content. The exporters are the SDK's ZabbixTemplateExporter and PrometheusTemplateExporter; the same export from a variable set or a plan is the C# side of the documentation site.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-SnmpTemplate -Target core-1 -Format prometheus
```

```Output
modules:
  core-1:
    walk:
    - 1.3.6.1.2.1.1.1
    - 1.3.6.1.2.1.1.2
    - 1.3.6.1.2.1.1.3
    - 1.3.6.1.2.1.1.4
    - 1.3.6.1.2.1.1.5
    - 1.3.6.1.2.1.1.6
    - 1.3.6.1.2.1.1.7
    - 1.3.6.1.2.1.1.8
    - 1.3.6.1.2.1.1.9
    - 1.3.6.1.2.1.2.2
    - 1.3.6.1.2.1.4.35
    - 1.3.6.1.2.1.17.1.4
    - 1.3.6.1.2.1.17.4.3
    lookups:
    - source_indexes:
      - ifIndex
      lookup: ifDescr
```

The whole of mib-2 on core-1 as a snmp_exporter generator module: the system group, ifTable and the IP-MIB neighbour cache, the subtrees the switch answered.

### EXAMPLE 2
```powershell
$template = Export-SnmpTemplate -Target core-1 -Subtree system -TemplateName Lab
$template -split '\r?\n' | Select-Object -First 20
```

```Output
zabbix_export:
  version: "6.4"
  template_groups:
  - uuid: 4e6527b7d8214d7e92ebc09f6bbc44e9
    name: Templates/Fathom
  templates:
  - uuid: 989f503dc4164c93b463e47439faf1be
    template: Lab
    name: Lab
    groups:
    - name: Templates/Fathom
    items:
    - uuid: 1d5bfa84247d433aa16cf85f232ee9a9
      name: sysDescr
      type: SNMP_AGENT
      snmp_oid: 1.3.6.1.2.1.1.1.0
      key: sysDescr
      delay: 1m
      value_type: TEXT
    - uuid: cc7b22f5575f4105b611b46abc453756
```

The start of the system group as a Zabbix template: one item per scalar the device answered.

### EXAMPLE 3
```powershell
Export-SnmpTemplate -Target core-1 -TemplateName 'Lab switch' | Set-Content -Path ./lab-switch.yaml
Get-Content -Path ./lab-switch.yaml | Where-Object { $_ -match 'template:|key: \w+\.discovery' }
```

```Output
    template: Lab switch
      key: sysORTable.discovery
      key: ifTable.discovery
      key: ipNetToPhysicalTable.discovery
      key: dot1dBasePortTable.discovery
      key: dot1dTpFdbTable.discovery
```

The whole of mib-2 to a file the Zabbix importer reads, with a discovery rule for each table the switch holds.

### EXAMPLE 4
```powershell
Export-SnmpTemplate -Target 127.0.0.1:1 -Timeout 1s
```

```Output
Export-SnmpTemplate: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A device that does not answer is a non-terminating error, and no template is written.

### EXAMPLE 5
```powershell
$rule = @{ When = 'Object.Name == "ifOperStatus" && Value == 2'; Level = 'Warning'; Message = 'port is down' }
Set-FathomScope -Environment lab -Path dc-a -Variables ifTable -Interval 30s | Out-Null
Add-FathomWatch -Name ports -Rules $rule | Out-Null
(Export-SnmpTemplate -Scope lab -TemplateName Lab) -split '\r?\n' | Where-Object { $_ -match '^\s*(- host|template:|expression|name: port)' }
```

```Output
    template: Lab - ifTable
        expression: last(/Lab - ifTable/ifOperStatus[{#SNMPINDEX}])=2
        name: port is down ({#SNMPINDEX})
  - host: core-1
  - host: core-2
```

The lab projected: a host per switch, a template for the variable the scope pulls, and the watch's rule as a trigger prototype in the template whose items it is about.

### EXAMPLE 6
```powershell
Export-SnmpTemplate -Scope lab -Format prometheus
```

```Output
modules:
  lab:
    walk:
    - 1.3.6.1.2.1.2.2
    lookups:
    - source_indexes:
      - ifIndex
      lookup: ifDescr
```

The same scope as one snmp_exporter module, named after the scope, walking what its variables pull.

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
The device: a target's name in the config, or its path when more than one has the name (`lab/core-1`), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a node of the config's tree, an SnmpNeighbor, or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete.

```yaml
Type: Object
Parameter Sets: Device
Aliases: ComputerName, Address, Name

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### -Scope
A scope of the config to project instead of a device to walk: a path in the config's tree from an environment down — `lab`, `lab/dc-a` — or `*` for the whole config. A path the config does not hold is an error that names the environments it declares.

```yaml
Type: String
Parameter Sets: Scope
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Format
Which format: `zabbix` or `prometheus`. The exporters name themselves, so this is what they answer to.

```yaml
Type: String
Parameter Sets: (All)
Aliases:
Accepted values: zabbix, prometheus

Required: False
Position: 1
Default value: zabbix
Accept pipeline input: False
Accept wildcard characters: False
```

### -Subtree
The subtree to walk on a device: a MIB name or a dotted OID; names tab-complete. The whole of mib-2 when not given. No effect with -Scope.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 1.3.6.1.2.1
Accept pipeline input: False
Accept wildcard characters: False
```

### -TemplateName
What to call the template. For a device, the target's own name when not given. For a scope, the prefix of each variable's Zabbix template (`Fathom` when not given) or the Prometheus module's name (the scope's name when not given).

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

### -Community
The community string, for an address given inline (`public` when not given); beside a name in the config it overrides the config's community for this walk. No effect with -Scope.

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
How long one exchange of the walk may take: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the config it overrides the config's timeout for this call. No effect with -Scope.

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
The protocol version for the walk: `V1`, `V2c` or `V3`. v2c when not given for an address; beside a name it overrides the config. A `Version` column in piped rows binds to it. No effect with -Scope.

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
For SNMPv3: the name of a user the config declares (`Add-SnmpUser`). Naming one implies `-Version V3`; passphrases never travel as parameters. An unknown name is an error that lists the users the config knows. No effect with -Scope.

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

### System.String
The template document.

## NOTES

For a device the SDK's side is `channel.GetSubtreeAsync(subtree, mib)` and then `exporter.Export(set, mib)`; for a scope it is `exporter.Export(scope, $config.Options, mib)`, with `new ZabbixTemplateExporter(name)` or `new PrometheusTemplateExporter(name)` as the exporter.

## RELATED LINKS

[Invoke-SnmpWalk](Invoke-SnmpWalk.md)

[about_Fathom](about_Fathom.md)
