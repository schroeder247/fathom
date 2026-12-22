#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Prove a built release works on this machine: the checksums match, the CLI for this platform runs and reads
a device, the packages type a vendor's MIB in a project of their own, and the PowerShell module imports, exports every cmdlet it declares and reads the same device.

.DESCRIPTION
What the test suite proves is the source; this proves the shipped files. It unpacks the archives
tools/release.ps1 wrote, starts the documentation lab (samples/Lab: core-1 on 127.0.0.1:1161), and reads
sysName.0 through the CLI and through the module. CI runs it on Linux, Windows and macOS.

.EXAMPLE
./tools/release.ps1 -Runtime osx-arm64; ./tools/smoke.ps1
#>
[CmdletBinding()]
param(
    # The folder tools/release.ps1 built.
    [string] $Release = (Join-Path $PSScriptRoot '..' 'artifacts' 'release')
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$Release = Resolve-Path $Release
$work = Join-Path ([System.IO.Path]::GetTempPath()) "fathom-smoke-$PID"
$null = New-Item -ItemType Directory -Force -Path $work

function Assert-That([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw "smoke: $Message" }
    Write-Host "ok  $Message"
}

# 1. Every file is the one the checksum file names. The file names each by the name it downloads as from the release
#    page, which is flat (tools/checksums.ps1), so a name is found wherever it sits in the folder.
$byName = @{}
Get-ChildItem -File -Recurse -Path $Release | Where-Object Name -NE 'SHA256SUMS.txt' | ForEach-Object { $byName[$_.Name] = $_.FullName }
foreach ($line in Get-Content (Join-Path $Release 'SHA256SUMS.txt')) {
    $hash, $name = $line -split '\s+\*?', 2
    Assert-That $byName.ContainsKey($name) "the release holds $name"
    $actual = (Get-FileHash $byName[$name] -Algorithm SHA256).Hash
    if ($actual -ne $hash.ToUpperInvariant()) { throw "smoke: $name does not match its checksum" }
}
Assert-That $true 'every file matches SHA256SUMS.txt'

# 2. The CLI for this platform: unpack it and ask its version.
$rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
# The command line's own archive, by its extension: the release folder also holds the installers once they are built
# into it (fathom-snmp-<version>-win-x64.msi, -osx-arm64.pkg), which a bare "-$rid.*" matches and which sort first.
$archive = Get-ChildItem $Release -Filter "fathom-snmp-*-$rid$($rid -like 'win-*' ? '.zip' : '.tar.gz')" | Select-Object -First 1
Assert-That ($null -ne $archive) "a CLI archive for $rid"
$version = $archive.Name -replace ('^fathom-snmp-(.+)-' + [regex]::Escape($rid) + '\..*$'), '$1'
$cliDir = Join-Path $work 'cli'
$null = New-Item -ItemType Directory -Force -Path $cliDir
if ($archive.Extension -eq '.zip') { Expand-Archive $archive.FullName $cliDir } else { tar -xzf $archive.FullName -C $cliDir }
# The archive is the program's folder: fathom (fathom.exe) beside fathom.dll and the runtime it carries.
$fathom = Get-Item -ErrorAction SilentlyContinue (Join-Path $cliDir ($rid -like 'win-*' ? 'fathom.exe' : 'fathom'))
Assert-That ($null -ne $fathom) 'the archive holds the fathom executable'
$reported = & $fathom.FullName --version
Assert-That ("$reported" -like "*$version*") "fathom --version reports $version (said '$reported')"

# 2b. The shipped CLI compiles a MIB: Roslyn needs its references as files, which the shipped folder must hold --
#     a packaging fault no test of the source can see.
$mibs = Join-Path $work 'mibs'
$null = New-Item -ItemType Directory -Force -Path $mibs
Set-Content -Path (Join-Path $mibs 'SMOKE-MIB.mib') -Value @'
SMOKE-MIB DEFINITIONS ::= BEGIN
IMPORTS MODULE-IDENTITY, OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;
smokeMIB MODULE-IDENTITY
    LAST-UPDATED "202601010000Z"
    ORGANIZATION "Fathom"
    CONTACT-INFO "smoke@example.invalid"
    DESCRIPTION  "Compiled by the shipped CLI."
    ::= { enterprises 9995 }
smokeValue OBJECT-TYPE
    SYNTAX      Integer32
    MAX-ACCESS  read-only
    STATUS      current
    DESCRIPTION "A value."
    ::= { smokeMIB 1 }
END
'@
$env:FATHOM_MIBS_HOME = Join-Path $work 'mib-caches'
try {
    $compiled = & $fathom.FullName mib import (Join-Path $mibs 'SMOKE-MIB.mib') 2>&1
    Assert-That ($LASTEXITCODE -eq 0 -and "$compiled" -like 'SMOKE-MIB*') "the CLI compiles a MIB into its cache (said '$compiled')"
}
finally { Remove-Item Env:FATHOM_MIBS_HOME }

# 2c. The packages compile a vendor's MIB in a project of the consumer's own: tools/package-smoke, copied out of the
#     repository so none of its build files apply, restored from the release's packages into a cache of its own.
$consumer = Join-Path $work 'consumer'
Copy-Item -Recurse (Join-Path $root 'tools' 'package-smoke') $consumer
Get-ChildItem -Directory $consumer | Where-Object Name -In 'bin', 'obj' | Remove-Item -Recurse -Force
Set-Content -Path (Join-Path $consumer 'nuget.config') -Value @"
<configuration>
  <packageSources>
    <clear />
    <add key="release" value="$(Join-Path $Release 'nuget')" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"@
Push-Location $consumer
try {
    $env:NUGET_PACKAGES = Join-Path $work 'nuget-cache'
    & dotnet run --configuration Release "-p:FathomVersion=$version"
    Assert-That ($LASTEXITCODE -eq 0) 'a project outside the repository types a vendor MIB from the packages alone'
}
finally {
    Remove-Item Env:NUGET_PACKAGES
    Pop-Location
}

# 3. The documentation lab, for something to read.
# Built first and started as its own process: `dotnet run` would leave the lab running as an orphan when stopped.
& dotnet build (Join-Path $root 'samples' 'Lab') --configuration Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'smoke: the documentation lab did not build' }
$labDll = Join-Path $root 'samples' 'Lab' 'bin' 'Release' 'net10.0' 'Lab.dll'
$lab = Start-Process dotnet -ArgumentList $labDll -PassThru `
    -RedirectStandardOutput (Join-Path $work 'lab.out') -RedirectStandardError (Join-Path $work 'lab.err')
try {
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    do {
        Start-Sleep -Seconds 2
        $read = & $fathom.FullName get 127.0.0.1:1161 sysName.0 2>$null
    } until ($LASTEXITCODE -eq 0 -or [DateTime]::UtcNow -gt $deadline -or $lab.HasExited)
    Assert-That ("$read" -like '*core-1*') "the CLI reads sysName.0 from the lab (said '$read')"

    # 4. The module: import it from the zip as a user would, and read the same object.
    # By its exact name: Windows matches names without case, so a pattern like Fathom-*.zip also finds the CLI's zip.
    Expand-Archive (Join-Path $Release "Fathom.Snmp-$version.zip") (Join-Path $work 'module')
    $manifest = Join-Path $work 'module' 'Fathom.Snmp' 'Fathom.Snmp.psd1'
    $declared = (Import-PowerShellDataFile $manifest).CmdletsToExport
    $module = Import-Module $manifest -PassThru -Force
    Assert-That ($module.ExportedCmdlets.Count -eq $declared.Count) "the module exports all $($declared.Count) cmdlets it declares"
    $value = Get-SnmpValue -Target 127.0.0.1:1161 -Object sysName.0
    Assert-That ("$value" -like '*core-1*') "Get-SnmpValue reads sysName.0 from the lab (said '$value')"
}
finally {
    if (-not $lab.HasExited) { Stop-Process -Id $lab.Id -Force }
    Remove-Module Fathom.Snmp -ErrorAction SilentlyContinue
}
Write-Host "smoke: the $rid release works"
