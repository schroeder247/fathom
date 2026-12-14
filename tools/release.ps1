#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Build everything a Fathom release ships into one folder: the PowerShell module, the CLI for each platform,
the NuGet packages, and a SHA256SUMS file over all of them.

.DESCRIPTION
The version is the repository's own (Directory.Build.props: VersionPrefix-VersionSuffix), so a release built
here and one built by the release workflow are the same files. Nothing is tested here but the one thing the gate
cannot see -- that the .NET runtime each command line carries has its notice in THIRD-PARTY-NOTICES.md: run the build
and test gate first (dotnet build Fathom.slnx -warnaserror; dotnet test --solution Fathom.slnx), as the release
workflow does.

  Fathom.Snmp-<version>.zip                       the PowerShell module: a Fathom.Snmp folder to put on $env:PSModulePath
  fathom-snmp-<version>-<rid>.tar.gz|zip           the CLI, self-contained (no .NET needed), one per platform: a folder to
                                              unpack and run, the same folder every installer installs
  fathom-snmp-<version>-<rid>-bundle.tar.gz|zip    the CLI, the module and the SDK packages, with an install script, for
                                              an install by hand, system-wide or for one user, on any platform
  nuget/*.nupkg                               the SDK libraries
  tool/Fathom.Snmp.Cli.<version>.nupkg             the CLI as a .NET tool: dotnet tool install --global Fathom.Snmp.Cli
  SHA256SUMS.txt                              a checksum for every file above

The installers are built from this folder, each on its own platform: tools/package-windows.ps1 (MSI),
tools/package-linux.ps1 (deb, rpm, Arch), tools/package-macos.ps1 (pkg), then tools/package-manifests.ps1 (Homebrew,
Scoop, winget) and tools/checksums.ps1 again.

.EXAMPLE
./tools/release.ps1
Builds into ./artifacts/release.
#>
[CmdletBinding()]
param(
    # Where the release goes; emptied first.
    [string] $Output = (Join-Path $PSScriptRoot '..' 'artifacts' 'release'),

    # The platforms the CLI is published for.
    [string[]] $Runtime = @('osx-arm64', 'osx-x64', 'linux-x64', 'linux-arm64', 'win-x64', 'win-arm64')
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed with exit code $LASTEXITCODE" }
}

$version = (& dotnet msbuild (Join-Path $root 'src/Fathom.Snmp.Core/Fathom.Snmp.Core.csproj') -getProperty:Version).Trim()
if (-not $version) { throw 'could not read the version from Directory.Build.props' }
Write-Host "Fathom $version"

if (Test-Path $Output) { Remove-Item -Recurse -Force $Output }
$null = New-Item -ItemType Directory -Path $Output
$staging = Join-Path $Output '.staging'

# The PowerShell module: the build output of Fathom.Snmp.PowerShell, which carries every assembly it needs beside
# the DLL (CopyLocalLockFileAssemblies), in a folder named for the module.
$module = Join-Path $staging 'Fathom.Snmp'
Invoke-Dotnet publish (Join-Path $root 'src/Fathom.Snmp.PowerShell/Fathom.Snmp.PowerShell.csproj') --configuration Release --output $module -warnaserror
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $module
Compress-Archive -Path $module -DestinationPath (Join-Path $Output "Fathom.Snmp-$version.zip")

# The CLI: self-contained per platform, so a machine needs no .NET to run it, and a folder rather than one file. The MIB
# compiler hands Roslyn the framework's and Fathom's assemblies by path, which a single file has only once it extracts
# itself into every user's temp folder -- files no uninstall can reach. A folder is what an installed .NET program is
# (as PowerShell and dotnet install), what each installer here installs whole, and what removes cleanly.
# The notices it carries name the .NET runtime by the notice of the packages built with it (ThirdPartyNoticesTests, which
# has no runtime pack to read), so each folder's own runtime pack -- in NuGet's global packages folder once published --
# is checked here: a runtime whose notice THIRD-PARTY-NOTICES.md does not reproduce does not ship.
$globalPackages = ((& dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', '').Trim()
$notices = (Get-Content -Raw (Join-Path $root 'THIRD-PARTY-NOTICES.md')).ReplaceLineEndings("`n")
foreach ($rid in $Runtime) {
    $cli = Join-Path $staging "fathom-snmp-$rid"
    Invoke-Dotnet publish (Join-Path $root 'src/Fathom.Snmp.Cli/Fathom.Snmp.Cli.csproj') --configuration Release --runtime $rid --self-contained --output $cli '-p:DebugType=none' '-p:PublishDocumentationFiles=false' '-p:PublishReferencesDocumentationFiles=false'
    $pack = (Get-Content -Raw (Join-Path $cli 'fathom.deps.json') | ConvertFrom-Json -AsHashtable).libraries.Keys | Where-Object { $_ -like 'runtimepack.*' }
    $packId, $packVersion = ($pack -replace '^runtimepack\.', '') -split '/'
    $runtimeNotice = (Get-Content -Raw (Join-Path $globalPackages $packId.ToLowerInvariant() $packVersion 'THIRD-PARTY-NOTICES.TXT')).ReplaceLineEndings("`n").TrimEnd()
    if (-not $notices.Contains($runtimeNotice)) {
        throw "THIRD-PARTY-NOTICES.md does not reproduce the notice of $packId $packVersion, the runtime the $rid folder carries: render it again (CONTRIBUTING, Releasing)"
    }
    Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $cli
    $name = "fathom-snmp-$version-$rid"
    if ($rid -like 'win-*') {
        Compress-Archive -Path (Join-Path $cli '*') -DestinationPath (Join-Path $Output "$name.zip")
    }
    else {
        & tar -czf (Join-Path $Output "$name.tar.gz") -C $cli .
        if ($LASTEXITCODE -ne 0) { throw "tar failed for $rid" }
    }
}

# The SDK libraries, as the CI's pack step makes them.
$packages = Join-Path $Output 'nuget'
Invoke-Dotnet pack (Join-Path $root 'Fathom.slnx') --configuration Release --output $packages -warnaserror

# The CLI as a .NET tool, for a machine that has the .NET 10 runtime: a deliberate pack of the one project, as its
# project file says, not a side effect of packing the solution.
Invoke-Dotnet pack (Join-Path $root 'src/Fathom.Snmp.Cli/Fathom.Snmp.Cli.csproj') --configuration Release --output (Join-Path $Output 'tool') '-p:FathomTool=true' -warnaserror

# The bundles: everything a machine takes, laid out as it installs, with the script that installs it -- install.sh on
# Linux and macOS, install.ps1 on Windows -- for wherever a package manager is not the way in.
$moduleVersion = (Import-PowerShellDataFile (Join-Path $root 'src/Fathom.Snmp.PowerShell/Fathom.Snmp.psd1')).ModuleVersion
foreach ($rid in $Runtime) {
    $name = "fathom-snmp-$version-$rid"
    $bundle = Join-Path $staging 'bundles' $name
    $null = New-Item -ItemType Directory -Force -Path (Join-Path $bundle 'share/powershell/Modules/Fathom.Snmp'), (Join-Path $bundle 'share/fathom-snmp/packages'), (Join-Path $bundle 'share/doc/fathom-snmp')
    # The CLI's folder: bin on Windows, as the MSI installs it; lib/fathom-snmp elsewhere, linked into bin as the packages link it.
    $program = Join-Path $bundle ($rid -like 'win-*' ? 'bin' : 'lib/fathom-snmp')
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $program)
    Copy-Item -Recurse (Join-Path $staging "fathom-snmp-$rid") $program
    Remove-Item (Join-Path $program 'LICENSE'), (Join-Path $program 'THIRD-PARTY-NOTICES.md')
    Copy-Item -Recurse $module (Join-Path $bundle "share/powershell/Modules/Fathom.Snmp/$moduleVersion")
    Copy-Item (Join-Path $packages '*.nupkg') (Join-Path $bundle 'share/fathom-snmp/packages')
    Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') (Join-Path $bundle 'share/doc/fathom-snmp')
    if ($rid -like 'win-*') {
        Copy-Item (Join-Path $root 'installer/bundle/install.ps1') $bundle
        Compress-Archive -Path $bundle -DestinationPath (Join-Path $Output "$name-bundle.zip")
    }
    else {
        Copy-Item (Join-Path $root 'installer/bundle/install.sh') $bundle
        if (-not $IsWindows) { & chmod 0755 (Join-Path $bundle 'install.sh') }
        & tar -czf (Join-Path $Output "$name-bundle.tar.gz") -C (Join-Path $staging 'bundles') $name
        if ($LASTEXITCODE -ne 0) { throw "tar failed for the $rid bundle" }
    }
}

Remove-Item -Recurse -Force $staging
& (Join-Path $PSScriptRoot 'checksums.ps1') -Release $Output

Get-ChildItem -File -Recurse $Output | Sort-Object FullName | ForEach-Object {
    '{0,10:N0} KB  {1}' -f ($_.Length / 1KB), [System.IO.Path]::GetRelativePath($Output, $_.FullName)
}
