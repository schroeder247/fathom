// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>SNMP over TCP</b> (RFC 3430): the same channels and codecs over one kept connection per agent, and a listener
/// that answers each framed message as the UDP listener answers a datagram.
/// </summary>
public sealed class TcpTransportTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0e, 0x0f, 0x10, 0x11];

    private static SnmpAgent Agent(string? community = null) => new(SnmpVariableSet.From(
        [new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default), community);

    private static SnmpTarget Target(IPEndPoint agent, UsmUser? user = null)
        => new() { Name = "tcp", EndPoint = agent, User = user, Retries = 0, Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>A v2c channel reads twice over one kept connection.</summary>
    [Fact]
    public async Task A_v2c_channel_reads_over_tcp()
    {
        await using var listener = new TcpSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new TcpSnmpExchange();
        await using var channel = new SnmpChannel(Target(listener.EndPoint), exchange, new BerSnmpCodec());

        SnmpVariableSet read = await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);
        SnmpVariableSet again = await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("a switch", read.Get<string>(SysDescr.ToString()));
        Assert.Equal("a switch", again.Get<string>(SysDescr.ToString()));
    }

    /// <summary>A v3 channel discovers the engine and reads under USM over TCP, through the engine beside the listener.</summary>
    [Fact]
    public async Task A_v3_channel_reads_over_tcp()
    {
        UsmUser user = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));
        await using var listener = new TcpSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(EngineId, [user]));
        await using var exchange = new TcpSnmpExchange();
        await using var channel = new V3SnmpChannel(exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(), Target(listener.EndPoint, user));

        SnmpVariableSet read = await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("a switch", read.Get<string>(SysDescr.ToString()));
    }

    /// <summary>A community the agent declines gets no answer, and the read times out as unreachable.</summary>
    [Fact]
    public async Task A_declined_community_is_not_answered()
    {
        await using var listener = new TcpSnmpListener(Agent("secret"), new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new TcpSnmpExchange();
        await using var channel = new SnmpChannel(Target(listener.EndPoint) with { Timeout = TimeSpan.FromMilliseconds(300) }, exchange, new BerSnmpCodec());

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>A stream that stops framing is closed (event 1618), and the listener goes on serving others.</summary>
    [Fact]
    public async Task A_stream_that_is_not_snmp_is_closed()
    {
        var log = new FakeLogger<TcpSnmpListener>();
        await using var listener = new TcpSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), logger: log);
        using (var garbage = new TcpClient())
        {
            await garbage.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
            await garbage.GetStream().WriteAsync("GET / HTTP/1.1\r\n\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
            Assert.True(await Eventually.TrueAsync(() => log.Collector.GetSnapshot().Any(record => record.Id.Id == 1618)));
        }

        await using var exchange = new TcpSnmpExchange();
        await using var channel = new SnmpChannel(Target(listener.EndPoint), exchange, new BerSnmpCodec());
        Assert.Equal("a switch", (await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>
    /// A connection that says nothing is not a manager: it is closed once the admission deadline passes (event 1618),
    /// so idle connections cannot hold the listener's descriptors until the process runs out (beta SEC-001).
    /// </summary>
    [Fact]
    public async Task A_connection_that_sends_nothing_is_closed_at_the_admission_deadline()
    {
        var clock = new FakeTimeProvider();
        var log = new FakeLogger<TcpSnmpListener>();
        await using var listener = new TcpSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), logger: log, timeProvider: clock);
        using var idle = new TcpClient();
        await idle.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
#pragma warning disable CA2025 // awaited below, before the client is disposed
        Task<bool> closed = ClosedByPeerAsync(idle);
#pragma warning restore CA2025

        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(1), () => closed.IsCompleted));
        Assert.True(await closed);
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1618 && record.Message.Contains("not admitted", StringComparison.Ordinal));
    }

    /// <summary>The deadline is for the first message only: a manager that has asked keeps its connection however long it then waits.</summary>
    [Fact]
    public async Task A_connection_that_has_asked_is_kept_past_the_admission_deadline()
    {
        var clock = new FakeTimeProvider();
        var log = new FakeLogger<TcpSnmpListener>();
        await using var listener = new TcpSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), logger: log, timeProvider: clock);
        await using var exchange = new TcpSnmpExchange();
        await using var channel = new SnmpChannel(Target(listener.EndPoint), exchange, new BerSnmpCodec());
        await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);

        clock.Advance(TcpListenerDeadline * 6);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        SnmpVariableSet again = await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("a switch", again.Get<string>(SysDescr.ToString()));
        Assert.Single(log.Collector.GetSnapshot(), record => record.Id.Id == 1614);
        Assert.DoesNotContain(log.Collector.GetSnapshot(), record => record.Id.Id == 1618);
    }

    /// <summary>
    /// <b>A connection that has asked and then says nothing gives its slot back</b> (design review DOS-01). The
    /// admission deadline covered the first message only, so a connection that sent one held its slot for as long as
    /// it cared to: a thousand of them, two octets each, and the listener accepted no one else. Past
    /// <see cref="SnmpServerLimits.IdleTimeout"/> it is closed (1618), and a manager opens another when it next asks.
    /// </summary>
    [Fact]
    public async Task A_connection_that_has_asked_and_then_says_nothing_is_closed_when_it_has_idled()
    {
        var clock = new FakeTimeProvider();
        var log = new FakeLogger<TcpSnmpListener>();
        await using var listener = new TcpSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), logger: log, timeProvider: clock, limits: new SnmpServerLimits { IdleTimeout = TimeSpan.FromSeconds(30) });
        using var quiet = new TcpClient();
        await quiet.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
        await quiet.GetStream().WriteAsync(Asked(1), TestContext.Current.CancellationToken);
        byte[] answer = new byte[256];
        Assert.True(await quiet.GetStream().ReadAsync(answer, TestContext.Current.CancellationToken) > 0);      // it was a manager once
