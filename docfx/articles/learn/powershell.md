<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# Learn Fathom for PowerShell

This path takes an administrator from reading a device at the prompt to configurations kept in files and scripts that
run on a schedule with no one at the keyboard. It has six levels, and each builds on the ones before it. You don't need
to know C#: every page and section it sends you to is written for PowerShell, and every solution below is run against
the lab on every build, so what it prints is what you'll see.

> [!NOTE]
> Working in Bash or cmd rather than PowerShell? [The CLI path](cli.md) teaches the same tasks as `fathom` commands.

| Level | Stage | When you finish it, you can |
| --- | --- | --- |
| [1. Read a device](#level-1-read-a-device) | Beginner | Find a cmdlet and its examples, read objects from a device, look inside what comes back, and handle a device that doesn't answer |
| [2. Walks, tables, and the MIB](#level-2-walks-tables-and-the-mib) | Beginner | Read subtrees and tables, sort, filter, group and export them with the shell's own cmdlets, and ask the MIB what an object is |
| [3. Work from a configuration](#level-3-work-from-a-configuration) | Intermediate | Build a configuration with cmdlets, keep it in a file, read a whole environment at once, and find where each setting came from |
| [4. Write and secure](#level-4-write-and-secure) | Intermediate | Preview and make a write, and keep communities and passphrases out of scripts, history and transcripts |
| [5. Watching, maps, and templates](#level-5-watching-maps-and-templates) | Advanced | Poll on an interval, find what changed, map devices and cables, and export a Zabbix template |
| [6. Run unattended](#level-6-run-unattended) | Advanced | Write a script that reports by exit code, handles each device's failure, reads secrets from a vault or files, and runs on a schedule |

Each level has the same parts:

- **What you'll learn:** the skills the level adds.
- **Read:** the pages, sections and help topics to read, in order.
- **Try it:** exercises to run against [the lab](lab.md), each with a solution to compare yours with.
- **Check yourself:** what you should be able to do before you move on.

## Before you start

- You use PowerShell: variables, the pipeline, `Get-Help`, and `-WhatIf`.
- You have PowerShell 7.6 or later, and the module: from a release, as [Install](../get-started/install.md#install-from-a-release)
  shows, or built from a checkout, as [step 0](../powershell/00-install-and-lab-agent.md) shows.
- [The lab](lab.md) is running.
- Know `snmpget` and `snmpwalk`? Read [Coming from Net-SNMP](coming-from-net-snmp.md). New to SNMP? Read
  [SNMP and Fathom, in plain words](snmp-and-fathom.md).

The solutions below start from a context set to the lab, from the repository's root:

<!-- not run: the examples already run in a context set to the lab -->
```powershell
Import-Module -Name Fathom.Snmp
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

> [!TIP]
> Every cmdlet has worked examples: `Get-Help -Name Get-SnmpValue -Examples`. The rules every cmdlet shares are a help
> topic too, `Get-Help -Name about_Fathom`. This path links to the same text on the web, so you can read it before you
> install.

## Level 1: Read a device

**Stage:** Beginner. **Before it:** [Before you start](#before-you-start).

### What you'll learn

- Find the module's cmdlets, and each one's parameters and examples, from the prompt.
- Read one object, or several in one request, by name, from a device the context names or from an address.
- Look inside what a read returns with `Get-Member`, and cast a value to a number, a string or a time.
- Read a failure: which kind it was, and why one dead device doesn't end a run.

### Read

1. [Quickstart: PowerShell](../get-started/quickstart-powershell.md), end to end.
2. [0. Install and start the lab](../powershell/00-install-and-lab-agent.md) and [1. Read a device](../powershell/01-read-a-device.md).
3. [about_Fathom](../../powershell/about_Fathom.md): [Which target a call addresses](../../powershell/about_Fathom.md#which-target-a-call-addresses)
   and [Errors](../../powershell/about_Fathom.md#errors).
4. Skim the [cmdlet reference](../../powershell/Fathom.md), to see what there is.

### Try it

**Exercise 1.1: Find the cmdlets for values.** Which cmdlets work with values, and where are the examples of the one
that reads them?

<details>
<summary>Solution</summary>

Every cmdlet is a verb and a noun, so asking by noun finds the family:

```powershell
Get-Command -Module Fathom.Snmp -Noun SnmpValue | Select-Object -ExpandProperty Name
```

```Output
Get-SnmpValue
Set-SnmpValue
Watch-SnmpValue
```

`Get-Help -Name Get-SnmpValue -Examples` shows the examples. The [cmdlet reference](../../powershell/Get-SnmpValue.md)
has the same text on the web.

</details>

**Exercise 1.2: Read core-2.** Read `core-2`'s name, location and uptime in one request.

<details>
<summary>Solution</summary>

```powershell
Get-SnmpValue -Target core-2 -Object sysName, sysLocation, sysUpTime
```

```Output
Target             Object                       Value
------             ------                       -----
core-2             sysName                      core-2
core-2             sysLocation                  dc-a, rack 5
core-2             sysUpTime                    3.04:05:06.00
```

`core-2` is a name the context's configuration declares. An address works too: `-Target 127.0.0.1:1162`.

</details>

**Exercise 1.3: Look inside a sample.** What does a read return? List its properties, then print how many days
`core-1` has been up.

<details>
<summary>Solution</summary>

```powershell
Get-SnmpValue -Target core-1 -Object sysUpTime | Get-Member -MemberType Properties | Select-Object -ExpandProperty Name
([timespan](Get-SnmpValue -Target core-1 -Object sysUpTime).Value).Days
```

```Output
Raw
Text
Value
At
Definition
DiscontinuityAt
Environment
Failure
Object
Scope
Target
Oid
3
```

A read returns a sample. `Value` is what you compare, sort and sum: a number, a label such as `up`, a time, or text.
`Text` is the value as the screen shows it, and `Raw` as the agent sent it. `Oid` is the numeric address it was read
at, for a script or another tool: the screen shows the name instead. Cast `Value` to the type a script needs:
`[string]`, `[long]` or `[timespan]`.

</details>

**Exercise 1.4: Fail on purpose.** Read `sysName` from `127.0.0.1:9`, where nothing answers, waiting one second. Make
the failure stop the command, and print which kind of failure it was.

<details>
<summary>Solution</summary>

```powershell
try { Get-SnmpValue -Target 127.0.0.1:9 -Object sysName -Timeout 1s -ErrorAction Stop }
catch { $_.FullyQualifiedErrorId }
```

```Output
SnmpNoAnswer,Fathom.PowerShell.GetSnmpValueCommand
```

A device that doesn't answer is a non-terminating error, so a run over a hundred devices goes on past one that's dark.
`-ErrorAction Stop` makes it stop, and the id says which kind it was: [Errors](../../powershell/about_Fathom.md#errors)
lists them.

</details>

### Check yourself

- You can find any cmdlet's parameters and examples without leaving the shell.
- You can read any object from any device, by the name the context gives it or by its address.
- You know a failed read is non-terminating, and how to make it stop a script when you want it to.

## Level 2: Walks, tables, and the MIB

**Stage:** Beginner. **Before it:** level 1.

### What you'll learn

- Walk a subtree, and stop the walk at the device by taking only what you need.
- Read a table as rows, and read the same table from every device at once.
- Sort, filter, group and export with `Sort-Object`, `Where-Object`, `Group-Object` and `Export-Csv`: filter left, format
  right.
- Ask the MIB what an object is, and turn names into OIDs and back, with no device asked.

### Read

1. [2. Walk and read tables](../powershell/02-walks-and-tables.md) and [7. Explore the MIB](../powershell/07-explore-the-mib.md).
2. The [PowerShell cookbook](../powershell/cookbook.md), recipes 5 to 10, 14 and 15.

### Try it

**Exercise 2.1: The busiest port.** Which port in the whole lab has received the most octets?

<details>
<summary>Solution</summary>

```powershell
(Get-FathomContext).Environments | Get-SnmpTable -Table ifTable | Sort-Object -Property ifInOctets -Descending | Select-Object -First 1 -Property Target, ifDescr, ifInOctets
```

```Output
Target IfDescr  IfInOctets
------ -------  ----------
core-2 Gi1/0/24 7340032
```

The context's tree, piped into a read, reads every target beneath it.

</details>

**Exercise 2.2: Count what's up.** How many ports are up on each switch?

<details>
<summary>Solution</summary>

```powershell
(Get-FathomContext).Environments | Get-SnmpTable -Table ifTable | Where-Object -Property ifOperStatus -EQ -Value up | Group-Object -Property Target | Sort-Object -Property Name | Select-Object -Property Name, Count
```

```Output
Name   Count
----   -----
core-1     1
core-2     2
```

`ifOperStatus` is an enumeration, and it compares with its name: `up`, `down`.

</details>

**Exercise 2.3: Hand the ports to a spreadsheet.** Save every port's switch, description and status as `ports.csv`.

<details>
<summary>Solution</summary>

```powershell
(Get-FathomContext).Environments | Get-SnmpTable -Table ifTable | Sort-Object -Property Target, ifDescr | Select-Object -Property Target, ifDescr, ifOperStatus | Export-Csv -Path ./ports.csv
Get-Content -Path ./ports.csv
```

```Output
"Target","IfDescr","IfOperStatus"
"core-1","Gi1/0/1","Up"
"core-1","Gi1/0/2","Down"
"core-2","Gi1/0/23","Up"
"core-2","Gi1/0/24","Up"
```

`Select-Object` picks the columns before `Export-Csv` writes them. `Format-Table` would make text a file can't use, so it
only ever goes last, for the screen.

</details>

**Exercise 2.4: Ask the MIB.** What values may `ifAdminStatus` take, and may it be written? What is
`1.3.6.1.2.1.1.6.0`?

<details>
<summary>Solution</summary>

```powershell
Get-SnmpMibNode -Name ifAdminStatus | Format-List -Property Name, Kind, Access, @{ Name = 'Values'; Expression = { $_.Enumeration.Name -join ', ' } }
Resolve-SnmpName -Name 1.3.6.1.2.1.1.6.0
```

```Output
Name   : ifAdminStatus
Kind   : Column
Access : ReadWrite
Values : up, down, testing

sysLocation.0
```

Neither cmdlet sends anything: the MIB answers.

</details>

**Exercise 2.5: Stop a walk early.** Read only the first three objects of `core-1`'s `system` group.

<details>
<summary>Solution</summary>

```powershell
Invoke-SnmpWalk -Target core-1 -Subtree system | Select-Object -First 3
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysDescr                     Fathom lab switch
core-1             sysObjectID                  linux
core-1             sysUpTime                    3.04:05:06.00
```

A walk is a stream: `Select-Object -First 3` stops it at the device after the third object, instead of reading the
rest and throwing it away.

</details>

### Check yourself

- You can read a table from every device at once, and sort, filter, group and export it.
- You know why `Format-Table` goes last, and `Where-Object` as early as it can.
- You can say what any object is and what it accepts, with no device.

## Level 3: Work from a configuration

**Stage:** Intermediate. **Before it:** level 2.

### What you'll learn

- Build a configuration a cmdlet at a time, from objects such as a CSV file's rows.
- Save it as YAML, open it again, and know the file is what a service or the CLI reads too.
- Read every target of an environment or a scope at once, and walk the configuration as the `Fathom:` drive.
- Find which setting is in force for a target, and which level of the configuration said it.

### Read

1. [3. Targets and the context](../powershell/03-targets-and-sessions.md) and [9. Configuration files](../powershell/09-config-files.md).
2. [12. Build a configuration in the shell](../powershell/12-build-a-configuration.md) and
   [13. Explore the drive](../powershell/13-explore-the-drive.md).
3. [SNMP and Fathom: The words Fathom adds](snmp-and-fathom.md#the-words-fathom-adds), and
   [The configuration file](../reference/config-file.md): read the YAML, skip the C# tabs.
4. The [configuration cookbook](../configuration-cookbook.md): [Before you start](../configuration-cookbook.md#before-you-start),
   then the recipe closest to your estate, in its PowerShell tab: the same configuration as a hashtable, which
   [Authoring in PowerShell](../reference/config-file.md#authoring-in-powershell) explains; [Expressions](../reference/expressions.md)
   when a file selects by a condition.

### Try it

**Exercise 3.1: Describe an office.** Build a configuration with an environment `office`, the community `public` and a
two-second timeout said once on it, and a scope `hq` holding `sw-1` at `127.0.0.1:1161` and `sw-2` at `127.0.0.1:1162`.
Save it as `office.yaml`, with its secret, and show the file.

<details>
<summary>Solution</summary>

```powershell
$configuration = New-FathomConfiguration | Add-FathomEnvironment -Name office -Community public -Timeout 2s | Add-FathomScope -Environment office -Path hq
$switches = @(
    [pscustomobject]@{ Name = 'sw-1'; Address = '127.0.0.1:1161' }
    [pscustomobject]@{ Name = 'sw-2'; Address = '127.0.0.1:1162' }
)
$switches | Add-SnmpTarget -Configuration $configuration -Environment office -Scope hq | Out-Null
$configuration | Export-FathomConfiguration -Path ./office.yaml -IncludeSecret
Get-Content -Path ./office.yaml
```

```Output
Fathom:
  Environments:
    office:
      Timeout: 00:00:02
      Community: public
      Scopes:
        hq:
          Targets:
          - Address: 127.0.0.1:1161
            Name: sw-1
          - Address: 127.0.0.1:1162
            Name: sw-2
```

`Add-SnmpTarget` takes `Name` and `Address` from any object's properties, so `Import-Csv -Path hosts.csv` feeds it the
same way. Without `-IncludeSecret`, the file says `'***'` where the community is.

</details>

**Exercise 3.2: Read the office.** Make `office.yaml` the context, and read `sysName` from every switch in it.

<details>
<summary>Solution</summary>

```powershell
Set-FathomContext -Path ./office.yaml
(Get-FathomContext).Environments | Get-SnmpValue -Object sysName | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
sw-1               sysName                      core-1
sw-2               sysName                      core-2
```

</details>

**Exercise 3.3: Who said that?** Which timeout and community does `sw-2` run with, and which level said each?

<details>
<summary>Solution</summary>

```powershell
Get-FathomConfiguration -Target sw-2 | Where-Object -Property Setting -In -Value Timeout, Community, Retries | Format-Table -Property Setting, Value, Origin
```

```Output
Setting   Value    Origin
-------   -----    ------
Community ***      environment office
Timeout   00:00:02 environment office
Retries   2        default
```

The environment said the timeout and the community; nobody said the retries, so they're the default. The community is a
secret, so every view shows `***`.

</details>

**Exercise 3.4: Walk the office.** List what's beneath the scope `hq` on the `Fathom:` drive, then go back to the lab.

<details>
<summary>Solution</summary>

```powershell
Get-ChildItem -Path Fathom:\office\hq -Name
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

```Output
sw-1
sw-2
```

</details>

### Check yourself

- You can build a configuration from a list of devices, keep it in a file, and open it again.
- You know the file you saved is what `fathom --config` and a service read too.
- You can find where any setting a target runs with came from.

## Level 4: Write and secure

**Stage:** Intermediate. **Before it:** level 3.

### What you'll learn

- Preview a write with `-WhatIf`, make it, read it back, and put it back.
- Know why `Set-SnmpValue` always asks, and how a script says yes on purpose.
- Read through an SNMPv3 user, with every passphrase a `SecureString`.
- Keep secrets out of scripts, history, transcripts and exported files.
- Send a trap and an inform to a manager, and read what a receiver heard.

### Read

1. [4. Write safely](../powershell/04-write-safely.md) and [5. SNMPv3](../powershell/05-snmpv3.md).
2. [about_Fathom](../../powershell/about_Fathom.md): [A write asks first](../../powershell/about_Fathom.md#a-write-asks-first)
   and [Secrets](../../powershell/about_Fathom.md#secrets).
3. [Add-SnmpUser](../../powershell/Add-SnmpUser.md), and [6. Traps and informs](../powershell/06-traps.md) to send
   notifications and receive what devices send.

### Try it

**Exercise 4.1: Move a switch.** Preview changing `core-1`'s location to `dc-a, rack 9`. Then make the change, read it
back, and put it back.

<details>
<summary>Solution</summary>

```powershell
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 9' -WhatIf
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 9' -Confirm:$false | Out-Null
Get-SnmpValue -Target core-1 -Object sysLocation
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 4' -Confirm:$false | Out-Null
```

```Output
What if: Performing the operation "Set SNMP value" on target "core-1 sysLocation.0".

Target             Object                       Value
------             ------                       -----
core-1             sysLocation                  dc-a, rack 9
```

`Set-SnmpValue` asks even when `$ConfirmPreference` hasn't been lowered, because it changes a production device.
`-Confirm:$false` is how a script says yes, on purpose.

</details>

**Exercise 4.2: A value the MIB refuses.** Preview setting `core-1`'s second port's `ifAdminStatus` to `sideways`. What
stops it, and was anything sent?

<details>
<summary>Solution</summary>

```powershell
Set-SnmpValue -Target core-1 -Object ifAdminStatus.2 -Value sideways -WhatIf
```

```Output
Set-SnmpValue: 'sideways' is not a value of ifAdminStatus: give one of up(1), down(2), testing(3)
```

The MIB types every value, so a word the enumeration doesn't have is refused before anything is sent.

</details>

**Exercise 4.3: A v3 user, with nothing typed in the clear.** Declare the v3 user `ops`, at authPriv, with passphrases
that never appear as text: in a script, in history, or in a transcript.

<details>
<summary>Solution</summary>

<!-- not run: Get-Credential and Read-Host ask at the keyboard -->
```powershell
$user = @{
    Credential   = Get-Credential -UserName ops -Message 'The authentication passphrase'
    Auth         = 'HmacSha256'
    Priv         = 'Aes128'
    PrivPassword = Read-Host -AsSecureString -Prompt 'The privacy passphrase'
}
$configuration = New-FathomConfiguration
Add-SnmpUser @user -Configuration $configuration | Out-Null
```

Each passphrase is a `SecureString` from the start. [5. SNMPv3](../powershell/05-snmpv3.md) reads through such a user,
and [level 6](#level-6-run-unattended) takes the passphrases from a vault instead of the keyboard.

</details>

**Exercise 4.4: Raise your own alarm.** Declare a receiver on a free loopback port, send it a `linkDown` trap saying
`core-2`'s first port went down, and read it back. Then go back to the lab's context.

<details>
<summary>Solution</summary>

```powershell
Set-FathomContext -Receivers @{ alarms = @{ Bind = '127.0.0.1:0' } }
$manager = (Get-FathomContext).Receivers.Create('alarms').EndPoint.ToString()
Send-SnmpTrap -Target $manager -Notification linkDown -Varbind @{ 'ifIndex.1' = 1 }
Receive-SnmpTrap -First 1 -Timeout 5s | Format-Table -Property Kind, Notification, Payload
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

```Output
  Kind Notification Payload
  ---- ------------ -------
TrapV2 linkDown     ifIndex.1 = 1
```

The notification is named by the MIB, and the varbind's value is typed by it. A real manager listens on port 162,
which an address without a port means; `-Inform` asks it to acknowledge.

</details>

### Check yourself

- You never write to a device without `-WhatIf` first, or `-Confirm:$false` said on purpose in a script.
- No community or passphrase you use is text in a script or in your history.
- You know `Export-FathomConfiguration` writes `***` for a secret unless you ask for it with `-IncludeSecret`.

## Level 5: Watching, maps, and templates

**Stage:** Advanced. **Before it:** level 4.

### What you'll learn

- Declare a watch, read its status and the latest value of everything, and read samples as they arrive.
- Find what changed between two reads.
- Say what each device is, who is on each port, and the cables between devices.
- Export a Zabbix or Prometheus template from what a device implements.

### Read

1. [10. Watch continuously](../powershell/10-watch-continuously.md) and [11. Compare and test](../powershell/11-compare-and-test.md).
2. [8. Export a template](../powershell/08-export-a-template.md).
3. The [PowerShell cookbook](../powershell/cookbook.md), recipes 18 to 23.

### Try it

**Exercise 5.1: Poll the ports.** Poll every port's status on both switches every second, and show the first four
samples.

<details>
<summary>Solution</summary>

```powershell
Set-FathomContext -Watches @{ ports = @{ Objects = @('ifOperStatus'); Interval = '1s' } }
Watch-SnmpValue -First 4 | Sort-Object -Property Target, Object
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             ifOperStatus.1               up
core-1             ifOperStatus.2               down
core-2             ifOperStatus.1               up
core-2             ifOperStatus.2               up
```

The watch polls whether anyone reads it or not; `Watch-SnmpValue` reads what it polls as it arrives.

</details>

**Exercise 5.2: What changed?** Read `core-1`'s location and contact, change the contact, read them again, and show only
what differs. Then put the contact back.

<details>
<summary>Solution</summary>

```powershell
$fields = @{ Property = @{ Name = 'Object'; Expression = { [string]$_.Object } }, @{ Name = 'Value'; Expression = { [string]$_.Value } } }
$before = Get-SnmpValue -Target core-1 -Object sysLocation, sysContact | Select-Object @fields
Set-SnmpValue -Target core-1 -Object sysContact -Value 'netops@example.net' -Confirm:$false | Out-Null
$after = Get-SnmpValue -Target core-1 -Object sysLocation, sysContact | Select-Object @fields
Compare-Object -ReferenceObject $before -DifferenceObject $after -Property Object, Value
Set-SnmpValue -Target core-1 -Object sysContact -Value 'noc@example.net' -Confirm:$false | Out-Null
```

```Output
Object       Value              SideIndicator
------       -----              -------------
sysContact.0 netops@example.net =>
sysContact.0 noc@example.net    <=
```

`=>` is the value after, `<=` the value before; an object that didn't change isn't listed.

</details>

**Exercise 5.3: Map the lab.** What is each switch, and who is on each of `core-2`'s ports?

<details>
<summary>Solution</summary>

```powershell
Get-SnmpIdentity
Get-SnmpNeighbor -Target core-2 | Format-Table -Property Local, SystemName, PortId
```

```Output
Target             Vendor         Model            Modules                      Description
------             ------         -----            -------                      -----------
core-1             netSnmp        linux            IF-MIB, IP-MIB, LLDP-MIB     Fathom lab switch
core-2             netSnmp        linux            IF-MIB, IP-MIB, LLDP-MIB     Fathom lab switch


Local           SystemName PortId
-----           ---------- ------
core-2:Gi1/0/24 core-1     Gi1/0/1
```

</details>

**Exercise 5.4: Hand a switch to Zabbix.** Export a Zabbix template named `Lab core-2` from what `core-2` implements,
save it, and show its first lines.

<details>
<summary>Solution</summary>

```powershell
Export-SnmpTemplate -Target core-2 -TemplateName 'Lab core-2' | Set-Content -Path ./lab-core-2.yaml
Get-Content -Path ./lab-core-2.yaml -TotalCount 9
```

```Output
zabbix_export:
  version: "6.4"
  template_groups:
  - uuid: 4e6527b7d8214d7e92ebc09f6bbc44e9
    name: Templates/Fathom
  templates:
  - uuid: 1917ec0dc9fc40f1a37e96e23d885d47
    template: Lab core-2
    name: Lab core-2
```

`-Format prometheus` writes an `snmp_exporter` module instead.

</details>

### Check yourself

- You know a watch is part of the configuration, and polls whether anyone reads it or not.
- You can show what changed on a device, and leave out what didn't.
- You can map a network you've just been handed, and give a monitoring system its template.

## Level 6: Run unattended

**Stage:** Advanced. **Before it:** level 5.

### What you'll learn

- Write a script that takes its configuration as a parameter, reports what it found, and ends with an exit code.
- Handle each device's failure in a script: `-ErrorAction`, `-ErrorVariable`, and `try` and `catch`.
- Take secrets from a vault or a credentials directory, never from the script.
- Run the script on a schedule, with Task Scheduler on Windows, or cron or a systemd timer on Linux.

### Read

1. [about_Fathom](../../powershell/about_Fathom.md): [Errors](../../powershell/about_Fathom.md#errors),
   [What the context logs](../../powershell/about_Fathom.md#what-the-context-logs) and
   [Secrets](../../powershell/about_Fathom.md#secrets).
2. [9. Configuration files: The file is followed](../powershell/09-config-files.md#the-file-is-followed), and
   [The configuration file: How a file is read](../reference/config-file.md#how-a-file-is-read).
3. Microsoft's [Everything you wanted to know about exceptions](https://learn.microsoft.com/powershell/scripting/learn/deep-dives/everything-about-exceptions)
   and [Use SecretStore in automation](https://learn.microsoft.com/powershell/utility-modules/secretmanagement/how-to/using-secrets-in-automation).

A script that runs unattended says everything itself: the configuration's full path as a parameter, `-Confirm:$false`
on a write, and an exit code that Task Scheduler or cron can read. Keep `Start-Transcript` for interactive work: a transcript records
everything the shell shows, and a secret should never be shown.

### Try it

**Exercise 6.1: A check with an exit code.** Write `Test-Switches.ps1`: it takes a configuration file, probes every
target in it, writes the ones that didn't answer to a CSV file, and exits `1` if there are any, `0` if not. Run it
against the lab, then against a configuration with a device that isn't there.

<details>
<summary>Solution</summary>

```powershell
$check = './Test-Switches.ps1'
Set-Content -Path $check -Value @'
param([Parameter(Mandatory)] [string] $Path, [string] $Report = './unanswered.csv')
Set-FathomContext -Path $Path
$silent = @((Get-FathomContext).Environments | Test-SnmpTarget -Timeout 1s | Where-Object -Property Answers -EQ -Value $false)
$silent | Select-Object -Property Target, Error | Export-Csv -Path $Report
if ($silent.Count -gt 0) { exit 1 }
exit 0
'@
& $check -Path ./samples/Lab/lab.yaml
$LASTEXITCODE
```

```Output
0
```

Now a configuration with a third switch that isn't there:

```powershell
(Get-Content -Path ./samples/Lab/lab.yaml -Raw) + "            - Name: core-3`n              Address: 127.0.0.1:9`n" | Set-Content -Path ./lab-plus.yaml
& $check -Path ./lab-plus.yaml
$LASTEXITCODE
Get-Content -Path ./unanswered.csv
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

```Output
1
"Target","Error"
"core-3","'127.0.0.1:9' did not answer within 2s (2 attempts of 1s)"
```

`Test-SnmpTarget` never fails for a device that doesn't answer: that's its answer, in `Answers` and `Error`. The script
runs with `pwsh -NoProfile -File ./Test-Switches.ps1 -Path …`, and its exit code is the process's.

</details>

**Exercise 6.2: Keep every failure.** Read `sysName` from both lab switches and from `127.0.0.1:9` in one call, without
stopping and without red text, then list what failed and why.

<details>
<summary>Solution</summary>

```powershell
Get-SnmpValue -Target core-1, core-2, 127.0.0.1:9 -Object sysName -Timeout 1s -ErrorAction SilentlyContinue -ErrorVariable failed | Sort-Object -Property Target
$failed | Select-Object -Property TargetObject, FullyQualifiedErrorId
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
core-2             sysName                      core-2

TargetObject          : 127.0.0.1:9
FullyQualifiedErrorId : SnmpNoAnswer,Fathom.PowerShell.GetSnmpValueCommand
```

`-ErrorVariable` collects the error records the call wrote, while the answers go down the pipeline. Each record's
`TargetObject` is the device.

</details>

**Exercise 6.3: Take the passphrases from a vault.** Declare the v3 user `ops` with passphrases that a scheduled script
reads from a SecretManagement vault, not from the keyboard.

<details>
<summary>Solution</summary>

<!-- not run: it needs the Microsoft.PowerShell.SecretManagement module and a vault -->
```powershell
$user = @{
    Name         = 'ops'
    Auth         = 'HmacSha256'
    AuthPassword = Get-Secret -Name 'snmp-ops-auth' -Vault 'Fathom'
    Priv         = 'Aes128'
    PrivPassword = Get-Secret -Name 'snmp-ops-priv' -Vault 'Fathom'
}
$configuration = New-FathomConfiguration
Add-SnmpUser @user -Configuration $configuration | Out-Null
```

`Get-Secret` returns a `SecureString` unless you ask for text, and `Add-SnmpUser` takes one. A configuration file needs
no vault: give the process a credentials directory, one file a key, before `Set-FathomContext -Path` reads the file, and
the secret is said by the file `Fathom__Environments__office__Community`. [The CLI path's exercise 6.3](cli.md#level-6-script-it)
shows it.

</details>

**Exercise 6.4: Run it every five minutes.** Run `Test-Switches.ps1` every five minutes, as an account that may read the
configuration and nothing more.

<details>
<summary>Solution</summary>

On Windows, with Task Scheduler:

<!-- not run: the ScheduledTasks module is Windows' own -->
```powershell
$task = @{
    TaskName = 'Test switches'
    Action   = New-ScheduledTaskAction -Execute 'pwsh.exe' -Argument '-NoProfile -NonInteractive -File C:\Scripts\Test-Switches.ps1 -Path C:\ProgramData\Fathom\fathom.yaml'
    Trigger  = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)
    User     = 'NT AUTHORITY\NETWORK SERVICE'
}
Register-ScheduledTask @task
```

On Linux, cron runs the same script:

```text
*/5 * * * * pwsh -NoProfile -NonInteractive -File /opt/scripts/Test-Switches.ps1 -Path /etc/fathom/fathom.yaml
```

Every path is a full one: a scheduled task starts in another folder, with another environment.

</details>

### Check yourself

- Your scripts take the configuration as a parameter, and end with an exit code.
- One dead device never ends a run, and you still know which device failed and why.
- No secret is in a script, a scheduled task's command line, or a transcript.

## Next steps

- The [PowerShell cookbook](../powershell/cookbook.md): one task a recipe, against the same lab.
- The [cmdlet reference](../../powershell/Fathom.md): every cmdlet and parameter.
- [The CLI path](cli.md): the same tasks as `fathom` commands, for a host with no PowerShell.
