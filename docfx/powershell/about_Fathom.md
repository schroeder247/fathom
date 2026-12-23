<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# Fathom
## about_Fathom

# SHORT DESCRIPTION
Typed, MIB-aware SNMP from the PowerShell prompt, over the Fathom SDK — and the rules every Fathom cmdlet shares.

# LONG DESCRIPTION
Every Fathom cmdlet emits objects, not text. A read emits the SDK's own SnmpVariableSample — one object's value on one target at one instant: Object (the name and OID), Value, At (when it was read), Definition (what the MIB says about the object), and Target, Scope and Environment (where in the context's tree it came from: a read fills Target only; samples from the plane, through Watch-SnmpValue, carry Scope and Environment too). In the shell, Value is the value you compare and compute with: a counter or gauge a number, TimeTicks a timespan, an enumeration its label, anything else what its MIB renders it as — so Where-Object Value -gt 1000, Sort-Object Value and Measure-Object Value -Sum work with no cast. Text is the value as the screen shows it, and Raw is the value as the agent sent it, typed ($s.Raw.Type, $s.Raw.As[long]()). A v2 exception in a reply (noSuchObject, noSuchInstance, endOfMibView) is an answer, not a failure: its Value is $null, its Text names it and $s.Raw.IsException is true.

A MIB name resolves against the context's MIB when the cmdlet runs and tab-completes as you type; a target name resolves against the context's tree; a write asks first; a context follows its configuration.

This topic holds the rules that are the same for every cmdlet, so that each cmdlet's own help (Get-Help Get-SnmpValue -Full) can stay about that cmdlet. The learning path — install, a lab agent, then one step per task — is the "Fathom for PowerShell" section of the documentation site.

## THE CMDLETS

```
The context               Set-FathomContext, Get-FathomContext, New-FathomContext, Save-FathomContext,
                          Get-FathomConfiguration, Get-FathomInForce
The configuration         Get-, Add-, Set- and Remove- with FathomEnvironment, FathomScope, SnmpTarget,
                          SnmpUser, FathomWatch, FathomPolicy, FathomSink, FathomSecretStore,
                          SnmpAgent; Set-SnmpIdentify,
                          Export-FathomConfiguration
Read and write            Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable, Get-SnmpModule, Set-SnmpValue,
                          Test-SnmpTarget, Compare-SnmpValue
Explore the network       Get-SnmpIdentity, Get-SnmpNeighbor, Get-SnmpLink,
                          Get-SnmpArpEntry, Find-SnmpDevice
Watch and listen          Watch-SnmpValue, Receive-SnmpTrap, Send-SnmpTrap
The MIB                   Get-SnmpMibNode, Resolve-SnmpName, Import-SnmpMib
Credentials and templates ConvertTo-SnmpUsmKey, Export-SnmpTemplate
Recordings                Export-SnmpSnapshot, Import-SnmpSnapshot
```

## THE LAB THE EXAMPLES RUN AGAINST
Every example in the cmdlet reference and the PowerShell cookbook runs against the same lab, and the output shown under it is what that run printed: the build runs the examples (DocumentationExampleTests), so an example that stops working fails the build. To follow along, start the lab in a second terminal from the repository root, then point the session at it:

```
dotnet run --project samples/Lab
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

The lab is two switches on loopback, core-1 on 127.0.0.1:1161 and core-2 on 127.0.0.1:1162, community public, in the environment lab, scope dc-a. Each answers SNMPv2-MIB, IF-MIB, LLDP-MIB and IP-MIB, says over LLDP that its first port is cabled to the other, and holds one ARP entry. The examples on a page run in order, so a later example may build on an earlier one.

## ONE CONTEXT PER RUNSPACE
A runspace has exactly one context (FathomContext), from the moment anything asks for it: the empty configuration, realised — no targets, no plane, the standard MIB. Get-FathomContext returns it; Set-FathomContext replaces it with another (a JSON or YAML file through -Path, or a context New-FathomContext made, piped in), and the noun cmdlets write it in place. Everything a cmdlet does goes through that context: the channel it reads with is minted by the context's channel factory over the context's one socket set, deserialised through the context's MIB, under the context's logging policy — so a read from the prompt is the same read the context's own polls make. The module holds no state of its own; what a runspace has, its context has.

A second runspace — a job, a ForEach-Object -Parallel worker, a hosted PowerShell — has its own context and cannot see or dispose another's. A runspace that closes releases its context, and with it the polls, receivers and sockets the context held.

## THE CONTEXT IS THE CONFIGURATION
The context is the configuration, live. It reads like configuration — $ctx['Environments:lab:Interval'], $ctx['Environments:lab:Scopes:dc-a:Targets:core-1:Address'], $ctx.GetSection('Environments:lab:Variables') — and $ctx.Options is the same configuration bound and validated. What the configuration made is on the context: Environments (the tree — every environment, scope and target node: $ctx.Environments.Targets, $ctx.Environments.Targets['core-1']), Plane (the observation of everything the configuration's variables pull; $null when nothing is pulled), Status (what the plane's polls know about themselves: polls, answering, broken, ticks, failures, the last tick and the last failure), Channels, Receivers, Senders and Agents (the factories the configuration's sections describe), and Mib (the corpus names resolve against). Get-FathomConfiguration -Effective lists every key in force with the source that supplied it (the file, the environment, a key set in place, a default), and -Target one target's settled words with the level of the tree or the policy each came from; Get-FathomInForce lists the variables a device pulls and the policies in force there, each with the level that assigned it. A section written by a noun cmdlet, a key written through $ctx['…'], or a saved change to the file -Path named, reaches the tree without a restart: a target added to a scope reads at once, an interval changed is the next tick's. A saved change that does not validate is not taken: the last good configuration stays live, $ctx.ConfigurationError names the key, and Get-FathomContext warns until a good save arrives; a followed file deleted keeps its targets the same way.

## ONE CONFIGURATION, EVERY WAY IN AND OUT
A configuration reaches the context however it is held, and every way in is read by its own provider into the one .NET configuration, then bound and checked as a file is. A file in any format .NET reads — YAML, JSON, INI or a key-per-file directory — is read where it lies by Set-FathomContext -Path or New-FathomContext -Path, the way a host reads its own and the CLI reads --config: the file, its environment overlay (fathom.Production.yaml), Fathom__… environment variables and the credentials directory CREDENTIALS_DIRECTORY names, farthest to closest, each followed as it is saved. In place, each section is written by its own noun cmdlets (Add-, Set- and Remove- with FathomEnvironment, FathomScope, SnmpTarget, SnmpUser, FathomWatch, FathomPolicy and FathomSink), each validated as the configuration would then stand; a section with no noun of its own is written by its key path, $ctx['Logging:Level'] = 'Debug'. Save-FathomContext writes it all into the followed file.

Out again, Get-FathomConfiguration -AsHashtable is the configuration as a hashtable in its own shape: ConvertTo-Json writes it and ConvertFrom-Json -AsHashtable reads it back. Export-FathomConfiguration writes the session's configuration in any of the formats, including an environment file (.env) for docker run --env-file. Both withhold secrets unless -IncludeSecret is given.

A call's own words are parameters, so PowerShell's own tools carry them too. Splat a hashtable of them ($reach = @{ Community = 'private'; Timeout = '1s' }; Set-SnmpValue -Target core-1 -Object sysLocation -Value 'rack 9' @reach), or set them for the session with $PSDefaultParameterValues ($PSDefaultParameterValues['*-Snmp*:Timeout'] = '5s').

## WHICH TARGET A CALL ADDRESSES
The device cmdlets — Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable, Get-SnmpModule, Set-SnmpValue, Test-SnmpTarget, Export-SnmpTemplate, Export-SnmpSnapshot — take -Target in one of four forms, dispatched by type:

```
1. A name in the context. 'core-1' resolves to the target the configuration
   declares under that name, at whatever depth: its address, version,
   community or v3 user, timeout and retries all come from the configuration.
   -Community, -Timeout, -Version and -User given beside a name override
   the configuration's words for that call only (Get-SnmpNeighbor and
   Get-SnmpArpEntry read through the tree's node and ignore them).
2. An address. 'host', 'host:port', '10.0.0.1', '[::1]:161'. A target is
   built on the spot: -Version (v2c when not given), -Community (public
   when not given), -Timeout (5s when not given; -TimeoutSeconds is its
   alias), two retries. For SNMPv3 give -User, the name of a user the
   context's Security section declares; passphrases are never parameters.
3. A target, a node of the tree or a neighbour, from the pipeline. An
   SnmpTarget, an SnmpNeighbor from Get-SnmpNeighbor, or an
   IFathomTargetNode: (Get-FathomContext).Environments | Get-SnmpValue -Object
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

-Target binds from the pipeline by value and by property name (aliases ComputerName, Address, Name), and it tab-completes the names the context knows, with the address and version as the tooltip.

## PROGRESS

Everything that takes time shows a progress bar on the progress stream, completed when the work ends: a walk (the objects so far and the object it has reached), a table read (the cells walked and the column it is in), a module read (the scalars' GET and each table's walk, as steps of the whole), a fan-out over several targets (n of m done, each target's own read a child bar beneath it), Import-SnmpMib (parse, generate, compile and sign, naming the module), Get-SnmpIdentity, Find-SnmpDevice, Get-SnmpLink, Export-SnmpTemplate's and Export-SnmpSnapshot's walks, Set-SnmpValue over piped targets, Watch-SnmpValue (how many samples, and the last one) and Receive-SnmpTrap (how many notifications, and the last). The SDK reports with the BCL's IProgress<T> from wherever the work runs, and the cmdlet writes each record on the pipeline thread, as PowerShell requires. $ProgressPreference = 'SilentlyContinue' hides it; output, warnings and errors are unchanged by it.

## WHAT THE CONTEXT LOGS
A context logs what it does on its own: a rule of a watch that matched (Watches: Rules: When, Level, Message), a definition nothing names (a policy no level assigns, a sink no watch feeds), a policy's audit, the log sink, a poll that failed, a sink that stopped. The module gives every context a logging provider named PowerShell, and Fathom cmdlets write what it logged to the shell's own streams: Warning, Error and Critical records as warnings, Information as information records (tagged Fathom and the record's category; their MessageData is a FathomLogRecord with the level, event id, category, message and structured state), Debug to the debug stream and Trace to the verbose stream. The ordinary preferences and common parameters apply: -WarningAction, -InformationVariable, $InformationPreference = 'Continue' to show information at the prompt.

A stream can only be written by the cmdlet that is running, from its own thread, so the records wait in a queue for one: Watch-SnmpValue and Receive-SnmpTrap write them live, as they arrive while each waits for the next sample or notification — which is where a rule fires — and Get-FathomContext, Set-FathomContext, Get-SnmpIdentity and Find-SnmpDevice write what waited when they run. The queue keeps the latest 1000 records; older ones are dropped, and the next cmdlet says how many. Get-FathomContext alone is the way to read what the context said while nothing was running.

The configuration's Logging section decides what is logged, as in any host: Information and up by default, Logging: { Level: Warning } for warnings only, Logging: { Kinds: { Rules: Debug } } per kind, Logging: { Providers: { PowerShell: Debug } } for this provider alone, and the same words on an environment, a scope or a target for its subtree. The context enables redaction, so a community or a passphrase a record carries as structured state arrives erased.

A read's own wire is the exception: each request, retransmit and reply, and its error-status, is already the cmdlet's outcome, so the shell is quiet about it unless asked. -Verbose on a read (Get-SnmpValue, Invoke-SnmpWalk, Get-SnmpTable, Set-SnmpValue and every cmdlet that reads a device), or $VerbosePreference = 'Continue', writes this invocation's wire as verbose records: GetRequest to 127.0.0.1:1161: 1 varbind(s), request-id 1234, then the reply. Only the reads that invocation made are said; a poll running meanwhile on its own timer is not.

## ERRORS
A device that does not answer — a timeout, a wrong community (answered with silence, as the standard requires) — writes a NON-TERMINATING error record and carries on to the next device — an id that says which kind of failure it was (FullyQualifiedErrorId SnmpNoAnswer, SnmpAuthenticationFailed, SnmpErrorStatus, SnmpNoSuchObject, SnmpProtocolError, SnmpRefused, SnmpUnknownObject), TargetObject the target, and a category in the shell's own words: ConnectionError when it did not answer, SecurityError when it refused the credential (a wrong v3 passphrase, which the agent reports rather than ignores), InvalidOperation when it answered with an error-status, ProtocolError when the bytes did not parse. The message names the target, the whole wait and the attempts it took: '127.0.0.1:1' did not answer within 15s (3 attempts of 5s). Non-terminating is the point: one dead device must not end a run over a hundred others. Say -ErrorAction Stop to make it stop, which is the shell's own way to ask, and every device verb behaves the same way.

A read, a walk and a table are STREAMS. Objects reach the pipeline as they arrive from the wire, not after the last one, so Invoke-SnmpWalk core-1 ifTable | Select-Object -First 1 stops the walk at the device instead of walking the whole table and discarding it. Ctrl+C stops a walk in flight. A walk also reports progress, so a slow device looks slow rather than hung.

The module ships views for the SDK's own types, so a sample, a probe, a target, a MIB node and a notification each print as a table of the columns that matter. Format-List gives a sample its full provenance and definition. What a device or a trap's sender wrote is shown with its control characters as escapes (\x1B), in Text, Payload and the views, so it cannot drive the terminal; Value is the text as it was sent. A cell of Get-SnmpTable and a side of Compare-SnmpValue print the same way, line breaks kept: -eq, [string] and ConvertTo-Json have the text as it was sent; -match and Export-Csv have the escapes. ConvertTo-Json writes a .NET object's own properties, so a sample's JSON has the number in Value.Number and the text in Text; Select-Object Target, Object, Value first for the shell's own Value. -ErrorAction Stop with try/catch handles it in a script; the exception is the SDK's own (SnmpUnreachableException, SnmpAuthenticationException for a v3 user the engine refuses, SnmpErrorException for an error-status the agent answers). A call that fans out from the pipeline carries on past a target that fails, writing its error and the other targets' answers; Test-SnmpTarget is the verb for "which of these answer", because a device that does not answer is its answer, not its failure.

A parameter problem is refused before anything is sent: a name no loaded MIB defines is an error naming it (SnmpUnknownObject), which Get-SnmpMibNode and Resolve-SnmpName write for that name alone; a -Target that is neither a name in the context nor an address that resolves is refused as no target named 'x' in the context (category ObjectNotFound, FullyQualifiedErrorId TargetNotFound); and a configuration key the options do not have is refused by Set-FathomContext naming the key.

Each refusal has its own FullyQualifiedErrorId, so a script can tell them apart: for a file, PathNotFound, ConfigurationNotReadable (it does not parse) and ConfigurationRefused (it parses, and says something the SDK does not take; the message names the key); for a read, UserRequired and UserNotDeclared; for a value to write, InvalidSnmpValue; for a watch, WatchNotFound and InvalidPredicate; for a scope, ScopeNotFound and InvalidScopePath; and for the words of a hashtable, InvalidVariable, InvalidRule and InvalidPolicyWord. A timeout or an interval below zero does not bind.

## SECRETS
The SDK decides which fields are secrets — a community, a v3 user's AuthPassword, PrivPassword, AuthKey and PrivKey, an agent's community per network — by its [Secret] classification, and every view follows it. A target's Community, and the one a received trap carried, renders as *** in every view (Format-List, ConvertTo-Json, Export-Csv); only a deliberate .Reveal() on the secret yields it. A reference to one (secret://ops/lab, in a store Add-FathomSecretStore names) says where the secret is and is shown as it was written. The context's own views do the same: $ctx.Options, and anything made from it (Format-List, Format-Table, ConvertTo-Json), $ctx['…:Community'] and $ctx.ToDictionary() show *** where a secret is, rendered by the redactor the context's host registers for the secret classification. What needs the value still has it — the channel a read goes through, the USM keys a v3 user is localised with — and $ctx.Options | Export-FathomConfiguration -IncludeSecret, the deliberate way out, writes the configuration as it is. An error record names the target but never its community. Export-FathomConfiguration writes *** in their place unless -IncludeSecret asks for them, and a file written with them carries them, so keep it where a credential belongs.

## OIDS
An OID (a Fathom.Snmp.Oid — a MibNode's Oid, a sample's Object.Oid, a row's Index) is a list of its arcs: $oid[0] is the first, $oid[-1] the last, $oid.Count how many, and foreach walks them. Every view prints it dotted, 1.3.6.1.2.1.1.5. Because it is a list, PowerShell itself joins it with spaces when it is put in a string or cast — "$oid" and [string]$oid are 1 3 6 1 2 1 1 5 — so for the dotted text name it: $oid.Text, or $oid.ToString(), as in "sysName is at $($oid.Text)".

## INTERVALS
Every interval the configuration has — Interval, Timeout, Stagger, Deadline, and the same words in a variable, a scope or a target — binds the way an operator writes one: a bare number is seconds (-Interval 30), a suffix is its unit (30s, 5m, 1h, 1d), and a literal 00:00:30 or a real [timespan] binds as itself. PowerShell's own conversion would make 30 ticks and '30' days; the module fixes that at binding. Inside a hashtable (a -Variables entry, a policy's -Set), '30s' and '00:00:30' both bind; write one of them, because a bare number there reads as days.

## PREDICATES
A predicate (Watch-SnmpValue -Where, a watch's -Where and its rules' When, a policy's -When and -Observed) is a scriptblock over $_, and the configuration stores it as the text grammar the SDK compiles: { $_.Value -gt 90 -and $_.Target.Tags.role -eq 'core' } is stored as Value > 90 && string.Equals(Tag("role"), "core", StringComparison.OrdinalIgnoreCase), and $ctx['Watches:ports:Where'] reads it back. A scriptblock says what the grammar can: members of $_ and their methods ({ $_.Implements('LLDP-MIB') }), -eq -ne -gt -ge -lt -le, -like with word*, *word or *word*, -in and -contains, -and -or -not, literals, and your own variables, read once when the cmdlet runs ({ $_.Value -gt $limit } is stored as Value > 90). A value compared with a word is compared by its label: { $_.Value -eq 'down' } is string.Equals(Text, "down", StringComparison.OrdinalIgnoreCase). Text compares as the shell compares it: -eq, -ne, -like and -in ignore case, and -ceq, -cne, -clike and -cin tell case apart. Anything else, a command, a loop or -match, is refused at the prompt naming the part. The grammar written as text is accepted too.

## A WRITE ASKS FIRST
Set-SnmpValue changes a production device, so it asks — even when $ConfirmPreference has not been lowered, because its impact is High. -WhatIf describes the write instead of doing it; -Confirm:$false does it without asking. Import-SnmpMib honours -WhatIf and -Confirm too, since it changes the context's configuration.

# EXAMPLES

The three ways to say which target: an address, a name in the context, and the tree piped.

```powershell
Get-SnmpValue -Target 127.0.0.1:1161 -Object sysName
Get-SnmpValue -Target core-1 -Object sysName
(Get-FathomContext).Environments | Get-SnmpValue -Object sysName | Sort-Object -Property Target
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

The context is the configuration, live: a key written in place is read back at once.

```powershell
Set-FathomEnvironment -Name lab -Interval 30s | Out-Null
(Get-FathomContext)['Environments:lab:Interval']
(Get-FathomContext).Options.Environments['lab'].Interval.ToString()
```

```Output
00:00:30
00:00:30
```

The same configuration as a file says it: the lab's file with the key written in place, which Set-FathomContext -Path reads as the same context.

```powershell
Get-FathomConfiguration | Export-FathomConfiguration -Path ./fathom.yaml -IncludeSecret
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

The "Fathom for PowerShell" section of the documentation site — the numbered learning path, from the lab agent to the configuration file.

## LICENSE AND WARRANTY
Fathom is open-source software, licensed under the Mozilla Public License 2.0 (https://mozilla.org/MPL/2.0/). It is provided "as is", without warranty of any kind, and you use it at your own risk: the authors are not liable for any outage, data loss or misconfiguration that results from using it. Set-SnmpValue changes a device's live configuration; try it against a lab agent first.
