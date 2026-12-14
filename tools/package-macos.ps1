#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Build the macOS installers for a release: fathom-snmp-<version>-osx-arm64.pkg and fathom-snmp-<version>-osx-x64.pkg, each with
the command line, the PowerShell module and the SDK packages as choices.

.DESCRIPTION
A Mac installs software for every user through Installer, and a product archive is what Installer, `installer -pkg` and
device management all take: this is the macOS counterpart of the Windows MSI (installer/windows/Package.wxs), with the
same three parts, made from the files tools/release.ps1 put in the release folder, so a package installs exactly what
the release ships. The choices are described in installer/macos/Distribution.xml:

  Command line       the self-contained fathom folder in /usr/local/lib/fathom-snmp, and /usr/local/bin/fathom a link to its
                     fathom, as PowerShell installs pwsh (the apphost finds its DLLs beside the file the link resolves
                     to); LICENSE and THIRD-PARTY-NOTICES.md in /usr/local/share/doc/fathom-snmp;
                     /usr/local/share/fathom-snmp/uninstall.sh. Always installed.
  PowerShell module  /usr/local/share/powershell/Modules/Fathom.Snmp/<ModuleVersion>, PowerShell 7's all-users module path
                     on macOS (about_PSModulePath). Selected by default.
  SDK packages       the .nupkg files in /usr/local/share/fathom-snmp/packages, and Fathom.Snmp.Offline.config registering them in
                     /Library/Application Support/NuGet/Config, the folder whose every *.config NuGet reads for the
                     whole Mac (NuGetEnvironment, MachineWideConfigDirectory). Not selected by default.

Each part is a component package with its own identifier (io.github.schroeder247.fathom-snmp.cli, .powershell, .sdk).
Installing a later version replaces the files of the earlier one, as the identifiers match, but Installer never removes
a file the later version lacks, and replaces the part's receipt, so such a file would be in no receipt and
installer/macos/uninstall.sh could never find it. So each part carries one preinstall script (installer/macos/scripts),
which empties what that part owns before the new files go in: the command line's folder, the packages folder, or the
module's version folder and every version folder the installed module's receipt lists. Nothing else runs.

Installer also gives folders that already exist the owner and mode the payload records, when a package says it may:
pkgbuild writes overwrite-permissions="true" into every package, and has no option against it (nor has productbuild),
so it is set to false in each package's PackageInfo. /usr/local/bin and /usr/local/share, which Homebrew owns on an
Intel Mac, keep their owner.

Installer orders versions as dot-separated numbers, and ranks 0.1.0-alpha.5 above 0.1.0 (installer -showChoicesXML over
system.compareVersions shows it), so the packages carry the release version as numbers that sort as SemVer does:
<major>.<minor>.<patch>.<stage>.<n>, stage 1 for alpha, 2 beta, 3 rc, and <major>.<minor>.<patch>.9 for the release.
0.1.0-alpha.5 is 0.1.0.1.5, 0.1.0-rc.2 is 0.1.0.3.2, 0.1.0 is 0.1.0.9. The title shows the version as released.

The packages are not signed yet. Opened from a download, an unsigned package is stopped by Gatekeeper: macOS says it
could not verify the package is free of malware, offers Done or Move to Trash, and opens it only after Open Anyway in
System Settings > Privacy & Security (since macOS 15, Control-click > Open no longer gets past it). The installer
command line does not ask Gatekeeper, so `sudo installer -pkg` installs it as it is. Signing slots in where the script
says so.

The packages are written into the release folder and nothing else there changes; SHA256SUMS.txt is left as it is, for
tools/checksums.ps1 to rewrite after every installer is in.

.EXAMPLE
./tools/release.ps1; ./tools/package-macos.ps1; ./tools/checksums.ps1 -Release artifacts/release
Builds a release, adds its macOS packages and rewrites its checksums.

.EXAMPLE
./tools/package-macos.ps1 -Release ~/Downloads/fathom-release -Version 0.1.0-alpha.5
Packages a release built from an earlier version of the repository.
#>
[CmdletBinding()]
param(
    # The folder tools/release.ps1 built; the packages are written into it.
    [string] $Release = (Join-Path $PSScriptRoot '..' 'artifacts' 'release'),

    # The release's version, as its file names carry it; by default the repository's (Directory.Build.props).
    [string] $Version,

    # The module's version, which names the folder it installs into; by default Fathom.Snmp.psd1's ModuleVersion.
    [string] $ModuleVersion
)

