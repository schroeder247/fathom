# Configuration cookbook

Each recipe is an everyday task as one complete configuration file. The files are in
[`samples/Configs`](https://github.com/schroeder247/fathom/tree/main/samples/Configs): copy one, change the names, addresses
and credentials, and run it. The build reads every file the way a host reads it (the product's YAML reader, the strict
binder, every validator, the composed tree, each watch's object names resolved), so each one works as written.

What every key means, its default and what it refuses, is in [The configuration file](reference/config-file.md). The
strings in `When`, `Where`, `Observed` and a rule's `When` are in [Expressions](reference/expressions.md). The files Fathom
reads and writes beside the configuration (recordings, captures, MIBs, engine state) are in
[Files and formats](reference/file-formats.md).

## Before you start

**Check a file before you run it.** `fathom config validate --config file.yaml` exits `0` for a configuration that
composes, and `2` with each problem and the key it is at. Check it where it will run: a file whose secrets come from a
credentials directory validates with that directory named (`CREDENTIALS_DIRECTORY=/etc/fathom/credentials fathom config
validate --config file.yaml`), and one that binds an interface validates on the host that has it. A file that also holds
`Store` or `AgentX` validates too: the command reads those sections without checking them, since it does not load the
packages that own them, and says so in a warning; the host that adds the package checks them when it starts. `fathom config show --config file.yaml` prints every key in
force and where it came from; `fathom config show --target core-e1 --config file.yaml` prints one device's settled words
and the level (or the policy) that settled each. In PowerShell, `Set-FathomContext -Path ./file.yaml` refuses a bad file
the same way, and `Get-FathomConfiguration -Target core-e1` shows one device's words.

**Where a file runs.** Polling runs on every face: `fathom watch --config file.yaml` prints every sample as it arrives,
`Set-FathomContext -Path ./file.yaml` then `Watch-SnmpValue` streams them into the shell, and a host polls from the moment it
starts. What listens or serves (receivers, agents, AgentX, the HTTP API) and what keeps data (sinks, the store) runs in a
host: the generic host of [Run as a service](how-to/run-as-a-service.md), reading the file with
`AddFathomConfiguration(path)` and composing with `AddFathom()`. Each recipe says what it needs beyond the file.

**Secrets stay out of the file.** A passphrase or a community is a file of its own in the directory `CREDENTIALS_DIRECTORY`
names (systemd's `LoadCredential`, a Docker or Kubernetes secret mount), or an environment variable, named for its key:
`Fathom__Security__Users__0__AuthPassword`. Every face reads both over the file. The recipes write communities inline
only to stay short; [One key in every source](reference/config-file.md#one-key-in-every-source) has the spelling for each.

**In PowerShell, a hashtable is the same configuration.** Every recipe but the last is also a PowerShell data file beside
its YAML (`monitor-the-core.psd1`), in the PowerShell tab: the same graph as a hashtable, without the file's `Fathom:`
root. `Set-FathomContext -Path ./samples/Configs/monitor-the-core.psd1` makes it the session's context, as the YAML does, and
`Export-FathomConfiguration -Path ./mine.psd1` writes a session's configuration back as one. A script builds or changes one as it builds any hashtable, adds a secret from a vault (a SecureString
from `Get-Secret` or `Read-Host -AsSecureString` is read as the text it holds), and `Export-FathomConfiguration -Path
fathom.yaml` writes it as the YAML a service reads. [Authoring in PowerShell](reference/config-file.md#authoring-in-powershell)
has the rules, and the build holds each data file to its YAML key for key.

**Your editor can check as you type.** Each file opens with `# yaml-language-server: $schema=../../docs/fathom.schema.json`,
which the YAML extensions of VS Code and other editors read: keys complete, and a misspelt one is marked before you save.

## Which recipe for which task

| Task | Recipe | Sections it uses |
| --- | --- | --- |
| Poll a set of switches, some objects more often than others | [Monitor the core](#monitor-the-core) | `Environments`, `Scopes`, `Targets`, `Watches` |
| Move devices to SNMPv3 with the passphrases outside the file | [Move a site to SNMPv3](#move-a-site-to-snmpv3) | `Security`, `User` |
| Monitor customers whose networks overlap | [Customers with overlapping networks](#customers-with-overlapping-networks) | `Environments`, `Exchange` |
| Monitor a subnet without listing it | [Discover a subnet](#discover-a-subnet) | `Discover`, `Breaker` |
| Find devices by following cables from a seed | [Map the network](#map-the-network) | `Identify`, `Discover: lldp://` |
| Find routers by following the routing from the core | [Follow the routing](#follow-the-routing) | `Identify`, `Discover: ospf://`, `bgp://` |
| Enforce rules on every device, wherever it is declared | [Hold the estate to standards](#hold-the-estate-to-standards) | `Policies`, `Exempt` |
| Warn when a value crosses a line, and poll faster while it does | [Alert on trouble](#alert-on-trouble) | `Rules`, `Observed` |
| Pause a site or a device without deleting it | [A maintenance window](#a-maintenance-window) | a `Deny` policy |
| Receive traps and informs | [Receive traps](#receive-traps) | `Receivers` |
| Keep history and spot unusual values | [Keep history](#keep-history) | `Store`, `Sinks` |
| Be gentle with slow links and old agents | [Fragile devices](#fragile-devices) | wire words, `Breaker` |
| Poll thousands of devices from one process | [A large estate](#a-large-estate) | `Exchange`, `Stagger`, `Breaker` |
| Read vendor objects by name | [Vendor MIBs](#vendor-mibs) | `Mibs` |
| Log quietly, and loudly where it helps | [Logging for a service](#logging-for-a-service) | `Logging` |
| Answer as a device that is being replaced | [Serve a stand-in](#serve-a-stand-in) | `Agents` |
| Extend snmpd, or be extended by its subagents | [AgentX](#agentx) | `Agents`, `Channels`, `AgentX` |
| Give dashboards the estate over HTTP | [Dashboards over HTTP](#dashboards-over-http) | `Api` |
| Keep one file for every stage, and each stage's differences beside it | [One file per stage](#one-file-per-stage) | an overlay file |

## Monitor the core

Two data centres' core and distribution switches: every device's name and uptime every five minutes, and the core's
interfaces every thirty seconds. A watch with a `Where` selects by tag wherever a device sits, so a new core switch needs
only `role: core` on its row.

# [fathom.yaml](#tab/yaml)

<!-- sample: monitor-the-core.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Monitor the core: the core and distribution switches of two data centres. Every device reports its name and
# uptime every five minutes; the core's interfaces are read every thirty seconds.
Fathom:
  Environments:
    corp:
      Community: corp-ro              # better kept out of the file: see snmpv3.yaml for how
      Timeout: 2s
      Retries: 1
      Interval: 5m                    # a watch with no cadence of its own polls every five minutes
      Stagger: 1m                     # and its first polls spread across a minute, so they never land together
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1, Tags: { role: core } }
            - { Name: core-e2, Address: 10.10.0.2, Tags: { role: core } }
            - { Name: dist-e1, Address: 10.10.1.1, Tags: { role: distribution } }
        dc-west:
          Targets:
            - { Name: core-w1, Address: 10.20.0.1, Tags: { role: core } }
            - { Name: dist-w1, Address: 10.20.1.1, Tags: { role: distribution } }
  Watches:
    system:                           # assigned nowhere and selecting nothing: every device
      Objects: [ sysName, sysUpTime, sysDescr ]
    core-interfaces:
      Where: Tag("role") == "core"    # the devices tagged core, wherever they sit
      Interval: 30s
      Objects: [ ifDescr, ifOperStatus, ifHCInOctets, ifHCOutOctets, ifInErrors ]
```

# [PowerShell](#tab/powershell)

<!-- sample: monitor-the-core.psd1 -->
```powershell
# Monitor the core: the core and distribution switches of two data centres. Every device reports its name and
# uptime every five minutes; the core's interfaces are read every thirty seconds.
#
# monitor-the-core.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/monitor-the-core.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/monitor-the-core.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Community = 'corp-ro'    # better added by the script, from a vault: see snmpv3.psd1
            Timeout = '2s'
            Retries = 1
            Interval = '5m'    # a watch with no cadence of its own polls every five minutes
            Stagger = '1m'    # and its first polls spread across a minute, so they never land together
            Scopes = @{
                'dc-east' = @{
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1'; Tags = @{ role = 'core' } }
                        @{ Name = 'core-e2'; Address = '10.10.0.2'; Tags = @{ role = 'core' } }
                        @{ Name = 'dist-e1'; Address = '10.10.1.1'; Tags = @{ role = 'distribution' } }
                    )
                }
                'dc-west' = @{
                    Targets = @(
                        @{ Name = 'core-w1'; Address = '10.20.0.1'; Tags = @{ role = 'core' } }
                        @{ Name = 'dist-w1'; Address = '10.20.1.1'; Tags = @{ role = 'distribution' } }
                    )
                }
            }
        }
    }
    Watches = @{
        system = @{ Objects = @('sysName', 'sysUpTime', 'sysDescr') }    # assigned nowhere and selecting nothing: every device
        'core-interfaces' = @{
            Where = 'Tag("role") == "core"'    # the devices tagged core, wherever they sit
            Interval = '30s'
            Objects = @('ifDescr', 'ifOperStatus', 'ifHCInOctets', 'ifHCOutOctets', 'ifInErrors')
        }
    }
}
```

---

- **Run it:** `fathom watch --config samples/Configs/monitor-the-core.yaml`, or `Set-FathomContext -Path ./samples/Configs/monitor-the-core.yaml` and then `Watch-SnmpValue`.
- **Check it:** `fathom config show --target core-e1 --config samples/Configs/monitor-the-core.yaml` shows `Interval` from `environment corp` and the 2-second `Timeout`.

## Move a site to SNMPv3

The user is declared without its passphrases, and every device of one site is spoken to as that user; another site keeps
its v2c community, because a scope's own words win over the environment's.

# [fathom.yaml](#tab/yaml)

<!-- sample: snmpv3.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Move a data centre to SNMPv3, with the passphrases outside the file. The user is declared here without them;
# each passphrase is a file of its own in the directory CREDENTIALS_DIRECTORY names (systemd's LoadCredential, a
# Docker or Kubernetes secret), named for its key:
#
#   Fathom__Security__Users__0__AuthPassword
#   Fathom__Security__Users__0__PrivPassword
#
# or an environment variable of the same name. A site that still speaks v2c keeps its community.
Fathom:
  Security:
    Users:
      - Name: monitor
        Auth: SHA-256                 # net-snmp's names, or HmacSha256; at least 8 characters each passphrase
        Priv: AES-256
  Environments:
    corp:
      Scopes:
        dc-east:
          User: monitor               # every device here is spoken to as monitor, which means v3
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }
            - { Name: core-e2, Address: 10.10.0.2 }
        plant:
          Community: plant-ro         # still v2c: a scope's own words win over the environment's
          Targets:
            - { Name: ups-1, Address: 10.30.9.20 }
  Watches:
    system:
      Objects: [ sysName, sysUpTime ]
```

# [PowerShell](#tab/powershell)

<!-- sample: snmpv3.psd1 -->
```powershell
# Move a data centre to SNMPv3, with the passphrases outside the file. The user is declared here without them; the
# script that reads this file adds them from a vault before it hands the hashtable over, so they are never text in a
# file or in the shell's history. A SecureString (Get-Secret, Read-Host -AsSecureString) is read as the text it holds:
#
#   $config = Import-PowerShellDataFile ./samples/Configs/snmpv3.psd1
#   $config.Security.Users[0].AuthPassword = Get-Secret -Name monitor-auth
#   $config.Security.Users[0].PrivPassword = Get-Secret -Name monitor-priv
#   Set-FathomContext -Properties $config
#
# Set-FathomContext -Path ./samples/Configs/snmpv3.psd1 reads it as a file, with a credentials directory over it as the
# YAML has. A site that still speaks v2c keeps its community.
#
@{
    Security = @{
        Users = @(
            @{
                Name = 'monitor'
                Auth = 'SHA-256'    # net-snmp's names, or HmacSha256; at least 8 characters each passphrase
                Priv = 'AES-256'
            }
        )
    }
    Environments = @{
        corp = @{
            Scopes = @{
                'dc-east' = @{
                    User = 'monitor'    # every device here is spoken to as monitor, which means v3
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1' }
                        @{ Name = 'core-e2'; Address = '10.10.0.2' }
                    )
                }
                plant = @{
                    Community = 'plant-ro'    # still v2c: a scope's own words win over the environment's
                    Targets = @(@{ Name = 'ups-1'; Address = '10.30.9.20' })
                }
            }
        }
    }
    Watches = @{ system = @{ Objects = @('sysName', 'sysUpTime') } }
}
```

---

- **Beyond the file:** the two passphrases, at least 8 characters each. Under systemd, `LoadCredential=Fathom__Security__Users__0__AuthPassword:/etc/fathom/monitor-auth` (and the same for `PrivPassword`) in the unit; in a container, the secrets mounted in one directory and `CREDENTIALS_DIRECTORY` naming it. An environment variable of the same name works too, but stays in the shell's environment and history.
- **Check it:** `fathom config show --config samples/Configs/snmpv3.yaml` lists the passphrases as `***` with the source each came from; `fathom config show --target core-e1 …` shows `Version V3` and `User monitor`.

## Customers with overlapping networks

A managed service provider's estate: each customer is an environment, its own address space reached from its own
interface, so acme's `10.0.0.1` and globex's `10.0.0.1` are two devices. A watch assigned to one environment polls only
there.

# [fathom.yaml](#tab/yaml)

<!-- sample: customers.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Monitor several customers whose networks overlap. Each customer is an environment: its own address space, reached
# from its own interface, with its own credentials. acme's 10.0.0.1 and globex's 10.0.0.1 are two devices.
Fathom:
  Security:
    Users:
      - { Name: globex-mon, Auth: SHA, Priv: AES }    # passphrases from the credentials directory, as snmpv3.yaml
  Environments:
    acme:
      Exchange: { Bind: 192.0.2.10 }                  # acme's management network is reached from this interface
      Community: acme-ro
      Watches: [ sla ]                                # acme's contract: the interfaces every minute
      Scopes:
        hq:
          Targets:
            - { Name: core-1, Address: 10.0.0.1 }
            - { Name: core-2, Address: 10.0.0.2 }
    globex:
      Exchange: { Bind: 198.51.100.10 }
      User: globex-mon
      Scopes:
        dc:
          Targets:
            - { Name: core-1, Address: 10.0.0.1 }     # the same address as acme's core-1: another device
  Watches:
    system:                                           # every device of every customer
      Objects: [ sysName, sysUpTime ]
    sla:                                              # only where assigned
      Interval: 1m
      Objects: [ ifHCInOctets, ifHCOutOctets, ifOperStatus ]
```

# [PowerShell](#tab/powershell)

<!-- sample: customers.psd1 -->
```powershell
# Monitor several customers whose networks overlap. Each customer is an environment: its own address space, reached
# from its own interface, with its own credentials. acme's 10.0.0.1 and globex's 10.0.0.1 are two devices.
#
# customers.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/customers.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/customers.psd1; Set-FathomContext -Properties $config
@{
    Security = @{
        Users = @(
            @{ Name = 'globex-mon'; Auth = 'SHA'; Priv = 'AES' }    # passphrases added by the script, from a vault, as snmpv3.psd1
        )
    }
    Environments = @{
        acme = @{
            Exchange = @{ Bind = '192.0.2.10' }    # acme's management network is reached from this interface
            Community = 'acme-ro'
            Watches = @('sla')    # acme's contract: the interfaces every minute
            Scopes = @{
                hq = @{
                    Targets = @(
                        @{ Name = 'core-1'; Address = '10.0.0.1' }
                        @{ Name = 'core-2'; Address = '10.0.0.2' }
                    )
                }
            }
        }
        globex = @{
            Exchange = @{ Bind = '198.51.100.10' }
            User = 'globex-mon'
            Scopes = @{
                dc = @{
                    Targets = @(
                        @{ Name = 'core-1'; Address = '10.0.0.1' }    # the same address as acme's core-1: another device
                    )
                }
            }
        }
    }
    Watches = @{
        system = @{ Objects = @('sysName', 'sysUpTime') }    # every device of every customer
        sla = @{ Interval = '1m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') }    # only where assigned
    }
}
```

---

- **Beyond the file:** the host holds both addresses (`192.0.2.10`, `198.51.100.10`) on the interfaces that route to each customer's network; elsewhere the socket set cannot bind them ("Cannot assign requested address"). globex's passphrases come from the credentials directory.
- **Run it:** `fathom get acme sysName --config samples/Configs/customers.yaml` reads every device of acme alone; `acme/hq` narrows it to one site.

## Discover a subnet

A branch office's management subnet, with no device listed: every address is a target, tagged with where it came from, so
a policy or a watch can select the swept devices later. Most addresses hold nothing, so each waits a second, is not
retried, and after two silent polls is left alone for an hour.

# [fathom.yaml](#tab/yaml)

<!-- sample: discover-a-subnet.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Monitor a branch office without listing its devices: every address of its management subnet is a target, tagged
# with where it came from. Most addresses hold nothing, so each waits a second, is not retried, and once silent is
# left alone for an hour; a device that answers is polled as a listed one is.
Fathom:
  Environments:
    corp:
      Scopes:
        leeds:
          Discover:
            Service: 10.60.4.0/24             # one target per host address; IPv4, no wider than /16
            Community: branch-ro
            Tags: { site: leeds, source: sweep }
            Channel:
              Timeout: 1s
              Retries: 0
              Breaker: { FailureRatio: 1, MinimumThroughput: 2, SamplingDuration: 5m, BreakDuration: 1h }   # two silent polls, then an hour's rest
  Watches:
    system:
      Objects: [ sysName, sysObjectID, sysUpTime ]
```

# [PowerShell](#tab/powershell)

<!-- sample: discover-a-subnet.psd1 -->
```powershell
# Monitor a branch office without listing its devices: every address of its management subnet is a target, tagged
# with where it came from. Most addresses hold nothing, so each waits a second, is not retried, and once silent is
# left alone for an hour; a device that answers is polled as a listed one is.
#
# discover-a-subnet.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/discover-a-subnet.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/discover-a-subnet.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Scopes = @{
                leeds = @{
                    Discover = @{
                        Service = '10.60.4.0/24'    # one target per host address; IPv4, no wider than /16
                        Community = 'branch-ro'
                        Tags = @{ site = 'leeds'; source = 'sweep' }
                        Channel = @{
                            Timeout = '1s'
                            Retries = 0
                            Breaker = @{    # two silent polls, then an hour's rest
                                FailureRatio = 1
                                MinimumThroughput = 2
                                SamplingDuration = '5m'
                                BreakDuration = '1h'
                            }
                        }
                    }
                }
            }
        }
    }
    Watches = @{ system = @{ Objects = @('sysName', 'sysObjectID', 'sysUpTime') } }
}
```

---

- **Know this:** a sweep is IPv4 and no wider than a `/16`. The breaker's window is five minutes so that it holds two polls a minute apart: the 30-second default would never hold two, and the breaker would never open.
- **Check it:** `fathom identify corp/leeds --config samples/Configs/discover-a-subnet.yaml` says which addresses answered and what each is.

## Map the network

Fathom asks each device what it is (`sysObjectID`, `sysORTable`), reads the seed's LLDP neighbours, and makes each
neighbour whose management address is inside `10.0.0.0/8` a target; then it reads theirs, three cables out, and looks again
every six hours.

# [fathom.yaml](#tab/yaml)

<!-- sample: map-the-network.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Map the network from one seed: Fathom asks each device what it is, follows its LLDP neighbours three cables out,
# and makes every neighbour inside the company's address space a target. It looks again every six hours.
Fathom:
  Identify:
    Hops: 3                           # how far out from each seed; 1 to 16
    Every: 6h                         # unset, once at start
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }      # the seed
          Discover:
            Service: lldp://core-e1
            Networks: [ 10.0.0.0/8 ]                    # required for a neighbour source: how wide it may reach
            Tags: { source: lldp }
  Watches:
    system:
      Objects: [ sysName, sysObjectID ]
```

# [PowerShell](#tab/powershell)

<!-- sample: map-the-network.psd1 -->
```powershell
# Map the network from one seed: Fathom asks each device what it is, follows its LLDP neighbours three cables out,
# and makes every neighbour inside the company's address space a target. It looks again every six hours.
#
# map-the-network.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/map-the-network.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/map-the-network.psd1; Set-FathomContext -Properties $config
@{
    Identify = @{
        Hops = 3    # how far out from each seed; 1 to 16
        Every = '6h'    # unset, once at start
    }
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1' }    # the seed
                    )
                    Discover = @{
                        Service = 'lldp://core-e1'
                        Networks = @('10.0.0.0/8')    # required for a neighbour source: how wide it may reach
                        Tags = @{ source = 'lldp' }
                    }
                }
            }
        }
    }
    Watches = @{ system = @{ Objects = @('sysName', 'sysObjectID') } }
}
```

---

- **Run it:** a host explores when it starts and on `Identify: Every`. In PowerShell, `Set-FathomContext -Path ./samples/Configs/map-the-network.yaml` and then `Find-SnmpDevice -Hops 3`; on the command line, `fathom neighbors corp/dc-east --config …` lists who is on each port.
- **Know this:** `Networks` is required for an `lldp://` source: `Hops` says how far an exploration walks, never how wide, so the file says the width.

## Follow the routing

Where the cables are not the map — a routed backbone, sites joined over a provider — the routing is. Fathom reads the
core routers' OSPF neighbours and makes each router OSPF is up with (at `twoWay` or beyond) a target at the address OSPF
reaches it at, four routers out; and core-r1's `established` BGP peers inside `10.0.0.0/8`, so the providers' routers on
the far end of eBGP stay out. `isis://` follows IS-IS adjacencies the same way.

# [fathom.yaml](#tab/yaml)

<!-- sample: follow-the-routing.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Follow the routing from the core: Fathom reads the core routers' OSPF neighbours, four routers out, and makes every
# router OSPF is up with inside the backbone a target; and the core's BGP peers inside the company's address space too,
# so the providers' routers on the other end of eBGP stay out. It looks again every six hours.
Fathom:
  Identify:
    Hops: 4                           # how far out from each seed; 1 to 16
    Every: 6h                         # unset, once at start
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        backbone:
          Targets:
            - { Name: core-r1, Address: 10.255.0.1 }     # the seeds: the core routers, at their loopbacks
            - { Name: core-r2, Address: 10.255.0.2 }
          Discover:
            Service: ospf://*                           # every router the environment holds, each hop
            Networks: [ 10.0.0.0/8 ]                    # required for a neighbour source: how wide it may reach
            Tags: { source: ospf }
        peers:
          Discover:
            Service: bgp://core-r1                      # established sessions only
            Networks: [ 10.0.0.0/8 ]                    # an eBGP peer in a provider's space is left out, and said
            Tags: { source: bgp }
  Watches:
    system:
      Objects: [ sysName, sysObjectID ]
```

# [PowerShell](#tab/powershell)

<!-- sample: follow-the-routing.psd1 -->
```powershell
# Follow the routing from the core: Fathom reads the core routers' OSPF neighbours, four routers out, and makes every
# router OSPF is up with inside the backbone a target; and the core's BGP peers inside the company's address space too,
# so the providers' routers on the other end of eBGP stay out. It looks again every six hours.
#
# follow-the-routing.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/follow-the-routing.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/follow-the-routing.psd1; Set-FathomContext -Properties $config
@{
    Identify = @{
        Hops = 4    # how far out from each seed; 1 to 16
        Every = '6h'    # unset, once at start
    }
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                backbone = @{
                    Targets = @(
                        @{ Name = 'core-r1'; Address = '10.255.0.1' }    # the seeds: the core routers, at their loopbacks
                        @{ Name = 'core-r2'; Address = '10.255.0.2' }
                    )
                    Discover = @{
                        Service = 'ospf://*'    # every router the environment holds, each hop
                        Networks = @('10.0.0.0/8')    # required for a neighbour source: how wide it may reach
                        Tags = @{ source = 'ospf' }
                    }
                }
                peers = @{
                    Discover = @{
                        Service = 'bgp://core-r1'    # established sessions only
                        Networks = @('10.0.0.0/8')    # an eBGP peer in a provider's space is left out, and said
                        Tags = @{ source = 'bgp' }
                    }
                }
            }
        }
    }
    Watches = @{ system = @{ Objects = @('sysName', 'sysObjectID') } }
}
```

---

- **Run it:** in PowerShell, `Set-FathomContext -Path ./samples/Configs/follow-the-routing.yaml` and then `Find-SnmpDevice -Hops 4`, or `Get-SnmpRoutingNeighbor core-r1` to see what it would follow; on the command line, `fathom routing corp --config …` lists every router's neighbours.
- **Know this:** a router the tree already holds is recognised by its own router id, whatever address its neighbour reaches it at, so a core router held at its loopback is not found again at a link address. A BGP peer that is not established, or an OSPF neighbour stuck below `twoWay`, is not followed: it names an address, not a router that answers.

## Hold the estate to standards

Rules that hold wherever a device is declared, because a policy selects by what a device is, not where it sits: no SNMPv1
anywhere, the core on SNMPv3, Cisco devices with their CPU watched, and a warning for anything still monitored in the
quarantine range. The lab is exempt from the first.

# [fathom.yaml](#tab/yaml)

<!-- sample: standards.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Hold the estate to standards, wherever a device is declared: no SNMPv1, the core on SNMPv3, Cisco devices with
# their CPU watched, and a warning for anything still monitored in the quarantine range. The lab is exempt from
# the first rule.
Fathom:
  Security:
    Users:
      - { Name: monitor, Auth: SHA-256, Priv: AES }   # passphrases from the credentials directory, as snmpv3.yaml
  Policies:
    no-v1:                                          # assigned nowhere: in force everywhere
      When: Version == "V1"
      Effect: Deny                                  # a denied device is held and never asked
    core-is-v3:
      When: Tag("role") == "core"
      Effect: Modify
      Set: { User: monitor }
    cisco-cpu:
      When: Tag("vendor") == "cisco"
      Effect: Append
      Add: { Watches: [ cisco-cpu ], Tags: { detail: full } }
    quarantine:
      When: In("10.99.0.0/16")
      Effect: Audit
      Log: { Level: Warning, Message: a device in the quarantine range is still monitored }
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1, Tags: { role: core, vendor: cisco } }
            - { Name: edge-e9, Address: 10.99.3.7 }
        lab:
          Exempt: [ no-v1 ]                         # the lab keeps its v1 test devices
          Targets:
            - { Name: old-ups, Address: 10.40.9.1, Version: V1 }
  Watches:
    system:
      Objects: [ sysName, sysUpTime ]
    cisco-cpu:                                      # in force where the policy appends it
      Objects: [ 1.3.6.1.4.1.9.9.109.1.1.1.1.8 ]    # cpmCPUTotal5minRev, by OID: no Cisco MIB needed
```

# [PowerShell](#tab/powershell)

<!-- sample: standards.psd1 -->
```powershell
# Hold the estate to standards, wherever a device is declared: no SNMPv1, the core on SNMPv3, Cisco devices with
# their CPU watched, and a warning for anything still monitored in the quarantine range. The lab is exempt from
# the first rule.
#
# standards.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/standards.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/standards.psd1; Set-FathomContext -Properties $config
@{
    Security = @{
        Users = @(
            @{ Name = 'monitor'; Auth = 'SHA-256'; Priv = 'AES' }    # passphrases added by the script, from a vault, as snmpv3.psd1
        )
    }
    Policies = @{
        'no-v1' = @{    # assigned nowhere: in force everywhere
            When = 'Version == "V1"'
            Effect = 'Deny'    # a denied device is held and never asked
        }
        'core-is-v3' = @{ When = 'Tag("role") == "core"'; Effect = 'Modify'; Set = @{ User = 'monitor' } }
        'cisco-cpu' = @{
            When = 'Tag("vendor") == "cisco"'
            Effect = 'Append'
            Add = @{ Watches = @('cisco-cpu'); Tags = @{ detail = 'full' } }
        }
        quarantine = @{
            When = 'In("10.99.0.0/16")'
            Effect = 'Audit'
            Log = @{ Level = 'Warning'; Message = 'a device in the quarantine range is still monitored' }
        }
    }
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1'; Tags = @{ role = 'core'; vendor = 'cisco' } }
                        @{ Name = 'edge-e9'; Address = '10.99.3.7' }
                    )
                }
                lab = @{
                    Exempt = @('no-v1')    # the lab keeps its v1 test devices
                    Targets = @(@{ Name = 'old-ups'; Address = '10.40.9.1'; Version = 'V1' })
                }
            }
        }
    }
    Watches = @{
        system = @{ Objects = @('sysName', 'sysUpTime') }
        'cisco-cpu' = @{    # in force where the policy appends it
            Objects = @('1.3.6.1.4.1.9.9.109.1.1.1.1.8')    # cpmCPUTotal5minRev, by OID: no Cisco MIB needed
        }
    }
}
```

---

- **Check it:** `fathom config show --target core-e1 --config samples/Configs/standards.yaml` shows `User monitor` with the origin `policy core-is-v3`. `edge-e9` is logged at the audit's level, and `old-ups` is polled, since the lab is exempt.
- **Know this:** a policy assigned nowhere is in force everywhere; assigned (`Policies: [name]` on a node), it is in force only beneath that node, and the nearest assignment speaks last.

## Alert on trouble

A warning for every port that is down and every server above 90% CPU, and a closer look while a port is down: that device
is polled every ten seconds until ten minutes after the port comes back.

# [fathom.yaml](#tab/yaml)

<!-- sample: alert-on-trouble.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Say when something is wrong, and look closer while it is: a warning for every port that is down and every server
# above 90% CPU, and a device with a port down polled every ten seconds until ten minutes after it comes back.
Fathom:
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }
            - { Name: srv-e1, Address: 10.10.5.1, Tags: { role: server } }
  Watches:
    ports:
      Interval: 1m
      Objects: [ ifOperStatus ]
      Rules:
        - When: Object.Name.StartsWith("ifOperStatus.") && Value.ToInt64() == 2
          Level: Warning
          Message: a port is down
    cpu:
      Where: Tag("role") == "server"
      Interval: 1m
      Objects: [ hrProcessorLoad ]
      Rules:
        - When: Object.Name.StartsWith("hrProcessorLoad.") && Value.ToInt64() > 90
          Level: Warning
          Message: a processor above 90%
  Policies:
    closer-while-down:
      Observed: Object.Name.StartsWith("ifOperStatus.") && Value.ToInt64() == 2
      Holds: 10m                      # in force until ten minutes after the last sample that matched
      Effect: Modify
      Set: { Interval: 10s }          # every watch at that device, every ten seconds
```

# [PowerShell](#tab/powershell)

<!-- sample: alert-on-trouble.psd1 -->
```powershell
# Say when something is wrong, and look closer while it is: a warning for every port that is down and every server
# above 90% CPU, and a device with a port down polled every ten seconds until ten minutes after it comes back.
#
# alert-on-trouble.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/alert-on-trouble.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/alert-on-trouble.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1' }
                        @{ Name = 'srv-e1'; Address = '10.10.5.1'; Tags = @{ role = 'server' } }
                    )
                }
            }
        }
    }
    Watches = @{
        ports = @{
            Interval = '1m'
            Objects = @('ifOperStatus')
            Rules = @(
                @{
                    When = 'Object.Name.StartsWith("ifOperStatus.") && Value.ToInt64() == 2'
                    Level = 'Warning'
                    Message = 'a port is down'
                }
            )
        }
        cpu = @{
            Where = 'Tag("role") == "server"'
            Interval = '1m'
            Objects = @('hrProcessorLoad')
            Rules = @(
                @{
                    When = 'Object.Name.StartsWith("hrProcessorLoad.") && Value.ToInt64() > 90'
                    Level = 'Warning'
                    Message = 'a processor above 90%'
                }
            )
        }
    }
    Policies = @{
        'closer-while-down' = @{
            Observed = 'Object.Name.StartsWith("ifOperStatus.") && Value.ToInt64() == 2'
            Holds = '10m'    # in force until ten minutes after the last sample that matched
            Effect = 'Modify'
            Set = @{ Interval = '10s' }    # every watch at that device, every ten seconds
        }
    }
}
```

---

- **Know this:** a sample's `Object.Name` carries its instance (`ifOperStatus.3`), so a rule for any port reads `Object.Name.StartsWith("ifOperStatus.")`; `== "ifOperStatus"` matches nothing. A rule speaks on every poll while it matches.
- **Where it goes:** a rule's message is a log entry under the category `Fathom.Rules`, on whatever providers the host logs to. `fathom export corp --format zabbix --config samples/Configs/alert-on-trouble.yaml` writes the same rules and the observed policy as Zabbix triggers.

## A maintenance window

Stop polling a site, or one device, for its window without taking it out of the file: assign a `Deny` policy for the window
and remove the line after. A running host follows the file, so the save is the switch.

# [fathom.yaml](#tab/yaml)

<!-- sample: maintenance-window.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Stop polling a site during its maintenance window without taking it out of the file. Assign the policy to the
# site for the window and remove the line after; a saved file reaches a running process without a restart.
Fathom:
  Policies:
    maintenance:
      Effect: Deny                    # no When: every device where it is assigned
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Policies: [ maintenance ]   # dc-east is in its window
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }
            - { Name: core-e2, Address: 10.10.0.2 }
        dc-west:
          Targets:
            - { Name: core-w1, Address: 10.20.0.1 }
            - { Name: core-w2, Address: 10.20.0.2, Policies: [ maintenance ] }   # one device alone
  Watches:
    system:
      Objects: [ sysName, sysUpTime ]
```

