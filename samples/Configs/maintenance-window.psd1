# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
