# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Serve a stand-in for a device being replaced: what it answered, recorded once, answered again from this host to
# whatever still polls it. Who reads and who writes is decided by the network a request comes from.
#
# serve-a-stand-in.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/serve-a-stand-in.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/serve-a-stand-in.psd1; Set-FathomContext -Properties $config
@{
    Agents = @{
        'stand-in' = @{
            Bind = '0.0.0.0:16100'    # a port of its own; 161 needs the privilege to bind below 1024
            Serves = 'captures/core-e1.snmprec'    # what fathom snapshot recorded; relative to the working directory
            Community = 'lab-ro'    # anyone not listed below reads with this
            Communities = @{ '10.0.0.0/8' = 'ops-ro' }
            WriteCommunities = @{ '10.10.0.0/16' = 'ops-rw' }    # only this network writes, and only with this
            Concurrency = 32
        }
    }
}
