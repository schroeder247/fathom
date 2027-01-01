#!/usr/bin/env bash
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
# Build outside the source tree so only the explicitly referenced SDK projects provide APIs.
set -euo pipefail
cd "$(dirname "$0")/../../.."
export FathomReviewRoot="$PWD"
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

run_check() {
    local name="$1" source="$FathomReviewRoot/design/snmp-review/consumer/$1.cs" tf
    mkdir "$scratch/$name"
    cp "$source" "$scratch/$name/Program.cs"
    cat >"$scratch/$name/$name.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$(FathomReviewRoot)/src/Fathom.Snmp.Environment/Fathom.Snmp.Environment.csproj" />
    <ProjectReference Condition="'$(MSBuildProjectName)' == 'Edge'" Include="$(FathomReviewRoot)/src/Fathom.Snmp.Configuration/Fathom.Snmp.Configuration.csproj" />
  </ItemGroup>
</Project>
XML
    dotnet build "$scratch/$name/$name.csproj" -c Release --nologo --verbosity quiet
    for tf in net10.0 net11.0; do
        echo "=== $name ($tf) ==="
        dotnet "$scratch/$name/bin/Release/$tf/$name.dll" || result=1
    done
}

result=0
run_check Lifecycle
run_check TargetContract
run_check Edge
exit "$result"
