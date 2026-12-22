# The lab

Opt-in and real: a network of net-snmp agents and a Zabbix stack. What a served twin cannot prove, a real agent does.

## The SNMP lab — `compose.yaml`, profile `lab`

The repository's [`compose.yaml`](../../../compose.yaml) defines the lab and the workspace the facts run in, on one
network (10.99.7.0/24):

| | |
|---|---|
| `workspace` | .2: the dev container (`.devcontainer/`): the .NET SDK, PowerShell, net-snmp's tools |
| `agent-01`…`agent-06` | net-snmp agents at .101–.106 (`agent/`): v2c `public`, v3 user `zbxmon` (SHA/AES) |
| `legacy` | .121: v3 users `legacy` (MD5/DES) and `sha256user` (SHA-256/AES) |
| `zabbix-web` / `-server` / `-db` | Zabbix 7.4 at .10:8080 (the API), .11, .12 |
| `snmp-generator` | runs once: Prometheus's generator over the golden module, with the IETF MIBs in `mibs/` |
| `snmp-exporter` | .20:9116, serving what the generator built |
| `vault` | .30:8200, HashiCorp Vault in development mode: a KV version 2 engine at `secret`, root token `fathom-lab` |

```sh
docker compose --profile lab up -d --build
docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh
docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh --filter-class '*Zabbix*'
docker compose --profile lab down
```

`podman compose` takes the same arguments (it needs `docker-compose` or `podman-compose` on the PATH). In the dev
container, `test.sh` runs directly: the workspace is already on the lab's network. **That is the point of running
the facts there rather than on the host**: the agents are reachable at their own addresses on every engine --
rootless Podman, a VM on macOS or Windows, native Docker on Linux -- so the subnet sweep and the trap facts stay
real. A port-mapped lab would reduce them to localhost. The nightly `Lab` workflow, and every release, run exactly
the commands above.

`test.sh` waits for the first agent and for a Zabbix login that works, creates the Zabbix host the round-trip links
to when it is missing, then runs every fact pinned at 27, once on each release line the libraries target (.NET 10 and
.NET 11, each on its own runtime): the `AgentContract` against the in-process twins and against
these agents, the lab-only facts, and net-snmp's own tools against an agent Fathom serves (`NetSnmpToolsLabTests`:
every version, every USM protocol pair, each SMI type at the edge of its range, walks, SET and the refusals by name).
A skipped fact fails the run.

### The Zabbix round-trip's fixture

`ZabbixLabTests` exports a plan as a template, imports it through the API as an administrator would, links it
to a **pre-existing** Zabbix host, and compares what Zabbix polls against what Fathom reads on the same agent.
Everything it creates it deletes; the host it links to is the one thing it expects to find and does not make.

`runner/run.sh` creates that host (`lab-fw-edge-06`, SNMP interface on the last agent) when it is missing.
If it is missing anyway, the fact **skips and says so** rather than failing with "Sequence contains no elements".

The host name and the agent must agree: `FATHOM_LAB_ZABBIX_HOST` names the host, its SNMP interface must be
one of `FATHOM_LAB_AGENTS`, and the test finds Fathom's matching target by that address's position in the
list (`10.99.7.106` → `agent-06`).

