// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// The stream framing RFC 6353 §5.1.1 gives SNMP over TLS, and RFC 3430 §2.1 over TCP: none. A message is one BER SEQUENCE, so its own
/// length octets say where it ends; this reads exactly one, through them.
/// </summary>
internal static class SnmpStreamFraming
{
    /// <summary>The largest message accepted from a stream: far past any agent's msgMaxSize, short of a memory attack.</summary>
    public const int MaxMessage = 1 << 20;

    /// <summary>What is held for a message before its octets arrive: a declared length buys this much and no more.</summary>
    private const int FirstChunk = 8 * 1024;

    /// <summary>One whole message, or <see langword="null"/> when the stream ended cleanly between messages.</summary>
    public static ValueTask<byte[]?> ReadAsync(Stream stream, CancellationToken cancellationToken)
        => ReadAsync(stream, MaxMessage, began: null, cancellationToken);

    /// <summary>One whole message of at most <paramref name="maxMessage"/> octets, or <see langword="null"/> when the stream ended cleanly between messages.</summary>
    public static ValueTask<byte[]?> ReadAsync(Stream stream, int maxMessage, CancellationToken cancellationToken)
        => ReadAsync(stream, maxMessage, began: null, cancellationToken);

    /// <summary>
    /// One whole message as a listener reads it: <paramref name="idle"/> to begin, then <paramref name="whole"/> to
    /// arrive complete, or <see langword="null"/> when the stream ended cleanly between messages.
    /// </summary>
    /// <exception cref="TimeoutException">The peer said nothing for <paramref name="idle"/>, or began a message and did not finish it within <paramref name="whole"/>.</exception>
    public static async ValueTask<byte[]?> ReadAsync(Stream stream, TimeSpan idle, TimeSpan whole, int maxMessage, TimeProvider clock, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(idle, clock);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        bool begun = false;
        try
        {
            return await ReadAsync(stream, maxMessage, () => { begun = true; deadline.CancelAfter(whole); }, reading.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(begun
                ? $"a message was begun and not finished within {whole.TotalSeconds:0.##} s"
                : $"idle for {idle.TotalSeconds:0.##} s");
        }
    }

    private static async ValueTask<byte[]?> ReadAsync(Stream stream, int maxMessage, Action? began, CancellationToken cancellationToken)
    {
        byte[] head = new byte[128];
        int headerBytes = await stream.ReadAtLeastAsync(head.AsMemory(0, 2), 2, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (headerBytes == 0) return null;
        if (headerBytes < 2) throw new EndOfStreamException("truncated BER header");
        began?.Invoke();
        if (head[0] != Fathom.Asn.AsnIdentifiers.Sequence) throw new InvalidDataException($"a stream message begins with a SEQUENCE, not 0x{head[0]:x2}");

        int lengthOctets = head[1] < 0x80 ? 0 : head[1] & 0x7F;
        if (head[1] is 0x80 or 0xFF) throw new InvalidDataException("a stream message requires a definite BER length");
        await stream.ReadExactlyAsync(head.AsMemory(2, lengthOctets), cancellationToken).ConfigureAwait(false);
        long length = lengthOctets == 0 ? head[1] : 0;
        for (int i = 0; i < lengthOctets; i++)
        {
            length = (length << 8) | head[2 + i];
            if (length > maxMessage) throw new InvalidDataException($"a stream message is past the {maxMessage}-octet bound");
        }
        if (length + 2 + lengthOctets > maxMessage) throw new InvalidDataException($"a stream message of {length} octets is past the {maxMessage}-octet bound");

        // The length is the peer's claim, and five octets can claim the whole bound. The buffer grows with the octets
        // that arrive, so a claim alone holds one small chunk (design review DOS-02).
        int header = 2 + lengthOctets;
        int total = header + (int)length;
        byte[] message = new byte[Math.Min(total, header + FirstChunk)];
        head.AsSpan(0, header).CopyTo(message);
        int filled = header;
        while (filled < total)
        {
            if (filled == message.Length) Array.Resize(ref message, (int)Math.Min(total, (long)message.Length * 2));
            int read = await stream.ReadAsync(message.AsMemory(filled), cancellationToken).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("the stream ended inside a message");
            filled += read;
        }

        return message;
    }
}

/// <summary>
/// <b>An <see cref="ISnmpExchange"/> over a stream</b>: one session per agent, opened on the first request and kept,
/// every request written to it and every reply read back and matched by its request-id (a v3 message's <c>msgID</c>).
/// TLS (RFC 6353) and plain TCP (RFC 3430) differ only in what the connected stream becomes before messages cross it.
/// A session that fails is dropped with everything waiting on it, and the next request opens another.
/// </summary>
internal sealed partial class SnmpStreamExchange : ISnmpExchange
{
    private readonly string _transport;
    private readonly Func<IPEndPoint, NetworkStream, CancellationToken, Task<(Stream Stream, string Protocol)>> _secure;
    private readonly SnmpTlstmStatistics? _statistics;
    private readonly SnmpSessionTelemetry _telemetry;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<IPEndPoint, Lazy<Task<Session>>> _sessions = new();
    private readonly CancellationTokenSource _stop = new();
    private volatile bool _disposed;

    /// <summary>How long a session has to connect and be secured (a TLS handshake) before the open is given up.</summary>
    public static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(10);

    /// <param name="transport">The transport's name, as the log says it.</param>
    /// <param name="secure">What a connected stream becomes before messages cross it (a TLS handshake), and the protocol it settled on.</param>
    /// <param name="logger">Where a session that fails is said.</param>
    /// <param name="clock">The clock a request's timeout runs on.</param>
    /// <param name="statistics">Where the sessions are counted (SNMP-TLS-TM-MIB); none for a transport that MIB does not cover.</param>
    /// <param name="metrics">Where the sessions are measured; the package's own meter when <see langword="null"/>.</param>
    public SnmpStreamExchange(
        string transport, Func<IPEndPoint, NetworkStream, CancellationToken, Task<(Stream Stream, string Protocol)>> secure, ILogger? logger, TimeProvider? clock,
        SnmpTlstmStatistics? statistics = null, FathomMetrics? metrics = null)
    {
        _transport = transport;
        _statistics = statistics;
        _secure = secure;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
        _telemetry = new SnmpSessionTelemetry(metrics, transport, client: true, _clock);
    }

    /// <inheritdoc/>
    public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        Session session = await SessionAsync(target, cancellationToken).ConfigureAwait(false);
        var reply = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!session.Waiting.TryAdd(requestId, reply)) throw new SnmpRequestIdInUseException(requestId, target);
        try
        {
            // Closed between being handed out and the wait going up: nothing would ever answer the wait.
            if (session.Closed) throw new IOException($"the {_transport} session to '{target}' closed");
            await session.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            return await reply.Task.WaitAsync(timeout, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new SnmpUnreachableException(
                SnmpUnreachableReason.NoAnswer, target, $"'{target}' did not answer within {timeout.TotalSeconds:0.##}s over {_transport}");
        }
        catch (Exception failure) when (failure is IOException or AuthenticationException or SocketException or ObjectDisposedException)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Drop(target, session);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"the {_transport} session to '{target}' failed", failure);
        }
        finally
        {
            session.Waiting.TryRemove(requestId, out _);
        }
    }

    /// <inheritdoc/>
    public async ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        Session session = await SessionAsync(target, cancellationToken).ConfigureAwait(false);
        try
        {
            await session.WriteAsync(datagram, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or SocketException or ObjectDisposedException)
        {
            Drop(target, session);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"the {_transport} session to '{target}' failed", failure);
        }
    }

    private async Task<Session> SessionAsync(IPEndPoint target, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Lazy<Task<Session>> opening = _sessions.GetOrAdd(target, endPoint => new Lazy<Task<Session>>(() => OpenAsync(endPoint)));
        try
        {
            Session session = await opening.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            session.Opening ??= opening;
            session.Counted.Used();
            return session;
        }
        catch (Exception) when (_disposed && !cancellationToken.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(SnmpStreamExchange));                        // the open was given up with the exchange
        }
        catch (Exception failure) when (failure is IOException or AuthenticationException or SocketException)
        {
            _sessions.TryRemove(new KeyValuePair<IPEndPoint, Lazy<Task<Session>>>(target, opening));
            Log.SessionFailed(_logger, failure, _transport, target);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"no {_transport} session to '{target}': {failure.Message}", failure);
        }
    }

    // A session is opened once and waited on by every request to the agent, so an agent that accepts and then says
    // nothing would hold them all, and every later one, on a connect or a handshake that never ends (design review
    // TLS-05). It has OpenTimeout; past it the open fails as any other, and the next request tries again.
    private async Task<(Stream Stream, string Protocol)> ConnectAsync(TcpClient client, IPEndPoint target)
    {
        using var deadline = new CancellationTokenSource(OpenTimeout, _clock);
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, deadline.Token);
        try
        {
            await client.ConnectAsync(target, opening.Token).ConfigureAwait(false);
            return await _secure(target, client.GetStream(), opening.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !_stop.IsCancellationRequested)
        {
            throw new IOException($"'{target}' did not complete a {_transport} connection within {OpenTimeout.TotalSeconds:0} s");
        }
    }

    private async Task<Session> OpenAsync(IPEndPoint target)
    {
        TcpClient? client = null;
        using SnmpSessionTelemetry.Setup setup = _telemetry.Begin(target);
        _statistics?.Count(SnmpTlstmStatistics.SessionOpens);
        try
        {
            client = new TcpClient(target.AddressFamily) { NoDelay = true };
            (Stream stream, string protocol) = await ConnectAsync(client, target).ConfigureAwait(false);
#pragma warning disable CA2000 // the client is disposed in the finally until the session takes it, then the session's to dispose (Drop, DisposeAsync)
            var session = new Session(client, stream, setup.Opened());
#pragma warning restore CA2000
            client = null;                                                     // the session owns it now
            Log.SessionOpened(_logger, _transport, target, protocol);
#pragma warning disable CA2025 // the setup is over by here: Opened gave the session a count of its own, which the loop ends with (Drop)
            _ = ReadAsync(target, session);
#pragma warning restore CA2025
            return session;
        }
        catch (Exception failure)
        {
            setup.Failed(failure);
            _statistics?.Count(SnmpTlstmStatistics.SessionOpenErrors);
            throw;
        }
        finally
        {
            client?.Dispose();
        }
    }

    private async Task ReadAsync(IPEndPoint target, Session session)
    {
        await Task.Yield();                                                    // off the opener's stack: the loop runs for the session's life
        var peek = new BerSnmpCodec();
        try
        {
            while (await SnmpStreamFraming.ReadAsync(session.Stream, _stop.Token).ConfigureAwait(false) is { } message)
                if (peek.TryPeekRequestId(message, out int id) && session.Waiting.TryRemove(id, out TaskCompletionSource<ReadOnlyMemory<byte>>? waiting))
                    waiting.TrySetResult(message);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or SocketException or ObjectDisposedException)
        {
            Log.SessionFailed(_logger, failure, _transport, target);
        }

        Drop(target, session);
    }

    private void Drop(IPEndPoint target, Session session)
    {
        if (session.Closed) return;
        session.Closed = true;
        _statistics?.Count(SnmpTlstmStatistics.SessionClientCloses);
        if (session.Opening is { } opening) _sessions.TryRemove(new KeyValuePair<IPEndPoint, Lazy<Task<Session>>>(target, opening));
        foreach (TaskCompletionSource<ReadOnlyMemory<byte>> waiting in session.Waiting.Values)
            waiting.TrySetException(new IOException($"the {_transport} session to '{target}' closed"));
        session.Dispose();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        foreach (Lazy<Task<Session>> opening in _sessions.Values)
            if (opening.IsValueCreated && opening.Value.IsCompletedSuccessfully)
            {
                Session session = await opening.Value.ConfigureAwait(false);
                if (!session.Closed) _statistics?.Count(SnmpTlstmStatistics.SessionClientCloses);
                session.Closed = true;
                foreach (TaskCompletionSource<ReadOnlyMemory<byte>> waiting in session.Waiting.Values)
                    waiting.TrySetException(new ObjectDisposedException(nameof(SnmpStreamExchange)));
                session.Dispose();
            }

        _sessions.Clear();
        _stop.Dispose();
    }

    private sealed class Session(TcpClient client, Stream stream, SnmpSessionTelemetry.Open counted) : IDisposable
    {
        private readonly SemaphoreSlim _writing = new(1, 1);

        public Stream Stream { get; } = stream;

        public SnmpSessionTelemetry.Open Counted { get; } = counted;

        public ConcurrentDictionary<int, TaskCompletionSource<ReadOnlyMemory<byte>>> Waiting { get; } = new();

        public Lazy<Task<Session>>? Opening { get; set; }

        public volatile bool Closed;

        // One writer at a time: the bytes (or TLS records) of two messages must not interleave.
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
        {
            await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Stream.WriteAsync(message, cancellationToken).ConfigureAwait(false);
                await Stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
        }

        public void Dispose()
        {
            Counted.Dispose();
            Stream.Dispose();
            client.Dispose();
            _writing.Dispose();
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1307, Level = LogLevel.Debug, Message = "{Transport} session to {Target} opened ({Protocol})")]
        public static partial void SessionOpened(ILogger logger, string transport, IPEndPoint target, string protocol);

        [LoggerMessage(EventId = 1308, Level = LogLevel.Warning, Message = "The {Transport} session to {Target} failed; the next request opens another")]
        public static partial void SessionFailed(ILogger logger, Exception failure, string transport, IPEndPoint target);
    }
}

