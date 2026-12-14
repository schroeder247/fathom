# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