# [PowerShell](#tab/powershell)

<!-- sample: maintenance-window.psd1 -->
```powershell
# Stop polling a site during its maintenance window without taking it out of the file. Assign the policy to the
# site for the window and remove the line after; a saved file reaches a running process without a restart.
#
# maintenance-window.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/maintenance-window.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/maintenance-window.psd1; Set-FathomContext -Properties $config
@{
    Policies = @{
        maintenance = @{
            Effect = 'Deny'    # no When: every device where it is assigned
        }
    }
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{
                    Policies = @('maintenance')    # dc-east is in its window
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1' }
                        @{ Name = 'core-e2'; Address = '10.10.0.2' }
                    )
                }
                'dc-west' = @{
                    Targets = @(
                        @{ Name = 'core-w1'; Address = '10.20.0.1' }
                        @{ Name = 'core-w2'; Address = '10.20.0.2'; Policies = @('maintenance') }    # one device alone
                    )
                }
            }
        }
    }
    Watches = @{ system = @{ Objects = @('sysName', 'sysUpTime') } }
}
```

---

- **Know this:** a denied device stays in the tree and is never asked. A policy with no `When` selects every device where it is assigned, so this one is in force only on `dc-east` and on `core-w2`.

## Receive traps

The estate's traps and informs on port 162: a buffer for a storm that drops the oldest rather than blocking the socket,
and an engine identity kept across restarts, which a v3 inform is addressed to.

