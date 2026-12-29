#!/usr/bin/env bash
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
# Linux loopback only. Run in the SDK container from the repository root after a Release build.
set -euo pipefail
tmp=$(mktemp -d)
echo "Review fixture in $tmp"
export MIBS='' SNMP_PERSISTENT_DIR="$tmp" REVIEW_CONFIG="$tmp/review.yaml"
port=${REVIEW_PORT:-21161}
cat > "$tmp/snmpd.conf" <<CONFIG
agentaddress udp:127.0.0.1:$port
rocommunity public 127.0.0.0/8
rwcommunity fixture-write 127.0.0.2
sysName review-fixture
CONFIG
cat > "$REVIEW_CONFIG" <<CONFIG
Fathom:
  Environments:
    review:
      Exchange:
        Bind: 127.0.0.2
      Community: public
      Targets:
        fixture:
          Address: 127.0.0.1:$port
CONFIG
snmpd -f -Lo -a -C -c "$tmp/snmpd.conf" -p "$tmp/agent.pid" > "$tmp/agent.log" 2>&1 &
agent=$!
trap 'kill "$agent" 2>/dev/null || true; wait "$agent" || true' EXIT
ready=false
for attempt in {1..10}; do
    kill -0 "$agent"
    if snmpget -v2c -c public -t 1 -r 0 "127.0.0.1:$port" 1.3.6.1.2.1.1.5.0 2>/dev/null | grep -q review-fixture; then ready=true; break; fi
done
if [[ $ready != true ]]; then echo "Fixture failed to start. See $tmp/agent.log" >&2; exit 2; fi
kill -0 "$agent"
cli=(dotnet src/Fathom.Snmp.Cli/bin/Release/net10.0/fathom.dll)
failed=0
read_from() {
    local label=$1 start source attempt
    shift
    start=$(wc -l < "$tmp/agent.log")
    "$@"
    # A trap sender can return before snmpd has logged the packet.
    for attempt in {1..50}; do
        source=$(tail -n "+$((start+1))" "$tmp/agent.log" | grep 'Connection from UDP:' || true)
        [[ -n $source ]] && break
        sleep 0.1
    done
    printf '%s  %s\n' "$label" "$source"
    if [[ -z $source ]] || grep -qvF '[127.0.0.2]' <<< "$source"; then failed=1; fi
}
if [[ -n ${FATHOM_REVIEW_PACKAGES:-} ]]; then
    # Repacking the same version must never pick up an earlier Fathom build from NuGet's cache.
    dependencies=${NUGET_PACKAGES:-$HOME/.nuget/packages}
    export NUGET_PACKAGES="$tmp/nuget"
    mkdir -p "$NUGET_PACKAGES" "$tmp/consumer"
    for package in "$dependencies"/*; do
        [[ -d $package && ${package##*/} != fathom.* ]] || continue
        ln -s "$(realpath "$package")" "$NUGET_PACKAGES/"
    done
    # Build a consumer outside the Fathom tree, with the just-packed libraries and cached dependencies.
    cat > "$tmp/consumer/consumer.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Fathom.Snmp.Environment" Version="$(ReviewVersion)" />
    <PackageReference Include="Fathom.Snmp.Configuration" Version="$(ReviewVersion)" />
  </ItemGroup>
</Project>
PROJECT
    cat > "$tmp/consumer/Program.cs" <<'PROGRAM'
using Fathom;
using Fathom.Mibs;
using Microsoft.Extensions.Configuration;

