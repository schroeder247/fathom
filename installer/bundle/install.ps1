#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Install Fathom from this bundle on Windows, where the MSI is not the way in: for the current user by default, for every
user with -AllUsers, or under a folder of your own with -Prefix.

.DESCRIPTION
For the current user: the command line in %LOCALAPPDATA%\Programs\Fathom SNMP\bin, on the user's PATH; the module in the
user's PowerShell module folder (Documents\PowerShell\Modules); with -WithSdk, the SDK's packages in
%LOCALAPPDATA%\Programs\Fathom SNMP\packages, registered with `dotnet nuget add source`.
With -AllUsers (elevated): the places the MSI uses -- Program Files\Fathom SNMP\bin on the machine's PATH, Program
Files\PowerShell\Modules, and the packages registered in NuGet's machine-wide folder.
With -Prefix: bin, Modules and packages under that folder, bin on the user's PATH.

Like a package manager, an install writes down what it did -- every file it placed, every folder it created, the PATH
entry, how it registered the packages -- in install-manifest.json beside bin, and -Uninstall undoes exactly that,
whatever switches the install had: no file is left, a folder goes only if this install created it and it is empty (so
a shared folder never goes), the PATH entry and the package source are removed. An install over an earlier one
uninstalls it first, so nothing of the old version stays. Uninstalling twice, or where nothing is installed, does nothing.
-Uninstall -Purge also removes the MIB caches Fathom writes as it runs: your own (%LOCALAPPDATA%\fathom-snmp\mibs) and, in
an elevated session, the machine's (%ProgramData%\Fathom SNMP).

.EXAMPLE
./install.ps1 -WithSdk
.EXAMPLE
./install.ps1 -Uninstall
.EXAMPLE
./install.ps1 -Uninstall -Purge
#>
[CmdletBinding()]
param(
    # Install for every user of the machine (needs an elevated session).
    [switch] $AllUsers,
    # Install under this folder instead: bin, Modules and packages beneath it.
    [string] $Prefix,
    # Also install the SDK's NuGet packages, registered as the source "Fathom SNMP (installed)".
    [switch] $WithSdk,
    # Leave the PowerShell module out.
    [switch] $WithoutPowerShell,
    # Remove everything an install put there.
    [switch] $Uninstall,
    # With -Uninstall, also remove Fathom's MIB caches: yours, and the machine's in an elevated session.
    [switch] $Purge
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$sourceName = 'Fathom SNMP (installed)'
$version = (Get-ChildItem -Directory -LiteralPath (Join-Path $here 'share/powershell/Modules/Fathom.Snmp') | Select-Object -First 1).Name

if ($Prefix) {
    $root = [System.IO.Path]::GetFullPath($Prefix)
    $modules = [System.IO.Path]::GetFullPath((Join-Path $root 'Modules/Fathom.Snmp'))
    $packages = [System.IO.Path]::GetFullPath((Join-Path $root 'packages'))
    $scope = 'User'
}
elseif ($AllUsers) {
    $identity = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'install.ps1 -AllUsers needs an elevated session (Run as administrator)' }
    $root = Join-Path $env:ProgramFiles 'Fathom SNMP'
    $modules = Join-Path $env:ProgramFiles 'PowerShell\Modules\Fathom.Snmp'
    $packages = Join-Path ${env:ProgramFiles(x86)} 'Fathom SNMP\packages'
    $scope = 'Machine'
}
else {
    $root = Join-Path $env:LOCALAPPDATA 'Programs\Fathom SNMP'
    $modules = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'PowerShell\Modules\Fathom.Snmp'
    $packages = Join-Path $root 'packages'
    $scope = 'User'
}
$bin = [System.IO.Path]::GetFullPath((Join-Path $root 'bin'))
$manifest = Join-Path $root 'install-manifest.json'