$ErrorActionPreference = 'Stop'
if (-not $IsMacOS) {
    throw 'tools/package-macos.ps1 builds macOS packages with pkgbuild and productbuild, which only macOS has: run it on a Mac'
}
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$sources = Join-Path $root 'installer' 'macos'

function Invoke-Tool {
    $tool, $arguments = $args
    & $tool @arguments
    if ($LASTEXITCODE -ne 0) { throw "$tool $($arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

if (-not $Version) {
    $Version = (& dotnet msbuild (Join-Path $root 'src/Fathom.Snmp.Core/Fathom.Snmp.Core.csproj') -getProperty:Version).Trim()
    if (-not $Version) { throw 'could not read the version from Directory.Build.props: name it with -Version' }
}
if (-not $ModuleVersion) {
    $ModuleVersion = (Import-PowerShellDataFile (Join-Path $root 'src/Fathom.Snmp.PowerShell/Fathom.Snmp.psd1')).ModuleVersion
}
# The module part's preinstall removes Modules/Fathom.Snmp/<ModuleVersion> with rm -rf: an empty or odd version would widen
# that to every version, so it must be the dotted number PowerShell names the folder after.
if ($ModuleVersion -notmatch '^\d+(\.\d+){1,3}$') { throw "the module version '$ModuleVersion' is not a version: name it with -ModuleVersion" }

$semantic = [semver] $Version
$stages = @{ alpha = 1; beta = 2; rc = 3 }
$packageVersion = if (-not $semantic.PreReleaseLabel) { '{0}.{1}.{2}.9' -f $semantic.Major, $semantic.Minor, $semantic.Patch }
elseif ($semantic.PreReleaseLabel -match '^(alpha|beta|rc)\.(\d+)$') {
    '{0}.{1}.{2}.{3}.{4}' -f $semantic.Major, $semantic.Minor, $semantic.Patch, $stages[$Matches[1]], $Matches[2]
}
else { throw "Installer cannot order the pre-release $($semantic.PreReleaseLabel) of $Version`: name it alpha.<n>, beta.<n> or rc.<n>" }
Write-Host "Fathom $Version for macOS (package version $packageVersion, module $ModuleVersion)"

# The release's own files, every one checked before anything is built, so a wrong folder or version fails at once.
if (-not (Test-Path -LiteralPath $Release -PathType Container)) { throw "no release folder at $Release`: build one with tools/release.ps1" }
$Release = (Resolve-Path -LiteralPath $Release).ProviderPath
$architectures = [ordered]@{ 'osx-arm64' = 'arm64'; 'osx-x64' = 'x86_64' }    # the runtime and Installer's name for it
$expected = @("Fathom.Snmp-$Version.zip", "nuget/Fathom.Snmp.Core.$Version.nupkg") + @($architectures.Keys | ForEach-Object { "fathom-snmp-$Version-$_.tar.gz" })
$missing = $expected | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Release $_) -PathType Leaf) }
if ($missing) {
    throw "$Release has no $($missing -join ', '): build the release with tools/release.ps1, or name the version it holds with -Version"
}
$nupkgs = Get-ChildItem -LiteralPath (Join-Path $Release 'nuget') -Filter "*.$Version.nupkg" -File

$template = [xml]::new()
$template.PreserveWhitespace = $true
$template.Load((Join-Path $sources 'Distribution.xml'))
$minimumMacOS = $template.SelectSingleNode('/installer-gui-script/allowed-os-versions/os-version').GetAttribute('min')

# XML as macOS's own tools write it: UTF-8 with no byte-order mark, which XmlDocument.Save(path) would add.
function Save-Xml([System.Xml.XmlDocument] $Document, [string] $Path) {
    $writer = [System.Xml.XmlWriter]::Create($Path, [System.Xml.XmlWriterSettings]@{ Encoding = [System.Text.UTF8Encoding]::new($false) })
    try { $Document.Save($writer) } finally { $writer.Dispose() }
}

