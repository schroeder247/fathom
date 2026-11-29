// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;

namespace Fathom.Samples.Snippets.HowTo;

// docfx/articles/how-to/scale-and-buffering.md: every stream's buffer, declared once, from the socket up.
internal static class ScaleAndBuffering
{
    public static async Task StreamPolicyAsync()
    {
        #region scale-and-buffering-stream-policy
        await using var receiver = new UdpSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Any, 162),
            policy: SnmpStreamPolicy.DropOldest(10_000));
        #endregion
    }

    public static void CountTheLoss(UdpSnmpNotificationReceiver receiver)
    {
        #region scale-and-buffering-count-the-loss
        Console.WriteLine($"{receiver.DroppedCount} dropped");
        #endregion
    }
}
