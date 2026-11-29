#!/bin/sh
# Write snmpd.conf from the environment, then run snmpd in the foreground.
#
#   SYSNAME   what sysName.0 answers (every agent's differs, so a reading proves which agent answered)
#   PROFILE   standard: v2c "public" and the v3 user zbxmon (SHA/AES), like a modern device
#             legacy:   v2c "public", plus legacy (MD5/DES) and sha256user (SHA-256/AES)
set -eu
conf=/etc/snmp/snmpd.conf
{
    echo "agentaddress udp:161"
    echo "rocommunity public default"
    echo "sysName ${SYSNAME:-lab-agent}"
    echo "sysContact lab@fathom.invalid"
    echo "sysLocation fathom lab"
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
