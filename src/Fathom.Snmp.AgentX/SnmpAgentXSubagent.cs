// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.Retry;

namespace Fathom;

/// <summary>
/// <b>An AgentX subagent</b> (RFC 2741): an <see cref="ISnmpAgent"/> served into another master — snmpd, a vendor's agent,
/// another Fathom — as subtrees of that master's tree. It connects, opens a session, registers its subtrees, and answers
/// what the master dispatches to it exactly as the agent answers over UDP; it is also the way the agent's notifications
/// reach the master's managers, as an <see cref="ISnmpNotificationSender"/>: <c>subagent.Trap(oid)…SendAsync()</c>.
/// </summary>
/// <remarks>
/// <para>
/// A hosted service. A master that is not there yet, refuses the session, or goes away is tried again, the wait starting at
/// a second and doubling with jitter up to <see cref="SnmpAgentXSubagentOptions.MaxReconnectDelay"/> — Polly's retry, as
/// the rest of Fathom waits — and the subtrees are registered again on every new session, since a master keeps nothing for
/// a session that closed (§7.1.8). A master that stopped answering without closing the connection is found by the Ping
/// it is sent every <see cref="SnmpAgentXSubagentOptions.PingInterval"/>.
/// </para>
/// <para>
/// The master has already decided who may reach these objects — AgentX carries no principal — so the agent is asked as a
/// principal it has vetted, with every object writable that its MIB says is: a SET the master sends is made, or refused
/// for what the object is, never for who asked.
/// </para>
/// </remarks>
public sealed class SnmpAgentXSubagent : BackgroundService, ISnmpNotificationSender
{
    // What the options say, resolved once and replaced whole when the config changes them (Follow): the session in
    // progress is ended, and the next one is opened from the words then in force.
    private sealed record Words(SnmpAgentXSubagentOptions Options, EndPoint Master, string Described, IReadOnlyList<Oid> Subtrees, string Context, Oid ObjectId, string Text);

    private Words _words;
    private CancellationTokenSource? _alive;
    private readonly ILogger _logger;
    private AgentXAgentResponder _responder;
    private readonly SnmpMessage _template = new() { Version = SnmpVersion.V2c, Community = "agentx", Pdu = new Pdu { Type = PduType.GetRequest } };
    private readonly AgentXTelemetry _telemetry;
    private Session? _session;

    // What the master has, while it has it: the connection, the session it assigned, what it accepted, and the SET
    // transactions whose TestSet this session successfully began. The latter keeps later phases from being authorized
    // by a transaction number left by another session.
    private sealed record Session(AgentXConnection Connection, uint Id, IReadOnlyList<Oid> Registered, Words From)
    {
        public string Context => From.Context;
        public ConcurrentDictionary<uint, string> Writes { get; } = new();
    }

    /// <summary>A subagent serving <paramref name="agent"/> into the master <paramref name="options"/> names.</summary>
    /// <param name="name">What to call it, in its log and its description.</param>
    /// <param name="agent">What it serves.</param>
    /// <param name="options">Where the master is, and what to register with it.</param>
    /// <param name="mib">How the subtrees and object id the options name are resolved; the default MIB when <see langword="null"/>.</param>
    /// <param name="timeProvider">The clock its waits run on; the system clock when <see langword="null"/>.</param>
    /// <param name="loggerFactory">Where it logs; nowhere when <see langword="null"/>.</param>
    /// <param name="meterFactory">Where it counts the sessions it opens (<see cref="SnmpAgentXTelemetryNames.Opened"/>); the package's own meter when <see langword="null"/>.</param>
    /// <exception cref="ArgumentException">The options name a subtree or object id the MIB cannot resolve, no subtree at all, or a non-local unauthenticated master.</exception>
    /// <exception cref="FormatException">The master's address is not one AgentX reaches.</exception>
    public SnmpAgentXSubagent(string name, ISnmpAgent agent, SnmpAgentXSubagentOptions options, SnmpMib? mib = null, TimeProvider? timeProvider = null, ILoggerFactory? loggerFactory = null, IMeterFactory? meterFactory = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(options);
        Name = name;
        Time = timeProvider ?? TimeProvider.System;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger(AgentXLog.SubagentCategory(name));
        _words = Read(name, options, mib ?? SnmpMib.Default);
        _responder = new AgentXAgentResponder(agent);
        _telemetry = AgentXTelemetry.Of(meterFactory);
    }