# [fathom.yaml](#tab/yaml)

<!-- sample: receive-traps.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Receive the estate's traps and informs on port 162: a buffer for a storm that drops the oldest rather than
# blocking, and an engine identity kept across restarts, which v3 informs are addressed to. The user is the one v3
# senders authenticate as.
Fathom:
  Security:
    Users:
      - { Name: trapper, Auth: SHA-256, Priv: AES }   # passphrases from the credentials directory, as snmpv3.yaml
  Receivers:
    estate:
      Bind: 0.0.0.0:162               # every IPv4 address of the host; below 1024 needs the privilege to bind it
      Buffer: 50000
      WhenFull: DropOldest            # every drop is counted and logged
      EngineIdFile: /var/lib/fathom/estate.engine
```

# [PowerShell](#tab/powershell)

<!-- sample: receive-traps.psd1 -->
```powershell
# Receive the estate's traps and informs on port 162: a buffer for a storm that drops the oldest rather than
# blocking, and an engine identity kept across restarts, which v3 informs are addressed to. The user is the one v3
# senders authenticate as.
#
# receive-traps.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/receive-traps.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/receive-traps.psd1; Set-FathomContext -Properties $config
@{
    Security = @{
        Users = @(
            @{ Name = 'trapper'; Auth = 'SHA-256'; Priv = 'AES' }    # passphrases added by the script, from a vault, as snmpv3.psd1
        )
    }
    Receivers = @{
        estate = @{
            Bind = '0.0.0.0:162'    # every IPv4 address of the host; below 1024 needs the privilege to bind it
            Buffer = 50000
            WhenFull = 'DropOldest'    # every drop is counted and logged
            EngineIdFile = '/var/lib/fathom/estate.engine'
        }
    }
}
```

---

- **Beyond the file:** the privilege to bind a port below 1024 (on Linux, `CAP_NET_BIND_SERVICE`), the folder `/var/lib/fathom` writable by the service, and the user's passphrases. v3 senders send as `trapper` with them.
- **Run it:** a host opens the receiver when it starts. In PowerShell, `Set-FathomContext -Path ./samples/Configs/receive-traps.yaml` and then `Receive-SnmpTrap`, which reads the one receiver the file declares. `fathom trap` and `Send-SnmpTrap` send a test notification to it.

## Keep history

Ninety days of interface history, and a log entry for anything unusual in it.

# [fathom.yaml](#tab/yaml)

<!-- sample: keep-history.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Keep ninety days of interface history and log anything unusual in it. The store and the spike detector are
# packages a host adds in code (AddFathomStore with its database, AddFathomAnalysis); this file says what they keep.
Fathom:
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }
            - { Name: core-e2, Address: 10.10.0.2 }
  Watches:
    interfaces:
      Interval: 1m
      Objects: [ ifHCInOctets, ifHCOutOctets, ifOperStatus ]
  Store:                              # read by AddFathomStore; checked by the host that adds it
    BatchSize: 500
    FlushInterval: 15s
    Retention: 90d                    # unset keeps everything
  Sinks:
    history:
      Kind: store                     # every sample the plane carries
    unusual:
      Kind: spikes
      Where: Object.Name.StartsWith("ifHC")
      Settings: { Confidence: 99, History: 60, Rates: true, Level: Warning }
```

