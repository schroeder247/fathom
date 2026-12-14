#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Write SHA256SUMS.txt over every file in a release folder.

.DESCRIPTION
One checksum file for the whole release, written last: tools/release.ps1 writes it, and the packaging steps that add
installers to the folder (tools/package-*.ps1) are followed by this again, so it always covers every file shipped.
Each file is named as a GitHub release names its asset -- by its file name alone, whatever folder it was built in -- so
`sha256sum -c SHA256SUMS.txt --ignore-missing` (or `shasum -a 256 -c`) checks a folder of downloads; two files with one
name would be one asset, and are refused.
#>
[CmdletBinding()]
param(
    # The release folder.
    [Parameter(Mandatory)] [string] $Release
)

$ErrorActionPreference = 'Stop'
$folder = Resolve-Path $Release
$files = @(Get-ChildItem -File -Recurse -Path $folder | Where-Object Name -NE 'SHA256SUMS.txt' | Sort-Object Name)
$twice = @($files | Group-Object Name | Where-Object Count -GT 1 | ForEach-Object Name)
if ($twice) { throw "the release has more than one file named $($twice -join ', '): a release asset is named by its file name alone" }
$files | ForEach-Object { '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -Path $_.FullName).Hash.ToLowerInvariant(), $_.Name } |
    Set-Content -Path (Join-Path $folder 'SHA256SUMS.txt')
