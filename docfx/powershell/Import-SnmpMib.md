---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Import-SnmpMib.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Import-SnmpMib

## SYNOPSIS

Add MIB modules to the context from a file or a directory, so their names resolve and complete, compiled into types the cmdlets hand back.

## SYNTAX

```
Import-SnmpMib [-Path] <String[]> [-PassThru] [-Scope <MibAssemblyScope>] [-WhatIf] [-Confirm] [-Context <FathomContext>] [<CommonParameters>]

Import-SnmpMib -LiteralPath <String[]> [-PassThru] [-Scope <MibAssemblyScope>] [-WhatIf] [-Confirm] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Import-SnmpMib adds a `.mib` file, or a directory of them, to the context. The import is a word in the configuration — `Mibs.Modules` gains the file, or `Mibs.Directories` the directory — and the context takes it in place, as it takes any change: its file is still followed, its receivers and polls run on, and with -Context it is that context the import changes and not the session's. What the runspace resolves is always what its configuration says and `(Get-FathomContext).Options.Mibs` shows it. Files pipe in from Get-ChildItem, or a wildcard names them (`-Path ./mibs/*.mib`); however many there are, the modules are read once, after the last. In a configuration file the same words are the `Mibs` section's `Modules` and `Directories` lists.

Each file is also compiled into the module's types, by the same emitter the SDK's build uses for the modules it ships: parse, generate, compile, sign, each a stage of the progress bar, naming the module. The compiled assembly, `Fathom.Mibs.<MODULE>.dll`, goes into the -Scope's cache beside a manifest signed with that scope's key; the configuration gains the MIB file's path, never the assembly's, and the assembly is found from it. From then on Get-SnmpTable hands back the module's tables as their compiled records, Get-SnmpValue its groups as their records, and Get-SnmpModule the module as its snapshot — exactly as for IF-MIB. The next session, or a service reading the same configuration file, loads the cached assembly without compiling; a change to the MIB file, or a new Fathom, makes it stale, and it is compiled again rather than loaded. A file that parses but does not compile is an error (`MibCompileFailed`, InvalidData) naming the module, and the context stays as it was; in a directory it is a warning and the rest import. A definition the parser cannot read (an OID assignment not written `::= { parent n }`) means the file does not compile, said at its line; what compiles but deserves a look (a string closed where the author forgot to, a module it imports that no file defines) is a warning at the file and line.

The caches: CurrentUser is `~/.local/share/fathom-snmp/mibs` on Linux, `~/Library/Application Support/fathom-snmp/mibs` on macOS and `%LOCALAPPDATA%\fathom-snmp\mibs` on Windows; AllUsers is `/var/lib/fathom-snmp/mibs` on Linux, `/Library/Application Support/Fathom SNMP/mibs` on macOS and `%ProgramData%\Fathom SNMP\mibs` on Windows, and writing it needs elevation. A module the user compiled replaces the machine's, which replaces the SDK's.

Security: Fathom loads a compiled MIB assembly only from its own caches, found from a MIB file the configuration names — never by scanning a folder, and never from elsewhere: an assembly compiled on another machine or by another account is refused — and only when its manifest verifies under the scope's public key, the assembly hashes to what the manifest signed, and the MIB sources hash to what they were; the bytes loaded are the bytes checked. MIB text is data: every string from a module is written as a C# literal by Roslyn's own formatter, and the compiled assembly is audited before it is signed, so one that reaches for the file system, a process, the network, reflection by name or emit, or native code is refused. This protects against a planted, swapped or tampered DLL and against anyone who can write the cache but does not hold the scope's private key. It cannot protect against code already running as the same user, which can use that user's key. The how-to on typed MIBs says how each key is kept.

Once imported, a module's names resolve in every cmdlet, tab-complete, and name the objects a read returns. The import changes the configuration, so it honours -WhatIf and -Confirm. A path that does not exist is a non-terminating error (`PathNotFound`, ObjectNotFound) naming the path, and the context stays as it was; the next path piped in still imports. A module that does not parse ends the command naming the file and the line, and so does a configuration that cannot start with it; either way the context stays as it was. Importing the same path twice writes it once.

A module the standard corpus already holds — Net-SNMP's own `share/snmp/mibs` restates SNMPv2-SMI, RFC1213-MIB, IP-MIB and the rest — can be imported over it without loss: a node keeps the facts of the module it was built from, and every module that defines it names it, so `SNMPv2-SMI::enterprises` and `RFC1155-SMI::enterprises`, `RFC1213-MIB::ipForwarding` and `IP-MIB::ipForwarding` all resolve. In a directory, one file that does not parse is skipped and the rest import.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
$fan = @'
ACME-FAN-MIB DEFINITIONS ::= BEGIN

IMPORTS
    OBJECT-TYPE, Integer32, Gauge32, enterprises FROM SNMPv2-SMI
    DisplayString FROM SNMPv2-TC;

acmeFan OBJECT IDENTIFIER ::= { enterprises 99999 7 }

acmeFanChassis OBJECT-TYPE
    SYNTAX      DisplayString
    MAX-ACCESS  read-only
    STATUS      current
    DESCRIPTION "The chassis the fans cool."
    ::= { acmeFan 1 }

acmeFanTable OBJECT-TYPE
    SYNTAX      SEQUENCE OF AcmeFanEntry
    MAX-ACCESS  not-accessible
    STATUS      current
    DESCRIPTION "One row per fan."
    ::= { acmeFan 2 }

acmeFanEntry OBJECT-TYPE
    SYNTAX      AcmeFanEntry
    MAX-ACCESS  not-accessible
    STATUS      current
    DESCRIPTION "A fan."
    INDEX       { acmeFanTray, acmeFanSlot }
    ::= { acmeFanTable 1 }

AcmeFanEntry ::= SEQUENCE {
    acmeFanTray   Integer32,
    acmeFanSlot   Integer32,
    acmeFanSpeed  Gauge32
}

acmeFanTray OBJECT-TYPE
    SYNTAX      Integer32 (1..16)
    MAX-ACCESS  not-accessible
    STATUS      current
    DESCRIPTION "The tray."
    ::= { acmeFanEntry 1 }

acmeFanSlot OBJECT-TYPE
    SYNTAX      Integer32 (1..8)
    MAX-ACCESS  not-accessible
    STATUS      current
    DESCRIPTION "The slot in the tray."
    ::= { acmeFanEntry 2 }

acmeFanSpeed OBJECT-TYPE
    SYNTAX      Gauge32
    UNITS       "rpm"
    MAX-ACCESS  read-only
    STATUS      current
    DESCRIPTION "How fast it turns."
    ::= { acmeFanEntry 3 }

END
'@
Set-Content -Path ./ACME-FAN-MIB.mib -Value $fan
Import-SnmpMib -Path ./ACME-FAN-MIB.mib
Resolve-SnmpName -Name acmeFanSpeed
Resolve-SnmpName -Name 1.3.6.1.4.1.99999.7.1
Get-SnmpMibNode -Name acmeFanSpeed | Format-List
```

```Output
1.3.6.1.4.1.99999.7.2.1.3
acmeFanChassis

Name        : acmeFanSpeed
Oid         : 1.3.6.1.4.1.99999.7.2.1.3
Module      : ACME-FAN-MIB
Kind        : Column
Syntax      : Gauge32
Access      : ReadOnly
Units       : rpm
DisplayHint :
Enumeration :
Description : How fast it turns.
```

A vendor module written to the working folder and imported: its names resolve to OIDs, an OID beneath it now has its name rather than `enterprises.99999.7.1`, and its objects carry what the module says of them — UNITS, DESCRIPTION — in Get-SnmpMibNode's list view.

### EXAMPLE 2

```powershell
$psu = @'
ACME-PSU-MIB DEFINITIONS ::= BEGIN

IMPORTS
    OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;

acmePsu OBJECT IDENTIFIER ::= { enterprises 99999 8 }

acmePsuCount OBJECT-TYPE
    SYNTAX      Integer32
    MAX-ACCESS  read-only
    STATUS      current
    DESCRIPTION "How many power supplies are fitted."
    ::= { acmePsu 1 }

acmePsuWatts OBJECT-TYPE
    SYNTAX      Integer32
    UNITS       "W"
    MAX-ACCESS  read-only
    STATUS      current
    DESCRIPTION "What they draw together."
    ::= { acmePsu 2 }

END
'@
$null = New-Item -ItemType Directory -Path ./vendor-mibs
Set-Content -Path ./vendor-mibs/ACME-PSU-MIB.mib -Value $psu
Import-SnmpMib -Path ./vendor-mibs -PassThru | Group-Object -Property Module -NoElement
```

```Output
Count Name
----- ----
    7 ACME-FAN-MIB
    3 ACME-PSU-MIB
```

A directory imported with -PassThru: the three nodes of ACME-PSU-MIB, and the seven of ACME-FAN-MIB again, because a module imported earlier from a file is read again with every import.

### EXAMPLE 3

```powershell
$null = New-Item -ItemType Directory -Path ./more-mibs
Import-SnmpMib -Path ./more-mibs -WhatIf
$mibs = (Get-FathomContext).Options.Mibs
$mibs.Modules | Split-Path -Leaf
$mibs.Directories | Split-Path -Leaf
```

```Output
What if: Performing the operation "Import MIB modules" on target "./more-mibs".
ACME-FAN-MIB.mib
vendor-mibs
```

The rehearsal adds nothing: the configuration still names the one file and the one directory imported above.

### EXAMPLE 4

```powershell
Get-SnmpMibNode -Module ACME-PSU-MIB
```

```Output
Name                       Oid                        Kind       Syntax           Access
----                       ---                        ----       ------           ------
acmePsu                    1.3.6.1.4.1.99999.8        Node                        NotAccessible
acmePsuCount               1.3.6.1.4.1.99999.8.1      Scalar     Integer32        ReadOnly
acmePsuWatts               1.3.6.1.4.1.99999.8.2      Scalar     Integer32        ReadOnly
```

Every node the imported module defines, in OID order.

### EXAMPLE 5

```powershell
Get-SnmpValue -Target core-1 -Object sysName, acmeFanChassis
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             acmeFanChassis.0             noSuchObject
```

An imported name works in a read and names the sample; the lab's switches do not implement ACME-FAN-MIB, so the agent answers noSuchObject.

### EXAMPLE 6

```powershell
try { Import-SnmpMib -Path ./missing.mib -ErrorAction Stop }
catch { $_.Exception.Message }
((Get-FathomContext).Options.Mibs.Modules | Split-Path -Leaf) -join ', '
```

```Output
Cannot find path './missing.mib' because it does not exist.
ACME-FAN-MIB.mib
```

A path that does not exist is an error naming the path; with -ErrorAction Stop it ends the command, and the configuration is as it was.

### EXAMPLE 7

```powershell
(Get-FathomContext).Options.Mibs.Modules | Split-Path -Leaf
$fan = (Get-FathomContext).Types['ACME-FAN-MIB']
$fan.Class.FullName
$fan.Tables['acmeFanTable'].GetType().GetGenericArguments().Name -join ', '
```

```Output
ACME-FAN-MIB.mib
Fathom.Mibs.AcmeFanMib
AcmeFanEntry, ValueTuple`2
```

What the imports left: a MIB file imported by its path is a word in `Mibs.Modules` (a directory is one in `Mibs.Directories`), and each file's signed assembly is in the cache, found from it; the context knows ACME-FAN-MIB as the class `Fathom.Mibs.AcmeFanMib`, whose acmeFanTable is keyed by its two-part INDEX, a tuple of the two Integer32s — so Get-SnmpTable hands an acmeFanTable back as `AcmeFanEntry` records.

## PARAMETERS

### -Path
A `.mib` file, or a directory of them, or a wildcard naming several (`./mibs/*.mib`); a relative path is taken from the current location. A file joins the configuration's `Mibs.Modules`, a directory its `Mibs.Directories`. A path that names nothing is a PathNotFound error, and the rest still import.

```yaml
Type: String[]
Parameter Sets: Path
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: True
```

### -LiteralPath
A file or directory taken exactly as written, wildcard characters and all. What a file piped from Get-ChildItem binds to, by its PSPath or FullName.

```yaml
Type: String[]
Parameter Sets: LiteralPath
Aliases: PSPath, FullName, LP

Required: True
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -PassThru
Write MibNode objects after the import, rather than staying quiet: every node the MIB holds then that the MIB before it did not hold as the same object. That is the new module's nodes and also those of every module imported earlier from a file, which are read again; the compiled-in standard set is not repeated. `Group-Object -Property Module` tells them apart.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Scope
Whose cache the compiled assembly goes to, after Install-Module's convention: `CurrentUser` (the default), the user's own, or `AllUsers`, the machine's, which needs elevation — without it the import is refused with `MibCompileFailed`, saying so, and the context stays as it was. Each scope has its own signing key: CurrentUser's private key is protected by the platform's data protection, AllUsers' is readable by its owner only.

```yaml
Type: MibAssemblyScope
Parameter Sets: (All)
Aliases:
Accepted values: CurrentUser, AllUsers

Required: False
Position: Named
Default value: CurrentUser
Accept pipeline input: False
Accept wildcard characters: False
```

### -WhatIf
Describe the import instead of doing it; nothing is added to the configuration.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: wi

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Confirm
Ask before importing.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: cf

Required: False
Position: Named
Default value: False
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
A file or directory path; a FileInfo or DirectoryInfo from Get-ChildItem binds by its FullName.

## OUTPUTS

### Fathom.MibNode
With -PassThru: the nodes the import added, and the nodes of modules imported earlier from files.

## NOTES

The file's text is compiled when the configuration takes its path, and again when a path it already has is imported again, so an edited module is read afresh; a file that is not a module the compiler accepts ends the import naming the file, and `Mibs.Modules` keeps the paths it had. A file in an imported directory that does not parse is skipped, and its names do not resolve; check with `Resolve-SnmpName` or `Get-SnmpMibNode -Module` after an import. `Mibs.Modules` is a set of paths: importing the same file twice leaves it there once.

## RELATED LINKS

[Get-SnmpMibNode](Get-SnmpMibNode.md)

[Resolve-SnmpName](Resolve-SnmpName.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