# [PowerShell](#tab/powershell)

<!-- sample: keep-history.psd1 -->
```powershell
# Keep ninety days of interface history and log anything unusual in it. The store and the spike detector are
# packages a host adds in code (AddFathomStore with its database, AddFathomAnalysis); this file says what they keep.
#
# keep-history.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/keep-history.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/keep-history.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1' }
                        @{ Name = 'core-e2'; Address = '10.10.0.2' }
                    )
                }
            }
        }
    }
    Watches = @{ interfaces = @{ Interval = '1m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') } }
    Store = @{    # read by AddFathomStore; checked by the host that adds it
        BatchSize = 500
        FlushInterval = '15s'
        Retention = '90d'    # unset keeps everything
    }
    Sinks = @{
        history = @{
            Kind = 'store'    # every sample the plane carries
        }
        unusual = @{
            Kind = 'spikes'
            Where = 'Object.Name.StartsWith("ifHC")'
            Settings = @{ Confidence = 99; History = 60; Rates = $true; Level = 'Warning' }
        }
    }
}
```

---

- **Beyond the file:** the host adds the store with its database, `AddFathomStore(db => db.UseSqlite("Data Source=history.db"))`, and the spike detector with `AddFathomAnalysis()`. The store's table is described in [Files and formats](reference/file-formats.md#the-history-store).
- **Know this:** a `store` sink's own `Settings` override `BatchSize` and `FlushInterval` for that sink. `fathom config validate` and `Set-FathomContext` read the `Store` section without checking it, and say so; the host that adds the store checks it.

