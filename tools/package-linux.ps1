#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Build Fathom's Linux packages -- deb, rpm and Arch -- from a release folder, and the PKGBUILD for the AUR's fathom-snmp-bin.

.DESCRIPTION
On Linux a machine installs software through its package manager, which also upgrades and removes it and knows what it
needs; the release's tarballs are for everywhere else. nfpm builds all three formats from one YAML per package
(installer/linux) with no dpkg, rpmbuild or makepkg on the build machine, so one runner builds them all, and it packs
the very files the release ships: nothing is rebuilt here. Run tools/release.ps1 first and tools/checksums.ps1 after;
this adds files to the release folder and leaves SHA256SUMS.txt to that step.

Three packages, split as distributions split optional parts, each standing alone:
  fathom-snmp         the self-contained CLI folder in /usr/lib/fathom-snmp, /usr/bin/fathom a link to its apphost, its
                      license and notices; one per architecture (amd64, arm64). Removing it (a deb: purging it) also
                      removes the all-users MIB cache the app writes, /var/lib/fathom-snmp
  fathom-snmp-powershell   the module in /usr/local/share/powershell/Modules/Fathom.Snmp/<ModuleVersion>; any architecture
  fathom-snmp-sdk          the .nupkg files in /usr/share/fathom-snmp/packages, and /etc/opt/NuGet/Config/Fathom.Snmp.Offline.config,
                      which registers them with NuGet; any architecture
Each package owns every directory it creates but the system's own, so removing it leaves none behind (rpm removes only
the directories a package owns), and carries its copyright where its format keeps it: deb /usr/share/doc/<package>/
copyright, rpm and Arch /usr/share/licenses/<package>. Each file goes in with the mode its format gives it, set here
before nfpm packs it, since the tarballs carry what NuGet unpacked (0744 for every runtime file).

Each package manager must sort a prerelease before its release, and each spells that its own way: deb and rpm take
nfpm's prerelease field (Version 0.1.0~alpha.6-1: a tilde sorts first), Arch takes it joined to the version (pkgver
0.1.0alpha.6, which vercmp sorts before 0.1.0, and which nfpm would otherwise leave out of .PKGINFO). So a prerelease
must start with a letter, as alpha.6 and rc.1 do.

The files keep nfpm's conventional names, with one change: a tilde is spelled as a hyphen, since GitHub rewrites a
tilde in a release asset's name to a period, which would name a version after its release and break SHA256SUMS.txt.
For 0.1.0-alpha.6:
  fathom-snmp_0.1.0-alpha.6-1_amd64.deb                fathom-snmp_0.1.0-alpha.6-1_arm64.deb
  fathom-snmp-0.1.0-alpha.6-1.x86_64.rpm               fathom-snmp-0.1.0-alpha.6-1.aarch64.rpm
  fathom-snmp-0.1.0alpha.6-1-x86_64.pkg.tar.zst        fathom-snmp-0.1.0alpha.6-1-aarch64.pkg.tar.zst
  fathom-snmp-powershell_0.1.0-alpha.6-1_all.deb       fathom-snmp-powershell-0.1.0-alpha.6-1.noarch.rpm
  fathom-snmp-powershell-0.1.0alpha.6-1-any.pkg.tar.zst
  fathom-snmp-sdk_0.1.0-alpha.6-1_all.deb              fathom-snmp-sdk-0.1.0-alpha.6-1.noarch.rpm
  fathom-snmp-sdk-0.1.0alpha.6-1-any.pkg.tar.zst
  PKGBUILD                                        fathom-snmp-bin for the AUR: the linux-x64 and linux-arm64 tarballs from
                                                  the GitHub release and the licence texts from its tag, with their sha256
                                                  sums
  fathom-snmp-bin.install                              its install script, which removes /var/lib/fathom-snmp with the package

.EXAMPLE
./tools/package-linux.ps1
Packages ./artifacts/release at the repository's version.