    private Words Said => Volatile.Read(ref _words);

    private static Words Read(string name, SnmpAgentXSubagentOptions options, SnmpMib mib)
    {
        EndPoint master = AgentXEndpoint.Parse(options.Master ?? AgentXEndpoint.Default);
        if (!AgentXEndpoint.Local(master))
            throw new ArgumentException($"subagent '{name}' cannot connect to non-local AgentX master '{AgentXEndpoint.Describe(master)}': AgentX has no authenticated remote transport", nameof(options));
        IReadOnlyList<Oid> subtrees = options.Subtrees.Count > 0
            ? [.. options.Subtrees.Select(subtree => Resolve(mib, subtree, $"Fathom:AgentX:Subagents:{name}:Subtrees"))]
            : throw new ArgumentException($"subagent '{name}' registers no subtree, and would serve nothing: name one at Fathom:AgentX:Subagents:{name}:Subtrees", nameof(options));
        Oid objectId = options.ObjectId is { Length: > 0 } id ? Resolve(mib, id, $"Fathom:AgentX:Subagents:{name}:ObjectId") : default;
        string text = string.Join('\n', options.Master, string.Join(',', options.Subtrees), options.Priority, options.Context, options.Serves, options.Description,
            options.ObjectId, options.Timeout, options.PingInterval, options.MaxReconnectDelay);
        return new Words(options, master, AgentXEndpoint.Describe(master), subtrees, options.Context ?? string.Empty, objectId, text);
    }

    /// <summary>
    /// Take the words the config now says. The same words change nothing; changed ones end the session in progress,
    /// and the next is opened from them: at the master they name, registering the subtrees they name.
    /// </summary>
    /// <param name="options">The subagent's options as they stand.</param>
    /// <param name="mib">The MIB its names resolve against; the built-in one when <see langword="null"/>.</param>
    /// <param name="serves">Makes the agent the changed words say it serves from; the agent in use stays when <see langword="null"/>.</param>
    /// <returns>Whether the words changed.</returns>
    /// <exception cref="ArgumentException">The words name no subtree, or a name the MIB does not know; the words in force stay in force.</exception>
    internal bool Follow(SnmpAgentXSubagentOptions options, SnmpMib? mib = null, Func<ISnmpAgent>? serves = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Words was = Said, next = Read(Name, options, mib ?? SnmpMib.Default);
        if (next.Text == was.Text) return false;
        if (serves is not null && next.Options.Serves != was.Options.Serves) _responder = new AgentXAgentResponder(serves());
        Volatile.Write(ref _words, next);
        try
        {
            Volatile.Read(ref _alive)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The session ended by itself as the words changed: the next one reads them.
        }
        return true;
    }

    internal static Oid Resolve(SnmpMib mib, string name, string where)
        => mib.TryResolve(name, out Oid oid) && oid.Length > 0
            ? oid
            : throw new ArgumentException($"{where}: '{name}' is neither an OID nor a name the MIB knows");

    /// <summary>Its name.</summary>
    public string Name { get; }

    /// <summary>The master, as the destination its notifications go to.</summary>
    public SnmpTarget Target => new() { EndPoint = Said.Master, Name = $"agentx:{Name}" };

    /// <summary>The session the master assigned it; <see langword="null"/> while it has none.</summary>
    public uint? SessionId => Volatile.Read(ref _session)?.Id;