## Fragile devices

Small branches over thin links, and old agents wherever they are: each exchange waits longer but never too long, few
requests go at once, and a device that stops answering is left alone for two minutes instead of being asked every tick.

# [fathom.yaml](#tab/yaml)

<!-- sample: fragile-devices.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Be gentle with devices that cannot take much: small branches over thin links, and old agents wherever they are.
# Each exchange waits longer but never too long, few requests go at once, and a device that stops answering is
# left alone for two minutes instead of being asked every tick.
Fathom:
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        branches:
          Timeout: 4s                 # a long round trip: wait longer for each answer
          Retries: 1
          Deadline: 10s               # but no more than ten seconds for one exchange, retries included
          InFlight: 2                 # two requests at a time per device
          Rate: 5                     # five a second at most
          MaxRepetitions: 10          # smaller walk pages for agents with small buffers
          Breaker:
            FailureRatio: 0.5         # half of the exchanges failed ...
            MinimumThroughput: 6      # ... of at least six ...
            SamplingDuration: 10m     # ... in the last ten minutes (wide enough to hold six polls a minute apart) ...
            BreakDuration: 2m         # ... so leave the device alone for two minutes, then try one
          Targets:
            - { Name: br-york, Address: 10.61.0.1 }
            - { Name: br-hull, Address: 10.62.0.1, Tags: { agent: legacy } }
  Policies:
    old-agents:                       # by tag, wherever the device sits
      When: Tag("agent") == "legacy"
      Set: { MaxRepetitions: 5, InFlight: 1 }
  Watches:
    system:
      Objects: [ sysName, sysUpTime ]