#pragma warning disable CA2025 // awaited below, before the client is disposed
        Task<bool> closed = ClosedByPeerAsync(quiet);
#pragma warning restore CA2025

        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(5), () => closed.IsCompleted));
        Assert.True(await closed);
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1618 && record.Message.Contains("idle for 30 s", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>A message that is begun arrives, or the connection ends.</b> One octet of a message is not an idle
    /// connection, so the idle deadline never closed it: the message deadline does (design review DOS-01).
    /// </summary>
    [Fact]
    public async Task A_message_that_is_begun_and_never_finished_closes_the_connection()
    {
        var clock = new FakeTimeProvider();
        var log = new FakeLogger<TcpSnmpListener>();
        await using var listener = new TcpSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0), logger: log, timeProvider: clock);
        using var slow = new TcpClient();
        await slow.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
        await slow.GetStream().WriteAsync(Asked(1), TestContext.Current.CancellationToken);
        byte[] answer = new byte[256];
        Assert.True(await slow.GetStream().ReadAsync(answer, TestContext.Current.CancellationToken) > 0);
        await slow.GetStream().WriteAsync(new byte[] { 0x30, 0x82, 0x40, 0x00 }, TestContext.Current.CancellationToken);     // 16 KiB promised, none sent
#pragma warning disable CA2025 // awaited below, before the client is disposed
        Task<bool> closed = ClosedByPeerAsync(slow);