    /// <summary>The subtrees the master accepted in the current session; empty while it has none.</summary>
    public IReadOnlyList<Oid> Registered => Volatile.Read(ref _session)?.Registered ?? [];

    internal TimeProvider Time { get; }

    /// <summary>
    /// The builder its reconnection backoff is built from: the container's, so Polly's telemetry reaches the host's logging
    /// and meter (<c>pipeline.name</c> is <c>fathom.agentx.&lt;name&gt;</c>), as the channels' pipelines do; a bare one on
    /// <see cref="Time"/> without a container.
    /// </summary>
    internal ResiliencePipelineBuilder? Resilience { get; init; }

    /// <summary>The subtrees it registers, as its options named them.</summary>
    internal IReadOnlyList<Oid> Subtrees => Said.Subtrees;

    /// <summary>The master's address, as the endpoint grammar spells it.</summary>
    internal string MasterAddress => Said.Described;

    // How long the master has to answer what this side asks of it: an Open, a Register, a Ping, a Notify.
    private static readonly TimeSpan Answering = TimeSpan.FromSeconds(5);

    /// <inheritdoc/>
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();     // what it answers belongs to no one who started it
        return SessionsAsync(stoppingToken);
    }

    private async Task SessionsAsync(CancellationToken stoppingToken)
    {
        ResiliencePipelineBuilder builder = Resilience ?? new ResiliencePipelineBuilder { TimeProvider = Time };
        builder.Name = $"fathom.agentx.{Name}";
        ResiliencePipeline reconnecting = builder
            .AddRetry(new RetryStrategyOptions
            {
                Name = "agentx-reconnect",
                ShouldHandle = new PredicateBuilder().Handle<Exception>(failure => failure is not OperationCanceledException),
                MaxRetryAttempts = int.MaxValue,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = TimeSpan.FromSeconds(1),
                MaxDelay = Said.Options.MaxReconnectDelay > TimeSpan.Zero ? Said.Options.MaxReconnectDelay : TimeSpan.FromMinutes(1),
                OnRetry = arguments =>
                {
                    _logger.SubagentDisconnected(arguments.Outcome.Exception, Name, Said.Described, arguments.RetryDelay);
                    return default;
                },
            })
            .Build();

        try
        {
            // One session after another: the backoff covers reaching the master, and starts again from a second each
            // time a session that was working ends.
            while (!stoppingToken.IsCancellationRequested)
            {
                (Session session, Task serving) = await reconnecting.ExecuteAsync(ConnectAsync, stoppingToken).ConfigureAwait(false);
                using var alive = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                Volatile.Write(ref _alive, alive);
                if (!ReferenceEquals(session.From, Said)) await alive.CancelAsync().ConfigureAwait(false);   // the words changed while it opened
                Task pinging = KeepAliveAsync(session, alive.Token);
                try
                {
                    // The session lasts until the master ends it, the connection breaks, or a Ping goes unanswered.
                    await Task.WhenAny(serving, pinging).ConfigureAwait(false);
                }
                finally
                {
                    Volatile.Write(ref _alive, null);
                    // Ended by changed words, not by the master or the host: the master is told, as a stop tells it.
                    if (alive.IsCancellationRequested && !stoppingToken.IsCancellationRequested) await CloseAsync(session, stoppingToken).ConfigureAwait(false);
                    Volatile.Write(ref _session, null);
                    await alive.CancelAsync().ConfigureAwait(false);
                    await session.Connection.DisposeAsync().ConfigureAwait(false);
                    await serving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await pinging.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
    }

    /// <summary>Close the session with <c>reasonShutdown</c>, as a subagent leaving tells its master (§6.2.2), then stop.</summary>
    /// <param name="cancellationToken">Abandons the graceful part of the stop.</param>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _session) is { } session) await CloseAsync(session, cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask CloseAsync(Session session, CancellationToken cancellationToken)
    {
        try
        {
            await session.Connection.SendAsync(new AgentXClose(Header(session, AgentXPduType.Close), AgentXCloseReason.Shutdown), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception gone) when (gone is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // A master that cannot be told is gone already.
        }
    }

    private static AgentXHeader Header(Session session, AgentXPduType type)
        => new(type, AgentXFlags.NetworkByteOrder, session.Id, 0, session.Connection.NextPacketId());

    private static AgentXHeader Header(AgentXConnection connection, uint session, AgentXPduType type)
        => new(type, AgentXFlags.NetworkByteOrder, session, 0, connection.NextPacketId());

    /// <summary>Reach the master, open a session, and register every subtree: the session, and the task answering on it.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the connection is handed to the session returned, which the session loop disposes; a failure disposes it here")]
    private async ValueTask<(Session, Task)> ConnectAsync(CancellationToken cancellationToken)
    {
        // One session is opened from one saying of the words: a change while it opens ends it once it is open.
        Words said = Said;
        Socket socket = await AgentXEndpoint.ConnectAsync(said.Master, cancellationToken).ConfigureAwait(false);
        var connection = new AgentXConnection(new NetworkStream(socket, ownsSocket: true), said.Described);
        Task serving = Task.CompletedTask;
        try
        {
            var assigned = new System.Runtime.CompilerServices.StrongBox<Session?>();
            serving = ServeAsync(connection, assigned, cancellationToken);

            var open = new AgentXOpen(
                new AgentXHeader(AgentXPduType.Open, AgentXFlags.NetworkByteOrder, 0, 0, connection.NextPacketId()),
                (byte)Math.Clamp((int)Math.Round((said.Options.Timeout ?? TimeSpan.Zero).TotalSeconds), 0, byte.MaxValue),
                said.ObjectId,
                said.Options.Description ?? $"Fathom subagent '{Name}'");
            AgentXResponse answer = await connection.OpenAsync(open, Answering, Time, cancellationToken).ConfigureAwait(false);
            if (!answer.Succeeded)
            {
                string refusal = Refusal(answer.Error);
                _logger.SubagentOpenRefused(Name, said.Described, refusal);
                throw new IOException($"the master at {said.Described} refused the session: {refusal}");
            }
            uint id = answer.Header.SessionId;

            var registered = new List<Oid>(said.Subtrees.Count);
            foreach (Oid subtree in said.Subtrees)
            {
                var register = new AgentXRegister(Header(connection, id, AgentXPduType.Register), 0, (byte)Math.Clamp(said.Options.Priority, 1, byte.MaxValue), 0, subtree, 0)
                {
                    Context = said.Context is { Length: > 0 } context ? context : null,
                };
                AgentXResponse registering = await connection.RequestAsync(register, Answering, Time, cancellationToken).ConfigureAwait(false);
                if (registering.Succeeded) registered.Add(subtree);
                else _logger.SubagentRefused(Name, subtree.ToString(), said.Context, said.Options.Priority, Refusal(registering.Error));
            }
            var session = new Session(connection, id, [.. registered], said);
            Volatile.Write(ref assigned.Value, session);
            Volatile.Write(ref _session, session);
            _telemetry.Opened(Name);
            _logger.SubagentOpened(Name, id, said.Described, registered.Count, said.Subtrees.Count);
            return (session, serving);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            await serving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
    }

    private static string Refusal(ushort error) => error < 256
        ? ((SnmpErrorStatus)error).RfcName
        : SnmpAgentXMaster.Describe((AgentXError)error);

    /// <summary>
    /// What the master sends, answered in order (§7.2.2): a request it dispatches is answered from the agent; its Close
    /// ends the session; anything for another session is <c>notOpen</c>.
    /// </summary>
    private async Task ServeAsync(AgentXConnection connection, System.Runtime.CompilerServices.StrongBox<Session?> assigned, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (AgentXPdu pdu in connection.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Session? session = Volatile.Read(ref assigned.Value);
                AgentXHeader header = pdu.Header;
                if (pdu is AgentXClose close && session is not null && header.SessionId == session.Id)
                {
                    if (_logger.IsEnabled(LogLevel.Information)) _logger.SubagentClosedByMaster(Name, header.SessionId, SnmpAgentXMaster.Describe(close.Reason));
                    return;
                }
                AgentXResponse? answer = pdu switch
                {
                    AgentXUnparsable => AgentXResponse.Failed(header, 0, AgentXError.ParseError),
                    _ when session is null || header.SessionId != session.Id => AgentXResponse.Failed(header, 0, AgentXError.NotOpen),
                    _ => await AnswerAsync(session, pdu, cancellationToken).ConfigureAwait(false),
                };
                if (answer is not null) await connection.SendAsync(answer, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ended) when (ended is IOException or SocketException or ObjectDisposedException or InvalidDataException
            || (ended is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // The connection is over; the session loop reconnects.
        }
    }

    private async ValueTask<AgentXResponse?> AnswerAsync(Session session, AgentXPdu pdu, CancellationToken cancellationToken)
    {
        AgentXHeader header = pdu.Header;
        using Activity? activity = AgentXTelemetry.Answering(Name, header.Type);
        if (Refused(session, pdu) is { } refused)
            return header.Type == AgentXPduType.CleanupSet ? null : AgentXResponse.Failed(header, 0, refused.Error, refused.Index);

        pdu = Constrained(session, pdu);
        var request = new AgentXRequest(header.TransactionId, pdu.ContextName, _template, Vetted(session, pdu.ContextName), Answering);
        try
        {
            AgentXAnswer? answer = pdu switch
            {
                AgentXGet { Header.Type: AgentXPduType.Get } get => await _responder.GetAsync(request, get.Ranges, cancellationToken).ConfigureAwait(false),
                AgentXGet next => await _responder.GetNextAsync(request, next.Ranges, cancellationToken).ConfigureAwait(false),
                AgentXGetBulk bulk => await _responder.GetBulkAsync(request, bulk.NonRepeaters, bulk.MaxRepetitions, bulk.Ranges, cancellationToken).ConfigureAwait(false),
                AgentXVarbinds { Header.Type: AgentXPduType.TestSet } test => await _responder.TestSetAsync(request, test.Varbinds, cancellationToken).ConfigureAwait(false),
                AgentXBare { Header.Type: AgentXPduType.CommitSet } => await _responder.CommitSetAsync(request, cancellationToken).ConfigureAwait(false),
                AgentXBare { Header.Type: AgentXPduType.UndoSet } => await _responder.UndoSetAsync(request, cancellationToken).ConfigureAwait(false),
                AgentXBare { Header.Type: AgentXPduType.CleanupSet } => await CleanupAsync(request, cancellationToken).ConfigureAwait(false),
                _ => AgentXAnswer.Failed((SnmpErrorStatus)(ushort)AgentXError.ProcessingError, 0),
            };
            if (pdu is AgentXVarbinds { Header.Type: AgentXPduType.TestSet })
            {
                if (answer is { Succeeded: true }) session.Writes[header.TransactionId] = pdu.ContextName;
                else session.Writes.TryRemove(header.TransactionId, out _);
            }
            else if (header.Type is AgentXPduType.UndoSet or AgentXPduType.CleanupSet)
            {
                session.Writes.TryRemove(header.TransactionId, out _);
            }
            if (pdu.Header.Type == AgentXPduType.CleanupSet) return null;                  // §7.2.4.4: no Response
            AgentXAnswer given = answer ?? AgentXAnswer.Failed(SnmpErrorStatus.GenErr, 1);
            if (!given.Succeeded) activity?.SetTag(FathomTelemetryNames.TagErrorType, given.Status.RfcName);
            return new AgentXResponse(header.Answer(), 0, (ushort)given.Status, (ushort)given.Index, given.Succeeded ? given.Varbinds : []);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            if (header.Type == AgentXPduType.TestSet) session.Writes.TryRemove(header.TransactionId, out _);
            activity.Fail(failure);
            _logger.SubagentAnswerFailed(failure, Name, header.Type);
            return pdu.Header.Type == AgentXPduType.CleanupSet ? null : AgentXResponse.Failed(header, 0, (AgentXError)(ushort)SnmpErrorStatus.GenErr, 1);
        }
    }

    private async ValueTask<AgentXAnswer?> CleanupAsync(AgentXRequest request, CancellationToken cancellationToken)
    {
        await _responder.CleanupSetAsync(request, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private static (AgentXError Error, int Index)? Refused(Session session, AgentXPdu pdu)
    {
        if (!string.Equals(pdu.ContextName, session.Context, StringComparison.Ordinal)) return (AgentXError.UnsupportedContext, 0);

        int outside = pdu switch
        {
            AgentXGet { Header.Type: AgentXPduType.Get } get => FirstOutside(session, get.Ranges.Select(range => range.Start)),
            AgentXGet next => FirstOutside(session, next.Ranges),
            AgentXGetBulk bulk => FirstOutside(session, bulk.Ranges),
            AgentXVarbinds { Header.Type: AgentXPduType.TestSet } test => FirstOutside(session, test.Varbinds.Select(varbind => varbind.Oid)),
            AgentXBare { Header.Type: AgentXPduType.CommitSet or AgentXPduType.UndoSet or AgentXPduType.CleanupSet }
                when !session.Writes.TryGetValue(pdu.Header.TransactionId, out string? context)
                    || !string.Equals(context, pdu.ContextName, StringComparison.Ordinal) => 0,
            _ => -1,
        };
        return outside >= 0 ? (AgentXError.RequestDenied, outside + 1) : null;
    }

    private static int FirstOutside(Session session, IEnumerable<Oid> oids)
    {
        int index = 0;
        foreach (Oid oid in oids)
        {
            if (!Within(session, oid)) return index;
            index++;
        }
        return -1;
    }

    private static int FirstOutside(Session session, IEnumerable<AgentXSearchRange> ranges)
    {
        int index = 0;
        foreach (AgentXSearchRange range in ranges)
        {
            if (!Within(session, range)) return index;
            index++;
        }
        return -1;
    }

    private static bool Within(Session session, Oid oid)
        => session.Registered.Any(oid.StartsWith);

    private static bool Within(Session session, AgentXSearchRange range)
    {
        if (range.Bounded && range.End <= range.Start) return false;
        foreach (Oid subtree in session.Registered)
        {
            if (!range.Start.StartsWith(subtree)) continue;
            Oid end = AgentXPartition.After(subtree);
            if (!range.Bounded || end.Length == 0 || range.End <= end) return true;
        }
        return false;
    }

    // An unbounded search is valid AgentX input, but the served agent must still receive the accepted registration's
    // edge as its bound. This also confines a custom ISnmpAgent that does not itself apply SnmpRequestContext.ReadView.
    private static AgentXPdu Constrained(Session session, AgentXPdu pdu) => pdu switch
    {
        AgentXGet { Header.Type: AgentXPduType.GetNext } next => next with { Ranges = [.. next.Ranges.Select(range => Constrained(session, range))] },
        AgentXGetBulk bulk => bulk with { Ranges = [.. bulk.Ranges.Select(range => Constrained(session, range))] },
        _ => pdu,
    };

    private static AgentXSearchRange Constrained(Session session, AgentXSearchRange range)
    {
        if (range.Bounded) return range;
        Oid end = default;
        foreach (Oid subtree in session.Registered)
        {
            if (!range.Start.StartsWith(subtree)) continue;
            Oid candidate = AgentXPartition.After(subtree);
            if (candidate.Length == 0) return range;
            if (end.Length == 0 || candidate > end) end = candidate;
        }
        return end.Length > 0 ? range with { End = end } : range;
    }

    // AgentX carries no principal, so a local master is accepted only for the context and successfully registered OIDs
    // this session owns. The views are a second boundary beneath the PDU checks above.
    private static SnmpRequestContext Vetted(Session session, string context) => new()
    {
        SecurityModel = 2,
        SecurityName = "agentx",
        ContextName = context,
        PrincipalVetted = true,
        ReadView = oid => Within(session, oid),
        WriteView = oid => Within(session, oid),
    };

    /// <summary>Ping the master every interval (§7.1.11); a Ping that goes unanswered ends the session, and the loop reconnects.</summary>
    private async Task KeepAliveAsync(Session session, CancellationToken cancellationToken)
    {
        if (Said.Options.PingInterval <= TimeSpan.Zero)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, Time, cancellationToken).ConfigureAwait(false);
            return;
        }
        using var ticks = new PeriodicTimer(Said.Options.PingInterval, Time);
        try
        {
            while (await ticks.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var ping = new AgentXBare(Header(session, AgentXPduType.Ping)) { Context = session.Context is { Length: > 0 } context ? context : null };
                AgentXResponse pong = await session.Connection.RequestAsync(ping, Answering, Time, cancellationToken).ConfigureAwait(false);
                if (pong.Error == (ushort)AgentXError.NotOpen) return;                    // the master no longer knows the session
            }
        }
        catch (Exception unanswered) when (unanswered is TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            // The master is connected and silent: the session is over, and the loop reconnects (and says so).
            _logger.SubagentDisconnected(unanswered, Name, Said.Described, TimeSpan.Zero);
        }
        catch (Exception ended) when (ended is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The session ended under the Ping; the loop has already noticed.
        }
    }

    /// <summary>
    /// Send a notification through the master (§6.2.10): its <c>sysUpTime.0</c> and <c>snmpTrapOID.0</c>, then its payload.
    /// The master sends it on to its managers; <see langword="true"/> when the master accepted it, <see langword="false"/>
    /// when there is no session or the master refused it. A trap and an inform are the same to AgentX: how the manager
    /// is notified is the master's configuration.
    /// </summary>
    /// <param name="notification">The notification.</param>
    /// <param name="cancellationToken">Abandons the wait for the master's answer.</param>
    public async Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (Volatile.Read(ref _session) is not { } session) return false;

        using Activity? activity = AgentXTelemetry.Notifying(Name, notification.TrapOid);
        var varbinds = new List<Varbind>(notification.Varbinds.Count + 2);
        if (notification.Uptime > TimeSpan.Zero)
            varbinds.Add(new Varbind(SnmpAgentXMaster.SysUpTime0, SnmpValue.TimeTicks(unchecked((uint)(notification.Uptime.Ticks / TimeSpan.TicksPerMillisecond / 10)))));
        varbinds.Add(new Varbind(SnmpAgentXMaster.SnmpTrapOid0, SnmpValue.ObjectIdentifier(notification.TrapOid)));
        varbinds.AddRange(notification.Varbinds);
        var notify = new AgentXVarbinds(Header(session, AgentXPduType.Notify), varbinds) { Context = session.Context is { Length: > 0 } context ? context : null };
        try
        {
            AgentXResponse answer = await session.Connection.RequestAsync(notify, Answering, Time, cancellationToken).ConfigureAwait(false);
            if (answer.Succeeded) return true;
            string refusal = Refusal(answer.Error);
            _logger.SubagentNotifyRefused(Name, refusal);
            activity?.SetStatus(ActivityStatusCode.Error, $"the master refused it: {refusal}");
            return false;
        }
        catch (Exception unsent) when (unsent is TimeoutException or IOException or SocketException or ObjectDisposedException)
        {
            activity.Fail(unsent);
            return false;
        }
    }
}
