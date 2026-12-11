# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

<#
.SYNOPSIS
Writes each library's PublicAPI.Unshipped.txt from what the library exposes, after an intentional change to its public
surface.

.DESCRIPTION
Every library declares its public surface in PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt, beside its project
(Directory.Build.targets), and the build fails while the files and the assembly disagree: RS0016 for a member nobody
declared, RS0017 for a declared member that is gone. This script runs the analyzer's own code fix through
`dotnet format analyzers`, which adds and removes the lines as the compiler sees them; a line written by hand, with its
return type and nullability spelled out, is how a file drifts from the assembly.

- RS0016 and RS0017 are asked for together: dotnet format applies neither code fix when one is asked for alone.
- --include-generated is needed: the typed MIB modules and the configuration binder are generated, and without it the
  workspace never sees a generator's output, so it would never declare it.
- One pass does not always declare everything: dotnet format applies one fix per diagnostic location, and a record's
  synthesized members share the record's. The script runs the fix and a build until the build reports no RS0016 or
  RS0017, at most five times, then fails with the build's errors if any remain.
- The libraries run in dependency order, so a library builds against references whose files are already right.

PublicAPI.Shipped.txt is never written here. It stays empty until the first stable release, which moves the unshipped
lines into it.

.PARAMETER Project
The libraries to refresh, by folder name (Fathom.Snmp.Core). Every library when left out.

.EXAMPLE
./tools/refresh-public-api.ps1

Refreshes every library's PublicAPI.Unshipped.txt.

.EXAMPLE
./tools/refresh-public-api.ps1 -Project Fathom.Snmp.Core

Refreshes Fathom.Snmp.Core's file alone.
#>
[CmdletBinding()]
param(
    [string[]] $Project
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Path $PSScriptRoot -Parent

# Dependency order: a library comes after every library it references.
$libraries = @(
    'Fathom.Snmp.Asn'
    'Fathom.Snmp.Compute'
    'Fathom.Snmp.Wire'
    'Fathom.Snmp.Core'
    'Fathom.Snmp.AgentX'
    'Fathom.Snmp.Analysis'
    'Fathom.Snmp.AspNetCore'
    'Fathom.Snmp.Configuration'
    'Fathom.Snmp.Ldap'
    'Fathom.Snmp.Mib.Runtime'
    'Fathom.Snmp.Store'
    'Fathom.Snmp.Templates'
    'Fathom.Snmp.Testing'
    'Fathom.Snmp.Testing.Containers'
    'Fathom.Snmp.PowerShell'
)

$tracked = Get-ChildItem -Path (Join-Path -Path $root -ChildPath 'src') -Directory |
    Where-Object -FilterScript { Test-Path -Path (Join-Path -Path $_.FullName -ChildPath 'PublicAPI.Unshipped.txt') } |
    Select-Object -ExpandProperty Name
$difference = Compare-Object -ReferenceObject $libraries -DifferenceObject @($tracked)
if ($difference) {
    $listed = ($difference | ForEach-Object -Process { "$($_.InputObject) ($(if ($_.SideIndicator -eq '<=') { 'listed, no PublicAPI files' } else { 'has PublicAPI files, not listed' }))" }) -join ', '
    throw "refresh-public-api: the list in this script and the libraries with PublicAPI files differ: $listed"
}

if ($Project) {
    $Project = $Project -split ',' | ForEach-Object -Process { $_.Trim() }   # pwsh -File passes A,B as one string
    $unknown = $Project | Where-Object -FilterScript { $_ -notin $libraries }
    if ($unknown) { throw "refresh-public-api: not a library under the rule: $($unknown -join ', ')" }
    $libraries = $libraries | Where-Object -FilterScript { $_ -in $Project }
}

foreach ($library in $libraries) {
    $csproj = Join-Path -Path $root -ChildPath "src/$library/$library.csproj"
    $declared = $false
    for ($pass = 1; $pass -le 5 -and -not $declared; $pass++) {
        & dotnet format analyzers $csproj --diagnostics RS0016 RS0017 --include-generated | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "refresh-public-api: dotnet format failed on $library" }
        $build = & dotnet build $csproj -warnaserror -nologo -consoleLoggerParameters:NoSummary 2>&1
        $declared = -not ($build -match 'error RS001[67]')
    }
    if (-not $declared) {
        throw "refresh-public-api: $library still has undeclared or removed members after five passes:`n$(($build -match 'error RS001[67]' | Select-Object -Unique) -join "`n")"
    }
    if ($LASTEXITCODE -ne 0) {
        throw "refresh-public-api: $library's API files are right, but it does not build:`n$(($build -match ': error ' | Select-Object -Unique) -join "`n")"
    }
    $lines = (Get-Content -Path (Join-Path -Path $root -ChildPath "src/$library/PublicAPI.Unshipped.txt")).Count - 1
    Write-Information -MessageData "$library`: $lines member(s) declared" -InformationAction Continue
}
