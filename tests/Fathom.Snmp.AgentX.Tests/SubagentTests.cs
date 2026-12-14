// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.AgentX.Tests;

/// <summary>
/// <b>The subagent against masters that misbehave</b>: one that refuses the session, one that refuses a subtree, one that
/// refuses a notification, one that goes away — scripted, so each answer is the one the test wants.
/// </summary>
public sealed class SubagentTests
{
    private static SnmpVariableSet Values() => Lab.Values(("1.3.6.1.4.1.99999.1.0", Lab.Text("served")), ("1.3.6.1.4.1.99999.2.0", SnmpValue.Integer(1)));

    private static (SnmpAgentXSubagent Subagent, FakeLogCollector Log, ILoggerFactory Loggers) Subagent(string master, ISnmpAgent? agent = null, Action<SnmpAgentXSubagentOptions>? configure = null)
    {
        var provider = new FakeLoggerProvider();
        ILoggerFactory loggers = LoggerFactory.Create(logging => logging.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        var options = new SnmpAgentXSubagentOptions { Master = master, Subtrees = { "1.3.6.1.4.1.99999" }, MaxReconnectDelay = TimeSpan.FromSeconds(1) };
        configure?.Invoke(options);
        return (new SnmpAgentXSubagent("scripted", agent ?? new SnmpAgent(Values()), options, loggerFactory: loggers), provider.Collector, loggers);
    }

    [Fact]
    public async Task A_master_that_refuses_the_session_is_tried_again()
    {
        await using RawMaster master = RawMaster.Start();
        (SnmpAgentXSubagent subagent, FakeLogCollector log, ILoggerFactory loggers) = Subagent(master.Address);
        using (loggers)
        using (subagent)
        {
            await subagent.StartAsync(CancellationToken.None);
            AgentXPdu open = await master.NextAsync();
            await master.AnswerAsync(open, (ushort)AgentXError.OpenFailed);

            Assert.IsType<AgentXOpen>(await master.NextAsync(afresh: true));             // a new connection, a new Open
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1856 && record.Message.Contains("openFailed", StringComparison.Ordinal));
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1852);
            Assert.Null(subagent.SessionId);
            await subagent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_subtree_the_master_refuses_is_logged_and_the_rest_are_served()
    {
        await using RawMaster master = RawMaster.Start();
        (SnmpAgentXSubagent subagent, FakeLogCollector log, ILoggerFactory loggers) = Subagent(master.Address, configure: options => options.Subtrees.Add("1.3.6.1.4.1.88888"));
        using (loggers)
        using (subagent)
        {
            await subagent.StartAsync(CancellationToken.None);
            await master.OpenAsync(session: 5);
            AgentXRegister first = Assert.IsType<AgentXRegister>(await master.NextAsync());
            Assert.Equal((5u, (byte)127), (first.Header.SessionId, first.Priority));
            await master.AnswerAsync(first);
            await master.AnswerAsync(await master.NextAsync(), (ushort)AgentXError.DuplicateRegistration);

            Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == 1));
            Assert.Equal(Oid.Parse("1.3.6.1.4.1.99999"), subagent.Registered[0]);
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1851 && record.Message.Contains("duplicateRegistration", StringComparison.Ordinal));
            await subagent.StopAsync(CancellationToken.None);
            Assert.Equal(AgentXCloseReason.Shutdown, Assert.IsType<AgentXClose>(await master.NextAsync()).Reason);
        }
    }

    [Fact]
    public async Task The_subagent_answers_what_the_master_dispatches_within_its_ranges()
    {
        await using RawMaster master = RawMaster.Start();
        (SnmpAgentXSubagent subagent, _, ILoggerFactory loggers) = Subagent(master.Address);
        using (loggers)
        using (subagent)
        {
            await subagent.StartAsync(CancellationToken.None);
            await master.OpenAsync(session: 3);
            await master.AnswerAsync(await master.NextAsync());

            // A GetNext bounded before the second object finds the first; one starting there, included, finds it; past both, nothing.
            AgentXResponse bounded = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.GetNext, 3), [
                new AgentXSearchRange(Oid.Parse("1.3.6.1.4.1.99999"), false, Oid.Parse("1.3.6.1.4.1.99999.2")),
                new AgentXSearchRange(Oid.Parse("1.3.6.1.4.1.99999.2.0"), true, default),
                new AgentXSearchRange(Oid.Parse("1.3.6.1.4.1.99999.1.0"), false, Oid.Parse("1.3.6.1.4.1.99999.2")),
            ]));

            Assert.Equal(["1.3.6.1.4.1.99999.1.0", "1.3.6.1.4.1.99999.2.0", "1.3.6.1.4.1.99999.1.0"], bounded.Varbinds.Select(found => found.Oid.ToString()));
            Assert.Equal(SmiType.EndOfMibView, bounded.Varbinds[2].Value.Type);             // §7.2.3.2: named by the start
            AgentXResponse other = await master.AskAsync(new AgentXBare(master.Header(AgentXPduType.CommitSet, 4)));
            Assert.Equal((ushort)AgentXError.NotOpen, other.Error);                          // another session's
            await subagent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task An_agent_that_throws_is_answered_genErr()
    {
        await using RawMaster master = RawMaster.Start();
        (SnmpAgentXSubagent subagent, FakeLogCollector log, ILoggerFactory loggers) = Subagent(master.Address, new ThrowingAgent());
        using (loggers)
        using (subagent)
        {
            await subagent.StartAsync(CancellationToken.None);
            await master.OpenAsync(session: 1);
            await master.AnswerAsync(await master.NextAsync());

            AgentXResponse failed = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.Get, 1), [new AgentXSearchRange(Oid.Parse("1.3.6.1.4.1.99999.1.0"), false, default)]));

            Assert.Equal(((ushort)SnmpErrorStatus.GenErr, (ushort)1), (failed.Error, failed.Index));
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1853);
            await subagent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_notification_the_master_refuses_is_not_sent()
    {
        await using RawMaster master = RawMaster.Start();
        (SnmpAgentXSubagent subagent, FakeLogCollector log, ILoggerFactory loggers) = Subagent(master.Address);
        using (loggers)
        using (subagent)
        {
            Assert.False(await subagent.Trap(Oid.Parse("1.3.6.1.4.1.99999.0.1")).SendAsync());   // no session yet: nothing to send it through
            await subagent.StartAsync(CancellationToken.None);
            await master.OpenAsync(session: 1);
            await master.AnswerAsync(await master.NextAsync());
            Assert.True(await Eventually.TrueAsync(() => subagent.SessionId == 1));

            Task<bool> sent = subagent.Trap(Oid.Parse("1.3.6.1.4.1.99999.0.1")).WithUptime(TimeSpan.FromSeconds(3)).SendAsync();
            AgentXVarbinds notify = Assert.IsType<AgentXVarbinds>(await master.NextAsync());
            Assert.Equal(SnmpAgentXMaster.SysUpTime0, notify.Varbinds[0].Oid);
            Assert.Equal(SnmpValue.TimeTicks(300), notify.Varbinds[0].Value);
            Assert.Equal(SnmpAgentXMaster.SnmpTrapOid0, notify.Varbinds[1].Oid);
            await master.AnswerAsync(notify, (ushort)AgentXError.ProcessingError, 2);

            Assert.False(await sent);
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1855);
            await subagent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_master_that_goes_away_is_reconnected_to_and_registered_with_again()
    {
        await using Lab lab = await Lab.StartAsync();
        string address = lab.Address;
        SnmpAgentXSubagent subagent = await lab.SubagentAsync(Values(), "1.3.6.1.4.1.99999");
        uint first = subagent.SessionId!.Value;

        // Every session closed under it, as a master that restarts does.
        foreach (SnmpAgentXSession session in lab.Master.Sessions)
            Assert.Equal(SnmpErrorStatus.NoError, (await Lab.AskAsync(lab.Master.Extend(new SnmpAgent(Lab.Values())), PduType.SetRequest,
                [new Varbind(Oid.Parse($"1.3.6.1.2.1.74.1.3.2.1.4.{session.Connection}.{session.Id}"), SnmpValue.Integer(2))], Lab.Writer)).Status);

        Assert.True(await Eventually.TrueAsync(() => subagent.SessionId is { } again && again != first && subagent.Registered.Count == 1));
        Assert.Equal(address, lab.Address);
        Assert.Single(lab.Master.Registrations);
    }

    [Fact]
    public async Task A_master_that_is_not_there_is_waited_for()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        (SnmpAgentXSubagent subagent, FakeLogCollector log, ILoggerFactory loggers) = Subagent($"tcp:127.0.0.1:{port}");
        using (loggers)
        using (subagent)
        {
            await subagent.StartAsync(CancellationToken.None);

            Assert.True(await Eventually.TrueAsync(() => log.GetSnapshot().Any(record => record.Id.Id == 1852)));
            Assert.Null(subagent.SessionId);
            await subagent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void A_subagent_with_nothing_to_register_or_a_name_the_MIB_does_not_know_is_refused()
    {
        ArgumentException none = Assert.Throws<ArgumentException>(() => new SnmpAgentXSubagent("empty", new SnmpAgent(Values()), new SnmpAgentXSubagentOptions()));
        ArgumentException unknown = Assert.Throws<ArgumentException>(() => new SnmpAgentXSubagent("unknown", new SnmpAgent(Values()), new SnmpAgentXSubagentOptions { Subtrees = { "noSuchThingAnywhere" } }));

        Assert.Contains("Fathom:AgentX:Subagents:empty:Subtrees", none.Message, StringComparison.Ordinal);
        Assert.Contains("noSuchThingAnywhere", unknown.Message, StringComparison.Ordinal);
    }

    private sealed class ThrowingAgent : ISnmpAgent
    {
        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("the agent broke");
    }
}

/// <summary>A master scripted by its test: it accepts a subagent and hands the test what the subagent sends.</summary>
internal sealed class RawMaster : IAsyncDisposable
{
    private readonly Socket _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<(AgentXConnection Connection, AgentXPdu Pdu)> _inbox = Channel.CreateUnbounded<(AgentXConnection, AgentXPdu)>();
    private readonly List<AgentXConnection> _connections = [];
    private readonly Task _accepting;
    private AgentXConnection? _current;

    private RawMaster()
    {
        _listener = AgentXEndpoint.Listen(new IPEndPoint(IPAddress.Loopback, 0), default);
        _accepting = AcceptAsync();
    }

    public static RawMaster Start() => new();

    public string Address => $"tcp:127.0.0.1:{((IPEndPoint)_listener.LocalEndPoint!).Port}";

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                Socket socket = await _listener.AcceptAsync(_stop.Token);
                var connection = new AgentXConnection(new NetworkStream(socket, ownsSocket: true), "subagent");
                lock (_connections) _connections.Add(connection);
                _ = ReadAsync(connection);
            }
        }
        catch (Exception stopped) when (stopped is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Stopped.
        }
    }

    private async Task ReadAsync(AgentXConnection connection)
    {
        try
        {
            await foreach (AgentXPdu pdu in connection.ReadAsync(_stop.Token)) await _inbox.Writer.WriteAsync((connection, pdu));
        }
        catch (Exception ended) when (ended is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
            // The subagent went away.
        }
    }

    /// <summary>The next PDU a subagent sent; with <paramref name="afresh"/>, the next on a connection other than the current one.</summary>
    public async Task<AgentXPdu> NextAsync(bool afresh = false)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            (AgentXConnection connection, AgentXPdu pdu) = await _inbox.Reader.ReadAsync(patience.Token);
            if (afresh && ReferenceEquals(connection, _current)) continue;
            _current = connection;
            return pdu;
        }
    }

    /// <summary>Take the subagent's Open and give it <paramref name="session"/>.</summary>
    public async Task OpenAsync(uint session)
    {
        AgentXOpen open = Assert.IsType<AgentXOpen>(await NextAsync());
        await _current!.SendAsync(new AgentXResponse(open.Header.Answer() with { SessionId = session }, 0, 0, 0, []), CancellationToken.None);
    }

    public ValueTask AnswerAsync(AgentXPdu asked, ushort error = 0, ushort index = 0)
        => _current!.SendAsync(new AgentXResponse(asked.Header.Answer(), 0, error, index, []), CancellationToken.None);

    public AgentXHeader Header(AgentXPduType type, uint session) => new(type, AgentXFlags.NetworkByteOrder, session, 99, _current!.NextPacketId());

    public Task<AgentXResponse> AskAsync(AgentXPdu pdu) => _current!.RequestAsync(pdu, TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Dispose();
        await _accepting;
        AgentXConnection[] connections;
        lock (_connections) connections = [.. _connections];
        foreach (AgentXConnection connection in connections) await connection.DisposeAsync();
        _stop.Dispose();
    }
}
