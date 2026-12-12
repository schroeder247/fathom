# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
