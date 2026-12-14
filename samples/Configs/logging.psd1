# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
