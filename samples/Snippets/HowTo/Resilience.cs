// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/resilience.md: the five words a target carries, cascading, applied at the exchange.
internal static class Resilience
{
    public static async Task WordsOnOneTargetAsync(ISnmpChannelFactory factory)
    {
        #region resilience-words-on-one-target
        var target = new SnmpTarget
        {
            Name = "core-1",
            EndPoint = IPEndPoint.Parse("10.0.0.1:161"),
            Timeout = TimeSpan.FromSeconds(2),                  // one attempt
            Retries = 1,                                        // RFC 3413 §3: the same bytes, the same request id, again
            Breaker = new FathomBreaker(FailureRatio: 0.5, MinimumThroughput: 10, SamplingDuration: TimeSpan.FromSeconds(30), BreakDuration: TimeSpan.FromSeconds(30)),
            Deadline = TimeSpan.FromSeconds(5),                 // the whole exchange, retransmits included
            InFlight = 2,                                       // outstanding exchanges to this device at once
            Rate = 20,                                          // exchanges a second; the rest wait their turn
        };

        await using ISnmpChannel channel = factory.Create(target);
        #endregion
    }

    [ConfigurationExample("resilience-cascade")]
    public static FathomConfiguration Cascade()
    {
        #region resilience-cascade
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1).WithDeadline(TimeSpan.FromSeconds(6))
            .WithBreaker(breaker => { breaker.FailureRatio = 0.5; breaker.BreakDuration = TimeSpan.FromSeconds(30); })
            .WithInFlight(2)
            .Scope("dc-a", scope => scope.WithRetries(2)
                .Target("core-1", "10.0.0.1")
                .Target("core-2", "10.0.0.2", target => target.WithChannel(channel => channel.WithRetries(0)))));
        #endregion
        return configuration;
    }

    public static async Task CatchAnOpenCircuitAsync(ISnmpChannel channel)
    {
        #region resilience-catch-an-open-circuit
        try
        {
            await channel.ReadAsync(["sysName"]);
        }
        catch (SnmpUnreachableException silent)
        {
            Console.WriteLine(silent.Message);
        }

        if (channel is IFathomCircuit wire) Console.WriteLine(wire.Circuit);   // Closed, Open, HalfOpen, Isolated, or None
        #endregion
    }
}