```

# [PowerShell](#tab/powershell)

<!-- sample: fragile-devices.psd1 -->
```powershell
# Be gentle with devices that cannot take much: small branches over thin links, and old agents wherever they are.
# Each exchange waits longer but never too long, few requests go at once, and a device that stops answering is
# left alone for two minutes instead of being asked every tick.
#
# fragile-devices.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/fragile-devices.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/fragile-devices.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                branches = @{
                    Timeout = '4s'    # a long round trip: wait longer for each answer
                    Retries = 1
                    Deadline = '10s'    # but no more than ten seconds for one exchange, retries included
                    InFlight = 2    # two requests at a time per device
                    Rate = 5    # five a second at most
                    MaxRepetitions = 10    # smaller walk pages for agents with small buffers
                    Breaker = @{
                        FailureRatio = 0.5    # half of the exchanges failed ...
                        MinimumThroughput = 6    # ... of at least six ...
                        SamplingDuration = '10m'    # ... in the last ten minutes (wide enough to hold six polls a minute apart) ...
                        BreakDuration = '2m'    # ... so leave the device alone for two minutes, then try one
                    }
                    Targets = @(
                        @{ Name = 'br-york'; Address = '10.61.0.1' }
                        @{ Name = 'br-hull'; Address = '10.62.0.1'; Tags = @{ agent = 'legacy' } }
                    )
                }
            }
        }
    }
    Policies = @{
        'old-agents' = @{ When = 'Tag("agent") == "legacy"'; Set = @{ MaxRepetitions = 5; InFlight = 1 } }    # by tag, wherever the device sits
    }
    Watches = @{ system = @{ Objects = @('sysName', 'sysUpTime') } }
}
```

---

- **Check it:** `fathom config show --target br-hull --config samples/Configs/fragile-devices.yaml` shows `MaxRepetitions 5` from `policy old-agents` and `Timeout 4s` from the scope.
- **Know this:** a `Deadline` bounds the whole exchange, retries included, and may not be shorter than a `Timeout` said at the same level.

## A large estate

Thousands of devices from one process: a wider socket set, more exchanges in flight, each watch's first polls spread
across most of its interval, and a breaker so a dark device costs one timeout every half hour instead of one every poll.

# [fathom.yaml](#tab/yaml)

<!-- sample: large-estate.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Poll thousands of devices from one process: a wider socket set, more exchanges in flight, polls spread across
# most of each interval, and a breaker so dark devices cost nothing. Each region is a swept range here; the same
# words hold for ranges listed by a service or a directory.
Fathom:
  Exchange:
    Sockets: 8                        # receive loops; spreads a burst of replies across cores
    InFlight: 65536                   # exchanges outstanding at once, across the process
    Queue: 16384                      # how many may wait for a slot before one is refused
    ReceiveBuffer: 16777216           # bytes asked of the kernel per socket; it caps what it gives
  Environments:
    estate:
      Community: estate-ro
      Timeout: 3s
      Retries: 1
      Interval: 5m
      Stagger: 4m                     # spread each watch's first polls across four of its five minutes
      Breaker: { FailureRatio: 1, MinimumThroughput: 3, SamplingDuration: 30m, BreakDuration: 30m }   # three silent polls: rest half an hour
      Scopes:
        region-1: { Discover: { Service: 10.1.0.0/22, Tags: { region: "1" } } }
        region-2: { Discover: { Service: 10.2.0.0/22, Tags: { region: "2" } } }
        region-3: { Discover: { Service: 10.3.0.0/22, Tags: { region: "3" } } }
  Watches:
    health:
      Objects: [ sysUpTime ]
    interfaces:
      Interval: 15m
      Objects: [ ifHCInOctets, ifHCOutOctets, ifOperStatus ]
```

# [PowerShell](#tab/powershell)

<!-- sample: large-estate.psd1 -->
```powershell
# Poll thousands of devices from one process: a wider socket set, more exchanges in flight, polls spread across
# most of each interval, and a breaker so dark devices cost nothing. Each region is a swept range here; the same
# words hold for ranges listed by a service or a directory.
#
# large-estate.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/large-estate.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/large-estate.psd1; Set-FathomContext -Properties $config
@{
    Exchange = @{
        Sockets = 8    # receive loops; spreads a burst of replies across cores
        InFlight = 65536    # exchanges outstanding at once, across the process
        Queue = 16384    # how many may wait for a slot before one is refused
        ReceiveBuffer = 16777216    # bytes asked of the kernel per socket; it caps what it gives
    }
    Environments = @{
        estate = @{
            Community = 'estate-ro'
            Timeout = '3s'
            Retries = 1
            Interval = '5m'
            Stagger = '4m'    # spread each watch's first polls across four of its five minutes
            Breaker = @{ FailureRatio = 1; MinimumThroughput = 3; SamplingDuration = '30m'; BreakDuration = '30m' }    # three silent polls: rest half an hour
            Scopes = @{
                'region-1' = @{ Discover = @{ Service = '10.1.0.0/22'; Tags = @{ region = '1' } } }
                'region-2' = @{ Discover = @{ Service = '10.2.0.0/22'; Tags = @{ region = '2' } } }
                'region-3' = @{ Discover = @{ Service = '10.3.0.0/22'; Tags = @{ region = '3' } } }
            }
        }
    }
    Watches = @{
        health = @{ Objects = @('sysUpTime') }
        interfaces = @{ Interval = '15m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') }
    }
}
```

