#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
    Description       = 'SNMP for PowerShell — read, walk, tabulate, write, and export what a device implements.'
    # The module is built for .NET 10, which PowerShell runs from 7.6 on; 7.4 and 7.5 cannot load it.
    PowerShellVersion = '7.6'
    # PowerShell 7 only: Windows PowerShell 5.1 runs on .NET Framework, which cannot load a .NET 10 assembly.
    CompatiblePSEditions = @('Core')

    # Named one by one rather than with a wildcard: an exported surface a module cannot enumerate is one
    # nobody can review, and Get-Command against a wildcard has to load the assembly to answer.
    CmdletsToExport   = @(
        'Set-FathomConfig',
        'Get-FathomConfig',
        'New-FathomConfig',
        'Save-FathomConfig',
        'Test-FathomConfig',
        'Get-FathomEnvironment',
        'Get-FathomAssignment',
        'Add-FathomEnvironment',
        'Set-FathomEnvironment',
        'Remove-FathomEnvironment',
        'Get-FathomScope',
        'Add-FathomScope',
        'Set-FathomScope',
        'Remove-FathomScope',
        'Get-SnmpTarget',
        'Add-SnmpTarget',
        'Set-SnmpTarget',
        'Remove-SnmpTarget',
        'Get-SnmpUser',
        'Add-SnmpUser',
        'Set-SnmpUser',
        'Remove-SnmpUser',
        'Get-FathomWatch',
        'Add-FathomWatch',
        'Set-FathomWatch',
        'Remove-FathomWatch',
        'Get-FathomPolicy',
        'Add-FathomPolicy',
        'Set-FathomPolicy',
        'Remove-FathomPolicy',
        'Get-FathomSink',
        'Add-FathomSink',
        'Set-FathomSink',
        'Remove-FathomSink',
        'Get-FathomSecretStore',
        'Add-FathomSecretStore',
        'Set-FathomSecretStore',
        'Remove-FathomSecretStore',
        'Get-FathomSecret',
        'Set-FathomSecret',
        'Remove-FathomSecret',
        'Set-SnmpIdentitySchedule',
        'Export-FathomConfig',
        'Get-SnmpIdentity',
        'Get-SnmpPort',
        'Get-SnmpNeighbor',
        'Get-SnmpLink',
        'Find-SnmpMachine',
        'Get-SnmpArpEntry',
        'Find-SnmpDevice',
        'Watch-SnmpValue',
        'Get-SnmpAgent',
        'Add-SnmpAgent',
        'Set-SnmpAgent',
        'Remove-SnmpAgent',
        'Receive-SnmpTrap',
        'Send-SnmpTrap',
        'ConvertTo-SnmpUsmKey',
        'Get-SnmpValue',
        'Set-SnmpValue',
        'Invoke-SnmpWalk',
        'Get-SnmpTable',
        'Get-SnmpModule',
        'Test-SnmpTarget',
        'Compare-SnmpValue',
        'Get-SnmpMibNode',
        'Import-SnmpMib',
        'Resolve-SnmpName',
        'Export-SnmpTemplate',
        'Export-SnmpRecording',
        'Import-SnmpRecording'
    )
    FunctionsToExport = @()
    VariablesToExport = @()
    AliasesToExport   = @()

    PrivateData = @{
        PSData = @{
            Tags         = @('SNMP', 'Networking', 'Monitoring', 'MIB', 'PSEdition_Core', 'Windows', 'Linux', 'MacOS')
            LicenseUri   = 'https://www.mozilla.org/en-US/MPL/2.0/'
            ProjectUri   = 'https://github.com/schroeder247/fathom'
            ReleaseNotes = 'https://github.com/schroeder247/fathom/blob/main/CHANGELOG.md'
            # 0.1.0-alpha.6 as PowerShell spells a pre-release: letters and digits, no dot.
            Prerelease = 'alpha6'
        }
    }
}
