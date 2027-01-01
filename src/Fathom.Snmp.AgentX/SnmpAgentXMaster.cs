// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>An AgentX session a subagent holds with the master, as the AgentX MIB's <c>agentxSessionTable</c> describes it (RFC 2742).</summary>
/// <param name="Id">The session's id (<c>h.sessionID</c>, <c>agentxSessionIndex</c>).</param>
/// <param name="Connection">The transport connection it is on (<c>agentxConnIndex</c>).</param>
/// <param name="Remote">The peer, as the endpoint grammar spells it.</param>
/// <param name="ObjectId">The object the subagent identified itself by (<c>o.id</c>); empty when it gave none.</param>
/// <param name="Description">How the subagent describes itself (<c>o.descr</c>).</param>
/// <param name="Timeout">How long it asked the master to wait for it; <see langword="null"/> for the master's default.</param>
/// <param name="Opened">The master's sysUpTime when it opened, in hundredths of a second.</param>
public sealed record SnmpAgentXSession(uint Id, uint Connection, string Remote, Oid ObjectId, string Description, TimeSpan? Timeout, uint Opened);

/// <summary>A region a session registered, as the AgentX MIB's <c>agentxRegistrationTable</c> describes it (RFC 2742).</summary>
/// <param name="Session">The session that registered it.</param>
/// <param name="Index">The registration's id (<c>agentxRegIndex</c>).</param>
/// <param name="Context">Its context; empty for the default one.</param>
/// <param name="Subtree">Its subtree (<c>agentxRegStart</c>).</param>
/// <param name="Priority">Its priority; the lower value wins between registrations of the same subtree.</param>
/// <param name="RangeSubid">The sub-identifier its range replaces, 1-based; 0 for no range.</param>
/// <param name="UpperBound">The range's last value; 0 for no range.</param>
/// <param name="Timeout">How long the master waits for answers in it; <see langword="null"/> for the session's.</param>
/// <param name="Instance">Whether it names a fully qualified instance.</param>
public sealed record SnmpAgentXRegistration(uint Session, uint Index, string Context, Oid Subtree, int Priority, int RangeSubid, uint UpperBound, TimeSpan? Timeout, bool Instance);

/// <summary>
/// <b>An AgentX master</b> (RFC 2741): it listens for subagents, holds their sessions and what they register, and
/// extends an agent's tree with their subtrees — so a request to that agent is answered from its own objects and
/// from every subagent's, each object by whoever is authoritative for it. net-snmp's <c>master agentx</c>, in Fathom.
/// </summary>
/// <remarks>
/// <para>
/// A hosted service: started with the host, it binds where <see cref="SnmpAgentXMasterOptions.Listen"/> says —
/// at start, so a socket that cannot be bound stops the host rather than a log line saying so later — and accepts
/// subagents until the host stops, when every session is closed with <c>reasonShutdown</c>. The agent it extends is
/// the one <see cref="SnmpAgentXMasterOptions.Agent"/> names; it is an <see cref="ISnmpAgentExtension"/>, so the agent
/// host applies it beneath the agent's decorators and the agent's access control covers every subagent's objects.
/// </para>
/// <para>
/// It serves objects of its own: the AgentX MIB (RFC 2742) in the default context — the connections, sessions and
/// registrations, so <c>snmpwalk … agentxSessionTable</c> says which subagents are attached, and setting a session's
/// <c>agentxSessionAdminStatus</c> to <c>down</c> closes it — and, in a context where a subagent advertised
/// capabilities, sysORTable and sysORLastChange, built from what the subagents advertised.
/// </para>
/// </remarks>
public sealed class SnmpAgentXMaster : BackgroundService, ISnmpAgentExtension
{
    // The words in force: replaced whole when the config changes them (Follow). A limit or a timeout is read where
    // it is applied, so it holds from the next connection, session or registration.
    private volatile SnmpAgentXMasterOptions _options;
    private readonly ILogger _logger;
    private readonly long _started;
    private readonly ConcurrentDictionary<uint, AgentXMasterSession> _sessions = new();
    private readonly ConcurrentDictionary<uint, AgentXMasterConnection> _connections = new();
    private readonly List<(Socket Socket, EndPoint Endpoint, string Address)> _listeners = [];
    // The listeners a change of Listen closed: their accept loops end quietly, as a stopping master's do.
    private readonly HashSet<Socket> _retired = [];
    private readonly List<Task> _accepting = [];
    private CancellationToken _serving;
    private bool _running;
    private readonly List<ChannelWriter<SnmpNotification>> _readers = [];
    private readonly Lock _listening = new();
    private readonly Lock _reading = new();
    private readonly SemaphoreSlim _sets = new(1, 1);
    private readonly AgentXOwnObjects _own;
    private volatile bool _stopping;
    private int _sessionIds;
    private int _connectionIds;
    private int _transactions;

