#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Build the Windows installers -- fathom-snmp-<version>-win-x64.msi and -win-arm64.msi -- from a release folder.

.DESCRIPTION
The MSI is built from what tools/release.ps1 made (the CLI's zip for each architecture, the module's zip, the SDK's
packages), so it carries the same files as the release's other forms; installer/windows/Package.wxs says what goes
where. It runs on Windows only: WiX writes the MSI through Windows Installer itself (msi.dll), so the release builds it
on a Windows runner. SHA256SUMS.txt is not touched; tools/checksums.ps1 runs after every packaging step.

The MSI's version is numeric -- major.minor.build, and Windows Installer compares only those three to decide an
upgrade -- so a SemVer pre-release is folded into the build field: build = patch * 1000 + stage + n, where alpha is
100, beta 200, rc 300 and a release 900. 0.1.0-alpha.6 is 0.1.106, 0.1.0 is 0.1.900, and 0.1.1-beta.2 is 0.1.1202:
each later SemVer is a higher MSI version.

.EXAMPLE
./tools/package-windows.ps1 -Release artifacts/release
#>
[CmdletBinding()]
param(
    # The release folder tools/release.ps1 built; the MSIs are written into it.
    [string] $Release = (Join-Path $PSScriptRoot '..' 'artifacts' 'release'),

    # The release's version; the repository's own by default.
    [string] $Version,

    # The module's folder version (Fathom.Snmp.psd1's ModuleVersion); the repository's own by default.
    [string] $ModuleVersion,

    # The architectures to build an MSI for.
    [ValidateSet('x64', 'arm64')] [string[]] $Platform = @('x64', 'arm64')
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'the MSI is built on Windows: WiX writes it through Windows Installer itself (msi.dll)' }
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$Release = Resolve-Path $Release

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed with exit code $LASTEXITCODE" }
}

# ConvertTo-MsiVersion: the version a SemVer maps to (see the description), shared with the winget manifest.
. (Join-Path $PSScriptRoot 'msi-version.ps1')

# The license as the installer shows it: RTF, the text escaped, one paragraph per line.
function ConvertTo-Rtf([string] $text) {
    $body = [System.Text.StringBuilder]::new()
    foreach ($character in $text.Replace("`r`n", "`n").ToCharArray()) {
        switch ($character) {
            '\' { [void]$body.Append('\\') }
            '{' { [void]$body.Append('\{') }
            '}' { [void]$body.Append('\}') }
            "`n" { [void]$body.Append("\par`n") }
            default { if ([int]$character -gt 127) { [void]$body.Append("\u$([int]$character)?") } else { [void]$body.Append($character) } }
        }
    }
    return "{\rtf1\ansi\deff0{\fonttbl{\f0 Consolas;}}\f0\fs16`n$body}"
}

if (-not $Version) { $Version = (& dotnet msbuild (Join-Path $root 'src/Fathom.Snmp.Core/Fathom.Snmp.Core.csproj') -getProperty:Version).Trim() }
if (-not $ModuleVersion) { $ModuleVersion = (Import-PowerShellDataFile (Join-Path $root 'src/Fathom.Snmp.PowerShell/Fathom.Snmp.psd1')).ModuleVersion }
$productVersion = ConvertTo-MsiVersion $Version
Write-Host "Fathom ${Version}: MSI version $productVersion, module folder $ModuleVersion"

$moduleZip = Join-Path $Release "Fathom.Snmp-$Version.zip"
$packages = Join-Path $Release 'nuget'
if (-not (Test-Path $moduleZip)) { throw "the release has no module zip '$moduleZip': run tools/release.ps1 first" }
if (-not (Get-ChildItem -Path $packages -Filter *.nupkg -ErrorAction SilentlyContinue)) { throw "the release has no SDK packages in '$packages'" }

$staging = Join-Path $Release '.windows'
if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
$null = New-Item -ItemType Directory -Path $staging
try {
    Expand-Archive -Path $moduleZip -DestinationPath (Join-Path $staging 'module')
    $license = Join-Path $staging 'License.rtf'
    Set-Content -Path $license -Value (ConvertTo-Rtf (Get-Content -Raw (Join-Path $root 'LICENSE'))) -Encoding ascii

    foreach ($platform in $Platform) {
        $cliZip = Join-Path $Release "fathom-snmp-$Version-win-$platform.zip"
        if (-not (Test-Path $cliZip)) { throw "the release has no CLI for win-$platform ('$cliZip'): build it with tools/release.ps1 -Runtime win-$platform" }
        $cli = Join-Path $staging "cli-$platform"
        Expand-Archive -Path $cliZip -DestinationPath $cli
        $out = Join-Path $staging "msi-$platform"
        # Each architecture its own intermediate folder: the second build in a shared one finds the first's outputs up to
        # date, skips the link, and has no MSI of its own name to copy.
        $obj = Join-Path $staging "obj-$platform"
        Invoke-Dotnet build (Join-Path $root 'installer/windows/Fathom.Installer.wixproj') --configuration Release --output $out `
            "-p:IntermediateOutputPath=$obj/" "-p:InstallerPlatform=$platform" "-p:FathomVersion=$Version" "-p:ProductVersion=$productVersion" "-p:ModuleVersion=$ModuleVersion" `
            "-p:CliDir=$cli" "-p:ModuleDir=$(Join-Path $staging 'module' 'Fathom.Snmp')" "-p:PackagesDir=$packages" "-p:LicenseRtf=$license"
        Copy-Item (Join-Path $out "fathom-snmp-$Version-win-$platform.msi") $Release
        Write-Host "fathom-snmp-$Version-win-$platform.msi"
    }
}
finally {
    Remove-Item -Recurse -Force $staging -ErrorAction SilentlyContinue
}