.EXAMPLE
./tools/package-linux.ps1 -Release ./artifacts/release -Version 0.1.0-alpha.5 -Nfpm ~/bin/nfpm
Packages a release folder built at another version, with an nfpm that is not on PATH.
#>
[CmdletBinding()]
param(
    # The release folder tools/release.ps1 made; the packages and the PKGBUILD are written into it.
    [string] $Release = (Join-Path $PSScriptRoot '..' 'artifacts' 'release'),

    # The release's version, as its file names carry it. By default the repository's own (Directory.Build.props).
    [string] $Version,

    # The module's ModuleVersion, which names its folder. By default that of src/Fathom.Snmp.PowerShell/Fathom.Snmp.psd1.
    [string] $ModuleVersion,

    # The nfpm to run: a command on PATH or a path to one.
    [string] $Nfpm = 'nfpm'
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$installer = Join-Path $root 'installer' 'linux'

# The packages carry each file's Unix mode as it is on disk here (see Set-UnixModes), which Windows does not keep.
if ($IsWindows) { throw 'build the Linux packages on Linux or macOS: they take each file''s Unix mode from the staged copy' }

# Every timestamp the packages carry is one fixed time, the commit's, unless the caller fixed one (reproducible-builds.org's
# SOURCE_DATE_EPOCH, which nfpm reads): a package built twice from one commit is the same package, and no file's time in
# an Arch package's .MTREE differs from its time in the archive, which pacman -Qkk would report as altered.
if (-not $env:SOURCE_DATE_EPOCH) { $env:SOURCE_DATE_EPOCH = "$(& git -C $root log -1 --format=%ct)".Trim() }

# The Maintainer of every package, its changelog's author and the PKGBUILD's, said once. Debian Policy 5.6.2 wants a
# name and an e-mail address ("Name <address>"), as the changelog's trailer and the AUR do; the project has no address
# yet, so this is the name alone until it has one.
$maintainer = 'Fathom contributors'

if (-not (Test-Path $Release -PathType Container)) { throw "no release folder at ${Release}: build one with tools/release.ps1" }
$Release = (Resolve-Path $Release).Path

if (-not $Version) {
    $Version = "$(& dotnet msbuild (Join-Path $root 'src/Fathom.Snmp.Core/Fathom.Snmp.Core.csproj') -getProperty:Version)".Trim()
    if ($LASTEXITCODE -ne 0 -or -not $Version) { throw 'could not read the version from Directory.Build.props: pass -Version' }
}
if (-not $ModuleVersion) {
    $ModuleVersion = (Import-PowerShellDataFile (Join-Path $root 'src/Fathom.Snmp.PowerShell/Fathom.Snmp.psd1')).ModuleVersion
}

# The version as each package manager sorts it (see the description).
if ($Version -notmatch '^(?<base>\d+\.\d+\.\d+)(-(?<prerelease>[A-Za-z][0-9A-Za-z.-]*))?$') {
    throw "version $Version is not major.minor.patch with an optional prerelease that starts with a letter (alpha.6, rc.1): Arch's pkgver joins the prerelease to the version, and only a letter keeps it sorting before the release"
}
$base = $Matches['base']
$prerelease = "$($Matches['prerelease'])"
$pkgver = $base + $prerelease.Replace('-', '_')

# Everything the packages are made of, before anything is made.
$cliTarballs = [ordered]@{ amd64 = "fathom-snmp-$Version-linux-x64.tar.gz"; arm64 = "fathom-snmp-$Version-linux-arm64.tar.gz" }
$moduleZip = "Fathom.Snmp-$Version.zip"
$missing = @(@($cliTarballs.Values) + $moduleZip | Where-Object { -not (Test-Path (Join-Path $Release $_) -PathType Leaf) })
$nupkgs = @(Get-ChildItem (Join-Path $Release 'nuget') -Filter '*.nupkg' -File -ErrorAction SilentlyContinue)
if (-not $nupkgs) { $missing += 'nuget/*.nupkg' }
if ($missing) { throw "the release folder $Release has no $($missing -join ', '): build it with tools/release.ps1, or pass the -Version it was built at" }
$strays = @($nupkgs | Where-Object Name -NotLike "*.$Version.nupkg")
if ($strays) { throw "nuget/ in $Release holds packages that are not ${Version}: $($strays.Name -join ', ')" }
$nfpmCommand = Get-Command $Nfpm -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $nfpmCommand) { throw "nfpm not found as '$Nfpm': install it (https://github.com/goreleaser/nfpm/releases; installer/linux is written against 2.49.0) or pass -Nfpm with its path" }

Write-Host "Fathom $Version for Linux: deb and rpm $base$($prerelease ? "~$prerelease" : ''), Arch $pkgver; module $ModuleVersion"

