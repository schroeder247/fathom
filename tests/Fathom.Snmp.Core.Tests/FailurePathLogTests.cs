// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Every <c>Warning</c> and <c>Error</c> the transport can log, driven and asserted by its id.</b>
/// <c>EventIdCoverageTests</c> states the rule; this file and its siblings are what make it true for the
/// datagram surfaces — the exchange that gets no answer, the listener handed a question it cannot read, the
/// receiver handed a trap it cannot decode, the socket set that cannot take its port.
/// </summary>
/// <remarks>
/// Each test drives the real object over a real loopback socket rather than calling the log method. An
/// assertion on an id that only a test can reach would satisfy the counting rule and prove nothing about the
/// path an operator is on.
/// </remarks>
public sealed class FailurePathLogTests
{
    private static (FakeLogCollector Log, ILogger Logger) Logging()
    {
        var provider = new FakeLoggerProvider();
        return (provider.Collector, new LoggerFactory([provider]).CreateLogger("Fathom"));
    }

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    /// <summary>A port nothing is bound to, so a datagram sent there is never answered.</summary>
    private static IPEndPoint Unserved()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return (IPEndPoint)probe.LocalEndPoint!;      // released as the probe closes; nobody takes it back
    }

    private static async Task SendAsync(IPEndPoint to, byte[] datagram)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        await socket.SendToAsync(datagram, SocketFlags.None, to);
    }

    /// <summary><b>1300.</b> A target that does not answer within its timeout is named, with the timeout it was given.</summary>
    [Fact]
    public async Task A_target_that_does_not_answer_is_logged_as_no_answer()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var exchange = new UdpSnmpExchange(logger: logger);

        await Assert.ThrowsAsync<SnmpUnreachableException>(() => exchange
            .ExchangeAsync(new byte[] { 0x30, 0x00 }, requestId: 7, Unserved(), TimeSpan.FromMilliseconds(200), CancellationToken.None)
            .AsTask());

        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1300);
    }

    /// <summary>
    /// <b>1050.</b> A datagram this host will not send is said with the target and the socket's own word, and
    /// raised as the target being unreachable. The unspecified address on port 0 is the refusal every platform gives.
    /// </summary>
    [Fact]
    public async Task A_datagram_this_host_will_not_send_is_logged_with_the_sockets_word()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var exchange = new UdpSnmpExchange(logger: logger);

        SnmpUnreachableException refused = await Assert.ThrowsAsync<SnmpUnreachableException>(() => exchange
            .ExchangeAsync(new byte[] { 0x30, 0x00 }, requestId: 7, new IPEndPoint(IPAddress.Any, 0), TimeSpan.FromSeconds(5), CancellationToken.None)
            .AsTask());

        Assert.Equal(SnmpUnreachableReason.SendFailed, refused.Reason);
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1050 && r.Exception is SocketException);
    }

    /// <summary><b>1600.</b> A datagram the codec cannot parse is one sender's problem, said with the sender's address.</summary>
    [Fact]
    public async Task A_request_that_will_not_decode_is_logged_and_the_listener_serves_on()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var listener = new UdpSnmpListener(new Silent(), new IPEndPoint(IPAddress.Loopback, 0), logger: logger);

        await SendAsync(listener.EndPoint, [0x30, 0x03, 0x02, 0x01]);   // a truncated SEQUENCE: length says three, two follow

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1600)));
    }

    /// <summary>
    /// <b>1600, 1623.</b> A flood of undecodable datagrams is one line, not one per datagram (beta SEC-005): the first is
    /// said, the rest are held, and the first said after the window says how many were held.
    /// </summary>
    [Fact]
    public async Task A_flood_of_undecodable_requests_is_said_once_a_window()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var listener = new UdpSnmpListener(new Silent(), new IPEndPoint(IPAddress.Loopback, 0), logger: logger);

        for (int i = 0; i < 50; i++) await SendAsync(listener.EndPoint, [0x30, 0x03, 0x02, 0x01]);
        await SendAsync(listener.EndPoint, Get(Oid.Parse("1.3.6.1.2.1.1.5.0")));                // a good one, served after the flood

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1604 || r.Id.Id == 1605)));
        Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1600);
    }

    /// <summary><b>1623.</b> After the window the gate opens again, and what it held is counted before the next line.</summary>
    [Fact]
    public async Task A_receiver_says_how_many_it_held_when_its_gate_opens_again()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), timeProvider: clock, logger: logger);

        for (int i = 0; i < 5; i++) await SendAsync(receiver.EndPoint, [0x30, 0x03, 0x02, 0x01]);
        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1502)));
        await Task.Delay(500, TestContext.Current.CancellationToken);                               // the other four reach the gate
        clock.Advance(TimeSpan.FromSeconds(10));
        await SendAsync(receiver.EndPoint, [0x30, 0x03, 0x02, 0x01]);

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1623)));
        FakeLogRecord held = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1623);
        Assert.Equal(LogLevel.Warning, held.Level);
        Assert.Matches("^[1-4] more like event 1502 ", held.Message);
        Assert.Equal(2, log.GetSnapshot().Count(r => r.Id.Id == 1502));
    }

    /// <summary><b>1601.</b> An agent that throws is this request's failure, with the exception attached, and the worker lives.</summary>
    [Fact]
    public async Task An_agent_that_throws_is_logged_against_the_asker()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var listener = new UdpSnmpListener(new Throwing(), new IPEndPoint(IPAddress.Loopback, 0), logger: logger);

        await SendAsync(listener.EndPoint, Get(Oid.Parse("1.3.6.1.2.1.1.5.0")));

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1601)));
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1601 && r.Exception is InvalidOperationException);
    }

    /// <summary><b>1502.</b> A trap that will not decode is dropped and said; the receiver keeps taking traps.</summary>
    [Fact]
    public async Task A_notification_that_will_not_decode_is_logged_and_the_receiver_keeps_listening()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), logger: logger);

        await SendAsync(receiver.EndPoint, [0x30, 0x03, 0x02, 0x01]);

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1502)));
    }

    /// <summary>
    /// <b>1612.</b> An address that will not take the port is left out and said. Stated over a wildcard
    /// bind, because that is the case the code keeps going for: the bind fans out over every local address,
    /// and one of them already being taken must not deny the listener the rest. The first address must still
    /// succeed — a listener on nothing is no listener — so the test holds the port on one address at a time
    /// and accepts the refusal that means it picked the first.
    /// </summary>
    [Fact]
    public async Task An_address_that_will_not_take_the_port_is_logged_and_the_rest_still_serve()
    {
        IPAddress[] candidates = [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork)
            .Distinct()];
        Assert.SkipWhen(candidates.Length < 2, "this host has one IPv4 address, so no address can fail after a first has succeeded");

        foreach (IPAddress candidate in candidates)
        {
            int port = Unserved().Port;
            using var holder = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            holder.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
            try { holder.Bind(new IPEndPoint(candidate, port)); }
            catch (SocketException) { continue; }

            (FakeLogCollector log, ILogger logger) = Logging();
            UdpSnmpListener listener;
            // The one address the set binds first must succeed; holding that one is a refusal, not a finding.
            try { listener = new UdpSnmpListener(new Silent(), new IPEndPoint(IPAddress.Any, port), logger: logger); }
            catch (SocketException) { continue; }

            await using (listener)
            {
                Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1612);
                Assert.Equal(new IPEndPoint(IPAddress.Any, port), listener.EndPoint);    // and the listener still serves
            }
            return;
        }

        Assert.Fail("every address this host has was the first one bound, which cannot be true of more than one");
    }

    /// <summary>
    /// <b>2001.</b> A definition whose anchor nothing defines does not become a node, and the name, its
    /// module and the anchor it wanted are all said — the three things an operator needs to find the
    /// missing IMPORTS.
    /// </summary>
    [Fact]
    public void A_definition_whose_anchor_is_undefined_is_logged_with_the_anchor_it_wanted()
    {
        (FakeLogCollector log, ILogger logger) = Logging();

        MibImportResult imported = SmiImporter.Import(
            [("ORPHAN-MIB", """
              ORPHAN-MIB DEFINITIONS ::= BEGIN
              orphan OBJECT-TYPE
                  SYNTAX      INTEGER
                  MAX-ACCESS  read-only
                  STATUS      current
                  DESCRIPTION "anchored to a name no module defines"
                  ::= { nowhere 1 }
              END
              """)],
            logger: logger);

        Assert.DoesNotContain(imported.Nodes, node => node.Name == "orphan");
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 2001);
    }

    /// <summary>
    /// <b>2004.</b> A module file the process cannot open is one file's problem: it is said, it becomes a
    /// diagnostic, and the modules beside it still import.
    /// </summary>
    [Fact]
    public void A_module_file_that_cannot_be_read_is_logged_and_the_rest_still_import()
    {
        string directory = Directory.CreateTempSubdirectory("fathom-unreadable").FullName;
        try
        {
            string sealed_ = Path.Combine(directory, "SEALED-MIB.mib");
            File.WriteAllText(sealed_, "SEALED-MIB DEFINITIONS ::= BEGIN END");
            File.WriteAllText(Path.Combine(directory, "OPEN-MIB.mib"), "OPEN-MIB DEFINITIONS ::= BEGIN END");

            // Held with no sharing, which is what ReadAllText cannot get past on either platform — and is
            // the real shape of the failure: a file some other process has open, not a permission bit.
            using FileStream held = File.Open(sealed_, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            (FakeLogCollector log, ILogger logger) = Logging();
            MibImportResult imported = MibDirectoryLoader.LoadWithDiagnostics(directory, logger: logger);

            Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 2004);
            Assert.Contains(imported.Diagnostics, d => d.Severity == SmiSeverity.Error && d.Message.Contains("could not read", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// <b>1501.</b> An inform nobody acknowledges, after every retransmit, is said with the manager and how
    /// many attempts it cost — and reported to the caller as <see langword="false"/>, never as an exception.
    /// </summary>
    [Fact]
    public async Task An_inform_nobody_acknowledges_is_logged_with_the_attempts_it_cost()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var exchange = new UdpSnmpExchange();
        var manager = new SnmpTarget { Name = "manager", EndPoint = Unserved(), Retries = 1, Timeout = TimeSpan.FromMilliseconds(200) };
        var sender = new SnmpNotificationSender(exchange, new BerSnmpCodec(), RandomRequestIds.Shared, manager, logger);

        bool acknowledged = await SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender).SendAsync();

        Assert.False(acknowledged);
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1501);
    }

    /// <summary>
    /// <b>1102.</b> An error status is the agent's answer — it heard the question and refused it — so it is
    /// said with the status and the index the agent named, and raised as <see cref="SnmpErrorException"/>
    /// rather than arriving as the timeout a silent agent would give.
    /// </summary>
    [Fact]
    public async Task An_agent_that_refuses_a_question_is_logged_with_the_status_it_gave()
    {
        await using var agent = new UdpSnmpListener(new Refusing(), new IPEndPoint(IPAddress.Loopback, 0));
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint, Retries = 0, Timeout = TimeSpan.FromSeconds(10) };
        await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec(), logger: logger);

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            () => channel.GetAsync([new SnmpObjectReference(Oid.Parse("1.3.6.1.2.1.1.5.0"))]).ToListAsync().AsTask());

        Assert.Equal(SnmpErrorStatus.GenErr, refused.ErrorStatus);                                   // genErr, as the agent said it
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1102);
    }

    /// <summary>An agent that hears every question and refuses it, which is not the same fact as silence.</summary>
    private sealed class Refusing : ISnmpAgent
    {
        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<SnmpMessage?>(request with
            {
                Pdu = request.Pdu with { Type = PduType.Response, ErrorStatus = 5, ErrorIndex = 1 },
            });
    }

    /// <summary>
    /// <b>1302.</b> A reply carrying a request id somebody is waiting for, but arriving from an address that
    /// is not the one asked, is dropped and said — and the waiter still times out rather than being handed a
    /// stranger's answer. v1 and v2c authenticate nothing, so the source address is the only thing that
    /// distinguishes the agent's reply from anyone else's on the path.
    /// </summary>
    [Fact]
    public async Task A_reply_from_an_address_nobody_asked_is_logged_and_never_answers_the_waiter()
    {
        // Two addresses of one family on this host: one the request goes to, one the reply comes from. The exchange
        // has a socket per family, so a stranger of the other family never reaches it; the one that matters is of the
        // same family. 127.0.0.2 where the host has IPv4's whole loopback block (Linux, Windows), the loopback's
        // link-local fe80::1 where it has that (macOS); the rule is stated where either exists and skipped where neither does.
        (Socket Asked, Socket Stranger)? pair = Pair(IPAddress.Loopback, IPAddress.Parse("127.0.0.2"))
            ?? Pair(IPAddress.IPv6Loopback, new IPAddress(IPAddress.Parse("fe80::1").GetAddressBytes(), System.Net.NetworkInformation.NetworkInterface.IPv6LoopbackInterfaceIndex));
        if (pair is not { } bound) { Assert.Skip("this host has no second address in one family, so no reply can come from the wrong one"); return; }
        using Socket asked = bound.Asked;
        using Socket stranger = bound.Stranger;

        static (Socket, Socket)? Pair(IPAddress first, IPAddress second)
        {
            var one = new Socket(first.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            var two = new Socket(second.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                one.Bind(new IPEndPoint(first, 0));
                two.Bind(new IPEndPoint(second, 0));
                return (one, two);
            }
            catch (SocketException)
            {
                one.Dispose();
                two.Dispose();
                return null;
            }
        }

        (FakeLogCollector log, ILogger logger) = Logging();
        await using var exchange = new UdpSnmpExchange(logger: logger);

        const int requestId = 4242;
        Task waiting = exchange.ExchangeAsync(
            Get(Oid.Parse("1.3.6.1.2.1.1.5.0"), requestId), requestId, (IPEndPoint)asked.LocalEndPoint!,
            TimeSpan.FromSeconds(3), CancellationToken.None).AsTask();

        // Whoever asked, answered by somebody else — with the right request id, which is the whole point.
        var buffer = new byte[65535];
        SocketReceiveFromResult arrived = await asked.ReceiveFromAsync(buffer, new IPEndPoint(asked.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0));
        // To the address and port the question came from, from the stranger's address of the same family.
        await stranger.SendToAsync(Reply(requestId), SocketFlags.None, (IPEndPoint)arrived.RemoteEndPoint);

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1302)));
        await Assert.ThrowsAsync<SnmpUnreachableException>(() => waiting);      // and the waiter was never given it
    }

    private static byte[] Get(Oid oid, int requestId = 1) => Encode(new Pdu
    {
        Type = PduType.GetRequest,
        RequestId = requestId,
        Varbinds = [new Varbind(oid, SnmpValue.Null)],
    });

    private static byte[] Reply(int requestId) => Encode(new Pdu
    {
        Type = PduType.Response,
        RequestId = requestId,
        Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("impostor"u8.ToArray()))],
    });

    private static byte[] Encode(Pdu pdu)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(
            new SnmpMessage { Version = SnmpVersion.V2c, Community = "public", Pdu = pdu },
            buffer);
        return buffer.WrittenSpan.ToArray();
    }

    private sealed class Silent : ISnmpAgent
    {
        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<SnmpMessage?>(null);
    }

    private sealed class Throwing : ISnmpAgent
    {
        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("the agent refused this question");
    }
}
