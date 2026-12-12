# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
