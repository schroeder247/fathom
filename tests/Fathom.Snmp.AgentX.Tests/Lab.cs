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

/// <summary>A master on loopback, the subagents it hosts, and the log they all write to; stopped and disposed together.</summary>
internal sealed class Lab : IAsyncDisposable
{
    private readonly List<IAsyncDisposable> _owned = [];
    private readonly List<SnmpAgentXSubagent> _subagents = [];
    private readonly FakeLoggerProvider _log = new();

    private Lab(TimeSpan timeout, Action<SnmpAgentXMasterOptions>? configure)
    {
        Loggers = LoggerFactory.Create(logging => logging.AddProvider(_log).SetMinimumLevel(LogLevel.Trace));
        var options = new SnmpAgentXMasterOptions { Listen = { "tcp:127.0.0.1:0" }, Timeout = timeout };
        configure?.Invoke(options);
        Master = new SnmpAgentXMaster(options, loggerFactory: Loggers);
    }

    public SnmpAgentXMaster Master { get; }

    public ILoggerFactory Loggers { get; }

    public FakeLogCollector Log => _log.Collector;

    /// <summary>Where the master listens, in the AgentX address grammar.</summary>
    public string Address => $"tcp:127.0.0.1:{((IPEndPoint)Master.Endpoints[0]).Port}";

    public static async Task<Lab> StartAsync(TimeSpan? timeout = null, Action<SnmpAgentXMasterOptions>? configure = null)
    {
        var lab = new Lab(timeout ?? TimeSpan.FromSeconds(5), configure);
        await lab.Master.StartAsync(CancellationToken.None);
        return lab;
    }

    /// <summary>A Fathom subagent serving <paramref name="values"/> under <paramref name="subtrees"/>, registered before this returns.</summary>
    public Task<SnmpAgentXSubagent> SubagentAsync(SnmpVariableSet values, params string[] subtrees)
        => SubagentAsync(new SnmpAgent(values), subtrees);

    public async Task<SnmpAgentXSubagent> SubagentAsync(ISnmpAgent agent, string[] subtrees, Action<SnmpAgentXSubagentOptions>? configure = null)
    {
        var options = new SnmpAgentXSubagentOptions { Master = Address, Description = "lab subagent" };
        foreach (string subtree in subtrees) options.Subtrees.Add(subtree);
        configure?.Invoke(options);
        var subagent = new SnmpAgentXSubagent($"lab{_subagents.Count}", agent, options, loggerFactory: Loggers);
        _subagents.Add(subagent);
        await subagent.StartAsync(CancellationToken.None);
        Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == subtrees.Length), "the subagent registered its subtrees");
        return subagent;
    }

    /// <summary>A raw AgentX peer, for the PDUs a Fathom subagent never sends.</summary>
    public async Task<RawPeer> PeerAsync(bool open = true)
    {
        RawPeer peer = await RawPeer.ConnectAsync(Address);
        _owned.Add(peer);
        if (open) Assert.True((await peer.OpenAsync()).Succeeded);
        return peer;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (SnmpAgentXSubagent subagent in _subagents)
        {
            await subagent.StopAsync(CancellationToken.None);
            subagent.Dispose();
        }
        foreach (IAsyncDisposable owned in _owned) await owned.DisposeAsync();
        await Master.StopAsync(CancellationToken.None);
        Master.Dispose();
        Loggers.Dispose();
        _log.Dispose();
    }

    public static SnmpVariableSet Values(params (string Oid, SnmpValue Value)[] values)
        => SnmpVariableSet.From(values.Select(value => new Varbind(Oid.Parse(value.Oid), value.Value)));

    public static SnmpValue Text(string text) => SnmpValue.OctetString(System.Text.Encoding.UTF8.GetBytes(text));

    public static SnmpRequestContext Reader { get; } = new() { SecurityModel = 2, SecurityName = "public" };

    public static SnmpRequestContext Writer { get; } = new() { SecurityModel = 2, SecurityName = "private", WriteView = static _ => true };

    /// <summary>Put a request to an agent as a listener would.</summary>
    public static async Task<Pdu> AskAsync(ISnmpAgent agent, PduType type, IEnumerable<Varbind> varbinds, SnmpRequestContext? context = null, SnmpVersion version = SnmpVersion.V2c, int nonRepeaters = 0, int maxRepetitions = 0)
    {
        SnmpMessage? answer = await agent.HandleAsync(
            new SnmpMessage { Version = version, Community = "public", Pdu = new Pdu { Type = type, RequestId = 1, ErrorStatus = nonRepeaters, ErrorIndex = maxRepetitions, Varbinds = [.. varbinds] } },
            context ?? Reader);
        Assert.NotNull(answer);
        Assert.Equal(PduType.Response, answer.Pdu.Type);
        return answer.Pdu;
    }

    public static Task<Pdu> GetAsync(ISnmpAgent agent, params string[] oids)
        => AskAsync(agent, PduType.GetRequest, oids.Select(oid => new Varbind(Oid.Parse(oid), SnmpValue.Null)));

    /// <summary>Every object a walk of the agent finds after <paramref name="from"/>, one GETNEXT at a time, to the end of its view.</summary>
    public static async Task<List<Varbind>> WalkAsync(ISnmpAgent agent, string from = "0", SnmpRequestContext? context = null, SnmpVersion version = SnmpVersion.V2c)
    {
        var found = new List<Varbind>();
        Oid at = Oid.Parse(from);
        for (int i = 0; i < 1000; i++)
        {
            Pdu next = await AskAsync(agent, PduType.GetNextRequest, [new Varbind(at, SnmpValue.Null)], context, version);
            if (next.Status != SnmpErrorStatus.NoError || next.Varbinds[0].Value.IsException) return found;
            Assert.True(next.Varbinds[0].Oid > at, $"the walk went from {at} back to {next.Varbinds[0].Oid}");
            found.Add(next.Varbinds[0]);
            at = next.Varbinds[0].Oid;
        }
        throw new InvalidOperationException("the walk did not end");
    }
}

