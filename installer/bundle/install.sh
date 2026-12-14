#!/bin/sh
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
# Install Fathom from this bundle, on Linux or macOS, where a package manager is not the way in.
#
#   ./install.sh                       the command line and the PowerShell module: under /usr/local as root,
#                                      under ~/.local otherwise
#   ./install.sh --prefix DIR          under DIR instead
#   ./install.sh --with-sdk            also the SDK's NuGet packages, registered as the source "Fathom SNMP (installed)"
#   ./install.sh --without-powershell  the command line alone
#   ./install.sh --uninstall           remove everything an install put under the prefix, whatever its options were
#   ./install.sh --uninstall --purge   and Fathom's MIB caches too: the machine's as root, and your own
#
# The paths are PowerShell's and NuGet's own: <prefix>/share/powershell/Modules is the all-users module path for
# /usr/local and the current user's for ~/.local, and as root the packages are registered in NuGet's machine-wide
# folder, as the deb, rpm and pkg installers register them.
#
# Like a package manager, an install writes down what it did -- every file it placed, every folder it created, how it
# registered the packages -- in <prefix>/share/fathom-snmp/install-manifest.txt, and an uninstall undoes exactly that: no
# file is left, a folder goes only if this install created it and it is empty (so a shared folder never goes), and the
# package source is unregistered. An install over an earlier one uninstalls it first, so nothing of the old version
# stays. Uninstalling twice, or where nothing is installed, does nothing.
set -eu

here=$(cd "$(dirname "$0")" && pwd)
if [ "$(id -u)" -eq 0 ]; then prefix=/usr/local; else prefix="$HOME/.local"; fi
powershell=yes
sdk=no
uninstall=no
purge=no
while [ $# -gt 0 ]; do
    case "$1" in
        --prefix) prefix="$2"; shift 2 ;;
        --prefix=*) prefix="${1#--prefix=}"; shift ;;
        --with-sdk) sdk=yes; shift ;;
        --without-powershell) powershell=no; shift ;;
        --uninstall) uninstall=yes; shift ;;
        --purge) purge=yes; shift ;;
        -h|--help) sed -n '5,24p' "$0"; exit 0 ;;
        *) echo "install.sh: unknown option '$1'; see ./install.sh --help" >&2; exit 2 ;;
    esac
done

manifest="$prefix/share/fathom-snmp/install-manifest.txt"
source_name="Fathom SNMP (installed)"
case "$(uname -s)" in
    Darwin) nuget_machine="/Library/Application Support/NuGet/Config" ;;
    *) nuget_machine=/etc/opt/NuGet/Config ;;
esac

# Undo what the manifest records: files, then the package source, then the folders this install created, deepest
# first, each only if empty.
uninstall() {
    [ -f "$manifest" ] || return 0
    while IFS= read -r line; do
        kind=${line%% *}; path=${line#* }
        case "$kind" in
            f) rm -f "$path" ;;
            nuget-machine) rm -f "$path" ;;
            nuget-user)
                if command -v dotnet >/dev/null 2>&1; then (cd / && dotnet nuget remove source "$source_name") >/dev/null 2>&1 || true
                else echo "No dotnet on PATH: unregister the packages yourself with  dotnet nuget remove source \"$source_name\""; fi ;;
        esac
    done < "$manifest"
    dirs=$(sed -n 's/^d //p' "$manifest" | awk '{ line[NR] = $0 } END { for (i = NR; i > 0; i--) print line[i] }')
    rm -f "$manifest"
    printf '%s\n' "$dirs" | while IFS= read -r dir; do [ -n "$dir" ] && rmdir "$dir" 2>/dev/null || true; done
}

if [ "$uninstall" = yes ]; then
    if [ -f "$manifest" ]; then uninstall; echo "Fathom removed from $prefix"; else echo "Fathom is not installed under $prefix"; fi
    if [ "$purge" = yes ]; then
        # The MIB caches Fathom writes as it runs (src/Fathom.Snmp.Core/MibAssemblies.cs): the machine's, as root, and the
        # user's own. Nothing else of theirs is touched.
        case "$(uname -s)" in
            Darwin) machine_cache="/Library/Application Support/Fathom SNMP"; user_cache="$HOME/Library/Application Support/fathom-snmp/mibs" ;;
            *) machine_cache=/var/lib/fathom-snmp; user_cache="${XDG_DATA_HOME:-$HOME/.local/share}/fathom-snmp/mibs" ;;
        esac
        if [ "$(id -u)" -eq 0 ] && [ -d "$machine_cache" ] && [ ! -L "$machine_cache" ]; then rm -rf "$machine_cache"; echo "removed $machine_cache"; fi
        if [ -d "$user_cache" ] && [ ! -L "$user_cache" ]; then rm -rf "$user_cache"; rmdir "$(dirname "$user_cache")" 2>/dev/null || true; echo "removed $user_cache"; fi
    fi
    exit 0
