# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