# Add or remove one entry of the user's or the machine's PATH, leaving every other entry as it was. PATH is written
# through the registry, as it is stored: [Environment]::SetEnvironmentVariable would rewrite it as REG_SZ with every
# %variable% in it expanded. That call is still what tells Explorer, and so every new terminal, that the environment
# changed (it broadcasts WM_SETTINGCHANGE), so the change ends with one that clears a variable nobody has.
function Set-PathEntry([string] $entry, [string] $target, [bool] $present) {
    $key = $target -eq 'Machine' `
        ? [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Session Manager\Environment', $true) `
        : [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment', $true)
    try {
        $value = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $kind = $value ? $key.GetValueKind('Path') : [Microsoft.Win32.RegistryValueKind]::ExpandString
        $entries = @(($value ? $value -split ';' : @()) | Where-Object { $_ -ne $entry })
        if ($present) { if ($entries.Count -and -not $entries[-1]) { $entries[-1] = $entry } else { $entries += $entry } }   # after a trailing ';', not past it
        $joined = $entries -join ';'
        if ($joined) { $key.SetValue('Path', $joined, $kind) } else { $key.DeleteValue('Path', $false) }    # none, as before
    }
    finally { $key.Dispose() }
    [Environment]::SetEnvironmentVariable('FATHOM_INSTALL_BROADCAST', $null, $target)
}

# Undo what the manifest records: files, the PATH entry, the package source, then the folders this install created,
# deepest first, each only if empty. False when nothing was installed here. A file Windows will not let go -- the
# module's assemblies, loaded by a PowerShell that imported it -- stops it with the files named, and the manifest
# stays, so -Uninstall run again from a session that has not loaded them finishes what this one could not.
function Undo-Install {
    if (-not (Test-Path -LiteralPath $manifest)) { return $false }
    $record = Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json
    $held = @(foreach ($file in @($record.Files)) {
            try { Remove-Item -LiteralPath $file -Force -ErrorAction Stop }
            catch [System.Management.Automation.ItemNotFoundException] { }     # already gone: nothing to undo
            catch { $file }
        })
    if ($record.Path) { Set-PathEntry $record.Path.Entry $record.Path.Scope $false }
    switch ($record.NuGet.Kind) {
        'Machine' { Remove-Item -LiteralPath $record.NuGet.Config -Force -ErrorAction SilentlyContinue }
        'User' {
            if (Get-Command -Name dotnet -ErrorAction SilentlyContinue) {
                Push-Location -LiteralPath ([IO.Path]::GetPathRoot($env:USERPROFILE))
                try { & dotnet nuget remove source $sourceName *> $null } finally { Pop-Location }
                # Repeat-safe: a source already gone (a retry after a refused uninstall) is the state asked for, and dotnet's
                # exit code 1 for it must not reach a caller who checks $LASTEXITCODE after a successful run.
                $global:LASTEXITCODE = 0
            }
            else { "No dotnet on PATH: unregister the packages with  dotnet nuget remove source `"$sourceName`"" }
        }
    }
    if ($held.Count -gt 0) {
        throw "Fathom could not remove $($held.Count) file(s) a running PowerShell has loaded: $($held -join ', '). Close every PowerShell session that imported Fathom.Snmp (this one too, if it did), then run install.ps1 -Uninstall again from a new one."
    }
    Remove-Item -LiteralPath $manifest -Force
    $folders = @($record.Directories)
    [array]::Reverse($folders)
    foreach ($folder in $folders) {
        if ((Test-Path -LiteralPath $folder) -and -not (Get-ChildItem -LiteralPath $folder -Force)) { Remove-Item -LiteralPath $folder -Force }
    }
    return $true
}

if ($Uninstall) {
    if (Undo-Install) { "Fathom removed from $root" } else { "Fathom is not installed in $root" }
    if ($Purge) {
        # The caches src/Fathom.Snmp.Core/MibAssemblies.cs writes; nothing else of the user's is touched.
        $userCache = Join-Path $env:LOCALAPPDATA 'fathom-snmp\mibs'
        if (Test-Path -LiteralPath $userCache) {
            Remove-Item -LiteralPath $userCache -Recurse -Force
            $parent = Split-Path -Parent $userCache
            if (-not (Get-ChildItem -LiteralPath $parent -Force)) { Remove-Item -LiteralPath $parent -Force }
            "removed $userCache"
        }
        $machineCache = Join-Path $env:ProgramData 'Fathom SNMP'
        $elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if ($elevated -and (Test-Path -LiteralPath $machineCache)) { Remove-Item -LiteralPath $machineCache -Recurse -Force; "removed $machineCache" }
    }
    exit 0                                                     # said, not left to whichever native command ran last
}

$null = Undo-Install                                           # an earlier install here, undone first
$files = [System.Collections.Generic.List[string]]::new()
$folders = [System.Collections.Generic.List[string]]::new()

# New-Item -ItemType Directory -Force, recording each folder it had to create, outermost first.
function New-Folder([string] $path) {
    $missing = @()
    for ($folder = $path; $folder -and -not (Test-Path -LiteralPath $folder); $folder = Split-Path -Parent $folder) { $missing = , $folder + $missing }
    $null = New-Item -ItemType Directory -Force -Path $path
    foreach ($made in $missing) { $folders.Add($made) }
}

# Copy a file into place, recorded.
function Copy-Placed([string] $source, [string] $destination) {
    New-Folder (Split-Path -Parent $destination)
    Copy-Item -LiteralPath $source -Destination $destination -Force
    $files.Add($destination)
}

# Copy a tree into place, file by file, recorded.
function Copy-Tree([string] $source, [string] $destination) {
    foreach ($file in Get-ChildItem -LiteralPath $source -File -Recurse) {
        Copy-Placed $file.FullName ([System.IO.Path]::GetFullPath((Join-Path $destination ([System.IO.Path]::GetRelativePath($source, $file.FullName)))))
    }
}

# Whatever this run places is recorded however it ends: an install that stops part-way -- a copy refused, the packages
# not registered -- is one -Uninstall can still undo, never files and a PATH entry with no manifest to find them by.
$path = $null
$nuget = $null
try {
    New-Folder $root
    Copy-Tree (Join-Path $here 'bin') $bin                       # the program's folder: fathom.exe and what it runs on
    Copy-Tree (Join-Path $here 'share/doc/fathom-snmp') (Join-Path $root 'doc')
    Set-PathEntry $bin $scope $true
    $path = @{ Entry = $bin; Scope = $scope }
    "fathom          $(Join-Path $bin 'fathom.exe')"

    if (-not $WithoutPowerShell) {
        Copy-Tree (Join-Path $here "share/powershell/Modules/Fathom.Snmp/$version") (Join-Path $modules $version)
        "module          $(Join-Path $modules $version)"
        if ($Prefix) { "                (not on PSModulePath: add $(Split-Path -Parent $modules) to it to import the module by name)" }
    }

    if ($WithSdk) {
        Copy-Tree (Join-Path $here 'share/fathom-snmp/packages') $packages
        if ($AllUsers) {
            $config = Join-Path ${env:ProgramFiles(x86)} 'NuGet\Config\Fathom.Snmp.Offline.config'
            New-Folder (Split-Path -Parent $config)
            @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="$sourceName" value="$packages" />
  </packageSources>
</configuration>
"@ | Set-Content -LiteralPath $config
            $nuget = @{ Kind = 'Machine'; Config = $config }
        }
        elseif (Get-Command -Name dotnet -ErrorAction SilentlyContinue) {
            # From the drive's root, so the user's own NuGet configuration is the one written: run in a folder with a
            # nuget.config above it (a project, a repository), dotnet nuget adds the source to that file instead.
            Push-Location -LiteralPath ([IO.Path]::GetPathRoot($env:USERPROFILE))
            try {
                & dotnet nuget remove source $sourceName *> $null           # none yet is the usual case, and fine
                & dotnet nuget add source $packages --name $sourceName | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "dotnet nuget add source could not register $packages as '$sourceName' (exit $LASTEXITCODE)" }
            }
            finally { Pop-Location }
            $nuget = @{ Kind = 'User' }
        }
        else { "No dotnet on PATH: register the packages with  dotnet nuget add source `"$packages`" --name `"$sourceName`"" }
        "SDK packages    $packages (source `"$sourceName`")"
    }
}
finally {
    if (Test-Path -LiteralPath $root) {
        @{ Version = $version; Files = $files; Directories = $folders; Path = $path; NuGet = $nuget } |
            ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifest
    }
}
'Open a new terminal for PATH to take effect.'
exit 0