IConfiguration config = new ConfigurationBuilder().AddYamlFile(args[0]).Build();
await using FathomHost host = FathomHost.From(config);
IFathomTargetNode node = host.Environments.Targets["fixture"];
string name = await node.GetAsync(SnmpV2Mib.SysName);
Console.WriteLine(name);
return name == "review-fixture" ? 0 : 1;
PROGRAM
    dotnet build "$tmp/consumer/consumer.csproj" -c Release --source "$FATHOM_REVIEW_PACKAGES" \
        -p:ReviewVersion="${FATHOM_REVIEW_VERSION:-0.1.0-alpha.6}"
    for framework in net10.0 net11.0; do
        for dll in "$tmp/consumer/bin/Release/$framework"/Fathom.Snmp.*.dll; do
            name=$(basename "$dll" .dll)
            cmp "$dll" "src/$name/bin/Release/$framework/$name.dll"
        done
        read_from "sdk-$framework" dotnet "$tmp/consumer/bin/Release/$framework/consumer.dll" "$REVIEW_CONFIG"
    done
fi
read_from cli-get "${cli[@]}" get fixture sysName --config "$REVIEW_CONFIG"
read_from cli-override "${cli[@]}" get fixture sysName --config "$REVIEW_CONFIG" --retries 1
read_from cli-next "${cli[@]}" get fixture sysName --next --config "$REVIEW_CONFIG"
read_from cli-next-override "${cli[@]}" get fixture sysName --next --retries 1 --config "$REVIEW_CONFIG"
read_from powershell pwsh -NoLogo -NoProfile -NonInteractive -Command '
    $ErrorActionPreference = "Stop"
    Import-Module ./src/Fathom.Snmp.PowerShell/bin/Release/net10.0/Fathom.Snmp.psd1
    Set-FathomConfig -Path $env:REVIEW_CONFIG
    Get-SnmpValue -Target fixture -Object sysName
'
read_from powershell-override pwsh -NoLogo -NoProfile -NonInteractive -Command '
    $ErrorActionPreference = "Stop"
    Import-Module ./src/Fathom.Snmp.PowerShell/bin/Release/net10.0/Fathom.Snmp.psd1
    Set-FathomConfig -Path $env:REVIEW_CONFIG
    Get-SnmpValue -Target fixture -Object sysName -Retries 1
'
read_from cli-set "${cli[@]}" set fixture sysLocation west sysContact cli --community fixture-write --yes --config "$REVIEW_CONFIG"
actual=$(snmpget -v2c -c public -Oqv -t 1 -r 0 "127.0.0.1:$port" 1.3.6.1.2.1.1.6.0 1.3.6.1.2.1.1.4.0 | tr -d '"')
[[ $actual == $'west\ncli' ]] || { echo "Unexpected CLI batch readback: $actual" >&2; failed=1; }
read_from powershell-set pwsh -NoLogo -NoProfile -NonInteractive -Command '
    $ErrorActionPreference = "Stop"
    Import-Module ./src/Fathom.Snmp.PowerShell/bin/Release/net10.0/Fathom.Snmp.psd1
    Set-FathomConfig -Path $env:REVIEW_CONFIG
    Set-SnmpValue -Target fixture -Community fixture-write -Bindings ([ordered]@{sysLocation = "east"; sysContact = "shell"}) -Confirm:$false
'
actual=$(snmpget -v2c -c public -Oqv -t 1 -r 0 "127.0.0.1:$port" 1.3.6.1.2.1.1.6.0 1.3.6.1.2.1.1.4.0 | tr -d '"')
[[ $actual == $'east\nshell' ]] || { echo "Unexpected batch readback: $actual" >&2; failed=1; }
# The agent logs the packet's source before discarding the unconfirmed trap.
read_from cli-trap "${cli[@]}" trap send fixture coldStart --config "$REVIEW_CONFIG"
read_from powershell-trap pwsh -NoLogo -NoProfile -NonInteractive -Command '
    $ErrorActionPreference = "Stop"
    Import-Module ./src/Fathom.Snmp.PowerShell/bin/Release/net10.0/Fathom.Snmp.psd1
    Set-FathomConfig -Path $env:REVIEW_CONFIG
    Send-SnmpTrap -Target fixture -Notification coldStart -Confirm:$false
'
echo "Net-SNMP agent log is in $tmp/agent.log"
exit "$failed"