# One component package per part, its payload laid out from / as it installs. Installer gives each file the owner, mode
# and extended attributes the payload records, so the payload is made exact first: owned by root (--ownership
# recommended), readable by every user, the programs runnable, and no extended attributes (a quarantine flag carried
# over from a downloaded archive would have Gatekeeper stop the installed fathom). The archives' own modes are not relied
# on: a zip may carry none. -Scripts names the part's folder under installer/macos/scripts, whose preinstall goes in with
# the module version written into it.
#
# xattr -c clears every attribute but com.apple.provenance, which macOS puts on each file written by a process it tracks
# (one started from an app downloaded from the internet, say) and lets no one remove. pkgbuild archives it as a ._
# AppleDouble file beside every file and folder of the payload, and neither COPYFILE_DISABLE nor --filter keeps those out
# (pkgbuild makes them as it archives): Installer would be handed the build machine's attributes for /usr/local/bin and
# the other folders Fathom shares, and every receipt would list the ._ paths. So a payload whose files still carry an
# attribute is built as a gzip cpio, which bsdtar copies without the ._ entries, and its bill of materials is made again
# without them; a payload with none keeps the smaller xz compression. Either way the bill is checked for ._ entries last.
$runnable = [System.IO.UnixFileMode] 'UserRead, UserWrite, UserExecute, GroupRead, GroupExecute, OtherRead, OtherExecute'
$readable = [System.IO.UnixFileMode] 'UserRead, UserWrite, GroupRead, OtherRead'
function New-ComponentPackage([string] $Payload, [string] $Identifier, [string] $Output, [string[]] $Program = @(), [string] $Scripts) {
    [System.IO.File]::SetUnixFileMode($Payload, $runnable)
    foreach ($item in Get-ChildItem -LiteralPath $Payload -Recurse -Force) {
        # chmod follows a link to the file it names, which has a mode of its own here.
        if (-not $item.LinkType) { [System.IO.File]::SetUnixFileMode($item.FullName, $item.PSIsContainer ? $runnable : $readable) }
    }
    foreach ($path in $Program) { [System.IO.File]::SetUnixFileMode((Join-Path $Payload $path), $runnable) }
    Invoke-Tool xattr -c -r $Payload
    $attributed = [bool] (& xattr -r -l $Payload)
    $work = New-Item -ItemType Directory -Path "$Payload-package"
    $withScripts = @()
    if ($Scripts) {
        $folder = New-Item -ItemType Directory -Path (Join-Path $work 'scripts')
        $preinstall = Join-Path $folder 'preinstall'
        (Get-Content -Raw -LiteralPath (Join-Path $sources 'scripts' $Scripts 'preinstall')).Replace('@ModuleVersion@', $ModuleVersion) |
            Set-Content -LiteralPath $preinstall -NoNewline
        [System.IO.File]::SetUnixFileMode($preinstall, $runnable)
        Invoke-Tool xattr -c -r $folder
        $withScripts = '--scripts', $folder.FullName
    }
    $built = Join-Path $work 'built.pkg'
    Invoke-Tool pkgbuild --root $Payload --install-location / --identifier $Identifier --version $packageVersion `
        --ownership recommended --min-os-version $minimumMacOS --compression ($attributed ? 'legacy' : 'latest') @withScripts `
        --quiet $built

    $expanded = Join-Path $work 'expanded'
    Invoke-Tool pkgutil --expand $built $expanded
    $bom = Join-Path $expanded 'Bom'
    if ($attributed) {
        # bsdtar copies the cpio entry by entry, owner, mode and time as pkgbuild wrote them, and mkbom makes the bill of
        # materials again from lsbom's listing of it, each without the ._ entries.
        $archived = Join-Path $expanded 'Payload'
        Invoke-Tool bsdtar -c -z --format odc --exclude '._*' -f "$archived.clean" "@$archived"
        Move-Item -LiteralPath "$archived.clean" -Destination $archived -Force
        $listing = Join-Path $work 'listing'
        @(& lsbom $bom) -notmatch '/\._[^/\t]*\t' | Set-Content -LiteralPath $listing
        Invoke-Tool mkbom -i $listing $bom
    }
    # pkgutil --expand writes a script's ._ AppleDouble out as a file of its own, which --flatten would archive as one.
    Get-ChildItem -LiteralPath $expanded -Recurse -Force -Filter '._*' | Remove-Item -Force
    $appleDouble = @(& lsbom -s $bom) -match '/\._'
    if ($appleDouble) { throw "$Identifier would install AppleDouble files: $($appleDouble -join ', ')" }

    # The package must not re-own folders that already exist: pkgbuild has no option for it, so PackageInfo is edited;
    # and it counts the files the bill of materials now lists, for Installer's progress.
    $info = [xml]::new()
    $info.PreserveWhitespace = $true
    $info.Load((Join-Path $expanded 'PackageInfo'))
    $info.DocumentElement.SetAttribute('overwrite-permissions', 'false')
    $info.DocumentElement.SelectSingleNode('payload').SetAttribute('numberOfFiles', @(& lsbom -s $bom).Count)
    Save-Xml $info (Join-Path $expanded 'PackageInfo')
    Invoke-Tool pkgutil --flatten $expanded $Output
}

