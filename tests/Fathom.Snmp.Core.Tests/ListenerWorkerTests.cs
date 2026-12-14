// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A listener's workers all read one queue.</b> The socket set fills it and as many workers as the
/// listener was sized for take from it at once, so one slow request never stops the port being read. A
/// channel's <c>SingleReader</c> option is its readers' promise that only one of them ever reads at a time;
/// this queue cannot make it.
/// </summary>
public sealed class ListenerWorkerTests
{
    /// <summary>An agent that keeps every request until as many are inside it at once as it was told to wait for.</summary>
    private sealed class Holding(int until) : ISnmpAgent
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _inside;

        public Task AllInside => _all.Task;

        public async ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _inside) == until) _all.TrySetResult();
            await _all.Task.WaitAsync(cancellationToken);
            return null;
        }
    }

    /// <summary>
    /// Four workers, four requests, and an agent that lets none of them go until all four are inside it: every
    /// worker took a request from the one queue while the others were still waiting on it.
    /// </summary>
    [Fact]
    public async Task Every_worker_of_a_listener_takes_requests_from_the_one_queue()
    {
        const int Workers = 4;
        var agent = new Holding(Workers);
        await using var listener = new UdpSnmpListener(agent, new IPEndPoint(IPAddress.Loopback, 0), options: new SnmpListenerOptions { Concurrency = Workers });
        var request = new System.Buffers.ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)] },
            },
            request);

        using var manager = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        for (int i = 0; i < Workers; i++) await manager.SendToAsync(request.WrittenMemory, SocketFlags.None, listener.EndPoint);

        await agent.AllInside.WaitAsync(Eventually.Patience);
    }

    /// <summary>
    /// So the queue is created without the promise. .NET's bounded channel does not act on
    /// <c>SingleReader</c> today; its unbounded single-consumer channel does, by cancelling the reader already
    /// waiting when a second one arrives — which, for this queue, would leave a listener one worker however
    /// many it started. What several workers read says nothing it would have to take back.
    /// </summary>
    [Fact]
    public void The_queue_the_workers_share_does_not_promise_a_single_reader()
    {
        string source = File.ReadAllText(Path.Combine(Repository.Root, "src", "Fathom.Snmp.Core", "SnmpSocketSet.cs"));

        Assert.DoesNotContain("SingleReader = true", source, StringComparison.Ordinal);
    }
}
