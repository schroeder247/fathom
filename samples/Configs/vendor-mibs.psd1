# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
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