$staging = Join-Path $Release '.package-macos'
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
try {
    # Every archive unpacked and checked before any package is built.
    $unpacked = Join-Path $staging 'module-archive'
    Expand-Archive -LiteralPath (Join-Path $Release "Fathom.Snmp-$Version.zip") -DestinationPath $unpacked
    $manifest = Join-Path $unpacked 'Fathom.Snmp' 'Fathom.Snmp.psd1'
    if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { throw "Fathom.Snmp-$Version.zip has no Fathom.Snmp/Fathom.Snmp.psd1: build the release with tools/release.ps1" }
    # PowerShell loads a module from a version folder only when the manifest's ModuleVersion is that version.
    $shipped = (Import-PowerShellDataFile -LiteralPath $manifest).ModuleVersion
    if ($shipped -ne $ModuleVersion) { throw "Fathom.Snmp-$Version.zip holds module version $shipped, not ${ModuleVersion}: name it with -ModuleVersion $shipped" }
    foreach ($rid in $architectures.Keys) {
        $archive = New-Item -ItemType Directory -Path (Join-Path $staging $rid 'archive')
        Invoke-Tool tar -xzf (Join-Path $Release "fathom-snmp-$Version-$rid.tar.gz") -C $archive
        $absent = 'fathom', 'LICENSE', 'THIRD-PARTY-NOTICES.md' | Where-Object { -not (Test-Path -LiteralPath (Join-Path $archive $_) -PathType Leaf) }
        if ($absent) { throw "fathom-snmp-$Version-$rid.tar.gz has no $($absent -join ', ') at its root: build the release with tools/release.ps1" }
    }

    # The two parts both architectures share, built once. The module goes in a folder named for its version.
    $shared = New-Item -ItemType Directory -Path (Join-Path $staging 'packages')
    $payload = Join-Path $staging 'powershell'
    $modules = New-Item -ItemType Directory -Path (Join-Path $payload 'usr/local/share/powershell/Modules/Fathom.Snmp')
    Move-Item -LiteralPath (Join-Path $unpacked 'Fathom.Snmp') -Destination (Join-Path $modules $ModuleVersion)
    New-ComponentPackage $payload 'io.github.schroeder247.fathom-snmp.powershell' (Join-Path $shared 'fathom-snmp-powershell.pkg') -Scripts 'powershell'

    # The SDK's packages, and the machine-wide NuGet configuration that makes them a source.
    $payload = Join-Path $staging 'sdk'
    $feed = New-Item -ItemType Directory -Path (Join-Path $payload 'usr/local/share/fathom-snmp/packages')
    Copy-Item -LiteralPath $nupkgs.FullName -Destination $feed
    $nugetConfig = New-Item -ItemType Directory -Path (Join-Path $payload 'Library/Application Support/NuGet/Config')
    Copy-Item -LiteralPath (Join-Path $sources 'Fathom.Snmp.Offline.config') -Destination $nugetConfig
    New-ComponentPackage $payload 'io.github.schroeder247.fathom-snmp.sdk' (Join-Path $shared 'fathom-snmp-sdk.pkg') -Scripts 'sdk'

    # The distribution's title and versions, the same for both architectures.
    $template.SelectSingleNode('/installer-gui-script/title').InnerText = "Fathom SNMP $Version"
    foreach ($node in $template.SelectNodes('/installer-gui-script/product | /installer-gui-script/pkg-ref[@version]')) {
        $node.SetAttribute('version', $packageVersion)
    }

    foreach ($rid in $architectures.Keys) {
        $work = Join-Path $staging $rid
        $archive = Join-Path $work 'archive'

        # The license Installer shows before installing: the one the command line carries.
        $resources = New-Item -ItemType Directory -Path (Join-Path $work 'resources')
        Copy-Item -LiteralPath (Join-Path $archive 'LICENSE') -Destination (Join-Path $resources 'LICENSE.txt')

        # The command line, its notices, and the uninstaller for all three parts. The archive is a self-contained folder
        # (no single file, which would extract a copy of itself into every user's temp folder, where no uninstall can
        # reach), installed whole in /usr/local/lib/fathom-snmp; /usr/local/bin/fathom is a link in the payload, relative, so
        # it names the folder on whichever volume it lands, and listed in the receipt, so uninstall.sh removes it.
        # Runnable: the apphost, createdump (the runtime's crash dumper) and every .dylib, the Mach-O files of the folder.
        $payload = Join-Path $work 'cli'
        $bin = New-Item -ItemType Directory -Path (Join-Path $payload 'usr/local/bin')
        $doc = New-Item -ItemType Directory -Path (Join-Path $payload 'usr/local/share/doc/fathom-snmp')
        $share = New-Item -ItemType Directory -Path (Join-Path $payload 'usr/local/share/fathom-snmp')
        Move-Item -LiteralPath (Join-Path $archive 'LICENSE'), (Join-Path $archive 'THIRD-PARTY-NOTICES.md') -Destination $doc
        $null = New-Item -ItemType Directory -Path (Join-Path $payload 'usr/local/lib')
        Move-Item -LiteralPath $archive -Destination (Join-Path $payload 'usr/local/lib/fathom-snmp')
        $null = [System.IO.File]::CreateSymbolicLink((Join-Path $bin 'fathom'), '../lib/fathom-snmp/fathom')
        Copy-Item -LiteralPath (Join-Path $sources 'uninstall.sh') -Destination $share
        $programs = @('usr/local/lib/fathom-snmp/fathom', 'usr/local/lib/fathom-snmp/createdump', 'usr/local/share/fathom-snmp/uninstall.sh') +
            @(Get-ChildItem -LiteralPath (Join-Path $payload 'usr/local/lib/fathom-snmp') -Filter '*.dylib' -Recurse -File |
                    ForEach-Object { [System.IO.Path]::GetRelativePath($payload, $_.FullName) }) |
            Where-Object { Test-Path -LiteralPath (Join-Path $payload $_) -PathType Leaf }
        # Signing goes here, once there is a Developer ID Application certificate, before the folder is packaged:
        # notarisation checks every Mach-O file inside the package, so each is signed with the hardened runtime and a
        # secure timestamp, the dylibs first. The apphost needs one exception, JIT, without which CoreCLR does not start
        # under the hardened runtime ("Failed to create CoreCLR, HRESULT: 0x80070008", tried with an ad hoc signature);
        # its dylibs, signed by the same team, pass library validation without disable-library-validation:
        #   codesign --sign 'Developer ID Application: <name> (<team>)' --options runtime --timestamp <each .dylib, createdump>
        #   codesign --sign 'Developer ID Application: <name> (<team>)' --options runtime --timestamp
        #            --entitlements <a plist: com.apple.security.cs.allow-jit true> usr/local/lib/fathom-snmp/fathom
        # (tools/release.ps1 may rather sign the folder before it archives it, so Homebrew's copy is signed too.)
        $own = New-Item -ItemType Directory -Path (Join-Path $work 'packages')
        New-ComponentPackage $payload 'io.github.schroeder247.fathom-snmp.cli' (Join-Path $own 'fathom-snmp-cli.pkg') -Program $programs -Scripts 'cli'

        # The distribution for this architecture: the Macs it installs on.
        $template.SelectSingleNode('/installer-gui-script/options').SetAttribute('hostArchitectures', $architectures[$rid])
        $distribution = Join-Path $work 'Distribution.xml'
        Save-Xml $template $distribution

        $name = "fathom-snmp-$Version-$rid.pkg"
        $unsigned = Join-Path $work $name
        Invoke-Tool productbuild --distribution $distribution --resources $resources --package-path $own --package-path $shared $unsigned

        # And here, once there is a Developer ID Installer certificate: sign the product archive (its component packages
        # need no signature of their own), notarise it, and staple the ticket so it installs offline:
        #   productsign --sign 'Developer ID Installer: <name> (<team>)' --timestamp $unsigned <signed>
        #   xcrun notarytool submit <signed> --keychain-profile <profile> --wait
        #   xcrun stapler staple <signed>
        # and move <signed> into the release in place of $unsigned.
        Move-Item -LiteralPath $unsigned -Destination (Join-Path $Release $name) -Force
        '{0,10:N0} KB  {1}' -f ((Get-Item -LiteralPath (Join-Path $Release $name)).Length / 1KB), $name
    }
}
finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
}
