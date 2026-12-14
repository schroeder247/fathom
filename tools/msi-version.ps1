#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
The version an MSI carries for a Fathom version: dot-source it for ConvertTo-MsiVersion.

.DESCRIPTION
An MSI's ProductVersion is major.minor.build, each at most 255.255.65535, and Windows Installer orders upgrades by it
alone, so a pre-release has to sort below its release in three numbers: build = patch * 1000 + the stage (alpha 100,
beta 200, rc 300, the release 900) + the pre-release number. 0.1.0-alpha.6 is 0.1.106, 0.1.0-rc.2 is 0.1.302 and 0.1.0
is 0.1.900. tools/package-windows.ps1 stamps the MSIs with it, and tools/package-manifests.ps1 gives it to winget as
the DisplayVersion Windows shows, so winget can match the installed MSI to the release it came from.
#>

function ConvertTo-MsiVersion([string] $semver) {
    if ($semver -notmatch '^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(-(?<stage>alpha|beta|rc)\.(?<n>\d+))?(\+.*)?$') {
        throw "'$semver' is not a version the MSI can say: major.minor.patch, optionally -alpha.N, -beta.N or -rc.N"
    }
    $stage = $Matches.stage ? @{ alpha = 100; beta = 200; rc = 300 }[$Matches.stage] : 900
    $n = [int]($Matches.n ?? 0)
    if ($n -gt 99) { throw "'$semver': a pre-release number above 99 does not fit the MSI's build field" }
    $build = [int]$Matches.patch * 1000 + $stage + $n
    if ([int]$Matches.major -gt 255 -or [int]$Matches.minor -gt 255 -or $build -gt 65535) { throw "'$semver' is beyond what an MSI version can hold (255.255.65535)" }
    return "$($Matches.major).$($Matches.minor).$build"
}
