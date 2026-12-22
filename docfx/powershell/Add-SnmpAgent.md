---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-SnmpAgent.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-SnmpAgent

## SYNOPSIS

Put an agent in the context: it serves from then on.

## SYNTAX

```
Add-SnmpAgent [-Name] <String> [-Bind <String>] [-Serves <String>] [-SecurityLevel <SnmpSecurityLevel>] [-WriteUsers <String[]>] [-Community <String>] [-WriteCommunity <String>] [-EngineIdFile <String>] [-EngineId <String>] [-Concurrency <Int32>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-SnmpAgent puts an agent in the context's `Agents` section, and the context binds it at once: a running context follows its configuration, so the agent answers from the moment the command returns and stops when Remove-SnmpAgent takes it out. What it serves is a recording (-Serves), where it listens is -Bind, and who may read and write it are its communities and -WriteUsers. An agent that cannot bind, its port taken or its recording unreadable, is an error, and the context is left as it was.

It serves v3 to the context's users (Add-SnmpUser) once it has an engine identity: -EngineIdFile mints one and keeps its count of starts, as RFC 3414 requires. -SecurityLevel is the least level it answers at, so an agent meant for v3 only says `AuthPriv` and v1 and v2c go unanswered.

The item it writes carries the EndPoint the agent answers at, which is how a port 0 bind is found again. A name already in the context is an error; Set-SnmpAgent changes one.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-SnmpSnapshot -Target core-1 -Subtree system -Path ./core-1.snmprec
$agent = Add-SnmpAgent -Name replay -Bind 127.0.0.1:0 -Serves ./core-1.snmprec -Community lab
Get-SnmpValue -Target $agent.EndPoint.ToString() -Community lab -Object sysName, sysLocation | Format-Table -Property Object, Value
```

```Output
Object        Value
------        -----
sysName.0     core-1
sysLocation.0 dc-a, rack 4
```

core-1's `system` group, recorded and served again as an agent of the session's own: a fixture for a script to read, on a free loopback port.

### EXAMPLE 2
```powershell
$auth = ConvertTo-SecureString -String 'auth-pass-2026' -AsPlainText -Force
$priv = ConvertTo-SecureString -String 'priv-pass-2026' -AsPlainText -Force
Add-SnmpUser -Name operator -Auth HmacSha256 -AuthPassword $auth -Priv Aes128 -PrivPassword $priv | Out-Null
$v3 = Add-SnmpAgent -Name replay-v3 -Bind 127.0.0.1:0 -Serves ./core-1.snmprec -EngineIdFile ./replay-v3.engine -SecurityLevel AuthPriv
Get-SnmpValue -Target $v3.EndPoint.ToString() -User operator -Object sysName | Format-Table -Property Object, Value
Get-SnmpValue -Target $v3.EndPoint.ToString() -Object sysName -Timeout 500ms -Retries 0 -ErrorAction SilentlyContinue -ErrorVariable silent
$silent.CategoryInfo.Category
```

```Output
Object    Value
------    -----
sysName.0 core-1

ConnectionError
```

The same recording served to the context's v3 user, signed and encrypted. A v2c read of it goes unanswered, because the agent's floor is AuthPriv.

## PARAMETERS

### -Name
The agent's name.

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

### -Bind
Where it listens: `host`, `host:port`, `[::]:161`; port 0 takes any free port, and the item's EndPoint says which. Port 161 when only a host is given. Required for a new agent.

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

### -Serves
What it serves: a recording in snmpsim's `.snmprec` format, as Export-SnmpSnapshot writes one, or a variable set saved as JSON. A relative path is taken from the current location and kept whole.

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

### -SecurityLevel
The least level it answers at. `AuthPriv` serves only signed and encrypted v3 requests and silences v1 and v2c; a v3 request below it is answered authorizationError. Every level when not given.

```yaml
Type: SnmpSecurityLevel
Parameter Sets: (All)
Aliases:
Accepted values: NoAuthNoPriv, AuthNoPriv, AuthPriv

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -WriteUsers
The USM users whose writes it applies, by name (Add-SnmpUser), as net-snmp's `rwuser`; every other user only reads. A list given is the whole list.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Community
The community that may read it; anyone when not given. Never bound from a piped item.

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

### -WriteCommunity
The community that may write it, and read it, as net-snmp's `rwcommunity`.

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

### -EngineIdFile
Where its engine identity is minted once and kept, with the count of its starts that v3's replay protection rests on. Serving v3 needs this or -EngineId.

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

### -EngineId
A fixed engine identity, as hex (`0x80001f88...`), instead of one minted in -EngineIdFile.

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

### -Concurrency
How many requests it may handle at once: 1 to 4096; the processor count when not given.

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

### -Context
The context to work in: one New-FathomContext made, or any other FathomContext. The session's context when not given. An item that carries a Context property binds it by name.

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

### System.String
An agent's name, from the Name property of a piped object.

## OUTPUTS

### Fathom.SnmpAgentOptions
The agent as the context holds it, its communities withheld, with its Name, the EndPoint it answers at, and the Context it lives in.

## NOTES

In a file, an agent is an entry under `Agents:` with the same words. In C#, `AddSnmpAgent` supplies what an agent serves in code.

## RELATED LINKS

[Get-SnmpAgent](Get-SnmpAgent.md)

[Set-SnmpAgent](Set-SnmpAgent.md)

[Remove-SnmpAgent](Remove-SnmpAgent.md)

[Export-SnmpSnapshot](Export-SnmpSnapshot.md)

[Add-SnmpUser](Add-SnmpUser.md)