fi

uninstall                                                     # an earlier install under this prefix, undone first
record=$(mktemp)
trap 'rm -f "$record"' EXIT

# mkdir -p, recording each folder it had to create, outermost first.
make_dir() {
    missing=""; dir=$1
    while [ ! -d "$dir" ]; do missing="$dir
$missing"; dir=$(dirname "$dir"); done
    mkdir -p "$1"
    printf '%s' "$missing" | while IFS= read -r made; do [ -n "$made" ] && printf 'd %s\n' "$made" >> "$record"; done
}

# Copy a file into place, recorded.
place() {
    make_dir "$(dirname "$2")"
    cp "$1" "$2"
    printf 'f %s\n' "$2" >> "$record"
}

# Copy a tree into place, file by file, recorded.
place_tree() {
    (cd "$1" && find . -type f) | while IFS= read -r file; do place "$1/${file#./}" "$2/${file#./}"; done
}

version=$(ls "$here/share/powershell/Modules/Fathom.Snmp")
modules="$prefix/share/powershell/Modules/Fathom.Snmp"
packages="$prefix/share/fathom-snmp/packages"

make_dir "$prefix/share/fathom-snmp"                               # where the manifest is kept
# The program's folder, modes kept, and the command a link to it, as the packages install it.
(cd "$here/lib/fathom-snmp" && find . -type f) | while IFS= read -r file; do
    make_dir "$(dirname "$prefix/lib/fathom-snmp/${file#./}")"
    cp -p "$here/lib/fathom-snmp/${file#./}" "$prefix/lib/fathom-snmp/${file#./}"
    printf 'f %s\n' "$prefix/lib/fathom-snmp/${file#./}" >> "$record"
done
make_dir "$prefix/bin"
ln -sf ../lib/fathom-snmp/fathom "$prefix/bin/fathom"
printf 'f %s\n' "$prefix/bin/fathom" >> "$record"
place_tree "$here/share/doc/fathom-snmp" "$prefix/share/doc/fathom-snmp"
echo "fathom          $prefix/bin/fathom"

if [ "$powershell" = yes ]; then
    place_tree "$here/share/powershell/Modules/Fathom.Snmp/$version" "$modules/$version"
    echo "module          $modules/$version"
fi

if [ "$sdk" = yes ]; then
    place_tree "$here/share/fathom-snmp/packages" "$packages"
    if [ "$(id -u)" -eq 0 ]; then
        make_dir "$nuget_machine"
        cat > "$nuget_machine/Fathom.Snmp.Offline.config" <<CONFIG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="$source_name" value="$packages" />
  </packageSources>
</configuration>
CONFIG
        printf 'nuget-machine %s\n' "$nuget_machine/Fathom.Snmp.Offline.config" >> "$record"
    elif command -v dotnet >/dev/null 2>&1; then
        # From the root, so the user's own NuGet configuration is the one written: run in a folder with a nuget.config
        # above it (a project, a repository), dotnet nuget adds the source to that file instead.
        (cd / && dotnet nuget remove source "$source_name") >/dev/null 2>&1 || true
        (cd / && dotnet nuget add source "$packages" --name "$source_name") >/dev/null
        printf 'nuget-user %s\n' "$source_name" >> "$record"
    else
        echo "No dotnet on PATH: register the packages yourself with"
        echo "  dotnet nuget add source \"$packages\" --name \"$source_name\""
    fi
    echo "SDK packages    $packages (source \"$source_name\")"
fi

cp "$record" "$manifest"

case ":$PATH:" in
    *":$prefix/bin:"*) ;;
    *) echo "Add $prefix/bin to PATH to run fathom by name." ;;
esac
