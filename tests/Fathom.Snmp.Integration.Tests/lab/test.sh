#!/usr/bin/env bash
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
# Run every lab fact against the lab compose.yaml starts. From the workspace container (the dev container, or
# `docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh`), or from any machine that
# reaches the lab's addresses. Arguments go to the test host, e.g. --filter-class '*Zabbix*' or --report-trx.
#
# It waits for the first agent and for a Zabbix login that works (the front end answers before the server has
# created its schema), creates the one Zabbix host the round-trip links to when it is missing, then runs the
# facts with FATHOM_LAB=1, pinned at all of them: a skipped fact fails the run.
set -euo pipefail
cd "$(dirname "$0")/../../.."
api="${FATHOM_LAB_ZABBIX_URL:-http://10.99.7.10:8080/api_jsonrpc.php}"
user="${FATHOM_LAB_ZABBIX_USER:-Admin}"
password="${FATHOM_LAB_ZABBIX_PASSWORD:-zabbix}"
host="${FATHOM_LAB_ZABBIX_HOST:-lab-fw-edge-06}"
agents="${FATHOM_LAB_AGENTS:-10.99.7.101,10.99.7.102,10.99.7.103,10.99.7.104,10.99.7.105,10.99.7.106}"
host_ip="${FATHOM_LAB_ZABBIX_HOST_IP:-${agents##*,}}"

token=""
call() {   # call METHOD PARAMS-JSON -> the response body
    local body
    body=$(jq -cn --arg m "$1" --argjson p "$2" '{jsonrpc:"2.0",method:$m,params:$p,id:1}')
    curl -sS --max-time 20 -X POST -H 'Content-Type: application/json-rpc' ${token:+-H "Authorization: Bearer $token"} -d "$body" "$api"
}

echo "lab: waiting for the first agent (${agents%%,*})"
for _ in $(seq 1 60); do
    snmpget -v2c -c "${FATHOM_LAB_COMMUNITY:-public}" -t 1 -r 0 "${agents%%,*}" 1.3.6.1.2.1.1.5.0 >/dev/null 2>&1 && break
    sleep 2
done

# The web front end answers before the server has created the schema, so "up" is a login that works.
echo "lab: waiting for the Zabbix API at $api"
for _ in $(seq 1 120); do
    token=$(call user.login "$(jq -cn --arg u "$user" --arg p "$password" '{username:$u,password:$p}')" 2>/dev/null | jq -r '.result // empty' 2>/dev/null || true)
    [[ -n "$token" ]] && break
    sleep 5
done
[[ -n "$token" ]] || { echo "lab: the Zabbix API never accepted a login" >&2; exit 1; }

# The fixture ZabbixLabTests links its template to: a host with an SNMP interface on the last agent.
group=$(call hostgroup.get '{"filter":{"name":["Lab SNMP"]},"output":["groupid"]}' | jq -r '.result[0].groupid // empty')
[[ -n "$group" ]] || group=$(call hostgroup.create '{"name":"Lab SNMP"}' | jq -r '.result.groupids[0]')
if [[ $(call host.get "$(jq -cn --arg h "$host" '{filter:{host:[$h]},output:["hostid"]}')" | jq '.result | length') == 0 ]]; then
    call host.create "$(jq -cn --arg h "$host" --arg g "$group" --arg ip "$host_ip" '{
        host:$h, groups:[{groupid:$g}],
        interfaces:[{type:2,main:1,useip:1,ip:$ip,dns:"",port:"161",details:{version:2,community:"public",bulk:1}}]}')" | jq -e '.result.hostids[0]' >/dev/null
    echo "lab: created the Zabbix host $host ($host_ip)"
fi

# Built, then run as itself, so the only pin is this one: `dotnet run` would add the project's gate pin (6) too. The
# facts run once per release line the libraries target (Directory.Build.props: FathomLts, FathomSts), each on its own
# runtime, and each run must reach the pin; the first that fails ends the script (set -e).
project=tests/Fathom.Snmp.Integration.Tests/Fathom.Snmp.Integration.Tests.csproj
dotnet build "$project" -nologo -v q
export FATHOM_LAB=1
frameworks="$(dotnet msbuild "$project" -getProperty:TargetFrameworks)"
for framework in ${frameworks//;/ }; do
    host="$(dotnet msbuild "$project" -p:TargetFramework="$framework" -getProperty:TargetPath)"
    echo "lab: the facts on $framework"
    dotnet "$host" --minimum-expected-tests 26 "$@"
done
