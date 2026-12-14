// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;

namespace Snippets.HowTo;

// docfx/articles/how-to/scale-an-environment.md: an environment named as a service, and the substrate sized for it.
internal static class ScaleAnEnvironment
{
    [ConfigurationExample("scale-an-environment-discovered")]
    public static FathomConfiguration Discovered()
    {
        #region scale-an-environment-discovered
        FathomConfiguration configuration = new FathomConfiguration()
            .Watch("counters", counters => counters.WithObjects("sysUpTime", "ifHCInOctets"))
            .Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromMinutes(1))
                .WithStagger(TimeSpan.FromSeconds(30))              // spread the first ticks across half the interval
                .WithTimeout(TimeSpan.FromSeconds(2))
                .WithRetries(1)
                .WithInFlight(2)                                    // per target: an agent is asked two things at once, never twenty
                .Scope("switches", switches => switches
                    .Discover("snmp://switches", service => service.WithCommunity("public")))   // Services:switches:snmp: [...] in configuration
                .Scope("campus", campus => campus
                    .Discover("10.20.0.0/16", sweep => sweep.WithCommunity("public"))));        // a sweep: a target per host address
        #endregion
        return configuration;
    }

    [ConfigurationExample("scale-an-environment-exchange")]
    public static FathomConfiguration Exchange()
    {
        #region scale-an-environment-exchange
        FathomConfiguration configuration = new FathomConfiguration()
            .WithExchange(exchange =>
            {
                exchange.Sockets = 4;                       // receive loops; more spread a burst of replies across cores
                exchange.ReceiveBuffer = 8 * 1024 * 1024;   // bytes per socket; the kernel caps it at its maximum (rmem_max on Linux)
                exchange.InFlight = 16_384;                 // exchanges outstanding across the whole process; a memory ceiling
            });
        #endregion
        return configuration;
    }
}
