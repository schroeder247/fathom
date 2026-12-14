// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/scale-and-buffering.md: every stream's buffer, declared once, from the socket up.
internal static class ScaleAndBuffering
{
    public static async Task StreamPolicyAsync()
    {
        #region scale-and-buffering-stream-policy
        await using var receiver = new UdpSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Any, 162),
            policy: FathomStreamPolicy.DropOldest(10_000));
        #endregion
    }

    public static void CountTheLoss(UdpSnmpNotificationReceiver receiver)
    {
        #region scale-and-buffering-count-the-loss
        Console.WriteLine($"{receiver.DroppedCount} dropped");
        #endregion
    }

    [ConfigurationExample("scale-and-buffering-bound-the-wire")]
    public static FathomConfiguration BoundTheWire()
    {
        #region scale-and-buffering-bound-the-wire
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .WithInFlight(2)
                .WithRate(20)
                .WithDeadline(TimeSpan.FromSeconds(10)));
        #endregion
        return configuration;
    }
}