# Unix modes, set on the staged files before nfpm packs them as they are (a tree keeps each file's mode, less the
# umask): the tarballs carry what NuGet unpacked, 0744 for every runtime file, which would make every assembly
# executable (rpmlint non-standard-executable-perm, lintian executable-not-elf-or-script).
$fileMode = [System.IO.UnixFileMode] 'UserRead, UserWrite, GroupRead, OtherRead'
$executableMode = $fileMode -bor [System.IO.UnixFileMode] 'UserExecute, GroupExecute, OtherExecute'

# Native code is ELF, whatever its name.
function Test-Elf([System.IO.FileInfo] $File) {
    $magic = [byte[]]::new(4)
    $stream = $File.OpenRead()
    try { $read = $stream.Read($magic, 0, 4) } finally { $stream.Dispose() }
    $read -eq 4 -and $magic[0] -eq 0x7F -and [System.Text.Encoding]::ASCII.GetString($magic, 1, 3) -ceq 'ELF'
}

# Folders 0755; an ELF executable (the apphost, createdump) 0755; a shared library as its format has it; the rest 0644.
function Set-UnixModes([string] $Folder, [System.IO.UnixFileMode] $SharedLibraryMode) {
    (Get-Item -LiteralPath $Folder).UnixFileMode = $executableMode
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Recurse -Force) {
        $item.UnixFileMode = if ($item -is [System.IO.DirectoryInfo]) { $executableMode }
            elseif (-not (Test-Elf $item)) { $fileMode }
            elseif ($item.Name -match '\.so(\.\d+)*$') { $SharedLibraryMode }
            else { $executableMode }
    }
}

