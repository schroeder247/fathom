# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Give dashboards the estate over HTTP: the tree, reads through it, and the data plane as server-sent events. Every
# route that sends SNMP needs the host's authorization policy, defined in code.
#
# http.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/http.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/http.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{ 'dc-east' = @{ Targets = @(@{ Name = 'core-e1'; Address = '10.10.0.1' }) } }
        }
    }
    Watches = @{ interfaces = @{ Interval = '1m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') } }
    Api = @{
        Path = '/snmp'    # where the routes are
        Plane = $true    # GET /snmp/plane streams every sample
        Writable = $false    # PUT /snmp/configuration/{key} is refused
        AuthorizationPolicy = 'snmp-readers'
    }
}
