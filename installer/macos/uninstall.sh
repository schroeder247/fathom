#!/bin/sh
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
# Remove Fathom as its macOS package installed it:  sudo /usr/local/share/fathom-snmp/uninstall.sh
#
# macOS keeps a receipt of every file a package installs, so this removes the files the receipts of Fathom's packages
# list (io.github.schroeder247.fathom-snmp.cli, .powershell and .sdk: whichever are installed), then Fathom's own folders
# once they are empty, then the all-users MIB cache Fathom wrote as it ran, then the receipts. Folders Fathom shares
# (/usr/local/bin, /usr/local/lib, PowerShell's Modules, NuGet's Config) stay, their owner and mode untouched, as does
# anything the packages did not install, which is named. So do the caches in users' home folders
# (~/Library/Application Support/fathom-snmp), as every uninstaller leaves home folders to their owners. This script goes
# last, so a run cut short can be run again; run again after it finished, it finds no receipt and changes nothing.
set -eu

if [ "$(id -u)" -ne 0 ]; then
    echo "uninstall.sh: Fathom is installed for every user, so removing it needs root: sudo $0" >&2
    exit 1
fi

installed=
for id in io.github.schroeder247.fathom-snmp.cli io.github.schroeder247.fathom-snmp.powershell io.github.schroeder247.fathom-snmp.sdk; do
    if pkgutil --pkg-info "$id" >/dev/null 2>&1; then installed="$installed $id"; fi
done
if [ -z "$installed" ]; then
    echo "Fathom's package is not installed: no receipt for io.github.schroeder247.fathom-snmp.*"
    exit 0
fi

# A receipt's paths are relative to the package's volume and install location.
base() {
    info=$(pkgutil --pkg-info "$1")
    volume=$(printf '%s\n' "$info" | sed -n 's/^volume: //p')
    location=$(printf '%s\n' "$info" | sed -n 's/^location: //p')
    path="${volume%/}/${location#/}"
    printf '%s' "${path%/}"
}

# Whatever a receipt lists, only Fathom's own paths are removed: those under a folder Fathom names (fathom-snmp: the
# program, its share and doc folders; Fathom.Snmp: the module), the command fathom, and NuGet's
# Fathom.Snmp.Offline.config. A receipt is only as good as the package that wrote it, and one that names another
# product's file must not cost that product the file.
ours() {
    case "/$1/" in
        */../*) return 1 ;;
        */fathom-snmp/* | */Fathom.Snmp/* | */bin/fathom/ | */Fathom.Snmp.Offline.config/) return 0 ;;
        *) return 1 ;;
    esac
}

# This script and its folder go last, after the receipts, so that until then it can be run again. Every part installs
# on the same volume, so whichever receipt is left says where it is.
self=usr/local/share/fathom-snmp/uninstall.sh
first=${installed# }
uninstaller="$(base "${first%% *}")/$self"

for id in $installed; do
    root=$(base "$id")
    pkgutil --only-files --files "$id" | while IFS= read -r file; do
        path="$root/$file"
        if [ "$file" = "$self" ]; then continue
        # Already gone, by a run cut short, say: nothing to do, and nothing to say.
        elif [ ! -e "$path" ] && [ ! -L "$path" ]; then continue
        elif ! ours "$file"; then echo "kept $path: it is not one of Fathom's paths"
        # The one link the packages install, /usr/local/bin/fathom, names Fathom's folder, ../lib/fathom-snmp/fathom; a link
        # naming anything else is someone else's: Homebrew's fathom, say, on an Intel Mac, where Homebrew's prefix is
        # /usr/local too. A folder where a file was is someone else's as well (and rm would stop).
        elif [ -L "$path" ] && [ "$(readlink "$path")" != ../lib/fathom-snmp/fathom ]; then
            echo "kept $path: the package installed a link to Fathom's folder there, not this"
        elif [ ! -L "$path" ] && [ -d "$path" ]; then echo "kept $path: the package installed a file there, not this"
        else rm -f "$path"; fi
    done
done

# Then Fathom's folders, deepest first: in reverse byte order (LC_ALL=C, not the locale's) everything in a folder comes
# before it. Paths are joined with printf, not sed, which would read a volume name's & or | as its own.
for id in $installed; do
    root=$(base "$id")
    pkgutil --only-dirs --files "$id" | while IFS= read -r dir; do
        if ours "$dir"; then printf '%s/%s\n' "$root" "$dir"; fi
    done
done | LC_ALL=C sort -r -u | while IFS= read -r dir; do
    if [ "$dir" = "${uninstaller%/*}" ]; then continue; fi
    if [ -d "$dir" ] && ! rmdir "$dir" 2>/dev/null; then echo "kept $dir: it holds files the package did not install"; fi
done

# The all-users MIB cache (the assemblies fathom mib and Import-SnmpMib -Scope AllUsers compile, and their signing.key):
# no receipt lists it, as Fathom wrote it as it ran, but it is Fathom's alone, so it goes whole; only as the folder it
# makes, never through a link to somewhere else.
# The command's link, which pkgutil --only-files does not list (it lists regular files): taken while it still names
# Fathom's folder, as the loop above takes a link, and kept otherwise -- Homebrew's fathom, say.
link="$(base "${first%% *}")/usr/local/bin/fathom"
if [ -L "$link" ]; then
    if [ "$(readlink "$link")" = ../lib/fathom-snmp/fathom ]; then rm -f "$link"
    else echo "kept $link: the package installed a link to Fathom's folder there, not this"; fi
fi

cache="$(base "${first%% *}")/Library/Application Support/Fathom SNMP"
if [ -d "$cache" ] && [ ! -L "$cache" ]; then rm -rf "$cache"; fi

for id in $installed; do
    pkgutil --forget "$id" >/dev/null
    echo "removed $id"
done
rm -f "$uninstaller"
if [ -d "${uninstaller%/*}" ] && ! rmdir "${uninstaller%/*}" 2>/dev/null; then
    echo "kept ${uninstaller%/*}: it holds files the package did not install"
fi
