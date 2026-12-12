# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
