# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Monitor several customers whose networks overlap. Each customer is an environment: its own address space, reached
# from its own interface, with its own credentials. acme's 10.0.0.1 and globex's 10.0.0.1 are two devices.
#
# customers.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/customers.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/customers.psd1; Set-FathomContext -Properties $config
@{
    Security = @{
        Users = @(
            @{ Name = 'globex-mon'; Auth = 'SHA'; Priv = 'AES' }    # passphrases added by the script, from a vault, as snmpv3.psd1
        )
    }
    Environments = @{
        acme = @{
            Exchange = @{ Bind = '192.0.2.10' }    # acme's management network is reached from this interface
            Community = 'acme-ro'
            Watches = @('sla')    # acme's contract: the interfaces every minute
            Scopes = @{
                hq = @{
                    Targets = @(
                        @{ Name = 'core-1'; Address = '10.0.0.1' }
                        @{ Name = 'core-2'; Address = '10.0.0.2' }
                    )
                }
            }
        }
        globex = @{
            Exchange = @{ Bind = '198.51.100.10' }
            User = 'globex-mon'
            Scopes = @{
                dc = @{
                    Targets = @(
                        @{ Name = 'core-1'; Address = '10.0.0.1' }    # the same address as acme's core-1: another device
                    )
                }
            }
        }
    }
    Watches = @{
        system = @{ Objects = @('sysName', 'sysUpTime') }    # every device of every customer
        sla = @{ Interval = '1m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') }    # only where assigned
    }
}