$staging = Join-Path $Release '.staging-linux'
if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
$variables = 'FATHOM_STAGING', 'FATHOM_ARCH', 'FATHOM_VERSION', 'FATHOM_PRERELEASE', 'FATHOM_MODULE_VERSION', 'FATHOM_MAINTAINER'
try {
    # The CLI, per architecture, as its tarball holds it: the self-contained folder -- the apphost, its assemblies, the
    # runtime -- for /usr/lib/fathom-snmp, and the license and the notices, which each format keeps in its own place, so
    # they move to legal/ (the same files for both architectures).
    $legal = Join-Path $staging 'legal'
    $null = New-Item -ItemType Directory -Force -Path $legal
    foreach ($arch in $cliTarballs.Keys) {
        $cli = Join-Path $staging 'cli' $arch
        $null = New-Item -ItemType Directory -Force -Path $cli
        & tar -xzf (Join-Path $Release $cliTarballs[$arch]) -C $cli
        if ($LASTEXITCODE -ne 0) { throw "tar could not unpack $($cliTarballs[$arch])" }
        $absent = @('fathom', 'LICENSE', 'THIRD-PARTY-NOTICES.md' | Where-Object { -not (Test-Path (Join-Path $cli $_) -PathType Leaf) })
        if ($absent) { throw "$($cliTarballs[$arch]) has no $($absent -join ', ') at its root, where tools/release.ps1 puts them" }
        Move-Item -Force -Path (Join-Path $cli 'LICENSE'), (Join-Path $cli 'THIRD-PARTY-NOTICES.md') -Destination $legal
    }

    # The deb's copyright file (Debian Policy 12.5): the copyright and licence of every file, with the third-party notices,
    # in the machine-readable format -- rendered with THIRD-PARTY-NOTICES.md from what the release ships, so it is whole
    # as it stands.
    Copy-Item -Path (Join-Path $installer 'copyright') -Destination (Join-Path $legal 'copyright')
    # Each licence's own text, for Arch, which keeps a package's uncommon licences in /usr/share/licenses/<package> beside
    # its notices (namcap's licensepkg counts one file per licence): LICENSES/<id>.txt, the texts the notices are rendered
    # from, for every licence THIRD-PARTY-NOTICES.md's SPDX tag names (ThirdPartyNoticesTests holds it to what ships)
    # but Fathom's own, which the package carries as LICENSE.
    # REUSE-IgnoreStart
    $noticesTag = [regex]::Match((Get-Content -Raw (Join-Path $root 'THIRD-PARTY-NOTICES.md')), '(?m)^SPDX-License-Identifier: (?<value>[^\r\n]+)').Groups['value'].Value
    if (-not $noticesTag) { throw 'THIRD-PARTY-NOTICES.md has no SPDX-License-Identifier line, which names the licences it reproduces' }
    # REUSE-IgnoreEnd
    $licenceTexts = @($noticesTag -split ' AND ' | Where-Object { $_ -ne 'MPL-2.0' } |
        ForEach-Object { Get-Item -LiteralPath (Join-Path $root 'LICENSES' "$_.txt") } | Sort-Object Name)
    $null = New-Item -ItemType Directory -Force -Path (Join-Path $legal 'licenses')
    Copy-Item -Path $licenceTexts.FullName -Destination (Join-Path $legal 'licenses')

    # The module, whose manifest must carry the version its folder will be named for, or PowerShell will not load it,
    # and which must be managed code only, as a package for any architecture.
    Expand-Archive -Path (Join-Path $Release $moduleZip) -DestinationPath (Join-Path $staging 'module')
    $moduleFolder = Join-Path $staging 'module' 'Fathom.Snmp'
    $manifest = Join-Path $moduleFolder 'Fathom.Snmp.psd1'
    if (-not (Test-Path $manifest -PathType Leaf)) { throw "$moduleZip has no Fathom/Fathom.Snmp.psd1" }
    $shipped = (Import-PowerShellDataFile $manifest).ModuleVersion
    if ($shipped -ne $ModuleVersion) { throw "$moduleZip holds module version $shipped, not ${ModuleVersion}: pass -ModuleVersion $shipped" }
    $native = @(Get-ChildItem -LiteralPath $moduleFolder -Recurse -File | Where-Object { Test-Elf $_ })
    if ($native) { throw "$moduleZip carries native code ($($native.Name -join ', ')), which a package for any architecture cannot" }
    Set-UnixModes $moduleFolder -SharedLibraryMode $fileMode

    # The SDK's packages, and the NuGet config that registers them.
    $packages = Join-Path $staging 'packages'
    $null = New-Item -ItemType Directory -Path $packages, (Join-Path $staging 'nuget')
    Copy-Item $nupkgs.FullName $packages
    Copy-Item (Join-Path $installer 'Fathom.Snmp.Offline.config') (Join-Path $staging 'nuget')

    # Each deb's lintian overrides, under the name lintian looks for.
    $lintian = Join-Path $staging 'lintian'
    $null = New-Item -ItemType Directory -Path $lintian
    foreach ($package in 'fathom-snmp', 'fathom-snmp-powershell', 'fathom-snmp-sdk') {
        Copy-Item (Join-Path $installer "$package.lintian-overrides") (Join-Path $lintian $package)
    }

    # What nfpm reads by a path it expands no variables in -- the changelog, the removal scripts fathom-snmp and
    # fathom-snmp-powershell share -- in
    # the folder it runs in. The changelog every deb and rpm carries (Debian Policy 12.7, rpmlint no-changelogname-tag)
    # has one entry, this release, pointing at its notes: under the deb's and the rpm's whole version (0.1.0~alpha.6-1,
    # the -1 being the release every installer/linux/*.yaml sets), dated SOURCE_DATE_EPOCH when it is set, as nfpm's
    # own timestamps are, and its lines short enough for lintian (debian-changelog-line-too-long).
    Copy-Item (Join-Path $installer 'fathom-snmp.postrm'), (Join-Path $installer 'fathom-snmp.postun'), (Join-Path $installer 'fathom-snmp.post_remove') $staging
    function ConvertTo-YamlString([string] $Text) { "'$($Text.Replace("'", "''"))'" }
    $date = $env:SOURCE_DATE_EPOCH ? [DateTimeOffset]::FromUnixTimeSeconds([long] $env:SOURCE_DATE_EPOCH) : [DateTimeOffset]::UtcNow
    $changelog = @(
        "- semver: $(ConvertTo-YamlString "$base$($prerelease ? "~$prerelease" : '')-1")"
        "  date: $($date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [cultureinfo]::InvariantCulture))"
        "  packager: $(ConvertTo-YamlString $maintainer)"
        '  deb:'
        '    urgency: medium'
        '    distributions:'
        '      - stable'
        '  changes:'
        "    - note: $(ConvertTo-YamlString "Fathom $Version.")"
        "    - note: $(ConvertTo-YamlString "See https://github.com/schroeder247/fathom/releases/tag/v$Version")"
    )
    Set-Content -Path (Join-Path $staging 'changelog.yaml') -Value (($changelog -join "`n") + "`n") -NoNewline

    # Every package in every format; the CLI once per architecture, the module and the SDK once, for any.
    $out = Join-Path $staging 'out'
    $null = New-Item -ItemType Directory -Path $out
    $env:FATHOM_STAGING = $staging
    $env:FATHOM_MODULE_VERSION = $ModuleVersion
    $env:FATHOM_MAINTAINER = $maintainer
    $builds = @(
        @{ Config = 'fathom-snmp.yaml'; Arch = 'amd64', 'arm64' }
        @{ Config = 'fathom-snmp-powershell.yaml'; Arch = 'all' }
        @{ Config = 'fathom-snmp-sdk.yaml'; Arch = 'all' }
    )
    Push-Location $staging
    try {
        foreach ($build in $builds) {
            foreach ($arch in $build.Arch) {
                foreach ($format in 'deb', 'rpm', 'archlinux') {
                    # A shared library is 0644 in a deb (Debian Policy 8.1, lintian shared-library-is-executable) and
                    # 0755 in an rpm or an Arch package, as Fedora and Arch install theirs.
                    if ($build.Config -eq 'fathom-snmp.yaml') {
                        Set-UnixModes (Join-Path $staging 'cli' $arch) -SharedLibraryMode ($format -eq 'deb' ? $fileMode : $executableMode)
                    }
                    $env:FATHOM_ARCH = $arch
                    $env:FATHOM_VERSION = $format -eq 'archlinux' ? $pkgver : $base
                    $env:FATHOM_PRERELEASE = $format -eq 'archlinux' ? '' : $prerelease
                    & $nfpmCommand package --config (Join-Path $installer $build.Config) --packager $format --target $out
                    if ($LASTEXITCODE -ne 0) { throw "nfpm could not build $($build.Config) as $format for $arch (exit code $LASTEXITCODE)" }
                }
            }
        }
    }
    finally { Pop-Location }
    foreach ($package in Get-ChildItem $out -File) {
        Move-Item -Force $package.FullName (Join-Path $Release $package.Name.Replace('~', '-'))
    }

    # The AUR's fathom-snmp-bin, which downloads the tarballs from the GitHub release: their sums are this folder's. The
    # licence texts the Arch packages carry come from the repository at the release's tag, as LICENSES holds them
    # here. Its install script is the fathom-snmp package's post_remove, wrapped as nfpm wraps it for that package's .INSTALL.
    $sha256 = @{}
    foreach ($arch in $cliTarballs.Keys) {
        $sha256[$arch] = (Get-FileHash -Algorithm SHA256 -Path (Join-Path $Release $cliTarballs[$arch])).Hash.ToLowerInvariant()
    }
    $licenceSources = ($licenceTexts | ForEach-Object { "`"fathom-snmp-`${_version}-$($_.Name)::`${url}/raw/v`${_version}/LICENSES/$($_.Name)`"" }) -join "`n        "
    $licenceSums = ($licenceTexts | ForEach-Object { "'$((Get-FileHash -Algorithm SHA256 -Path $_.FullName).Hash.ToLowerInvariant())'" }) -join "`n            "
    $pkgbuild = (Get-Content -Raw (Join-Path $installer 'PKGBUILD.in')).ReplaceLineEndings("`n").
        Replace('@VERSION@', $Version).
        Replace('@PKGVER@', $pkgver).
        Replace('@SHA256_X86_64@', $sha256['amd64']).
        Replace('@SHA256_AARCH64@', $sha256['arm64']).
        Replace('@LICENCE_SOURCES@', $licenceSources).
        Replace('@LICENCE_SHA256SUMS@', $licenceSums).
        Replace('@MAINTAINER@', $maintainer)
    if ($pkgbuild -match '@[A-Z0-9_]+@') { throw "installer/linux/PKGBUILD.in has a placeholder this script does not fill: $($Matches[0])" }
    Set-Content -Path (Join-Path $Release 'PKGBUILD') -Value $pkgbuild -NoNewline
    $postRemove = (Get-Content -Raw (Join-Path $installer 'fathom-snmp.post_remove')).ReplaceLineEndings("`n").TrimEnd()
    Set-Content -Path (Join-Path $Release 'fathom-snmp-bin.install') -Value "post_remove() {`n$postRemove`n}`n" -NoNewline
}
finally {
    if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
    foreach ($variable in $variables) { Remove-Item "Env:$variable" -ErrorAction SilentlyContinue }
}

Get-ChildItem -File $Release | Where-Object Name -Match '\.(deb|rpm|pkg\.tar\.zst)$|^PKGBUILD$|^fathom-snmp-bin\.install$' | Sort-Object Name | ForEach-Object {
    '{0,10:N0} KB  {1}' -f ($_.Length / 1KB), $_.Name
}
