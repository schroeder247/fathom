<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# Fathom
## about_Fathom

# SHORT DESCRIPTION
Typed, MIB-aware SNMP from the PowerShell prompt, over the Fathom SDK — and the rules every Fathom cmdlet shares.

# LONG DESCRIPTION
Every Fathom cmdlet emits objects, not text. A read emits the SDK's own SnmpVariableSample — one object's value on one target at one instant: Object (the name and OID), Value, At (when it was read), Definition (what the MIB says about the object), and Target, Scope and Environment (where in the config's tree it came from: a read fills Target only; samples from the plane, through Watch-SnmpValue, carry Scope and Environment too). In the shell, Value is the value you compare and compute with: a counter or gauge a number, TimeTicks a timespan, an enumeration its label, anything else what its MIB renders it as — so Where-Object Value -gt 1000, Sort-Object Value and Measure-Object Value -Sum work with no cast. Text is the value as the screen shows it, and Raw is the value as the agent sent it, typed ($s.Raw.Type, $s.Raw.As[long]()). A v2 exception in a reply (noSuchObject, noSuchInstance, endOfMibView) is an answer, not a failure: its Value is $null, its Text names it and $s.Raw.IsException is true.

A MIB name resolves against the config's MIB when the cmdlet runs and tab-completes as you type; a target name resolves against the config's tree; a write asks first; a config follows its config.

This topic holds the rules that are the same for every cmdlet, so that each cmdlet's own help (Get-Help Get-SnmpValue -Full) can stay about that cmdlet. The learning path — install, a lab agent, then one step per task — is the "Fathom for PowerShell" section of the documentation site.

## THE CMDLETS

```
The config                Set-FathomConfig, Get-FathomConfig, New-FathomConfig, Save-FathomConfig,
                          Export-FathomConfig, Test-FathomConfig, Get-FathomAssignment
What is in it             Get-, Add-, Set- and Remove- with FathomEnvironment, FathomScope, SnmpTarget,
                          SnmpUser, FathomWatch, FathomPolicy, FathomSink, FathomSecretStore,
                          SnmpAgent; Set-SnmpIdentitySchedule
Secrets                   Get-, Set- and Remove-FathomSecret, in the operating system's own store
Read and write            Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable, Get-SnmpModule, Set-SnmpValue,
                          Test-SnmpTarget, Compare-SnmpValue
Explore the network       Get-SnmpIdentity, Find-SnmpDevice
Watch and listen          Watch-SnmpValue, Receive-SnmpTrap, Send-SnmpTrap
The MIB                   Get-SnmpMibNode, Resolve-SnmpName, Import-SnmpMib
Credentials and templates ConvertTo-SnmpUsmKey, Export-SnmpTemplate
Recordings                Export-SnmpRecording, Import-SnmpRecording
```

## WHAT SCANS A NETWORK
These send requests to addresses nobody has said hold a device, with the community in each request:

```
Find-SnmpDevice -Network 10.0.0.0/24    every address of the network, now
Add-FathomScope, Set-FathomScope        -Discover 10.0.0.0/24 makes every address a target: each read,
                                        poll, probe or identify that covers the scope then asks them all
Set-SnmpIdentitySchedule                asks every target of the config, so it scans such a scope each time;
and Find-SnmpDevice without -Network    where a scope discovers from lldp://, they also ask the neighbours'
                                        addresses, inside the scope's -Networks; from arp://, every machine
                                        in the device's ARP table, whether or not it speaks SNMP
```

Scan only networks you are responsible for: an intrusion detection system may report it. Every other cmdlet asks the targets you name.

## THE LAB THE EXAMPLES RUN AGAINST
Every example in the cmdlet reference and the PowerShell cookbook runs against the same lab, and the output shown under it is what that run printed: the build runs the examples (DocumentationExampleTests), so an example that stops working fails the build. To follow along, start the lab in a second terminal from the repository root, then point the session at it:

```
dotnet run --project samples/Lab
Set-FathomConfig -Path ./samples/Lab/lab.yaml
```

The lab is two switches on loopback, core-1 on 127.0.0.1:1161 and core-2 on 127.0.0.1:1162, community public, in the environment lab, scope dc-a. Each answers SNMPv2-MIB, IF-MIB, LLDP-MIB and IP-MIB, says over LLDP that its first port is cabled to the other, and holds one ARP entry. The examples on a page run in order, so a later example may build on an earlier one.

## ONE CONFIG PER RUNSPACE
A runspace has exactly one config (FathomHost), from the moment anything asks for it: the empty config, realised — no targets, no plane, the standard MIB. Get-FathomConfig returns it; Set-FathomConfig replaces it with another (a JSON or YAML file through -Path, or a config New-FathomConfig made, piped in), and the noun cmdlets write it in place. Everything a cmdlet does goes through that config: the channel it reads with is minted by the config's channel factory over the config's one socket set, deserialised through the config's MIB, under the config's logging policy — so a read from the prompt is the same read the config's own polls make. The module holds no state of its own; what a runspace has, its config has.

A second runspace — a job, a ForEach-Object -Parallel worker, a hosted PowerShell — has its own config and cannot see or dispose another's. A runspace that closes releases its config, and with it the polls, receivers and sockets the config held.

## THE CONFIG IS LIVE
The config is a live object. It reads by key path — $config['Environments:lab:Interval'], $config['Environments:lab:Scopes:dc-a:Targets:core-1:Address'], $config.GetSection('Environments:lab:Variables') — and $config.Options is the same words bound and validated. What the config made is on the config: Environments (the tree — every environment, scope and target node: $config.Environments.Targets, $config.Environments.Targets['core-1']), Plane (the observation of everything the config's variables pull; $null when nothing is pulled), Status (what the plane's polls know about themselves: polls, answering, broken, ticks, failures, the last tick and the last failure), Channels, Receivers, Senders and Agents (the factories the config's sections describe), and Mib (the corpus names resolve against). Get-FathomConfig -Effective lists every key in force with the source that supplied it (the file, the environment, a key set in place, a default), and -Target one target's settled words with the level of the tree or the policy each came from; Get-FathomAssignment lists the variables a device pulls and the policies in force there, each with the level that assigned it. A section written by a noun cmdlet, a key written through $config['…'], or a saved change to the file -Path named, reaches the tree without a restart: a target added to a scope reads at once, an interval changed is the next tick's. A saved change that does not validate is not taken: the last good config stays live, $config.ConfigError names the key, and Get-FathomConfig warns until a good save arrives; a followed file deleted keeps its targets the same way.

## ONE CONFIG, EVERY WAY IN AND OUT
A config is read however it is held, and every way in is read by its own provider into the one .NET configuration, then bound and checked as a file is. A file in any format .NET reads — YAML, JSON, INI or a key-per-file directory — is read where it lies by Set-FathomConfig -Path or New-FathomConfig -Path, the way a host reads its own and the CLI reads --config: the file, its environment overlay (fathom.Production.yaml), Fathom__… environment variables and the credentials directory CREDENTIALS_DIRECTORY names, farthest to closest, each followed as it is saved. In place, each section is written by its own noun cmdlets (Add-, Set- and Remove- with FathomEnvironment, FathomScope, SnmpTarget, SnmpUser, FathomWatch, FathomPolicy and FathomSink), each validated as the config would then stand; a section with no noun of its own is written by its key path, $config['Logging:Level'] = 'Debug'. Save-FathomConfig writes it all into the followed file.

Out again, Get-FathomConfig -AsHashtable is the config as a hashtable in its own shape: ConvertTo-Json writes it and ConvertFrom-Json -AsHashtable reads it back. Export-FathomConfig writes the session's config in any of the formats, including an environment file (.env) for docker run --env-file. Both withhold secrets unless -IncludeSecret is given.

A call's own words are parameters, so PowerShell's own tools carry them too. Splat a hashtable of them ($reach = @{ Community = 'private'; Timeout = '1s' }; Set-SnmpValue -Target core-1 -Object sysLocation -Value 'rack 9' @reach), or set them for the session with $PSDefaultParameterValues ($PSDefaultParameterValues['*-Snmp*:Timeout'] = '5s').

## WHICH TARGET A CALL ADDRESSES
The device cmdlets — Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable, Get-SnmpModule, Set-SnmpValue, Test-SnmpTarget, Export-SnmpTemplate, Export-SnmpRecording — take -Target in one of four forms, dispatched by type:

```
1. A name in the config. 'core-1' resolves to the target the config
   declares under that name, at whatever depth: its address, version,
   community or v3 user, timeout and retries all come from the configuration.
   -Community, -Timeout, -Version and -User given beside a name override
   the configuration's words for that call only.
   A scope's path ('lab/dc-a'), a wildcard ('core-*', 'lab/*/core-?') and
   '*' are each target they name.
2. An address. 'host', 'host:port', '10.0.0.1', '[::1]:161'. A target is
   built on the spot: -Version (v2c when not given), -Community (public
   when not given), -Timeout (5s when not given; -TimeoutSeconds is its
   alias), two retries. For SNMPv3 give -User, the name of a user the
   config's Security section declares; passphrases are never parameters.
3. A target or a node of the tree, from the pipeline. An SnmpTarget or an
   IFathomTargetNode: (Get-FathomConfig).Environments | Get-SnmpValue -Object
   sysName reads every target of the tree, and each sample carries the
   Target it came from. Pipe the environments or a scope: one target node
   piped alone is enumerated by PowerShell into its branches and reads
   nothing, so pipe its name or its .Target instead.
4. A row, from the pipeline: Import-Csv, ConvertFrom-Json or
   [pscustomobject]. Its Target, Address, ComputerName, HostName,
   IPAddress, Host or Name column names the device (an address column
   beside a Name column reads as that name), and Community, Version, User
   and Timeout columns bind to those parameters.
```

Several targets piped into Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable, Get-SnmpModule or Test-SnmpTarget are read side by side, at most -ThrottleLimit (32) at once, and every answer says which target it came from: Import-Csv hosts.csv | Test-SnmpTarget takes as long as the slowest host, not the sum of them.

-Target binds from the pipeline by value and by property name (aliases ComputerName, Address, Name), and it tab-completes the names the config knows, with the address and version as the tooltip.

## PROGRESS

Everything that takes time shows a progress bar on the progress stream, completed when the work ends: a walk (the objects so far and the object it has reached), a table read (the cells walked and the column it is in), a module read (the scalars' GET and each table's walk, as steps of the whole), a fan-out over several targets (n of m done, each target's own read a child bar beneath it), Import-SnmpMib (parse, generate, compile and sign, naming the module), Get-SnmpIdentity, Find-SnmpDevice, Export-SnmpTemplate's and Export-SnmpRecording's walks, Set-SnmpValue over piped targets, Watch-SnmpValue (how many samples, and the last one) and Receive-SnmpTrap (how many notifications, and the last). The SDK reports with the BCL's IProgress<T> from wherever the work runs, and the cmdlet writes each record on the pipeline thread, as PowerShell requires. $ProgressPreference = 'SilentlyContinue' hides it; output, warnings and errors are unchanged by it.

## WHAT THE CONFIG LOGS
A config logs what it does on its own: a rule of a watch that became true, and that it is over (Watches: Rules: When, For, Repeat, Level, Message), a definition nothing names (a policy no level assigns, a sink no watch feeds), a policy's audit, the log sink, a poll that failed, a sink that stopped. The module gives every config a logging provider named PowerShell, and Fathom cmdlets write what it logged to the shell's own streams: Warning, Error and Critical records as warnings, Information as information records (tagged Fathom and the record's category; their MessageData is a FathomLogRecord with the level, event id, category, message and structured state), Debug to the debug stream and Trace to the verbose stream. The ordinary preferences and common parameters apply: -WarningAction, -InformationVariable, $InformationPreference = 'Continue' to show information at the prompt.

A stream can only be written by the cmdlet that is running, from its own thread, so the records wait in a queue for one: Watch-SnmpValue and Receive-SnmpTrap write them live, as they arrive while each waits for the next sample or notification — which is where a rule fires — and Get-FathomConfig, Set-FathomConfig, Get-SnmpIdentity and Find-SnmpDevice write what waited when they run. The queue keeps the latest 1000 records; older ones are dropped, and the next cmdlet says how many. Get-FathomConfig alone is the way to read what the config said while nothing was running.

The config's Logging section decides what is logged, as in any host: Information and up by default, Logging: { Level: Warning } for warnings only, Logging: { Kinds: { Rules: Debug } } per kind, Logging: { Providers: { PowerShell: Debug } } for this provider alone, and the same words on an environment, a scope or a target for its subtree. The config enables redaction, so a community or a passphrase a record carries as structured state arrives erased.

A read's own wire is the exception: each request, retransmit and reply, and its error-status, is already the cmdlet's outcome, so the shell is quiet about it unless asked. -Verbose on a read (Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable, Set-SnmpValue and every cmdlet that reads a device), or $VerbosePreference = 'Continue', writes this invocation's wire as verbose records: GetRequest to 127.0.0.1:1161: 1 varbind(s), request-id 1234, then the reply. Only the reads that invocation made are said; a poll running meanwhile on its own timer is not.

## ERRORS
A device that does not answer — a timeout, a wrong community (answered with silence, as the standard requires) — writes a NON-TERMINATING error record and carries on to the next device — an id that says which kind of failure it was (FullyQualifiedErrorId SnmpNoAnswer, SnmpAuthenticationFailed, SnmpErrorStatus, SnmpNoSuchObject, SnmpProtocolError, SnmpRefused, SnmpUnknownObject), TargetObject the target, and a category in the shell's own words: ConnectionError when it did not answer, SecurityError when it refused the credential (a wrong v3 passphrase, which the agent reports rather than ignores), InvalidOperation when it answered with an error-status, ProtocolError when the bytes did not parse. The message names the target, the whole wait and the attempts it took: '127.0.0.1:1' did not answer within 15s (3 attempts of 5s). Non-terminating is the point: one dead device must not end a run over a hundred others. Say -ErrorAction Stop to make it stop, which is the shell's own way to ask, and every device verb behaves the same way.

A read and a walk are STREAMS. Objects reach the pipeline as they arrive from the wire, not after the last one, so Invoke-SnmpWalk core-1 interfaces | Select-Object -First 1 stops the walk at the device instead of walking the whole subtree and discarding it. A TABLE is rows, whichever cmdlet asks for it (Get-SnmpTable, Get-SnmpValue, Invoke-SnmpWalk), and they arrive when the walk of it is done; -AsList streams its objects one by one. Ctrl+C stops a walk in flight. A walk also reports progress, so a slow device looks slow rather than hung.

The module ships views for the SDK's own types, so a sample, a probe, a target, a MIB node and a notification each print as a table of the columns that matter. Format-List gives a sample its full provenance and definition. What a device or a trap's sender wrote is shown with its control characters as escapes (\x1B), in Text, Payload and the views, so it cannot drive the terminal; Value is the text as it was sent. A cell of Get-SnmpTable and a side of Compare-SnmpValue print the same way, line breaks kept: -eq, [string] and ConvertTo-Json have the text as it was sent; -match and Export-Csv have the escapes. ConvertTo-Json writes a .NET object's own properties, so a sample's JSON has the number in Value.Number and the text in Text; Select-Object Target, Object, Value first for the shell's own Value. -ErrorAction Stop with try/catch handles it in a script; the exception is the SDK's own (SnmpUnreachableException, SnmpAuthenticationException for a v3 user the engine refuses, SnmpErrorException for an error-status the agent answers). A call that fans out from the pipeline carries on past a target that fails, writing its error and the other targets' answers; Test-SnmpTarget is the verb for "which of these answer", because a device that does not answer is its answer, not its failure.

A parameter problem is refused before anything is sent: a name no loaded MIB defines is an error naming it (SnmpUnknownObject), which Get-SnmpMibNode and Resolve-SnmpName write for that name alone; a -Target that is neither a name in the config nor an address that resolves is refused as no target named 'x' in the config (category ObjectNotFound, FullyQualifiedErrorId TargetNotFound); and a config key the options do not have is refused by Set-FathomConfig naming the key.

Each refusal has its own FullyQualifiedErrorId, so a script can tell them apart: for a file, PathNotFound, ConfigNotReadable (it does not parse) and ConfigRefused (it parses, and says something the SDK does not take; the message names the key); for a read, UserRequired and UserNotDeclared; for a value to write, InvalidSnmpValue; for a watch, WatchNotFound and InvalidPredicate; for a scope, ScopeNotFound and InvalidScopePath; and for the words of a hashtable, InvalidVariable, InvalidRule and InvalidPolicyWord. A timeout or an interval below zero does not bind.

## SECRETS
The SDK decides which fields are secrets — a community, a v3 user's AuthPassword, PrivPassword, AuthKey and PrivKey, an agent's community per network — by its [Secret] classification, and every view follows it. A target's Community, and the one a received trap carried, renders as *** in every view (Format-List, ConvertTo-Json, Export-Csv); only a deliberate .Reveal() on the secret yields it. A reference to one (secret://ops/lab, in a store Add-FathomSecretStore names) says where the secret is and is shown as it was written. The config's own views do the same: $config.Options, and anything made from it (Format-List, Format-Table, ConvertTo-Json), $config['…:Community'] and $config.ToDictionary() show *** where a secret is, rendered by the redactor the config's host registers for the secret classification. What needs the value still has it — the channel a read goes through, the USM keys a v3 user is localised with — and $config.Options | Export-FathomConfig -IncludeSecret, the deliberate way out, writes the config as it is. An error record names the target but never its community. Export-FathomConfig writes *** in their place unless -IncludeSecret asks for them, and a file written with them carries them, so keep it where a credential belongs.

## OIDS
An OID (a Fathom.Snmp.Oid — a MibNode's Oid, a sample's Object.Oid, a row's Index) is a list of its arcs: $oid[0] is the first, $oid[-1] the last, $oid.Count how many, and foreach walks them. Every view prints it dotted, 1.3.6.1.2.1.1.5. Because it is a list, PowerShell itself joins it with spaces when it is put in a string or cast — "$oid" and [string]$oid are 1 3 6 1 2 1 1 5 — so for the dotted text name it: $oid.Text, or $oid.ToString(), as in "sysName is at $($oid.Text)".

## INTERVALS
Every interval the config has — Interval, Timeout, Stagger, Deadline, and the same words in a variable, a scope or a target — binds the way an operator writes one: a bare number is seconds (-Interval 30), a suffix is its unit (30s, 5m, 1h, 1d), and a literal 00:00:30 or a real [timespan] binds as itself. PowerShell's own conversion would make 30 ticks and '30' days; the module fixes that at binding. Inside a hashtable (a -Variables entry, a policy's -Set), '30s' and '00:00:30' both bind; write one of them, because a bare number there reads as days.

## PREDICATES
A predicate (Watch-SnmpValue -Where, a watch's -Where and its rules' When, a policy's -When and -Observed) is a scriptblock over $_, and the config stores it as the text grammar the SDK compiles: { $_.Value -gt 90 -and $_.Target.Tags.role -eq 'core' } is stored as Value > 90 && string.Equals(Tag("role"), "core", StringComparison.OrdinalIgnoreCase), and $config['Watches:ports:Where'] reads it back. A scriptblock says what the grammar can: members of $_ and their methods ({ $_.Implements('LLDP-MIB') }), -eq -ne -gt -ge -lt -le, -like with word*, *word or *word*, -in and -contains, -and -or -not, literals, and your own variables, read once when the cmdlet runs ({ $_.Value -gt $limit } is stored as Value > 90). A value compared with a word is compared by its label: { $_.Value -eq 'down' } is string.Equals(Text, "down", StringComparison.OrdinalIgnoreCase). Text compares as the shell compares it: -eq, -ne, -like and -in ignore case, and -ceq, -cne, -clike and -cin tell case apart. Anything else, a command, a loop or -match, is refused at the prompt naming the part. The grammar written as text is accepted too.

## A WRITE ASKS FIRST
Set-SnmpValue changes a production device, so it asks — even when $ConfirmPreference has not been lowered, because its impact is High. -WhatIf describes the write instead of doing it; -Confirm:$false does it without asking. Import-SnmpMib honours -WhatIf and -Confirm too, since it changes the session's config.

# EXAMPLES

The three ways to say which target: an address, a name in the config, and the tree piped.

```powershell
Get-SnmpValue -Target 127.0.0.1:1161 -Object sysName
Get-SnmpValue -Target core-1 -Object sysName
(Get-FathomConfig).Environments | Get-SnmpValue -Object sysName | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
127.0.0.1:1161    sysName.0                    core-1
core-1             sysName.0                    core-1
core-1             sysName.0                    core-1
core-2             sysName.0                    core-2
```

The value is already the type it reads as.

```powershell
(Get-SnmpValue -Target core-1 -Object sysUpTime).Value.TotalHours
```

```Output
76.085
```

The config is live: a key written in place is read back at once.

```powershell
Set-FathomEnvironment -Name lab -Interval 30s | Out-Null
(Get-FathomConfig)['Environments:lab:Interval']
(Get-FathomConfig).Options.Environments['lab'].Interval.ToString()
```

```Output
00:00:30
00:00:30
```

The same config as a file says it: the lab's file with the key written in place, which Set-FathomConfig -Path reads as the same config.

```powershell
Get-FathomConfig | Export-FathomConfig -Path ./fathom.yaml -IncludeSecret
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: public
      Timeout: 00:00:02
      Retries: 1
      Interval: 00:00:30
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
```

A device that does not answer is a non-terminating error; -ErrorAction Stop makes it one you can catch.

```powershell
try { Get-SnmpValue -Target 127.0.0.1:1 -Object sysName -Timeout 1s -ErrorAction Stop }
catch { $_.Exception.Message }
```

```Output
'127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

# SEE ALSO
Get-Help Get-SnmpValue -Full — every cmdlet's own help: synopsis, description, parameters, inputs, outputs and examples, the same text as the cmdlet reference on the documentation site (docfx/powershell).

Get-Command -Module Fathom.Snmp — every cmdlet.

The PowerShell cookbook on the documentation site — short recipes, one task each, run against the lab.

The "Fathom for PowerShell" section of the documentation site — the numbered learning path, from the lab agent to the config file.

## LICENSE AND WARRANTY
Fathom is open-source software, licensed under the Mozilla Public License 2.0 (https://mozilla.org/MPL/2.0/). It is provided "as is", without warranty of any kind, and you use it at your own risk: the authors are not liable for any outage, data loss or misconfiguration that results from using it. Set-SnmpValue changes a device's live config; try it against a lab agent first.
