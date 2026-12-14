#!/bin/sh
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
# Write snmpd.conf from the environment, then run snmpd in the foreground.
#
#   SYSNAME   what sysName.0 answers (every agent's differs, so a reading proves which agent answered)
#   PROFILE   standard: v2c "public" and the v3 user zbxmon (SHA/AES), like a modern device
#             legacy:   v2c "public", plus legacy (MD5/DES) and sha256user (SHA-256/AES)
#   ROLE      agent:    an agent on udp:161 (the default)
#             subagent: an AgentX subagent (snmpd -X, RFC 2741) of the master at MASTER, serving its whole MIB into it
#   AGENTX    for an agent, also an AgentX master listening there (tcp:0.0.0.0:705), for subagents to register with
#   MASTER    for a subagent, the master it registers with (tcp:10.99.7.2:7705)
set -eu
conf=/etc/snmp/snmpd.conf
if [ "${ROLE:-agent}" = subagent ]; then
    {
        echo "agentXSocket ${MASTER:?a subagent needs MASTER, the master it registers with}"
        # Reconnect within a second of a master appearing, and notice within a second when it goes away.
        echo "agentXPingInterval 1"
        echo "sysName ${SYSNAME:-lab-subagent}"
        echo "sysContact lab@fathom.invalid"
        echo "sysLocation fathom lab"
    } > "$conf"
    # -X: an AgentX subagent, not an agent; it opens no SNMP port of its own.
    exec /usr/sbin/snmpd -X -C -c "$conf" -f -Lo
fi
{
    echo "agentaddress udp:161"
    echo "rocommunity public default"
    echo "sysName ${SYSNAME:-lab-agent}"
    echo "sysContact lab@fathom.invalid"
    echo "sysLocation fathom lab"
    if [ -n "${AGENTX:-}" ]; then
        echo "master agentx"
        echo "agentXSocket ${AGENTX}"
    fi
    case "${PROFILE:-standard}" in
        standard)
            echo 'createUser zbxmon SHA "ZbxAuth2026!" AES "ZbxPriv2026!"'
            echo "rouser zbxmon priv"
            ;;
        legacy)
            echo 'createUser legacy MD5 "LegacyAuth2026!" DES "LegacyPriv2026!"'
            echo 'createUser sha256user SHA-256 "Sha256Auth2026!" AES "Sha256Priv2026!"'
            echo "rouser legacy priv"
            echo "rouser sha256user priv"
            ;;
        *) echo "unknown PROFILE '${PROFILE}'" >&2; exit 2 ;;
    esac
} > "$conf"
# -C: only this file; -f: foreground; -Lo: log to stdout, which is the container's log.
exec /usr/sbin/snmpd -C -c "$conf" -f -Lo
