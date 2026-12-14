# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
