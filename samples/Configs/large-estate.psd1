# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Poll thousands of devices from one process: a wider socket set, more exchanges in flight, polls spread across
# most of each interval, and a breaker so dark devices cost nothing. Each region is a swept range here; the same
# words hold for ranges listed by a service or a directory.
#
# large-estate.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/large-estate.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/large-estate.psd1; Set-FathomContext -Properties $config
@{
    Exchange = @{
        Sockets = 8    # receive loops; spreads a burst of replies across cores
        InFlight = 65536    # exchanges outstanding at once, across the process
        Queue = 16384    # how many may wait for a slot before one is refused
        ReceiveBuffer = 16777216    # bytes asked of the kernel per socket; it caps what it gives
    }
    Environments = @{
        estate = @{
            Community = 'estate-ro'
            Timeout = '3s'
            Retries = 1
            Interval = '5m'
            Stagger = '4m'    # spread each watch's first polls across four of its five minutes
            Breaker = @{ FailureRatio = 1; MinimumThroughput = 3; SamplingDuration = '30m'; BreakDuration = '30m' }    # three silent polls: rest half an hour
            Scopes = @{
                'region-1' = @{ Discover = @{ Service = '10.1.0.0/22'; Tags = @{ region = '1' } } }
                'region-2' = @{ Discover = @{ Service = '10.2.0.0/22'; Tags = @{ region = '2' } } }
                'region-3' = @{ Discover = @{ Service = '10.3.0.0/22'; Tags = @{ region = '3' } } }
            }
        }
    }
    Watches = @{
        health = @{ Objects = @('sysUpTime') }
        interfaces = @{ Interval = '15m'; Objects = @('ifHCInOctets', 'ifHCOutOctets', 'ifOperStatus') }
    }
}
