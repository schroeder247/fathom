// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
    public async Task The_subagent_answers_only_the_context_and_subtrees_the_master_accepted()
    {
        await using RawMaster master = RawMaster.Start();
        var observed = new ObservedAgent(new SnmpAgent(Values()));
        (SnmpAgentXSubagent subagent, _, ILoggerFactory loggers) = Subagent(master.Address, observed);
        using (loggers)
        using (subagent)
        {
            await subagent.StartAsync(CancellationToken.None);
            await master.OpenAsync(session: 7);
            await master.AnswerAsync(await master.NextAsync());                          // Register
            Oid inside = Oid.Parse("1.3.6.1.4.1.99999.2.0");
            Oid outside = Oid.Parse("1.3.6.1.4.1.88888.1.0");

            Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == 1));

            AgentXResponse wrongContext = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.Get, 7), [new AgentXSearchRange(inside, false, default)]) { Context = "other" });
            AgentXResponse wrongObject = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.Get, 7), [new AgentXSearchRange(outside, false, default)]));
            AgentXResponse crossing = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.GetNext, 7), [new AgentXSearchRange(inside, false, Oid.Parse("1.3.6.1.5"))]));
            AgentXResponse wrongWrite = await master.AskAsync(new AgentXVarbinds(master.Header(AgentXPduType.TestSet, 7, transaction: 101), [new Varbind(outside, SnmpValue.Integer(2))]));
            AgentXResponse untestedCommit = await master.AskAsync(new AgentXBare(master.Header(AgentXPduType.CommitSet, 7, transaction: 102)));

            Assert.Equal((ushort)AgentXError.UnsupportedContext, wrongContext.Error);
            Assert.Equal((ushort)SnmpErrorStatus.CommitFailed, untestedCommit.Error);     // nothing this session tested
            Assert.All(new[] { wrongObject, crossing, wrongWrite }, refused => Assert.Equal((ushort)AgentXError.RequestDenied, refused.Error));
            Assert.Equal(0, observed.Calls);                                             // none reached the served agent

            AgentXResponse read = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.Get, 7), [new AgentXSearchRange(inside, false, default)]));
            Assert.Equal(SnmpValue.Integer(1), Assert.Single(read.Varbinds).Value);
            SnmpRequestContext context = Assert.IsType<SnmpRequestContext>(observed.LastContext);
            Func<Oid, bool> readView = Assert.IsType<Func<Oid, bool>>(context.ReadView);
            Func<Oid, bool> writeView = Assert.IsType<Func<Oid, bool>>(context.WriteView);
            Assert.True(context.PrincipalVetted);
            Assert.True(readView(inside));
            Assert.False(readView(outside));
            Assert.True(writeView(inside));
            Assert.False(writeView(outside));

            AgentXResponse tested = await master.AskAsync(new AgentXVarbinds(master.Header(AgentXPduType.TestSet, 7, transaction: 103), [new Varbind(inside, SnmpValue.Integer(2))]));
            AgentXResponse committed = await master.AskAsync(new AgentXBare(master.Header(AgentXPduType.CommitSet, 7, transaction: 103)));
            AgentXResponse changed = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.Get, 7), [new AgentXSearchRange(inside, false, default)]));

            Assert.True(tested.Succeeded);
            Assert.True(committed.Succeeded);
            Assert.Equal(SnmpValue.Integer(2), Assert.Single(changed.Varbinds).Value);     // an accepted in-scope SET still works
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
        (SnmpAgentXSubagent subagent, FakeLogCollector log, ILoggerFactory loggers) = Subagent($"tcp:127.0.0.1:{FreePort.Next()}");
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

    /// <summary>A master dispatches as soon as it accepts a Register, and other subtrees may still be waiting for theirs; one it refused is never its to ask for.</summary>
    [Fact]
    public async Task A_subtree_is_answered_from_the_moment_the_master_accepts_it_and_never_when_it_refuses()
    {
        await using RawMaster master = RawMaster.Start();
        (SnmpAgentXSubagent subagent, _, ILoggerFactory loggers) = Subagent(master.Address, configure: options =>
        {
            options.Subtrees.Clear();
            options.Subtrees.Add("1.3.6.1.4.1.99999.1");
            options.Subtrees.Add("1.3.6.1.4.1.99999.2");
        });
        using (loggers)
        using (subagent)
        {
            await subagent.StartAsync(CancellationToken.None);
            await master.OpenAsync(session: 7);
            await master.AnswerAsync(await master.NextAsync(), (ushort)AgentXError.DuplicateRegistration);
            AgentXPdu second = await master.NextAsync();
            await master.AnswerAsync(second);

            // In the same breath as the answer: nothing waits for the subagent to have read it.
            AgentXResponse accepted = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.Get, 7), [new AgentXSearchRange(Oid.Parse("1.3.6.1.4.1.99999.2.0"), false, default)]));
            AgentXResponse refused = await master.AskAsync(new AgentXGet(master.Header(AgentXPduType.Get, 7), [new AgentXSearchRange(Oid.Parse("1.3.6.1.4.1.99999.1.0"), false, default)]));

            Assert.Equal(SnmpValue.Integer(1), Assert.Single(accepted.Varbinds).Value);
            Assert.Equal((ushort)AgentXError.RequestDenied, refused.Error);
            await subagent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void A_subagent_refuses_a_non_local_plain_tcp_master()
    {
        var options = new SnmpAgentXSubagentOptions { Master = "tcp:192.0.2.1:705", Subtrees = { "1.3.6.1.4.1.99999" } };

        ArgumentException refused = Assert.Throws<ArgumentException>(() => new SnmpAgentXSubagent("remote", new SnmpAgent(Values()), options));

        Assert.Contains("non-local AgentX master", refused.Message, StringComparison.Ordinal);
        Assert.Contains("no authenticated remote transport", refused.Message, StringComparison.Ordinal);
    }

    private sealed class ObservedAgent(ISnmpAgent inner) : ISnmpStagingAgent
    {
        bool ISnmpStagingAgent.CanStage => inner is ISnmpStagingAgent { CanStage: true };
        public int Calls { get; private set; }
        public SnmpRequestContext? LastContext { get; private set; }

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastContext = context;
            return inner.HandleAsync(request, context, cancellationToken);
        }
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

    public AgentXHeader Header(AgentXPduType type, uint session, uint transaction = 99) => new(type, AgentXFlags.NetworkByteOrder, session, transaction, _current!.NextPacketId());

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
