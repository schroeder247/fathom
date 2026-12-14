// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Which door a datagram comes in by.</b> A listener sorts every datagram by the version it declares:
/// version 3 is the USM engine's to open, everything else the community codec's. The version is a field the
/// sender wrote and nothing authenticated, so what it selects must never be more than the sender already had.
/// </summary>
/// <remarks>
/// Driven over a real loopback socket, with bytes a manager would never send: the agent's own door
/// (<see cref="ISnmpAgent.HandleAsync"/>) is handed a context the listener built, so only the socket can say
/// what the listener builds from a datagram that lies about itself.
/// </remarks>
public sealed class UdpSnmpListenerTests
{
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");

    private static SnmpVariableSet Served()
        => SnmpVariableSet.From([new Varbind(SysName, SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default);

    /// <summary>A community message as the community codec writes it at v2c.</summary>
    private static byte[] Community(string community, PduType type, int requestId, Varbind varbind)
    {
        var buffer = new ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(
            new SnmpMessage { Version = SnmpVersion.V2c, Community = community, Pdu = new Pdu { Type = type, RequestId = requestId, Varbinds = [varbind] } },
            buffer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The same bytes with the version INTEGER rewritten to 3: <c>30 len 02 01 03 04 community A0 …</c>.</summary>
    private static byte[] LabelledVersion3(byte[] datagram)
    {
        Assert.Equal([0x02, 0x01, 0x01], datagram[2..5]);       // a short-form SEQUENCE header, then the version INTEGER
        byte[] relabelled = [.. datagram];
        relabelled[4] = 3;
        return relabelled;
    }

    /// <summary>
    /// A listener names the target a manager reaches it by: its endpoint with a target's defaults, the community said
    /// with <c>with</c> rather than a target rebuilt from the endpoint. The listener here is the concrete one, which
    /// says it in its own right, not only through the interface's default.
    /// </summary>
    [Fact]
    public async Task A_listener_is_reached_through_its_own_target()
    {
        await using var listener = new UdpSnmpListener(new SnmpAgent(Served(), "the-real-community"), new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();

        Assert.Equal(listener.EndPoint, listener.Target.EndPoint);
        await using var channel = new SnmpChannel(listener.Target with { Community = "the-real-community" }, exchange, new BerSnmpCodec());
        SnmpVariableSample read = await channel.GetAsync([SysName]).SingleAsync();

        Assert.Equal("core-1", read.Value.As<string>());
    }

    /// <summary>
    /// <b>A version-3 datagram is the engine's, or nobody's.</b> A listener with no USM engine once read a
    /// community message labelled version 3 through the community codec and told the agent it came from
    /// security model 3 — the model an agent takes as already vetted by the engine. So a wrong community read
    /// the value, and a community spelled like a write user's name wrote it. Both are sent here, then an
    /// honest request: the first and only thing the listener says back is the honest request's answer, and
    /// what it serves is what it served before.
    /// </summary>
    [Fact]
    public async Task A_v3_labelled_community_message_is_dropped_by_a_listener_with_no_engine()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        var agent = new SnmpAgent(Served(), "the-real-community", writeCommunity: null, writeUsers: ["ops"]);
        // One worker, so datagrams are handled in the order they were sent and the honest answer comes last.
        await using var listener = new UdpSnmpListener(
            agent, new IPEndPoint(IPAddress.Loopback, 0), options: new SnmpListenerOptions { Concurrency = 1 }, logger: logger);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        await socket.SendToAsync(
            LabelledVersion3(Community("anything", PduType.GetRequest, 1, new Varbind(SysName, SnmpValue.Null))), SocketFlags.None, listener.EndPoint);
        await socket.SendToAsync(
            LabelledVersion3(Community("ops", PduType.SetRequest, 2, new Varbind(SysName, SnmpValue.OctetString("taken"u8.ToArray())))), SocketFlags.None, listener.EndPoint);
        await socket.SendToAsync(
            Community("the-real-community", PduType.GetRequest, 3, new Varbind(SysName, SnmpValue.Null)), SocketFlags.None, listener.EndPoint);

        // Everything said back, up to the honest answer: by then the one worker has been through both forgeries.
        var codec = new BerSnmpCodec();
        var saidFirst = new List<SnmpVersion>();
        byte[] buffer = new byte[2048];
        using var patience = new CancellationTokenSource(Eventually.Patience);
        while (true)
        {
            SocketReceiveFromResult answered = await socket.ReceiveFromAsync(
                buffer, SocketFlags.None, new IPEndPoint(IPAddress.Loopback, 0), patience.Token);
            ReadOnlyMemory<byte> reply = buffer.AsMemory(0, answered.ReceivedBytes);
            Assert.True(codec.TryPeekVersion(reply, out SnmpVersion version));
            if (version is SnmpVersion.V2c)
            {
                Assert.Equal(3, codec.Parse(reply).Pdu.RequestId);
                break;
            }

            saidFirst.Add(version);
        }

        Assert.Equal("core-1", agent.Values[SysName].As<string>());              // nothing was written
        Assert.Empty(saidFirst);                                                 // and neither forgery was answered
        Assert.Equal(2, log.GetSnapshot().Count(r => r.Id.Id == 1600));          // each dropped, and said
    }

    /// <summary>
    /// <b>An agent traces what it answered, and what it declined.</b> The client traced every request it sent (1100)
    /// and every answer (1101); the agent said nothing of a request it answered, and nothing of one it declined, which
    /// is how it refuses a community it does not accept -- so "my manager gets no answer" had no trace at the agent's
    /// end. At Debug, as the client's are: what was asked, by whom, its request id and how it was answered (1604), or
    /// that it was declined (1605), never with the community it carried.
    /// </summary>
    [Fact]
    public async Task An_agent_traces_a_request_it_answers_and_one_it_declines_without_the_community()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        var agent = new SnmpAgent(Served(), "the-real-community");
        await using var listener = new UdpSnmpListener(
            agent, new IPEndPoint(IPAddress.Loopback, 0), options: new SnmpListenerOptions { Concurrency = 1 }, logger: logger);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        await socket.SendToAsync(Community("a-guess", PduType.GetRequest, 41, new Varbind(SysName, SnmpValue.Null)), SocketFlags.None, listener.EndPoint);
        await socket.SendToAsync(Community("the-real-community", PduType.GetRequest, 42, new Varbind(SysName, SnmpValue.Null)), SocketFlags.None, listener.EndPoint);
        byte[] buffer = new byte[2048];
        using var patience = new CancellationTokenSource(Eventually.Patience);
        await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Loopback, 0), patience.Token);
        Assert.True(await Eventually.TrueAsync(() => log.GetSnapshot().Any(r => r.Id.Id == 1604)));

        FakeLogRecord declined = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1605);
        FakeLogRecord answered = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1604);
        Assert.Equal(LogLevel.Debug, declined.Level);
        Assert.Contains("41", declined.Message, StringComparison.Ordinal);
        Assert.Contains("GetRequest", answered.Message, StringComparison.Ordinal);
        Assert.Contains("42", answered.Message, StringComparison.Ordinal);
        Assert.Contains("NoError", answered.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(log.GetSnapshot(), r => r.Message.Contains("community", StringComparison.Ordinal) && r.Message.Contains("a-guess", StringComparison.Ordinal));
        Assert.DoesNotContain(log.GetSnapshot(), r => r.Message.Contains("the-real-community", StringComparison.Ordinal));
    }

    private static (FakeLogCollector Log, ILogger Logger) Logging()
    {
        var provider = new FakeLoggerProvider();
        return (provider.Collector, new LoggerFactory([provider]).CreateLogger("Fathom"));
    }
}
