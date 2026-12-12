# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Keep ninety days of interface history and log anything unusual in it. The store and the spike detector are
# packages a host adds in code (AddFathomStore with its database, AddFathomAnalysis); this file says what they keep.
#
# keep-history.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/keep-history.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/keep-history.psd1; Set-FathomContext -Properties $config
@{
    Environments = @{
        corp = @{
            Community = 'corp-ro'
            Scopes = @{
                'dc-east' = @{
                    Targets = @(
                        @{ Name = 'core-e1'; Address = '10.10.0.1' }
                        @{ Name = 'core-e2'; Address = '10.10.0.2' }
                    )
                }
            }
        }
    }
    Watches = @{ interfaces = @{ Interval = '1m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') } }
    Store = @{    # read by AddFathomStore; checked by the host that adds it
        BatchSize = 500
        FlushInterval = '15s'
        Retention = '90d'    # unset keeps everything
    }
    Sinks = @{
        history = @{
            Kind = 'store'    # every sample the plane carries
        }
        unusual = @{
            Kind = 'spikes'
            Where = 'Object.Name.StartsWith("ifHC")'
            Settings = @{ Confidence = 99; History = 60; Rates = $true; Level = 'Warning' }
        }
    }
}
