#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Build the fathom-snmp container image (installer/container/Dockerfile) from a release folder: one platform loaded into the
local engine to try, or every platform pushed to a registry.

.DESCRIPTION
The image runs the release's own linux-x64 and linux-arm64 programs, taken from the release's tarballs, so it is the
same program every other form ships. The labels are the OCI ones a registry shows, and org.opencontainers.image.source
links the package on ghcr.io to the repository. Needs Docker with buildx.

.EXAMPLE
./tools/package-container.ps1 -Release artifacts/release -Tag fathom:test
Builds linux/amd64 and loads it, to `docker run --rm fathom:test --version`.

.EXAMPLE
./tools/package-container.ps1 -Release artifacts/release -Tag ghcr.io/schroeder247/fathom-snmp:0.1.0 -Platform linux/amd64, linux/arm64 -Push
#>
[CmdletBinding()]
param(
    # The release folder tools/release.ps1 built.
    [string] $Release = (Join-Path $PSScriptRoot '..' 'artifacts' 'release'),

    # The release's version; the repository's own by default.
    [string] $Version,

    # The image's names.
    [Parameter(Mandatory)] [string[]] $Tag,

    # The platforms to build.
    [ValidateSet('linux/amd64', 'linux/arm64')] [string[]] $Platform = @('linux/amd64'),

    # Push to the registry the tags name, rather than load one platform into the local engine.
    [switch] $Push
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$Release = Resolve-Path $Release
if (-not $Version) { $Version = (& dotnet msbuild (Join-Path $root 'src/Fathom.Snmp.Core/Fathom.Snmp.Core.csproj') -getProperty:Version).Trim() }
if (-not $Push -and $Platform.Count -ne 1) { throw 'the local engine loads one platform at a time: give one -Platform, or -Push' }

$context = Join-Path $Release '.container'
if (Test-Path $context) { Remove-Item -Recurse -Force $context }
try {
    foreach ($platform in $Platform) {
        $arch = $platform.Split('/')[1]
        $rid = @{ amd64 = 'linux-x64'; arm64 = 'linux-arm64' }[$arch]
        $tarball = Join-Path $Release "fathom-snmp-$Version-$rid.tar.gz"
        if (-not (Test-Path $tarball)) { throw "the release has no '$tarball' for $platform" }
        # The program's folder, modes kept, and its license files apart, for /usr/share/doc.
        $program = Join-Path $context "cli/$arch/program"
        $doc = Join-Path $context "cli/$arch/doc"
        $null = New-Item -ItemType Directory -Force -Path $program, $doc
        & tar -xzf $tarball -C $program
        if ($LASTEXITCODE -ne 0) { throw "tar failed for $tarball" }
        Move-Item (Join-Path $program 'LICENSE'), (Join-Path $program 'THIRD-PARTY-NOTICES.md') $doc
    }

    $arguments = @('buildx', 'build', '--file', (Join-Path $root 'installer/container/Dockerfile'), '--platform', ($Platform -join ','),
        '--label', 'org.opencontainers.image.title=fathom-snmp',
        '--label', 'org.opencontainers.image.description=SNMP from the command line: read, walk, tabulate and write devices by name',
        '--label', "org.opencontainers.image.version=$Version",
        '--label', 'org.opencontainers.image.licenses=MPL-2.0 AND Apache-2.0 AND BSD-3-Clause AND MIT AND MIT-CMU',
        '--label', 'org.opencontainers.image.source=https://github.com/schroeder247/fathom',
        '--label', 'org.opencontainers.image.documentation=https://schroeder247.github.io/fathom/')
    foreach ($name in $Tag) { $arguments += '--tag', $name }
    $arguments += $Push ? '--push' : '--load'
    $arguments += $context
    & docker @arguments
    if ($LASTEXITCODE -ne 0) { throw "docker buildx build failed with exit code $LASTEXITCODE" }
}
finally {
    Remove-Item -Recurse -Force $context -ErrorAction SilentlyContinue
}