---

- **Beyond the file:** the kernel caps a socket's receive buffer (on Linux, `net.core.rmem_max`); raise it to match `ReceiveBuffer`. [Scale an environment](how-to/scale-an-environment.md) has the measurements.

## Vendor MIBs

The vendors' MIB files beside the built-in ones, compiled so their tables are types, and followed, so a file dropped in
later is read without a restart.

# [fathom.yaml](#tab/yaml)

<!-- sample: vendor-mibs.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Read vendor objects by name: the vendors' MIB files are loaded beside the built-in ones, compiled so their tables
# are types, and followed, so a file dropped in later is read without a restart.
Fathom:
  Mibs:
    Directories:
      - /opt/mibs/cisco                 # a vendor's download, unpacked
      - /opt/mibs/juniper/**/*.txt      # a glob: every .txt beneath
    NetSnmpDirectories: true            # net-snmp's own directories too, where snmpd's MIBs already are
    Settle: 5s                          # wait for a copy to finish before reading it
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1, Tags: { vendor: cisco } }
            - { Name: edge-e1, Address: 10.10.2.1, Tags: { vendor: juniper } }
  Watches:
    cisco-cpu:
      Where: Tag("vendor") == "cisco"
      Objects: [ cpmCPUTotal5minRev ]   # CISCO-PROCESS-MIB
    juniper-cpu:
      Where: Tag("vendor") == "juniper"
      Objects: [ jnxOperatingCPU ]      # JUNIPER-MIB
```

# [PowerShell](#tab/powershell)

<!-- sample: vendor-mibs.psd1 -->
```powershell
# Read vendor objects by name: the vendors' MIB files are loaded beside the built-in ones, compiled so their tables
# are types, and followed, so a file dropped in later is read without a restart.
#
# vendor-mibs.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/vendor-mibs.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/vendor-mibs.psd1; Set-FathomContext -Properties $config
@{
    Mibs = @{
        Directories = @(
            '/opt/mibs/cisco'    # a vendor's download, unpacked
            '/opt/mibs/juniper/**/*.txt'    # a glob: every .txt beneath
        )
        NetSnmpDirectories = $true    # net-snmp's own directories too, where snmpd's MIBs already are
        Settle = '5s'    # wait for a copy to finish before reading it
    }
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1'; Tags = @{ vendor = 'cisco' } }
                        @{ Name = 'edge-e1'; Address = '10.10.2.1'; Tags = @{ vendor = 'juniper' } }
                    )
                }
            }
        }
    }
    Watches = @{
        'cisco-cpu' = @{
            Where = 'Tag("vendor") == "cisco"'
            Objects = @('cpmCPUTotal5minRev')    # CISCO-PROCESS-MIB
        }
        'juniper-cpu' = @{
            Where = 'Tag("vendor") == "juniper"'
            Objects = @('jnxOperatingCPU')    # JUNIPER-MIB
        }
    }
}
```

---

- **Beyond the file:** the MIB files at those paths. A directory that is not there is refused at start, naming its key.
- **Check it:** `fathom describe cpmCPUTotal5minRev --config samples/Configs/vendor-mibs.yaml` says what the name is; `fathom mib list` shows each compiled module and whether it is current. The compiled cache is described in [Files and formats](reference/file-formats.md#compiled-mib-assemblies).

## Logging for a service

Warnings, and the watches' own rules, on every provider; everything else held and written only when a poll beneath fails;
and every datagram of one troubled site while it is investigated.

# [fathom.yaml](#tab/yaml)

<!-- sample: logging.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Run quietly and say a lot only when it helps: warnings and the watches' own rules on every provider, everything
# else held and written only when a poll fails, and every datagram of one site while it is investigated.
Fathom:
  Logging:
    Level: Warning                    # Fathom's own categories, on every provider
    Kinds: { Rules: Information }     # a watch's rules speak at their own level
    Buffer: Debug                     # held, and written when a poll beneath fails; the host needs AddGlobalBuffer
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }
        troubled:
          Logging:
            Kinds: { Wire: Debug }            # every datagram to and from this site
            Providers: { Console: Warning }   # but not on the console
          Targets:
            - { Name: br-leeds, Address: 10.60.0.1 }
  Watches:
    ports:
      Objects: [ ifOperStatus ]
      Rules:
        - When: Object.Name.StartsWith("ifOperStatus.") && Value.ToInt64() == 2
          Level: Information
          Message: a port is down
```

# [PowerShell](#tab/powershell)

<!-- sample: logging.psd1 -->
```powershell
# Run quietly and say a lot only when it helps: warnings and the watches' own rules on every provider, everything
# else held and written only when a poll fails, and every datagram of one site while it is investigated.
#
# logging.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/logging.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/logging.psd1; Set-FathomContext -Properties $config
@{
    Logging = @{
        Level = 'Warning'    # Fathom's own categories, on every provider
        Kinds = @{ Rules = 'Information' }    # a watch's rules speak at their own level
        Buffer = 'Debug'    # held, and written when a poll beneath fails; the host needs AddGlobalBuffer
    }
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{ Targets = @(@{ Name = 'core-e1'; Address = '10.10.0.1' }) }
                troubled = @{
                    Logging = @{
                        Kinds = @{ Wire = 'Debug' }    # every datagram to and from this site
                        Providers = @{ Console = 'Warning' }    # but not on the console
                    }
                    Targets = @(@{ Name = 'br-leeds'; Address = '10.60.0.1' })
                }
            }
        }
    }
    Watches = @{
        ports = @{
            Objects = @('ifOperStatus')
            Rules = @(
                @{
                    When = 'Object.Name.StartsWith("ifOperStatus.") && Value.ToInt64() == 2'
                    Level = 'Information'
                    Message = 'a port is down'
                }
            )
        }
    }
}
```

---

- **Beyond the file:** `Buffer` needs the host's `AddGlobalBuffer`, as the service sample's host has.
- **Know this:** a category is `Fathom.{Kind}.{environment}.{scope}.{target}`, and the longest prefix wins, so a scope's `Logging` speaks for everything beneath it. A rule at `Information` is filtered by a root `Level: Warning` unless `Kinds` lets `Rules` through, as here.

## Serve a stand-in

What a device answered, recorded once, answered again from this host to whatever still polls it; who reads and who
writes is decided by the network a request comes from.

# [fathom.yaml](#tab/yaml)

<!-- sample: serve-a-stand-in.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Serve a stand-in for a device being replaced: what it answered, recorded once, answered again from this host to
# whatever still polls it. Who reads and who writes is decided by the network a request comes from.
Fathom:
  Agents:
    stand-in:
      Bind: 0.0.0.0:16100               # a port of its own; 161 needs the privilege to bind below 1024
      Serves: captures/core-e1.snmprec  # what fathom snapshot recorded; relative to the working directory
      Community: lab-ro                 # anyone not listed below reads with this
      Communities: { 10.0.0.0/8: ops-ro }
      WriteCommunities: { 10.10.0.0/16: ops-rw }   # only this network writes, and only with this
      Concurrency: 32