/// <summary>
/// <b>The stream side of a listener</b>: it accepts each connection, admits it (a TLS handshake that names the client,
/// or nothing), and reads its messages one at a time, writing each answer back in order on the same connection — RFC
/// 3430 §2.1 and RFC 6353 alike. One connection's failure is that connection's.
/// </summary>
internal sealed partial class SnmpStreamListener : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly string _transport;
    private readonly Func<NetworkStream, IPEndPoint, CancellationToken, Task<(Stream Stream, string Name)>> _admit;
    private readonly Func<ReadOnlyMemory<byte>, IPEndPoint, string, CancellationToken, ValueTask<ReadOnlyMemory<byte>?>> _answer;
    private readonly SnmpTlstmStatistics? _statistics;
    private readonly SnmpSessionTelemetry _telemetry;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly ConcurrentDictionary<Task, byte> _connections = new();
    private readonly ConcurrentDictionary<IPAddress, int> _perAddress = new();
    private readonly SnmpServerLimits _limits;
    private readonly SemaphoreSlim _slots;
    private readonly string _notAdmitted;
    private int _disposed;

    /// <summary>How long accepting pauses when the operating system refuses a connection (out of descriptors, say).</summary>
    private static readonly TimeSpan AcceptBackOff = TimeSpan.FromMilliseconds(100);

    /// <param name="bind">Where to listen.</param>
    /// <param name="transport">The transport's name, as the log says it.</param>
    /// <param name="admit">What a connection becomes before its messages are read, and the security name it is; throws to refuse it.</param>
    /// <param name="answer">One message's answer, or null to send none.</param>
    /// <param name="logger">Where connections are said.</param>
    /// <param name="statistics">Where the sessions are counted (SNMP-TLS-TM-MIB); none for a transport that MIB does not cover.</param>
    /// <param name="clock">The clock the limits' deadlines run on.</param>
    /// <param name="limits">How many connections it holds and how long each may say nothing; <see cref="SnmpServerLimits.Default"/> when <see langword="null"/>.</param>
    /// <param name="metrics">Where the sessions are measured; the package's own meter when <see langword="null"/>.</param>
    public SnmpStreamListener(
        IPEndPoint bind,
        string transport,
        Func<NetworkStream, IPEndPoint, CancellationToken, Task<(Stream Stream, string Name)>> admit,
        Func<ReadOnlyMemory<byte>, IPEndPoint, string, CancellationToken, ValueTask<ReadOnlyMemory<byte>?>> answer,
        ILogger logger,
        SnmpTlstmStatistics? statistics = null,
        TimeProvider? clock = null,
        SnmpServerLimits? limits = null,
        FathomMetrics? metrics = null)
    {
        _limits = (limits ?? SnmpServerLimits.Default).Validated();
        _slots = new SemaphoreSlim(_limits.MaxConnections, _limits.MaxConnections);
        _notAdmitted = $"not admitted, or no message, within {_limits.AdmissionTimeout.TotalSeconds:0.##} s";
        _clock = clock ?? TimeProvider.System;
        _transport = transport;
        _telemetry = new SnmpSessionTelemetry(metrics, transport, client: false, _clock);
        _statistics = statistics;
        _admit = admit;
        _answer = answer;
        _logger = logger;
        _listener = new TcpListener(bind);
        try { _listener.Start(); }
        catch (SocketException failure)
        {
            _listener.Dispose();
            throw SnmpSockets.CannotListen(failure, bind);
        }

        EndPoint = (IPEndPoint)_listener.LocalEndpoint;
        // It accepts for longer than whatever is starting it, so it leaves that caller's span.
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();
        _accepting = Task.Run(() => AcceptAsync(_stop.Token));
    }

    public IPEndPoint EndPoint { get; }

    private async Task AcceptAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                // A slot first: at the cap, the backlog waits in the kernel rather than as descriptors in this process.
                await _slots.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch
                {
                    _slots.Release();
                    throw;
                }
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (token.IsCancellationRequested) { return; }
            catch (SocketException refused)
            {
                // Out of descriptors (EMFILE), a connection reset before it was taken: the next one may be fine, so the
                // listener backs off and goes on accepting. It never stops for one connection it could not take.
                Log.AcceptFailed(_logger, _transport, refused.SocketErrorCode, refused.Message);
                try { await Task.Delay(AcceptBackOff, _clock, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            IPAddress address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            if (!Shares(client, address))
            {
                _slots.Release();
                continue;
            }

            Task connection = Task.Run(() => ServeAsync(client, token), CancellationToken.None);
            _connections[connection] = 0;
            _ = connection.ContinueWith(done =>
            {
                _connections.TryRemove(done, out _);
                Forget(address);
                _slots.Release();
            }, TaskScheduler.Default);
        }
    }

    // One address's share of the slots: a host that holds its share is refused its next connection as it is accepted,
    // so the rest of the slots stay everyone else's (design review DOS-01).
    private bool Shares(TcpClient client, IPAddress address)
    {
        if (_perAddress.AddOrUpdate(address, 1, static (_, held) => held + 1) <= _limits.MaxConnectionsPerAddress) return true;
        Log.Refused(_logger, _transport, (IPEndPoint)client.Client.RemoteEndPoint!, $"{_limits.MaxConnectionsPerAddress} connections from this address are already open");
        client.Dispose();
        Forget(address);
        return false;
    }

    // One connection fewer from an address, and the address itself once it holds none.
    private void Forget(IPAddress address)
    {
        while (_perAddress.TryGetValue(address, out int held))
        {
            if (held <= 1 ? _perAddress.TryRemove(new KeyValuePair<IPAddress, int>(address, held)) : _perAddress.TryUpdate(address, held - 1, held))
                return;
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        IPEndPoint from = (IPEndPoint)client.Client.RemoteEndPoint!;
        using (client)
        {
            // The admission deadline: the handshake and the first message, or the connection is closed.
            using var admission = new CancellationTokenSource(_limits.AdmissionTimeout, _clock);
            using var admitting = CancellationTokenSource.CreateLinkedTokenSource(token, admission.Token);
            using SnmpSessionTelemetry.Setup setup = _telemetry.Begin(from);
            Stream stream;
            string name;
            try
            {
                (stream, name) = await _admit(client.GetStream(), from, admitting.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (admission.IsCancellationRequested && !token.IsCancellationRequested)
            {
                setup.Failed(new TimeoutException(_notAdmitted));
                Log.Closed(_logger, _transport, from, _notAdmitted);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception refused) when (refused is AuthenticationException or IOException)
            {
                setup.Failed(refused);
                Log.Refused(_logger, _transport, from, refused.Message);
                return;
            }

            using SnmpSessionTelemetry.Open open = setup.Opened();
            await using (stream.ConfigureAwait(false))
            {
                Log.Accepted(_logger, _transport, from, name);
                try
                {
                    // The first message is the admission deadline's; each one after it has the idle deadline to begin
                    // and the message deadline to arrive whole. Once admitted, a connection held its slot for as long
                    // as it cared to say nothing (design review DOS-01).
                    byte[]? message = await SnmpStreamFraming.ReadAsync(stream, _limits.MaxMessageSize, admitting.Token).ConfigureAwait(false);
                    if (message is not null) _statistics?.Count(SnmpTlstmStatistics.SessionAccepts);
                    while (message is not null)
                    {
                        if (await _answer(message, from, name, token).ConfigureAwait(false) is { } answer)
                        {
                            using var deadline = new CancellationTokenSource(_limits.MessageTimeout, _clock);
                            using var writing = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                            try
                            {
                                await stream.WriteAsync(answer, writing.Token).ConfigureAwait(false);
                                await stream.FlushAsync(writing.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
                            {
                                throw new TimeoutException("SNMP response write timed out");
                            }
                        }

                        message = await SnmpStreamFraming.ReadAsync(stream, _limits.IdleTimeout, _limits.MessageTimeout, _limits.MaxMessageSize, _clock, token).ConfigureAwait(false);
                    }
                }
                catch (TimeoutException silent)
                {
                    Log.Closed(_logger, _transport, from, silent.Message);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (OperationCanceledException) when (admission.IsCancellationRequested)
                {
                    Log.Closed(_logger, _transport, from, _notAdmitted);
                }
                catch (Exception ended) when (ended is IOException or InvalidDataException or SocketException)
                {
                    Log.Closed(_logger, _transport, from, ended.Message);
                }

                _statistics?.Count(SnmpTlstmStatistics.SessionServerCloses);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        try { await Task.WhenAll([_accepting, .. _connections.Keys]).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* stopping */ }
        _listener.Dispose();
        _stop.Dispose();
        _slots.Dispose();
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1622, Level = LogLevel.Warning, Message = "{Transport} listener could not accept a connection ({Error}: {Reason}); it backs off and goes on accepting")]
        public static partial void AcceptFailed(ILogger logger, string transport, SocketError error, string reason);

        [LoggerMessage(EventId = 1614, Level = LogLevel.Debug, Message = "{Transport} connection from {Source} accepted as {SecurityName}")]
        public static partial void Accepted(ILogger logger, string transport, IPEndPoint source, string securityName);

        [LoggerMessage(EventId = 1615, Level = LogLevel.Warning, Message = "{Transport} connection from {Source} refused: {Reason}")]
        public static partial void Refused(ILogger logger, string transport, IPEndPoint source, string reason);

        [LoggerMessage(EventId = 1618, Level = LogLevel.Debug, Message = "{Transport} connection from {Source} closed: {Reason}")]
        public static partial void Closed(ILogger logger, string transport, IPEndPoint source, string reason);
    }
}
