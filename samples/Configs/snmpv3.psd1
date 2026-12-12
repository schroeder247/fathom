# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Move a data centre to SNMPv3, with the passphrases outside the file. The user is declared here without them; the
# script that reads this file adds them from a vault before it hands the hashtable over, so they are never text in a
# file or in the shell's history. A SecureString (Get-Secret, Read-Host -AsSecureString) is read as the text it holds:
#
#   $config = Import-PowerShellDataFile ./samples/Configs/snmpv3.psd1
#   $config.Security.Users[0].AuthPassword = Get-Secret -Name monitor-auth
#   $config.Security.Users[0].PrivPassword = Get-Secret -Name monitor-priv
#   Set-FathomContext -Properties $config
#
# Set-FathomContext -Path ./samples/Configs/snmpv3.psd1 reads it as a file, with a credentials directory over it as the
# YAML has. A site that still speaks v2c keeps its community.
#
@{
    Security = @{
        Users = @(
            @{
                Name = 'monitor'
                Auth = 'SHA-256'    # net-snmp's names, or HmacSha256; at least 8 characters each passphrase
                Priv = 'AES-256'
            }
        )
    }
    Environments = @{
        corp = @{
            Scopes = @{
                'dc-east' = @{
                    User = 'monitor'    # every device here is spoken to as monitor, which means v3
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1' }
                        @{ Name = 'core-e2'; Address = '10.10.0.2' }
                    )
                }
                plant = @{
                    Community = 'plant-ro'    # still v2c: a scope's own words win over the environment's
                    Targets = @(@{ Name = 'ups-1'; Address = '10.30.9.20' })
                }
            }
        }
    }
    Watches = @{ system = @{ Objects = @('sysName', 'sysUpTime') } }
}