```

# [PowerShell](#tab/powershell)

<!-- sample: serve-a-stand-in.psd1 -->
```powershell
# Serve a stand-in for a device being replaced: what it answered, recorded once, answered again from this host to
# whatever still polls it. Who reads and who writes is decided by the network a request comes from.
#
# serve-a-stand-in.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/serve-a-stand-in.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/serve-a-stand-in.psd1; Set-FathomContext -Properties $config
@{
    Agents = @{
        'stand-in' = @{
            Bind = '0.0.0.0:16100'    # a port of its own; 161 needs the privilege to bind below 1024
            Serves = 'captures/core-e1.snmprec'    # what fathom snapshot recorded; relative to the working directory
            Community = 'lab-ro'    # anyone not listed below reads with this
            Communities = @{ '10.0.0.0/8' = 'ops-ro' }
            WriteCommunities = @{ '10.10.0.0/16' = 'ops-rw' }    # only this network writes, and only with this
            Concurrency = 32
        }
    }
}
```

---

- **Beyond the file:** the recording: `fathom snapshot 10.10.0.1 --community corp-ro --out captures/core-e1.snmprec`, or `Export-SnmpSnapshot`, while the device is still there ([Recordings](reference/file-formats.md#recordings)). A variable set saved as JSON serves the same way. Without a host, `fathom serve captures/core-e1.snmprec --listen 0.0.0.0:16100 --community lab-ro` answers from the same file, with no configuration.

## AgentX

This process as the AgentX master snmpd's subagents register with, and a UPS served into another host's snmpd as a
subagent. The subagents' notifications go on to the network management station.

# [fathom.yaml](#tab/yaml)

<!-- sample: agentx.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Make this process the AgentX master snmpd's subagents register with, and serve a UPS into another host's snmpd
# as a subagent. The subagents' notifications go on to the network management station.
Fathom:
  Agents:
    main:
      Bind: 0.0.0.0:161
      Serves: captures/main.snmprec      # a recording; a saved variable set (.json) serves the same way
      Community: public
  Channels:
    nms: { Address: 10.0.0.50:162, Community: traps }   # where notifications go on to
  AgentX:                               # read by AddSnmpAgentX; checked by the host that adds it
    Master:
      Agent: main
      Listen: [ unix:/var/agentx/master, tcp:127.0.0.1:705 ]
      Timeout: 5s
      NotificationTargets: [ nms ]
    Subagents:
      ups:
        Master: tcp:snmpd.example.net:705
        Serves: captures/ups.json
        Subtrees: [ upsMIB ]
        Description: the UPS, served into the building's snmpd
```

# [PowerShell](#tab/powershell)

<!-- sample: agentx.psd1 -->
```powershell
# Make this process the AgentX master snmpd's subagents register with, and serve a UPS into another host's snmpd
# as a subagent. The subagents' notifications go on to the network management station.
#
# agentx.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/agentx.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/agentx.psd1; Set-FathomContext -Properties $config
@{
    Agents = @{
        main = @{
            Bind = '0.0.0.0:161'
            Serves = 'captures/main.snmprec'    # a recording; a saved variable set (.json) serves the same way
            Community = 'public'
        }
    }
    Channels = @{
        nms = @{ Address = '10.0.0.50:162'; Community = 'traps' }    # where notifications go on to
    }
    AgentX = @{    # read by AddSnmpAgentX; checked by the host that adds it
        Master = @{
            Agent = 'main'
            Listen = @('unix:/var/agentx/master', 'tcp:127.0.0.1:705')
            Timeout = '5s'
            NotificationTargets = @('nms')
        }
        Subagents = @{
            ups = @{
                Master = 'tcp:snmpd.example.net:705'
                Serves = 'captures/ups.json'
                Subtrees = @('upsMIB')
                Description = 'the UPS, served into the building''s snmpd'
            }
        }
    }
}
```

---

- **Beyond the file:** the host adds `AddSnmpAgentX()`. The other host's snmpd listens for subagents (`master agentx` and `agentXSocket tcp:0.0.0.0:705` in its `snmpd.conf`). [AgentX](how-to/agentx.md) walks through both sides.

## Dashboards over HTTP

The tree, reads through it, and the data plane as server-sent events, for a dashboard or a script.

# [fathom.yaml](#tab/yaml)

<!-- sample: http.yaml -->
```yaml
# yaml-language-server: $schema=../../docs/fathom.schema.json
#
# Give dashboards the estate over HTTP: the tree, reads through it, and the data plane as server-sent events. Every
# route that sends SNMP needs the host's authorization policy, defined in code.
Fathom:
  Environments:
    corp:
      Community: corp-ro
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }
  Watches:
    interfaces:
      Interval: 1m
      Objects: [ ifHCInOctets, ifHCOutOctets, ifOperStatus ]
  Api:
    Path: /snmp                         # where the routes are
    Plane: true                         # GET /snmp/plane streams every sample
    Writable: false                     # PUT /snmp/configuration/{key} is refused
    AuthorizationPolicy: snmp-readers
```

# [PowerShell](#tab/powershell)

<!-- sample: http.psd1 -->
```powershell
# Give dashboards the estate over HTTP: the tree, reads through it, and the data plane as server-sent events. Every
# route that sends SNMP needs the host's authorization policy, defined in code.
#
# http.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/http.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/http.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{ 'dc-east' = @{ Targets = @(@{ Name = 'core-e1'; Address = '10.10.0.1' }) } }
        }
    }
    Watches = @{ interfaces = @{ Interval = '1m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') } }
    Api = @{
        Path = '/snmp'    # where the routes are
        Plane = $true    # GET /snmp/plane streams every sample
        Writable = $false    # PUT /snmp/configuration/{key} is refused
        AuthorizationPolicy = 'snmp-readers'
    }
}
```

---

- **Beyond the file:** an ASP.NET Core host that calls `app.MapFathom()` and registers authorization with a policy named `snmp-readers`; a host without authorization cannot mount the routes that send SNMP. [Serve the context over HTTP](how-to/serve-over-http.md) has the routes; their payloads are in [Files and formats](reference/file-formats.md#the-http-api).

## One file per stage

One file every stage runs, and beside it a file for one stage's differences, laid over it key by key. This recipe is
about files, so it has no hashtable: a script that builds its hashtable sets the stage's differences on it before it
hands it over. The overlay is
named for the stage, and read where `DOTNET_ENVIRONMENT` (or `ASPNETCORE_ENVIRONMENT`) names it: `Production` when nothing
does.

<!-- sample: overlay/fathom.yaml -->
```yaml
# yaml-language-server: $schema=../../../docs/fathom.schema.json
#
# One file for every stage, and a second beside it for one stage's differences. This is the file production runs;
# fathom.Staging.yaml is read over it where DOTNET_ENVIRONMENT is Staging.
Fathom:
  Logging:
    Level: Warning
  Environments:
    corp:
      Community: corp-ro
      Interval: 1m
      Scopes:
        dc-east:
          Targets:
            - { Name: core-e1, Address: 10.10.0.1 }
            - { Name: core-e2, Address: 10.10.0.2 }
  Watches:
    system:
      Objects: [ sysName, sysUpTime ]
```

<!-- sample: overlay/fathom.Staging.yaml -->
```yaml
# yaml-language-server: $schema=../../../docs/fathom.schema.json
#
# Staging's differences from fathom.yaml, laid over it key by key: what this says wins, and what it does not say
# stays as fathom.yaml says it. A map entry (an environment, a scope) is added by name; a list item is replaced by
# its position, so a second scope is clearer than editing the first scope's targets.
Fathom:
  Logging:
    Level: Debug
  Environments:
    corp:
      Community: staging-ro
      Interval: 5m
      Scopes:
        staging-lab:
          Targets:
            - { Name: lab-sw1, Address: 10.250.0.1 }
```

- **Check it:** `DOTNET_ENVIRONMENT=Staging fathom config show --config samples/Configs/overlay/fathom.yaml` shows `Community` from the staging file and the targets of both scopes.
- **Know this:** a map entry (an environment, a scope, a watch) is added or changed by name; a list item is replaced by its position, so the overlay adds a scope rather than editing the first scope's targets.

## Next steps

- [The configuration file](reference/config-file.md): every key, its default, and what it refuses.
- [Expressions](reference/expressions.md): what `When`, `Where` and `Observed` can say.
- [Files and formats](reference/file-formats.md): recordings, captures, MIBs, outputs.
- [Run as a service](how-to/run-as-a-service.md): the host these files run in.
