// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A policy that says it is lossless must be lossless.</b> <c>FathomStreamPolicy</c> offers four shapes and
/// distinguishes them with a property: <c>IsLossy</c> is <see langword="true"/> only for the explicit drop
/// modes, and <c>Wait</c> is documented as "bound the buffer and slow the producer when it is full
/// (backpressure) — lossless".
/// <para>
/// The receiver writes with <c>TryWrite</c> unconditionally. On a bounded channel in <c>Wait</c> mode
/// <c>TryWrite</c> does not wait — it returns <see langword="false"/> the moment the buffer is full, and the
/// notification is discarded. So the one policy whose entire purpose is not to lose anything is the one that
/// loses quietly, and <c>DroppedCount</c> rises on a policy that reports <c>IsLossy == false</c>.
/// </para>
/// <para>
/// The class's own remarks say a silently lossy trap stream is exactly what must not happen. Defect id A16 (September 2026 review).
/// </para>
/// </summary>
public sealed class StreamPolicyTests
{

    /// <summary>One encoded v2c trap, distinguishable by the integer it carries.</summary>
    private static byte[] Trap(int n)
    {
        var buffer = new ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(
            SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3"))
                .WithUptime(TimeSpan.FromSeconds(n))
                .Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(n))
                .Build()
                .ToMessage(SnmpVersion.V2c, "public", requestId: n),
            buffer);
        return buffer.WrittenMemory.ToArray();
    }

    /// <summary>
    /// <b>A16.</b> Four traps into a two-deep lossless buffer, with nothing reading yet. Backpressure has
    /// nowhere to push — the sender is a UDP socket that cannot be slowed — so the honest options are to
    /// hold them or to count them as dropped. Discarding them while reporting <c>IsLossy == false</c> is
    /// neither.
    /// </summary>
    [Fact]
    public async Task A_policy_that_reports_itself_lossless_does_not_drop()
    {
        FathomStreamPolicy lossless = FathomStreamPolicy.Wait(2);
        Assert.False(lossless.IsLossy);     // the contract this test holds the receiver to

        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), policy: lossless);
        using var sender = new UdpClient(AddressFamily.InterNetwork);

        for (int n = 1; n <= 4; n++) await sender.SendAsync(Trap(n), receiver.EndPoint);

        // Give the receive loop time to take all four off the socket and try to buffer them.
        using var settle = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var seen = new List<long>();
        try
        {
            await foreach (SnmpNotification trap in receiver.WithCancellation(settle.Token))
            {
                seen.Add(trap.Uptime.Ticks);
                if (seen.Count == 4) break;
            }
        }
        catch (OperationCanceledException)
        {
            // fall through to the assertions, which say what was lost
        }

        Assert.Equal(0, receiver.DroppedCount);
        Assert.Equal(4, seen.Count);
    }

    /// <summary>
    /// <b>A16, the control.</b> A policy that <i>does</i> report itself lossy may drop, and must say so. This
    /// is what keeps the fix from being "never drop anything", which would reintroduce C3's unbounded growth.
    /// </summary>
    [Fact]
    public void The_drop_modes_are_the_only_ones_that_report_themselves_lossy()
    {
        Assert.True(FathomStreamPolicy.DropOldest(2).IsLossy);
        Assert.True(FathomStreamPolicy.DropNewest(2).IsLossy);
        Assert.False(FathomStreamPolicy.Wait(2).IsLossy);
        Assert.False(FathomStreamPolicy.Unbounded.IsLossy);
    }
}
