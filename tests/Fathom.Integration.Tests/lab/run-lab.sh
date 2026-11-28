#!/usr/bin/env bash
# Run the lab facts (tests/Fathom.Integration.Tests) inside the lab's rootless-podman network namespace.
#
# The lab is a rootless podman network (10.99.7.0/24: Zabbix behind a load balancer at .10:8080, six
# net-snmp agents at .101-.106) that the host's own namespace cannot reach; a host process can, by running
# INSIDE the rootless namespace: `podman unshare --rootless-netns <command>`. That is what this does, with
# FATHOM_LAB=1 so the lab facts stop skipping. Knobs (all with defaults matching the standing lab):
#
#   FATHOM_LAB_ZABBIX_URL / _USER / _PASSWORD / _HOST    the API and the host the template is linked to
#   FATHOM_LAB_AGENTS                                     the agents, comma-separated
#   FATHOM_LAB_NETWORK                                    the network a sweep names (10.99.7.96/27)
#   FATHOM_LAB_COMMUNITY, FATHOM_LAB_V3_USER/_AUTH/_PRIV  credentials
#   FATHOM_LAB_SELF                                       this process's address on the lab network (10.99.7.1)
#
# FATHOM_LAB_NETNS=0 runs without `podman unshare`, for a lab reachable from the host.
# A saturated kernel keyring (many standing containers) makes new `podman run`s fail with "Disk quota
# exceeded"; a private CONTAINERS_CONF with `keyring = false` avoids it without touching the user's config.
set -euo pipefail
cd "$(dirname "$0")/../../.."
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
EXE=tests/Fathom.Integration.Tests/bin/Debug/net10.0/Fathom.Integration.Tests
"$DOTNET" build tests/Fathom.Integration.Tests/Fathom.Integration.Tests.csproj -nologo -v q
if [[ "${FATHOM_LAB_NETNS:-1}" == "1" ]]; then
    exec podman unshare --rootless-netns env FATHOM_LAB=1 DOTNET_ROOT="$(dirname "$DOTNET")" "$EXE" --minimum-expected-tests 11 "$@"
else
    FATHOM_LAB=1 DOTNET_ROOT="$(dirname "$DOTNET")" exec "$EXE" --minimum-expected-tests 11 "$@"
fi
