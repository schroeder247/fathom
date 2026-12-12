# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