    /// <summary>A master configured by <paramref name="options"/>.</summary>
    /// <param name="options">Where it listens, how long it waits, which agent it extends.</param>
    /// <param name="timeProvider">The clock its sysUpTime and its timeouts run on; the system clock when <see langword="null"/>.</param>
    /// <param name="loggerFactory">Where it logs; nowhere when <see langword="null"/>.</param>
    /// <param name="meterFactory">
    /// Where it measures (<see cref="SnmpAgentXTelemetryNames"/>); the package's own meter when <see langword="null"/>. A host's container
    /// supplies its own.
    /// </param>
    public SnmpAgentXMaster(SnmpAgentXMasterOptions options, TimeProvider? timeProvider = null, ILoggerFactory? loggerFactory = null, IMeterFactory? meterFactory = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxConnections < 1) throw new ArgumentOutOfRangeException(nameof(options), options.MaxConnections, "Fathom:AgentX:Master:MaxConnections must be at least 1");
        if (options.MaxSessionsPerConnection < 1) throw new ArgumentOutOfRangeException(nameof(options), options.MaxSessionsPerConnection, "Fathom:AgentX:Master:MaxSessionsPerConnection must be at least 1");
        if (options.MaxRegistrationsPerSession < 1) throw new ArgumentOutOfRangeException(nameof(options), options.MaxRegistrationsPerSession, "Fathom:AgentX:Master:MaxRegistrationsPerSession must be at least 1");
        if (options.OpenTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), options.OpenTimeout, "Fathom:AgentX:Master:OpenTimeout must be more than nothing");
        _options = options;
        Time = timeProvider ?? TimeProvider.System;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger(AgentXLog.MasterCategory);
        _started = Time.GetTimestamp();
        Registry = new AgentXRegistry(() => SysUpTime);
        _own = new AgentXOwnObjects(this);
        Registry.Own(_own.Regions);

        Telemetry = AgentXTelemetry.Of(meterFactory);
    }

    /// <summary>What it says of itself.</summary>
    internal AgentXTelemetry Telemetry { get; }

    /// <summary>How long accepting pauses when the operating system refuses a connection.</summary>
    private static readonly TimeSpan AcceptBackOff = TimeSpan.FromMilliseconds(100);

    internal TimeProvider Time { get; }

    internal AgentXRegistry Registry { get; }

    internal ILogger Logger => _logger;

    internal TimeSpan DefaultTimeout => TimeSpan.FromSeconds(Math.Clamp((int)Math.Round(_options.Timeout.TotalSeconds), 1, byte.MaxValue));

    internal SemaphoreSlim Sets => _sets;

    /// <summary>The master's sysUpTime, in hundredths of a second since it started: what its responses carry (§6.2.16).</summary>
    internal uint SysUpTime => unchecked((uint)(Time.GetElapsedTime(_started).Ticks / TimeSpan.TicksPerMillisecond / 10));

    internal uint NextTransaction() => unchecked((uint)Interlocked.Increment(ref _transactions));

    internal uint ConnectionsChanged { get; private set; }

    internal uint SessionsChanged { get; private set; }

    /// <summary>The name of the agent it extends; any agent it is handed, when the options name none.</summary>
    public string? Agent => _options.Agent;

    /// <summary>Where it is listening, with the ports the system chose for any given as 0 — empty until it has started.</summary>
    public IReadOnlyList<EndPoint> Endpoints
    {
        get
        {
            lock (_listening) return [.. _listeners.Select(listener => listener.Socket.LocalEndPoint ?? listener.Endpoint)];
        }
    }

    /// <summary>The sessions open now.</summary>
    public IReadOnlyList<SnmpAgentXSession> Sessions
        => [.. _sessions.Values.OrderBy(session => session.Id).Select(session => session.Describe())];

    /// <summary>The registrations in force now, in the order they were made.</summary>
    public IReadOnlyList<SnmpAgentXRegistration> Registrations
        => [.. Registry.Regions().OrderBy(region => region.Order).Select(region => new SnmpAgentXRegistration(
            region.Session!.Id, region.Index, region.Context, region.Subtree, region.Priority, region.RangeSubid, region.UpperBound,
            region.Timeout == 0 ? null : TimeSpan.FromSeconds(region.Timeout), region.Instance))];

    /// <summary>
    /// The notifications subagents send (RFC 2741 §7.1.10), from now until <paramref name="cancellationToken"/> — the
    /// master's events, to react to with LINQ: <c>await foreach (var trap in master.ReadNotificationsAsync().Where(…))</c>.
    /// Each reader has every notification; a reader more than a thousand behind loses the oldest.
    /// </summary>
    /// <param name="cancellationToken">Ends the reading.</param>
    public async IAsyncEnumerable<SnmpNotification> ReadNotificationsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateBounded<SnmpNotification>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        lock (_reading) _readers.Add(channel.Writer);
        try
        {
            await foreach (SnmpNotification notification in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return notification;
        }
        finally
        {
            lock (_reading) _readers.Remove(channel.Writer);
        }
    }

    /// <summary>
    /// <paramref name="served"/>, its tree extended by the subagents' subtrees — what the agent host does with the agent
    /// <see cref="Agent"/> names; called directly, the agent to hand a listener.
    /// </summary>
    /// <param name="served">What the agent serves of its own.</param>
    public ISnmpAgent Extend(ISnmpAgent served)
    {
        ArgumentNullException.ThrowIfNull(served);
        return new AgentXMasterAgent(served, this);
    }

    /// <inheritdoc/>
    ISnmpAgent ISnmpAgentExtension.Extend(string name, ISnmpAgent served)
        => _options.Agent is null || string.Equals(_options.Agent, name, StringComparison.OrdinalIgnoreCase) ? Extend(served) : served;

    /// <summary>Bind every endpoint it listens on, then accept subagents on them until the host stops.</summary>
    /// <param name="cancellationToken">Abandons the start.</param>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        SnmpAgentXMasterOptions options = _options;
        UnixFileMode mode = Permissions(options.SocketPermissions);
        lock (_listening)
        {
            try
            {
                foreach (string address in Listening(options)) Open(address, mode, options);
            }
            catch
            {
                CloseListeners();
                throw;
            }
        }
        return base.StartAsync(cancellationToken);
    }

    private static IEnumerable<string> Listening(SnmpAgentXMasterOptions options) => options.Listen.Count > 0 ? options.Listen : [AgentXEndpoint.Default];

    // Under the listeners' lock.
    private Socket Open(string address, UnixFileMode mode, SnmpAgentXMasterOptions options)
    {
        EndPoint endpoint = AgentXEndpoint.Parse(address);
        Socket socket = AgentXEndpoint.Listen(endpoint, mode);
        _listeners.Add((socket, endpoint, address));
        string described = AgentXEndpoint.Describe(socket.LocalEndPoint ?? endpoint);
        _logger.Listening(options.Agent ?? "*", described);
        if (!AgentXEndpoint.Local(endpoint)) _logger.ListeningBeyondHost(described);
        return socket;
    }

    /// <summary>
    /// Take the words the config now says. Its limits and timeouts hold from the next connection, session or
    /// registration; an address it stops naming is closed and one it starts naming is opened, with the sessions already
    /// open left as they are; changed permissions are set on the Unix sockets it keeps. The agent it extends is fixed
    /// when that agent is composed, so a change of <see cref="SnmpAgentXMasterOptions.Agent"/> is not taken here.
    /// </summary>
    /// <param name="next">The master's options as they stand.</param>
    /// <returns>Whether everything the words changed was taken; <see langword="false"/> when they name another agent.</returns>
    /// <exception cref="FormatException">An address or the permissions do not parse; the words in force stay in force.</exception>
    /// <exception cref="IOException">An address it starts naming cannot be listened on; the words in force stay in force.</exception>
    /// <exception cref="SocketException">An address it starts naming cannot be listened on; the words in force stay in force.</exception>
    internal bool Follow(SnmpAgentXMasterOptions next)
    {
        ArgumentNullException.ThrowIfNull(next);
        SnmpAgentXMasterOptions was = _options;
        UnixFileMode mode = Permissions(next.SocketPermissions);
        string[] wanted = [.. Listening(next)];
        foreach (string address in wanted) _ = AgentXEndpoint.Parse(address);
        lock (_listening)
        {
            if (_running)
            {
                // Opened first, so words that cannot be listened on leave every listener as it was.
                var opened = new List<Socket>();
                try
                {
                    foreach (string address in wanted.Where(address => !_listeners.Exists(held => held.Address == address))) opened.Add(Open(address, mode, next));
                }
                catch
                {
                    foreach (Socket socket in opened) Close(_listeners.Find(held => held.Socket == socket));
                    _listeners.RemoveAll(held => opened.Contains(held.Socket));
                    throw;
                }

                foreach ((Socket Socket, EndPoint Endpoint, string Address) held in _listeners.FindAll(held => !wanted.Contains(held.Address)))
                {
                    _retired.Add(held.Socket);
                    Close(held);
                    _listeners.Remove(held);
                }

                if (next.SocketPermissions != was.SocketPermissions && !OperatingSystem.IsWindows())
                    foreach (UnixDomainSocketEndPoint unix in _listeners.Select(held => held.Endpoint).OfType<UnixDomainSocketEndPoint>()) File.SetUnixFileMode(unix.ToString(), mode);

                foreach (Socket socket in opened)
                {
                    (Socket Socket, EndPoint Endpoint, string Address) held = _listeners.Find(held => held.Socket == socket);
                    _accepting.Add(AcceptAsync(held.Socket, held.Endpoint, _serving));
                }
            }

            _options = next;
            if (next.Timeout != was.Timeout) _own.Changed();
        }

        return string.Equals(next.Agent, was.Agent, StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();     // what subagents send belongs to no one who started it
        using AgentXTelemetry.Running running = Telemetry.Run(this);
        lock (_listening)
        {
            _serving = stoppingToken;
            _running = true;
            _accepting.AddRange(_listeners.Select(held => AcceptAsync(held.Socket, held.Endpoint, stoppingToken)));
        }

        // Every accept loop, those a change of Listen started later too: the set is whole once the master is stopping.
        await Task.Delay(Timeout.InfiniteTimeSpan, Time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Task[] accepting;
        lock (_listening)
        {
            _running = false;
            accepting = [.. _accepting];
        }

        await Task.WhenAll(accepting).ConfigureAwait(false);
    }

    /// <summary>Close every session with <c>reasonShutdown</c>, stop listening, and wait for the connections to end.</summary>
    /// <param name="cancellationToken">Abandons the graceful part of the stop.</param>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // Said first: the listeners close under their accepts below, before the host's token says why.
        _stopping = true;
        foreach (AgentXMasterSession session in _sessions.Values)
            await CloseAsync(session, AgentXCloseReason.Shutdown, "the master is shutting down", tell: true).ConfigureAwait(false);
        lock (_listening) CloseListeners();
        foreach (AgentXMasterConnection connection in _connections.Values) await connection.Connection.DisposeAsync().ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        lock (_listening) CloseListeners();
        _sets.Dispose();
        base.Dispose();
    }

    // Under the listeners' lock.
    private void CloseListeners()
    {
        foreach ((Socket Socket, EndPoint Endpoint, string Address) held in _listeners) Close(held);
        _listeners.Clear();
    }

    private static void Close((Socket Socket, EndPoint Endpoint, string Address) held)
    {
        held.Socket?.Dispose();
        if (held.Endpoint is UnixDomainSocketEndPoint unix)
        {
            try
            {
                File.Delete(unix.ToString());
            }
            catch (IOException)
            {
                // Another master may already own the path; the file is its, not ours.
            }
        }
    }

    private bool Retired(Socket listener)
    {
        lock (_listening) return _retired.Contains(listener);
    }

    /// <summary>Octal permissions, as net-snmp's agentXPerms writes them.</summary>
    internal static UnixFileMode Permissions(string octal)
    {
        try
        {
            return (UnixFileMode)Convert.ToInt32(octal, 8) & (UnixFileMode)0x1FF;
        }
        catch (Exception unreadable) when (unreadable is FormatException or ArgumentException or OverflowException)
        {
            throw new FormatException($"Fathom:AgentX:Master:SocketPermissions: '{octal}' is not octal permissions (0660, 0600)", unreadable);
        }
    }

    private async Task AcceptAsync(Socket listener, EndPoint endpoint, CancellationToken stoppingToken)
    {
        var serving = new List<Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                Socket accepted;
                try
                {
                    accepted = await listener.AcceptAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (SocketException failure) when (!_stopping && !stoppingToken.IsCancellationRequested && !Retired(listener))
                {
                    // Out of descriptors, a connection reset before it was taken: the next accept may be fine. The
                    // master said so and stopped accepting for good, so one refused connection ended AgentX for every
                    // subagent that came after (design review DOS-04). It backs off and goes on, as the stream listener does.
                    _logger.AcceptFailed(failure, AgentXEndpoint.Describe(endpoint));
                    await Task.Delay(AcceptBackOff, Time, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                // AgentX authenticates no one (RFC 2741 §9), so a connection is whatever reached the socket: the
                // master holds so many and closes the one past them, as a stream listener does.
                if (Full(accepted, endpoint)) continue;

                if (accepted.ProtocolType == ProtocolType.Tcp) accepted.NoDelay = true;
                serving.RemoveAll(task => task.IsCompleted);
                serving.Add(ServeAsync(accepted, endpoint, stoppingToken));
            }
        }
        catch (Exception stopped) when (stopped is OperationCanceledException or ObjectDisposedException or SocketException
            && (_stopping || stoppingToken.IsCancellationRequested || Retired(listener)))
        {
            // The master is stopping: it closed the listener under the accept, or the host cancelled it.
        }
        await Task.WhenAll(serving).ConfigureAwait(false);
    }

    /// <summary>
    /// One connection's life: every PDU it brings is answered in order, and when it ends — closed by the subagent, broken,
    /// or unframeable — every session on it is closed as a Close would have (§7.1.9).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the connection is carried by the record the finally disposes it through")]
    internal async Task ServeAsync(Socket socket, EndPoint listening, CancellationToken stoppingToken)
    {
        EndPoint? peer = socket.RemoteEndPoint;
        string remote = peer is UnixDomainSocketEndPoint or null ? AgentXEndpoint.Describe(listening) : AgentXEndpoint.Describe(peer);
        var connection = new AgentXMasterConnection(
            unchecked((uint)Interlocked.Increment(ref _connectionIds)),
            new AgentXConnection(new NetworkStream(socket, ownsSocket: true), remote),
            AgentXEndpoint.Domain(peer is IPEndPoint ? peer : listening),
            AgentXEndpoint.Address(peer is UnixDomainSocketEndPoint ? null : peer),
            SysUpTime);
        _connections[connection.Index] = connection;
        ConnectionsChanged = SysUpTime;
        _own.Changed();
        var life = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        Task unopened = CloseUnopenedAsync(connection, remote, life.Token);
        try
        {
            await foreach (AgentXPdu pdu in connection.Connection.ReadAsync(stoppingToken).ConfigureAwait(false))
            {
                AgentXResponse? answer = await ProcessAsync(connection, pdu).ConfigureAwait(false);
                if (answer is not null) await connection.Connection.SendAsync(answer, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (InvalidDataException unframeable)
        {
            _logger.Unframeable(remote, unframeable.Message);
        }
        catch (Exception ended) when (ended is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The subagent went away, the master closed the connection, or the host is stopping: each ends the
            // connection, and the sessions with it.
        }
        finally
        {
            foreach (AgentXMasterSession session in _sessions.Values.Where(session => session.Connection == connection).ToArray())
                await CloseAsync(session, AgentXCloseReason.Other, "its connection ended", tell: false).ConfigureAwait(false);
            _connections.TryRemove(connection.Index, out _);
            ConnectionsChanged = SysUpTime;
            _own.Changed();
            await connection.Connection.DisposeAsync().ConfigureAwait(false);
            await life.CancelAsync().ConfigureAwait(false);
            await unopened.ConfigureAwait(false);
            life.Dispose();
        }
    }

    // Whether the master holds all the connections it serves; the one just accepted is closed when it does.
    private bool Full(Socket accepted, EndPoint endpoint)
    {
        if (_connections.Count < _options.MaxConnections) return false;
        _logger.ConnectionRefused(AgentXEndpoint.Describe(endpoint), $"the master holds {_options.MaxConnections} connections, the most it serves at once (Fathom:AgentX:Master:MaxConnections)");
        accepted.Dispose();
        return true;
    }

    // A connection has OpenTimeout to open a session. One that has opened none by then is closed: connecting and
    // saying nothing would otherwise hold a slot for as long as the peer cared to.
    private async Task CloseUnopenedAsync(AgentXMasterConnection connection, string remote, CancellationToken ended)
    {
        try
        {
            await Task.Delay(_options.OpenTimeout, Time, ended).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (connection.EverOpened || !_connections.ContainsKey(connection.Index)) return;
        _logger.ConnectionRefused(remote, $"it opened no session within {_options.OpenTimeout.TotalSeconds:0.#} s (Fathom:AgentX:Master:OpenTimeout)");
        await connection.Connection.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The administrative processing of RFC 2741 §7.1, one PDU: the common steps (parseError, notOpen), then the
    /// PDU's own. The answer, or <see langword="null"/> for a PDU that gets none.
    /// </summary>
    internal async ValueTask<AgentXResponse?> ProcessAsync(AgentXMasterConnection connection, AgentXPdu pdu)
    {
        uint up = SysUpTime;
        AgentXHeader header = pdu.Header;
        if (pdu is AgentXUnparsable unparsable)
        {
            _logger.Unparsable(header.Type, connection.Connection.Remote, unparsable.Reason);
            return AgentXResponse.Failed(header, up, AgentXError.ParseError);
        }
        if (pdu is AgentXOpen open) return Open(connection, open, up);
        if (!_sessions.TryGetValue(header.SessionId, out AgentXMasterSession? session) || session.Connection != connection)
            return AgentXResponse.Failed(header, up, AgentXError.NotOpen, echoed: (pdu as AgentXVarbinds)?.Varbinds);

        try
        {
            switch (pdu)
            {
                case AgentXClose { Reason: AgentXCloseReason.ByManager }:
                    return AgentXResponse.Failed(header, up, AgentXError.ParseError);
                case AgentXClose close:
                    await CloseAsync(session, close.Reason, $"the subagent closed it ({Describe(close.Reason)})", tell: false).ConfigureAwait(false);
                    return AgentXResponse.Done(header, up);

                case AgentXRegister register when header.Type == AgentXPduType.Register:
                    AgentXError registered = Registry.Register(session, register, out _, _options.MaxRegistrationsPerSession);
                    if (registered == AgentXError.NoAgentXError)
                    {
                        if (_logger.IsEnabled(LogLevel.Information)) _logger.Registered(session.Id, Describe(register), register.ContextName, register.Priority);
                    }
                    else
                    {
                        _logger.RegisterRefused(session.Id, Describe(register), register.ContextName, register.Priority, Describe(registered));
                    }
                    _own.Changed();
                    return registered == AgentXError.NoAgentXError ? AgentXResponse.Done(header, up) : AgentXResponse.Failed(header, up, registered);

                case AgentXRegister unregister:
                    AgentXError unregistered = Registry.Unregister(session, unregister, out _);
                    if (unregistered == AgentXError.NoAgentXError && _logger.IsEnabled(LogLevel.Debug))
                        _logger.Unregistered(session.Id, Describe(unregister), unregister.ContextName);
                    _own.Changed();
                    return unregistered == AgentXError.NoAgentXError ? AgentXResponse.Done(header, up) : AgentXResponse.Failed(header, up, unregistered);

                case AgentXVarbinds { Header.Type: AgentXPduType.IndexAllocate } allocate:
                    AgentXError allocated = Registry.Allocate(session, allocate.ContextName, allocate.Varbinds, header.Flags, out Varbind[] values, out int failedAt);
                    return allocated == AgentXError.NoAgentXError
                        ? AgentXResponse.Done(header, up, values)
                        : AgentXResponse.Failed(header, up, allocated, failedAt, allocate.Varbinds);

                case AgentXVarbinds { Header.Type: AgentXPduType.IndexDeallocate } release:
                    AgentXError released = Registry.Deallocate(session, release.ContextName, release.Varbinds, out int notHeld);
                    return released == AgentXError.NoAgentXError
                        ? AgentXResponse.Done(header, up, release.Varbinds)
                        : AgentXResponse.Failed(header, up, released, notHeld, release.Varbinds);

                case AgentXAgentCaps { Header.Type: AgentXPduType.AddAgentCaps } add:
                    Registry.AddCapabilities(session, add.ContextName, add.Id, add.Description ?? string.Empty);
                    _own.Changed();
                    return AgentXResponse.Done(header, up);

                case AgentXAgentCaps remove:
                    AgentXError removed = Registry.RemoveCapabilities(session, remove.ContextName, remove.Id);
                    _own.Changed();
                    return removed == AgentXError.NoAgentXError ? AgentXResponse.Done(header, up) : AgentXResponse.Failed(header, up, removed);

                case AgentXVarbinds { Header.Type: AgentXPduType.Notify } notify:
                    return Notify(session, notify, up);

                case AgentXBare { Header.Type: AgentXPduType.Ping }:
                    return AgentXResponse.Done(header, up);

                default:
                    // Get, TestSet and the rest travel from the master to a subagent; arriving here, they are the wrong way round.
                    _logger.WrongDirection(session.Id, header.Type);
                    return AgentXResponse.Failed(header, up, AgentXError.ProcessingError);
            }
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            _logger.ProcessingFailed(failure, header.Type, session.Id);
            return AgentXResponse.Failed(header, up, AgentXError.ProcessingError, echoed: (pdu as AgentXVarbinds)?.Varbinds);
        }
    }

    // §7.1.1: a session, in the subagent's byte order, keeping the timeout it asked for.
    private AgentXResponse Open(AgentXMasterConnection connection, AgentXOpen open, uint up)
    {
        int held = 0;
        foreach (AgentXMasterSession existing in _sessions.Values)
            if (existing.Connection == connection) held++;
        if (held >= _options.MaxSessionsPerConnection)
        {
            _logger.ConnectionRefused(connection.Connection.Remote, $"its connection holds {held} sessions, the most one may (Fathom:AgentX:Master:MaxSessionsPerConnection); answered openFailed");
            return AgentXResponse.Failed(open.Header, up, AgentXError.OpenFailed);
        }

        connection.EverOpened = true;
        uint id = unchecked((uint)Interlocked.Increment(ref _sessionIds));
        var session = new AgentXMasterSession(id, connection, open, up, this);
        _sessions[id] = session;
        SessionsChanged = up;
        _own.Changed();
        _logger.SessionOpened(id, connection.Connection.Remote, open.Description, open.Id.Length > 0 ? open.Id.ToString() : "no object id");
        return AgentXResponse.Done(open.Header with { SessionId = id }, up);
    }

    /// <summary>
    /// Close a session (§7.1.8): withdraw what it registered, allocated and advertised, and — when the master is the one
    /// closing it — tell the subagent why.
    /// </summary>
    internal async ValueTask CloseAsync(AgentXMasterSession session, AgentXCloseReason reason, string why, bool tell)
    {
        if (!_sessions.TryRemove(session.Id, out _)) return;
        int registrations = Registry.Regions().Count(region => ReferenceEquals(region.Session, session));
        Registry.Remove(session);
        SessionsChanged = SysUpTime;
        _own.Changed();
        _logger.SessionClosed(session.Id, session.Description, why, registrations);
        if (!tell) return;
        try
        {
            var close = new AgentXClose(session.Header(AgentXPduType.Close, 0), reason);
            await session.Connection.Connection.RequestAsync(close, TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception gone) when (gone is IOException or SocketException or ObjectDisposedException or OperationCanceledException or TimeoutException)
        {
            // A subagent that cannot be told is gone already.
        }
    }

    /// <summary>
    /// A session that has missed <see cref="UnresponsiveAfter"/> requests in a row is unable to respond, and the master
    /// closes it (§7.2.5.1): its regions go back to whoever is authoritative beneath them.
    /// </summary>
    internal async ValueTask TimedOutAsync(AgentXMasterSession session, AgentXPduType type, TimeSpan timeout)
    {
        _logger.TimedOut(session.Id, session.Description, type, timeout);
        Telemetry.TimedOut(session);
        int missed = Interlocked.Increment(ref session.Missed);
        if (missed < UnresponsiveAfter) return;
        _logger.Unresponsive(session.Id, session.Description, missed);
        await CloseAsync(session, AgentXCloseReason.Timeouts, "it stopped answering", tell: true).ConfigureAwait(false);
    }

    /// <summary>How many consecutive timeouts make a session unable to respond (RFC 2741 §7.2.5.1).</summary>
    internal const int UnresponsiveAfter = 3;

    /// <summary>Close a session a manager set down (RFC 2742 <c>agentxSessionAdminStatus</c>): <c>reasonByManager</c>.</summary>
    internal async ValueTask CloseByManagerAsync(uint id)
    {
        if (!_sessions.TryGetValue(id, out AgentXMasterSession? session)) return;
        _logger.ClosedByManager(session.Id, session.Description);
        await CloseAsync(session, AgentXCloseReason.ByManager, "a manager set it down", tell: true).ConfigureAwait(false);
    }

    internal IReadOnlyCollection<AgentXMasterSession> OpenSessions => [.. _sessions.Values];

    internal IReadOnlyCollection<AgentXMasterConnection> OpenConnections => [.. _connections.Values];

    // §7.1.10: sysUpTime.0 first if anywhere, then snmpTrapOID.0; a notification without that preamble is refused at the binding that broke it.
    private AgentXResponse Notify(AgentXMasterSession session, AgentXVarbinds notify, uint up)
    {
        IReadOnlyList<Varbind> varbinds = notify.Varbinds;
        bool timed = varbinds.Count > 0 && varbinds[0].Oid == SysUpTime0;
        if (timed && varbinds[0].Value.Type != SmiType.TimeTicks)
            return AgentXResponse.Failed(notify.Header, up, AgentXError.ProcessingError, 1, varbinds);
        int trapAt = timed ? 1 : 0;
        if (varbinds.Count <= trapAt || varbinds[trapAt].Oid != SnmpTrapOid0 || varbinds[trapAt].Value.Type != SmiType.ObjectIdentifier)
        {
            string reason = timed
                ? "sysUpTime.0 is not followed by snmpTrapOID.0"
                : "it begins with neither sysUpTime.0 nor snmpTrapOID.0";
            _logger.NotifyRefused(session.Id, reason);
            return AgentXResponse.Failed(notify.Header, up, AgentXError.ProcessingError, trapAt + 1, varbinds);
        }

        for (int i = trapAt + 1; i < varbinds.Count; i++)
            if (varbinds[i].Oid == SysUpTime0)
                return AgentXResponse.Failed(notify.Header, up, AgentXError.ProcessingError, i + 1, varbinds);
        Oid trap = varbinds[trapAt].Value.AsOid();
        using Activity? activity = Telemetry.Notified(session, trap);
        uint uptime = timed ? (uint)varbinds[0].Value.AsInt64() : up;
        var notification = new SnmpNotification(
            Source: null,
            Version: null,
            Kind: PduType.TrapV2,
            TrapOid: trap,
            Uptime: TimeSpan.FromMilliseconds(uptime * 10.0),
            Varbinds: [.. varbinds.Skip(trapAt + 1)])
        {
            ContextName = notify.ContextName,
            ReceiveContext = activity?.Context ?? default,
        };
        if (_logger.IsEnabled(LogLevel.Debug)) _logger.Notified(session.Id, notification.TrapOid.ToString());
        lock (_reading)
            foreach (ChannelWriter<SnmpNotification> reader in _readers) reader.TryWrite(notification);
        return AgentXResponse.Done(notify.Header, up, varbinds);
    }

    internal static readonly Oid SysUpTime0 = new([1, 3, 6, 1, 2, 1, 1, 3, 0]);
    internal static readonly Oid SnmpTrapOid0 = new([1, 3, 6, 1, 6, 3, 1, 1, 4, 1, 0]);

    internal static string Describe(AgentXRegister register)
        => register.RangeSubid == 0
            ? register.Subtree.ToString()
            : $"{register.Subtree} (sub-identifier {register.RangeSubid} through {register.UpperBound})";

    internal static string Describe(AgentXError error) => error switch
    {
        AgentXError.DuplicateRegistration => "duplicateRegistration: another session holds exactly that region at that priority",
        AgentXError.RequestDenied => "requestDenied: the region is the whole tree, or a range wider than " + AgentXRegion.MaxRange,
        AgentXError.ParseError => "parseError: the range's sub-identifier is not in the subtree, or its bound is below its start",
        _ => char.ToLowerInvariant(error.ToString()[0]) + error.ToString()[1..],
    };

    internal static string Describe(AgentXCloseReason reason) => reason switch
    {
        AgentXCloseReason.ParseError => "reasonParseError",
        AgentXCloseReason.ProtocolError => "reasonProtocolError",
        AgentXCloseReason.Timeouts => "reasonTimeouts",
        AgentXCloseReason.Shutdown => "reasonShutdown",
        AgentXCloseReason.ByManager => "reasonByManager",
        _ => "reasonOther",
    };
}

/// <summary>A transport connection a subagent made, as the AgentX MIB's <c>agentxConnectionTable</c> describes it.</summary>
internal sealed record AgentXMasterConnection(uint Index, AgentXConnection Connection, Oid Domain, byte[] Address, uint Opened)
{
    /// <summary>Whether it has opened a session yet; a connection that never does is closed at the master's <c>OpenTimeout</c>.</summary>
    public volatile bool EverOpened;
}

/// <summary>An open session: what the subagent's Open said, and how the master reaches it.</summary>
internal sealed class AgentXMasterSession
{
    public AgentXMasterSession(uint id, AgentXMasterConnection connection, AgentXOpen open, uint opened, SnmpAgentXMaster master)
    {
        Id = id;
        Connection = connection;
        Timeout = open.Timeout;
        NetworkByteOrder = open.Header.NetworkByteOrder;
        ObjectId = open.Id;
        Description = open.Description;
        Opened = opened;
        Responder = new AgentXSessionResponder(this, master);
    }

    public uint Id { get; }
    public AgentXMasterConnection Connection { get; }

    /// <summary>The seconds it asked the master to wait for it (<c>o.timeout</c>); 0 for the master's default.</summary>
    public byte Timeout { get; }

    /// <summary>The byte order it opened in, which every PDU the master starts on its session uses (§7.1.1).</summary>
    public bool NetworkByteOrder { get; }

    public Oid ObjectId { get; }
    public string Description { get; }
    public uint Opened { get; }
    public IAgentXResponder Responder { get; }

    /// <summary>Requests in a row it has not answered in time.</summary>
    public int Missed;

    /// <summary>The header of a PDU the master starts on this session.</summary>
    public AgentXHeader Header(AgentXPduType type, uint transaction)
        => new(type, NetworkByteOrder ? AgentXFlags.NetworkByteOrder : AgentXFlags.None, Id, transaction, Connection.Connection.NextPacketId());

    public SnmpAgentXSession Describe() => new(
        Id, Connection.Index, Connection.Connection.Remote, ObjectId, Description,
        Timeout == 0 ? null : TimeSpan.FromSeconds(Timeout), Opened);
}

/// <summary>
/// A subagent session, answering in AgentX's verbs by being asked over its connection: one PDU per call, its Response
/// the answer. A Response that does not come in time is <c>genErr</c> (§7.2.5.1) and a mark against the session.
/// </summary>
internal sealed class AgentXSessionResponder(AgentXMasterSession session, SnmpAgentXMaster master) : IAgentXResponder
{
    private async ValueTask<AgentXAnswer> AskAsync(AgentXPdu pdu, AgentXRequest request, CancellationToken cancellationToken)
    {
        using AgentXTelemetry.Dispatch dispatch = master.Telemetry.Dispatching(pdu.Header.Type, session, master.Time);
        try
        {
            AgentXResponse response = await session.Connection.Connection
                .RequestAsync(pdu with { Context = request.Context.Length > 0 ? request.Context : null }, request.Timeout, master.Time, cancellationToken)
                .ConfigureAwait(false);
            Interlocked.Exchange(ref session.Missed, 0);
            dispatch.Answered(response);
            return response.Succeeded
                ? AgentXAnswer.Of(response.Varbinds)
                : AgentXAnswer.Failed(response.Status, response.Index);
        }
        catch (TimeoutException unanswered)
        {
            dispatch.Failed(unanswered);
            await master.TimedOutAsync(session, pdu.Header.Type, request.Timeout).ConfigureAwait(false);
            return AgentXAnswer.Unanswered;
        }
        catch (Exception gone) when (gone is IOException or SocketException or ObjectDisposedException)
        {
            dispatch.Failed(gone);
            return AgentXAnswer.Unanswered;
        }
    }

    public async ValueTask<AgentXAnswer?> GetAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
        => await AskAsync(new AgentXGet(session.Header(AgentXPduType.Get, request.TransactionId), ranges), request, cancellationToken).ConfigureAwait(false);

    public async ValueTask<AgentXAnswer?> GetNextAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
        => await AskAsync(new AgentXGet(session.Header(AgentXPduType.GetNext, request.TransactionId), ranges), request, cancellationToken).ConfigureAwait(false);

    public async ValueTask<AgentXAnswer?> GetBulkAsync(AgentXRequest request, int nonRepeaters, int maxRepetitions, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
        => await AskAsync(
            new AgentXGetBulk(session.Header(AgentXPduType.GetBulk, request.TransactionId), (ushort)Math.Clamp(nonRepeaters, 0, ushort.MaxValue), (ushort)Math.Clamp(maxRepetitions, 0, ushort.MaxValue), ranges),
            request, cancellationToken).ConfigureAwait(false);

    public async ValueTask<AgentXAnswer?> TestSetAsync(AgentXRequest request, IReadOnlyList<Varbind> varbinds, CancellationToken cancellationToken)
        => await AskAsync(new AgentXVarbinds(session.Header(AgentXPduType.TestSet, request.TransactionId), varbinds), request, cancellationToken).ConfigureAwait(false);

    public ValueTask<AgentXAnswer> CommitSetAsync(AgentXRequest request, CancellationToken cancellationToken)
        => AskAsync(new AgentXBare(session.Header(AgentXPduType.CommitSet, request.TransactionId)), request, cancellationToken);

    public ValueTask<AgentXAnswer> UndoSetAsync(AgentXRequest request, CancellationToken cancellationToken)
        => AskAsync(new AgentXBare(session.Header(AgentXPduType.UndoSet, request.TransactionId)), request, cancellationToken);

    public async ValueTask CleanupSetAsync(AgentXRequest request, CancellationToken cancellationToken)
    {
        // CleanupSet gets no Response (§7.2.4.4): sent, and done.
        using AgentXTelemetry.Dispatch dispatch = master.Telemetry.Dispatching(AgentXPduType.CleanupSet, session, master.Time);
        try
        {
            await session.Connection.Connection.SendAsync(new AgentXBare(session.Header(AgentXPduType.CleanupSet, request.TransactionId)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception gone) when (gone is IOException or SocketException or ObjectDisposedException)
        {
            // A session that is gone has nothing left to clean up.
        }
    }
}

/// <summary>
/// <b>The master's own objects</b>: the AgentX MIB (RFC 2742) describing its connections, sessions and registrations, in
/// the default context; and sysORTable with sysORLastChange (RFC 3418) wherever a subagent advertised capabilities.
/// Read through an <see cref="SnmpAgent"/> over a variable set rebuilt when the state changes, so they are answered
/// with every rule the agent answers by; written only at <c>agentxSessionAdminStatus</c>, whose <c>down(2)</c> closes
/// the session.
/// </summary>
internal sealed class AgentXOwnObjects : IAgentXResponder
{
    private readonly SnmpAgentXMaster _master;
    private readonly AgentXRegion _agentxMib;
    private readonly AgentXRegion _sysOrLastChange;
    private readonly ConcurrentDictionary<uint, (uint[] Sessions, bool Committed)> _closing = new();
    private Built? _built;
    private int _version;

    // The objects as they stood at one version of the state, per context, read through an agent over them.
    private sealed record Built(int Version, ConcurrentDictionary<string, AgentXAgentResponder> Readers);

    public AgentXOwnObjects(SnmpAgentXMaster master)
    {
        _master = master;
        _agentxMib = Own(AgentXMib, string.Empty);
        _sysOrLastChange = Own(SysOrLastChange.Append(0), string.Empty) with { Instance = true };
    }

    private AgentXRegion Own(Oid subtree, string context) => new()
    {
        Session = null,
        Responder = this,
        Context = context,
        Subtree = subtree,
        Priority = 127,
        Subtrees = [subtree],
    };

    /// <summary>The regions the master owns in a context.</summary>
    public IEnumerable<AgentXRegion> Regions(string context, bool advertised)
    {
        if (context.Length == 0) yield return _agentxMib;
        if (advertised)
        {
            yield return _sysOrLastChange with { Context = context };
            // Claim only the advertised cells. The decorated agent can serve its own rows in the same table.
            foreach (AgentXCapability row in _master.Registry.Capabilities(context).Rows)
                for (uint column = 2; column <= 4; column++)
                    yield return Own(SysOrTable.Concat(new Oid([1, column, row.Index])), context) with { Instance = true };
        }
    }

    /// <summary>The state changed: the objects are rebuilt when next read.</summary>
    public void Changed() => Interlocked.Increment(ref _version);

    private AgentXAgentResponder Reader(string context)
    {
        int version = Volatile.Read(ref _version);
        Built? built = Volatile.Read(ref _built);
        if (built is null || built.Version != version)
        {
            built = new Built(version, new ConcurrentDictionary<string, AgentXAgentResponder>(StringComparer.Ordinal));
            Volatile.Write(ref _built, built);
        }
        return built.Readers.GetOrAdd(context, key => new AgentXAgentResponder(new SnmpAgent(SnmpVariableSet.From(Objects(key)))));
    }

    private IEnumerable<Varbind> Objects(string context)
    {
        (AgentXCapability[] capabilities, uint? changed) = _master.Registry.Capabilities(context);
        if (changed.HasValue)
        {
            yield return new Varbind(SysOrLastChange.Append(0), SnmpValue.TimeTicks(changed.Value));
            foreach (AgentXCapability row in capabilities)
            {
                yield return new Varbind(SysOrTable.Concat(new Oid([1, 2, row.Index])), SnmpValue.ObjectIdentifier(row.Id));
                yield return new Varbind(SysOrTable.Concat(new Oid([1, 3, row.Index])), SnmpValue.OctetString(Encoding.UTF8.GetBytes(row.Description)));
                yield return new Varbind(SysOrTable.Concat(new Oid([1, 4, row.Index])), SnmpValue.TimeTicks(row.UpTime));
            }
        }
        if (context.Length > 0) yield break;

        Oid general = AgentXMib.Concat(new Oid([1, 1]));
        yield return new Varbind(general.Concat(new Oid([1, 0])), SnmpValue.Integer((int)_master.DefaultTimeout.TotalSeconds));
        yield return new Varbind(general.Concat(new Oid([2, 0])), SnmpValue.Integer(1));

        Oid connections = AgentXMib.Concat(new Oid([1, 2]));
        yield return new Varbind(connections.Concat(new Oid([1, 0])), SnmpValue.TimeTicks(_master.ConnectionsChanged));
        foreach (AgentXMasterConnection connection in _master.OpenConnections)
        {
            yield return new Varbind(connections.Concat(new Oid([2, 1, 2, connection.Index])), SnmpValue.TimeTicks(connection.Opened));
            yield return new Varbind(connections.Concat(new Oid([2, 1, 3, connection.Index])), SnmpValue.ObjectIdentifier(connection.Domain));
            yield return new Varbind(connections.Concat(new Oid([2, 1, 4, connection.Index])), SnmpValue.OctetString(connection.Address));
        }

        Oid sessions = AgentXMib.Concat(new Oid([1, 3]));
        yield return new Varbind(sessions.Concat(new Oid([1, 0])), SnmpValue.TimeTicks(_master.SessionsChanged));
        foreach (AgentXMasterSession session in _master.OpenSessions)
        {
            Oid Row(uint column) => sessions.Concat(new Oid([2, 1, column, session.Connection.Index, session.Id]));
            yield return new Varbind(Row(2), SnmpValue.ObjectIdentifier(session.ObjectId.Length > 0 ? session.ObjectId : ZeroDotZero));
            yield return new Varbind(Row(3), SnmpValue.OctetString(Encoding.UTF8.GetBytes(session.Description)));
            yield return new Varbind(Row(4), SnmpValue.Integer(1));                                   // up(1): an open session is up
            yield return new Varbind(Row(5), SnmpValue.TimeTicks(session.Opened));
            yield return new Varbind(Row(6), SnmpValue.Integer(1));
            yield return new Varbind(Row(7), SnmpValue.Integer(session.Timeout));
        }

        Oid registrations = AgentXMib.Concat(new Oid([1, 4]));
        yield return new Varbind(registrations.Concat(new Oid([1, 0])), SnmpValue.TimeTicks(_master.Registry.RegistrationsChanged));
        foreach (AgentXRegion region in _master.Registry.Regions())
        {
            AgentXMasterSession session = region.Session!;
            Oid Row(uint column) => registrations.Concat(new Oid([2, 1, column, session.Connection.Index, session.Id, region.Index]));
            yield return new Varbind(Row(2), SnmpValue.OctetString(Encoding.UTF8.GetBytes(region.Context)));
            yield return new Varbind(Row(3), SnmpValue.ObjectIdentifier(region.Subtree));
            yield return new Varbind(Row(4), SnmpValue.Gauge32(region.RangeSubid));
            yield return new Varbind(Row(5), SnmpValue.Gauge32(region.UpperBound));
            yield return new Varbind(Row(6), SnmpValue.Gauge32(region.Priority));
            yield return new Varbind(Row(7), SnmpValue.Integer(region.Timeout));
            yield return new Varbind(Row(8), SnmpValue.Integer(region.Instance ? 1 : 2));             // TruthValue
        }
    }

    public ValueTask<AgentXAnswer?> GetAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
        => Reader(request.Context).GetAsync(request, ranges, cancellationToken);

    public ValueTask<AgentXAnswer?> GetNextAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
        => Reader(request.Context).GetNextAsync(request, ranges, cancellationToken);

    public ValueTask<AgentXAnswer?> GetBulkAsync(AgentXRequest request, int nonRepeaters, int maxRepetitions, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
        => Reader(request.Context).GetBulkAsync(request, nonRepeaters, maxRepetitions, ranges, cancellationToken);

    /// <summary>
    /// A write to the master's own objects: only <c>agentxSessionAdminStatus</c> is writable, only in the default context,
    /// and only to <c>down(2)</c> or the <c>up(1)</c> it already is (RFC 2742).
    /// </summary>
    public ValueTask<AgentXAnswer?> TestSetAsync(AgentXRequest request, IReadOnlyList<Varbind> varbinds, CancellationToken cancellationToken)
    {
        Oid adminStatus = AgentXMib.Concat(new Oid([1, 3, 2, 1, 4]));
        var closing = new List<uint>();
        for (int i = 0; i < varbinds.Count; i++)
        {
            Varbind write = varbinds[i];
            if (request.Context.Length > 0 || !write.Oid.StartsWith(adminStatus))
                return Answer(AgentXAnswer.Failed(SnmpErrorStatus.NotWritable, i + 1));
            if (write.Oid.Length != adminStatus.Length + 2)
                return Answer(AgentXAnswer.Failed(SnmpErrorStatus.NoCreation, i + 1));
            if (write.Value.Type != SmiType.Integer)
                return Answer(AgentXAnswer.Failed(SnmpErrorStatus.WrongType, i + 1));
            uint session = write.Oid[^1];
            if (!_master.OpenSessions.Any(open => open.Id == session && open.Connection.Index == write.Oid[^2]))
                return Answer(AgentXAnswer.Failed(SnmpErrorStatus.NoCreation, i + 1));
            switch (write.Value.AsInt64())
            {
                case 1:
                    break;
                case 2:
                    closing.Add(session);
                    break;
                default:
                    return Answer(AgentXAnswer.Failed(SnmpErrorStatus.WrongValue, i + 1));
            }
        }
        _closing[request.TransactionId] = ([.. closing], false);
        return Answer(AgentXAnswer.Of([]));

        static ValueTask<AgentXAnswer?> Answer(AgentXAnswer answer) => ValueTask.FromResult<AgentXAnswer?>(answer);
    }

    // Only the subagent can reopen a session. Defer this irreversible action until every
    // participant has committed and the master releases the transaction.
    public ValueTask<AgentXAnswer> CommitSetAsync(AgentXRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult(_closing.TryGetValue(request.TransactionId, out var pending)
            && _closing.TryUpdate(request.TransactionId, (pending.Sessions, true), pending)
            ? AgentXAnswer.Of([])
            : AgentXAnswer.Failed(SnmpErrorStatus.CommitFailed, 1));

    public ValueTask<AgentXAnswer> UndoSetAsync(AgentXRequest request, CancellationToken cancellationToken)
    {
        _closing.TryRemove(request.TransactionId, out _);
        return ValueTask.FromResult(AgentXAnswer.Of([]));
    }

    public async ValueTask CleanupSetAsync(AgentXRequest request, CancellationToken cancellationToken)
    {
        if (_closing.TryRemove(request.TransactionId, out var pending) && pending.Committed)
            foreach (uint session in pending.Sessions) await _master.CloseByManagerAsync(session).ConfigureAwait(false);
    }

    /// <summary>The AgentX MIB, <c>agentxMIB</c> (RFC 2742): <c>mib-2 74</c>.</summary>
    internal static readonly Oid AgentXMib = new([1, 3, 6, 1, 2, 1, 74]);

    /// <summary><c>sysORLastChange</c> (RFC 3418).</summary>
    internal static readonly Oid SysOrLastChange = new([1, 3, 6, 1, 2, 1, 1, 8]);

    /// <summary><c>sysORTable</c> (RFC 3418).</summary>
    internal static readonly Oid SysOrTable = new([1, 3, 6, 1, 2, 1, 1, 9]);

    private static readonly Oid ZeroDotZero = new([0, 0]);
}
