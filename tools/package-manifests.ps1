#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Render the package managers' manifests for a release -- Homebrew, Scoop, winget -- with the release's own checksums.

.DESCRIPTION
Each manifest names files the release carries and their SHA-256, so it is rendered last, from the finished folder:
installer/homebrew/fathom-snmp.rb.in, installer/scoop/fathom-snmp.json.in and installer/winget/*.yaml.in, into
manifests/homebrew, manifests/scoop and manifests/winget/<version> in the release folder. A placeholder is {{VERSION}},
{{URL}} (the release's download folder), {{DATE}}, {{MSIVERSION}} (the version the MSIs carry, tools/msi-version.ps1), or
{{SHA256:<file>}}; a manifest naming a file the release does not
carry is refused, naming the file, rather than published with a hole in it. The Arch PKGBUILD is rendered by
tools/package-linux.ps1 beside the packages it describes.

.EXAMPLE
./tools/package-manifests.ps1 -Release artifacts/release
#>
[CmdletBinding()]
param(
    # The finished release folder: every package already in it.
    [string] $Release = (Join-Path $PSScriptRoot '..' 'artifacts' 'release'),

    # The release's version; the repository's own by default.
    [string] $Version
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$Release = Resolve-Path $Release
if (-not $Version) { $Version = (& dotnet msbuild (Join-Path $root 'src/Fathom.Snmp.Core/Fathom.Snmp.Core.csproj') -getProperty:Version).Trim() }
. (Join-Path $PSScriptRoot 'msi-version.ps1')

$values = @{
    VERSION    = $Version
    MSIVERSION = ConvertTo-MsiVersion $Version
    URL        = "https://github.com/schroeder247/fathom/releases/download/v$Version"
    DATE       = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
}

function Expand-Template([string] $template, [string] $destination) {
    $text = (Get-Content -Raw $template) -replace '\{\{(VERSION|MSIVERSION|URL|DATE)\}\}', { $values[$_.Groups[1].Value] }
    $text = [regex]::Replace($text, '\{\{SHA256:(?<file>[^}]+)\}\}', {
            param($match)
            $file = Join-Path $Release $match.Groups['file'].Value
            if (-not (Test-Path $file)) { throw "$([System.IO.Path]::GetFileName($template)) names '$($match.Groups['file'].Value)', which the release does not carry" }
            (Get-FileHash -Algorithm SHA256 -Path $file).Hash.ToLowerInvariant()
        })
    if ($text -match '\{\{') { throw "$([System.IO.Path]::GetFileName($template)) has a placeholder nothing fills: $([regex]::Match($text, '\{\{[^}]*\}\}').Value)" }
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $destination)
    Set-Content -Path $destination -Value $text.TrimEnd() -NoNewline:$false
    Write-Host ([System.IO.Path]::GetRelativePath($Release, $destination))
}

$manifests = Join-Path $Release 'manifests'
Expand-Template (Join-Path $root 'installer/homebrew/fathom-snmp.rb.in') (Join-Path $manifests 'homebrew/fathom-snmp.rb')
Expand-Template (Join-Path $root 'installer/scoop/fathom-snmp.json.in') (Join-Path $manifests 'scoop/fathom-snmp.json')
foreach ($template in Get-ChildItem (Join-Path $root 'installer/winget') -Filter *.yaml.in) {
    Expand-Template $template.FullName (Join-Path $manifests "winget/$Version" ($template.Name -replace '\.in$'))
}
