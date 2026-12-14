#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
@{
    RootModule        = 'Fathom.Snmp.PowerShell.dll'

    # How the SDK's own types look at a prompt. The module owns the views; the SDK knows nothing about them.
    FormatsToProcess  = @('Fathom.format.ps1xml')

    # Members the shell adds to the SDK's types: an Oid's dotted Text.
    TypesToProcess    = @('Fathom.types.ps1xml')
    ModuleVersion     = '0.1.0'
    GUID              = 'f47b0f2e-4d3a-4c5a-9c1e-6a2f7c8d1b30'
    Author            = 'Fathom contributors'
    Copyright         = '(c) 2026 Fathom contributors. MPL-2.0. Provided as is, without warranty; use at your own risk.'
    Description       = 'SNMP for PowerShell — read, walk, tabulate, write, and export what a device implements. Provided as is, without warranty: use at your own risk. An independent project, not affiliated with, endorsed by or sponsored by Zabbix LLC, the Net-SNMP project or any vendor it works with; Zabbix is a registered trademark of Zabbix LLC.'
    # The module is built for .NET 10, which PowerShell runs from 7.6 on; 7.4 and 7.5 cannot load it.
    PowerShellVersion = '7.6'
    # PowerShell 7 only: Windows PowerShell 5.1 runs on .NET Framework, which cannot load a .NET 10 assembly.
    CompatiblePSEditions = @('Core')

    # Named one by one rather than with a wildcard: an exported surface a module cannot enumerate is one
    # nobody can review, and Get-Command against a wildcard has to load the assembly to answer.
    CmdletsToExport   = @(
        'Set-FathomContext',
        'Get-FathomContext',
        'Get-FathomConfiguration',
        'New-FathomConfiguration',
        'Add-FathomEnvironment',
        'Add-FathomScope',
        'Add-SnmpTarget',
        'Add-SnmpUser',
        'Add-FathomWatch',
        'Add-FathomPolicy',
        'Add-FathomSink',
        'Set-SnmpIdentify',
        'Export-FathomConfiguration',
        'Import-FathomConfiguration',
        'Get-SnmpIdentity',
        'Get-SnmpNeighbor',
        'Get-SnmpLink',
        'Get-SnmpArpEntry',
        'Find-SnmpDevice',
        'Watch-SnmpValue',
        'Receive-SnmpTrap',
        'ConvertTo-SnmpUsmKey',
        'Get-SnmpValue',
        'Set-SnmpValue',
        'Invoke-SnmpWalk',
        'Get-SnmpTable',
        'Get-SnmpModule',
        'Test-SnmpTarget',
        'Get-SnmpMibNode',
        'Import-SnmpMib',
        'Resolve-SnmpName',
        'Export-SnmpTemplate',
        'Export-SnmpSnapshot',
        'Import-SnmpSnapshot'
    )
    FunctionsToExport = @()
    VariablesToExport = @()
    AliasesToExport   = @()

    PrivateData = @{
        PSData = @{
            Tags         = @('SNMP', 'Networking', 'Monitoring', 'MIB', 'PSEdition_Core', 'Windows', 'Linux', 'MacOS')
            LicenseUri   = 'https://github.com/schroeder247/fathom/blob/main/LICENSE'
            ProjectUri   = 'https://github.com/schroeder247/fathom'
            ReleaseNotes = 'https://github.com/schroeder247/fathom/blob/main/CHANGELOG.md'
            # 0.1.0-alpha.6 as PowerShell spells a pre-release: letters and digits, no dot.
            Prerelease = 'alpha6'
        }
    }
}