/// <summary>
/// A raw AgentX peer on a socket: it opens a session and sends what a test says, and what the master sends it — a Get, a
/// TestSet, a Close — arrives in <see cref="Inbox"/>, for the test to answer or not.
/// </summary>
internal sealed class RawPeer : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reading;

    private RawPeer(AgentXConnection connection)
    {
        Connection = connection;
        _reading = ReadAsync();
    }

    public AgentXConnection Connection { get; }

    public uint Session { get; private set; }

    public Channel<AgentXPdu> Inbox { get; } = Channel.CreateUnbounded<AgentXPdu>();

    public static async Task<RawPeer> ConnectAsync(string address)
    {
        Socket socket = await AgentXEndpoint.ConnectAsync(AgentXEndpoint.Parse(address), CancellationToken.None);
        return new RawPeer(new AgentXConnection(new NetworkStream(socket, ownsSocket: true), "raw peer"));
    }

    private async Task ReadAsync()
    {
        try
        {
            await foreach (AgentXPdu pdu in Connection.ReadAsync(_stop.Token)) await Inbox.Writer.WriteAsync(pdu);
        }
        catch (Exception ended) when (ended is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
            // The connection ended.
        }
        finally
        {
            Inbox.Writer.TryComplete();
        }
    }

    public AgentXHeader Header(AgentXPduType type, AgentXFlags flags = AgentXFlags.NetworkByteOrder, uint transaction = 0)
        => new(type, flags, Session, transaction, Connection.NextPacketId());

    public async Task<AgentXResponse> OpenAsync(byte timeout = 0, string description = "raw peer")
    {
        AgentXResponse answer = await Connection.OpenAsync(
            new AgentXOpen(Header(AgentXPduType.Open), timeout, Oid.Parse("1.3.6.1.4.1.99999.42"), description), TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None);
        Session = answer.Header.SessionId;
        return answer;
    }

    public Task<AgentXResponse> AskAsync(AgentXPdu pdu) => Connection.RequestAsync(pdu, TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None);

    public Task<AgentXResponse> RegisterAsync(string subtree, byte priority = 127, byte timeout = 0)
        => AskAsync(new AgentXRegister(Header(AgentXPduType.Register), timeout, priority, 0, Oid.Parse(subtree), 0));

    /// <summary>The next PDU the master sends, within a few seconds.</summary>
    public async Task<AgentXPdu> NextAsync()
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await Inbox.Reader.ReadAsync(patience.Token);
    }

    /// <summary>Answer what the master asked, as a subagent does (§7.2.2).</summary>
    public ValueTask AnswerAsync(AgentXPdu asked, ushort error = 0, ushort index = 0, IReadOnlyList<Varbind>? varbinds = null)
        => Connection.SendAsync(new AgentXResponse(asked.Header.Answer(), 0, error, index, varbinds ?? []), CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await Connection.DisposeAsync();
        await _reading;
        _stop.Dispose();
    }
}