#pragma warning restore CA2025

        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(1), () => closed.IsCompleted));
        Assert.True(await closed);
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1618 && record.Message.Contains("begun and not finished", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>One address has a share of the slots, not all of them</b> (design review DOS-01): the connection past
    /// <see cref="SnmpServerLimits.MaxConnectionsPerAddress"/> is closed as it is accepted and said (1615), and the
    /// share is given back when a connection ends.
    /// </summary>
    [Fact]
    public async Task An_address_that_holds_its_share_of_connections_is_refused_the_next()
    {
        var log = new FakeLogger<TcpSnmpListener>();
        await using var listener = new TcpSnmpListener(
            Agent(), new IPEndPoint(IPAddress.Loopback, 0), logger: log, limits: new SnmpServerLimits { MaxConnectionsPerAddress = 2 });
        using var first = new TcpClient();
        using var second = new TcpClient();
        using var third = new TcpClient();
        await first.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
        await second.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
        await first.GetStream().WriteAsync(Asked(1), TestContext.Current.CancellationToken);
        await second.GetStream().WriteAsync(Asked(2), TestContext.Current.CancellationToken);
        byte[] answer = new byte[256];
        Assert.True(await first.GetStream().ReadAsync(answer, TestContext.Current.CancellationToken) > 0);
        Assert.True(await second.GetStream().ReadAsync(answer, TestContext.Current.CancellationToken) > 0);

        await third.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
        Assert.True(await ClosedByPeerAsync(third).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1615 && record.Message.Contains("2 connections from this address", StringComparison.Ordinal));

        first.Close();                                                               // a share given back, once the listener sees the close
        bool served = false;
        for (int attempt = 0; attempt < 100 && !served; attempt++)
        {
            using var next = new TcpClient();
            await next.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
            try
            {
                await next.GetStream().WriteAsync(Asked(4), TestContext.Current.CancellationToken);
                served = await next.GetStream().ReadAsync(answer, TestContext.Current.CancellationToken) > 0;
            }
            catch (IOException)
            {
                // refused while the share is still held
            }

            if (!served) await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(served);
    }

    /// <summary>
    /// <b>A message larger than the first chunk still arrives whole.</b> The framing holds a small buffer for a
    /// declared length and grows it with the octets that arrive (design review DOS-02: five octets could claim a
    /// megabyte), so a long request is read across several growths and answered like any other.
    /// </summary>
    [Fact]
    public async Task A_message_longer_than_the_first_chunk_is_read_whole()
    {
        await using var listener = new TcpSnmpListener(Agent(), new IPEndPoint(IPAddress.Loopback, 0));
        using var manager = new TcpClient();
        await manager.ConnectAsync(listener.EndPoint, TestContext.Current.CancellationToken);
        byte[] asked = Asked(7, varbinds: 3000);
        Assert.True(asked.Length > 32 * 1024);

        await manager.GetStream().WriteAsync(asked, TestContext.Current.CancellationToken);
        byte[] answer = new byte[4];
        await manager.GetStream().ReadExactlyAsync(answer, TestContext.Current.CancellationToken);

        Assert.Equal(0x30, answer[0]);                                               // an SNMP message came back: the request was read to its end
    }

    /// <summary>A v2c GET of sysDescr.0, asked <paramref name="varbinds"/> times over, as the octets a manager writes.</summary>
    private static byte[] Asked(int requestId, int varbinds = 1)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = requestId, Varbinds = [.. Enumerable.Repeat(new Varbind(SysDescr, SnmpValue.Null), varbinds)] },
            },
            buffer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The admission deadline the listener documents: ten seconds.</summary>
    private static readonly TimeSpan TcpListenerDeadline = TimeSpan.FromSeconds(10);

    /// <summary>Completes true when the peer closes the connection (end of stream, or a reset), and never otherwise.</summary>
    internal static async Task<bool> ClosedByPeerAsync(TcpClient client)
    {
        byte[] buffer = new byte[64];
        try
        {
            return await client.GetStream().ReadAsync(buffer) == 0;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>Nothing listening is unreachable, said once (event 1308), and a later request tries again.</summary>
    [Fact]
    public async Task Nothing_listening_is_unreachable()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var closed = (IPEndPoint)probe.LocalEndpoint;
        probe.Stop();
        var log = new FakeLogger<TcpSnmpExchange>();
        await using var exchange = new TcpSnmpExchange(log);
        await using var channel = new SnmpChannel(Target(closed), exchange, new BerSnmpCodec());

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1308);
    }
}
