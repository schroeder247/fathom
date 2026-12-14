# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
# Make this process the AgentX master snmpd's subagents register with, and serve a UPS into another host's snmpd
# as a subagent. The subagents' notifications go on to the network management station.
#
# agentx.yaml, as a hashtable. Set-FathomContext reads it as it reads the YAML, or a script reads it, changes it, and
# hands it over:
#
#   Set-FathomContext -Path ./samples/Configs/agentx.psd1
#   $config = Import-PowerShellDataFile ./samples/Configs/agentx.psd1; Set-FathomContext -Properties $config
@{
    Agents = @{
        main = @{
            Bind = '0.0.0.0:161'
            Serves = 'captures/main.snmprec'    # a recording; a saved variable set (.json) serves the same way
            Community = 'public'
        }
    }
    Channels = @{
        nms = @{ Address = '10.0.0.50:162'; Community = 'traps' }    # where notifications go on to
    }
    AgentX = @{    # read by AddSnmpAgentX; checked by the host that adds it
        Master = @{
            Agent = 'main'
            Listen = @('unix:/var/agentx/master', 'tcp:127.0.0.1:705')
            Timeout = '5s'
            NotificationTargets = @('nms')
        }
        Subagents = @{
            ups = @{
                Master = 'tcp:snmpd.example.net:705'
                Serves = 'captures/ups.json'
                Subtrees = @('upsMIB')
                Description = 'the UPS, served into the building''s snmpd'
            }
        }
    }
}
