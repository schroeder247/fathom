# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Receive the estate's traps and informs on port 162: a buffer for a storm that drops the oldest rather than
# blocking, and an engine identity kept across restarts, which v3 informs are addressed to. The user is the one v3
# senders authenticate as.
#
# receive-traps.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/receive-traps.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/receive-traps.psd1; Set-FathomContext -Properties $config
@{
    Security = @{
        Users = @(
            @{ Name = 'trapper'; Auth = 'SHA-256'; Priv = 'AES' }    # passphrases added by the script, from a vault, as snmpv3.psd1
        )
    }
    Receivers = @{
        estate = @{
            Bind = '0.0.0.0:162'    # every IPv4 address of the host; below 1024 needs the privilege to bind it
            Buffer = 50000
            WhenFull = 'DropOldest'    # every drop is counted and logged
            EngineIdFile = '/var/lib/fathom/estate.engine'
        }
    }
}
