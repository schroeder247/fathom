#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Build everything a Fathom release ships into one folder: the PowerShell module, the CLI for each platform,
the NuGet packages, and a SHA256SUMS file over all of them.

.DESCRIPTION
The version is the repository's own (Directory.Build.props: VersionPrefix-VersionSuffix), so a release built
here and one built by the release workflow are the same files. Nothing is tested here: run the build and
test gate first (dotnet build Fathom.slnx -warnaserror; dotnet test --solution Fathom.slnx), as the release
workflow does.

  Fathom-<version>.zip               the PowerShell module: a Fathom folder to put on $env:PSModulePath
  fathom-<version>-<rid>.tar.gz|zip   the CLI, self-contained and single-file, one per platform
  nuget/*.nupkg                       the SDK libraries
  SHA256SUMS.txt                      a checksum for every file above

.EXAMPLE
./tools/release.ps1
Builds into ./artifacts/release.
#>
[CmdletBinding()]
param(
    # Where the release goes; emptied first.
    [string] $Output = (Join-Path $PSScriptRoot '..' 'artifacts' 'release'),

    # The platforms the CLI is published for.
    [string[]] $Runtime = @('osx-arm64', 'osx-x64', 'linux-x64', 'linux-arm64', 'win-x64')
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed with exit code $LASTEXITCODE" }
}

$version = (& dotnet msbuild (Join-Path $root 'src/Fathom.Core/Fathom.Core.csproj') -getProperty:Version).Trim()
if (-not $version) { throw 'could not read the version from Directory.Build.props' }
Write-Host "Fathom $version"

if (Test-Path $Output) { Remove-Item -Recurse -Force $Output }
$null = New-Item -ItemType Directory -Path $Output
$staging = Join-Path $Output '.staging'

# The PowerShell module: the build output of Fathom.PowerShell, which carries every assembly it needs beside
# the DLL (CopyLocalLockFileAssemblies), in a folder named for the module.
$module = Join-Path $staging 'Fathom'
Invoke-Dotnet publish (Join-Path $root 'src/Fathom.PowerShell/Fathom.PowerShell.csproj') --configuration Release --output $module -warnaserror
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $module
Compress-Archive -Path $module -DestinationPath (Join-Path $Output "Fathom-$version.zip")

# The CLI: one self-contained, single-file executable per platform, so a machine needs no .NET to run it.
foreach ($rid in $Runtime) {
    $cli = Join-Path $staging "fathom-$rid"
    Invoke-Dotnet publish (Join-Path $root 'src/Fathom.Cli/Fathom.Cli.csproj') --configuration Release --runtime $rid --self-contained --output $cli '-p:PublishSingleFile=true' '-p:IncludeAllContentForSelfExtract=true' '-p:DebugType=none' '-p:PublishDocumentationFiles=false' '-p:PublishReferencesDocumentationFiles=false'
    Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $cli
    $name = "fathom-$version-$rid"
    if ($rid -like 'win-*') {
        Compress-Archive -Path (Join-Path $cli '*') -DestinationPath (Join-Path $Output "$name.zip")
    }
    else {
        & tar -czf (Join-Path $Output "$name.tar.gz") -C $cli .
        if ($LASTEXITCODE -ne 0) { throw "tar failed for $rid" }
    }
}

# The SDK libraries, as the CI's pack step makes them.
Invoke-Dotnet pack (Join-Path $root 'Fathom.slnx') --configuration Release --output (Join-Path $Output 'nuget') -warnaserror

Remove-Item -Recurse -Force $staging
Push-Location $Output
try {
    Get-ChildItem -File -Recurse | Where-Object Name -NE 'SHA256SUMS.txt' | Sort-Object FullName | ForEach-Object {
        $relative = [System.IO.Path]::GetRelativePath($Output, $_.FullName).Replace('\', '/')
        '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -Path $_.FullName).Hash.ToLowerInvariant(), $relative
    } | Set-Content -Path 'SHA256SUMS.txt'
}
finally { Pop-Location }

Get-ChildItem -File -Recurse $Output | Sort-Object FullName | ForEach-Object {
    '{0,10:N0} KB  {1}' -f ($_.Length / 1KB), [System.IO.Path]::GetRelativePath($Output, $_.FullName)
}
