// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Tls;

namespace Fathom;

/// <summary>
/// <b>An <see cref="ISnmpExchange"/> over DTLS</b> (RFC 6353 §5): one DTLS 1.2 session per agent over its own UDP
/// socket, opened on the first request and kept, every request sent as one record and every reply matched by its
/// <c>msgID</c>. It takes the same options the TLS exchange does, so a manager moves from TLS to DTLS by the one word:
/// <code>new SnmpChannel(target, new DtlsSnmpExchange(_ => SnmpTls.Client(certificate, SnmpTls.Expect(fingerprint))), new TsmCodec())</code>
/// </summary>
/// <remarks>
/// The handshake and the records are BouncyCastle's; the certificates, the trust decision and the keys stay .NET's (a
/// certificate's own key signs the handshake). A session that fails is dropped with everything waiting on it, and the
/// next request opens another. DTLS keeps a datagram's loss a loss: a target over it keeps its retransmissions.
/// </remarks>
public sealed partial class DtlsSnmpExchange : ISnmpSecureExchange, ISnmpTransport
{
    string ISnmpTransport.Transport => "udp";

    private readonly Func<IPEndPoint, SslClientAuthenticationOptions> _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly SnmpSessionTelemetry _telemetry;
    private readonly ConcurrentDictionary<IPEndPoint, Lazy<Task<Session>>> _sessions = new();
    private readonly CancellationTokenSource _stop = new();
    private volatile bool _disposed;

    /// <summary>An exchange that opens DTLS sessions with <paramref name="options"/>, asked per agent.</summary>
    /// <param name="options">The client options for an agent: its client certificate, and how the agent's certificate is judged.</param>
    /// <param name="logger">Where a session that fails is said.</param>
    /// <param name="clock">The clock a request's timeout runs on.</param>
    /// <param name="metrics">Where the sessions are measured; the package's own meter when <see langword="null"/>.</param>
    public DtlsSnmpExchange(Func<IPEndPoint, SslClientAuthenticationOptions> options, ILogger<DtlsSnmpExchange>? logger = null, TimeProvider? clock = null, FathomMetrics? metrics = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
        _telemetry = new SnmpSessionTelemetry(metrics, "DTLS", client: true, _clock);
    }

    /// <summary>This exchange's snmpTlstmSession counters (RFC 6353 §10): the sessions it opened, closed and failed to open, and the agents it did not trust.</summary>
    public SnmpTlstmStatistics Statistics { get; } = new();

    /// <inheritdoc/>
    public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        // The agent may close an idle session (close_notify) just as a request goes out: that request never reached an
        // application, so it goes once more over a fresh session rather than failing the caller.
        return await AttemptAsync(request, requestId, target, timeout, retryOnPeerClose: true, cancellationToken).ConfigureAwait(false)
            ?? (await AttemptAsync(request, requestId, target, timeout, retryOnPeerClose: false, cancellationToken).ConfigureAwait(false)).GetValueOrDefault();
    }

    // One request over the agent's current session; null when the agent had closed the session and retryOnPeerClose allows another.
    private async Task<ReadOnlyMemory<byte>?> AttemptAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, bool retryOnPeerClose, CancellationToken cancellationToken)
    {
        Session session = await SessionAsync(target, cancellationToken).ConfigureAwait(false);
        var reply = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!session.Waiting.TryAdd(requestId, reply)) throw new SnmpRequestIdInUseException(requestId, target);
        try
        {
            if (session.Closed) throw new IOException($"the DTLS session to '{target}' closed");
            session.Send(request.Span);
            return await reply.Task.WaitAsync(timeout, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Unanswered over a session is a session in doubt: the agent may have restarted and lost it, and would read
            // every record after as noise. The next request opens another rather than waiting on this one forever.
            Drop(target, session);
            throw new SnmpUnreachableException(
                SnmpUnreachableReason.NoAnswer, target, $"'{target}' did not answer within {timeout.TotalSeconds:0.##}s over DTLS");
        }
        catch (Exception failure) when (_disposed && failure is (IOException or SocketException or ObjectDisposedException))
        {
            throw new ObjectDisposedException(nameof(DtlsSnmpExchange), failure);                 // this end closed it: the device did not fail
        }
        catch (IOException) when (retryOnPeerClose && session.PeerClosed)
        {
            return null;
        }
        catch (Exception failure) when (failure is IOException or SocketException or ObjectDisposedException)
        {
            Drop(target, session);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"the DTLS session to '{target}' failed", failure);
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
            session.Send(datagram.Span);
        }
        catch (Exception failure) when (failure is IOException or SocketException or ObjectDisposedException)
        {
            Drop(target, session);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"the DTLS session to '{target}' failed", failure);
        }
    }

    private async Task<Session> SessionAsync(IPEndPoint target, CancellationToken cancellationToken)
    {
        while (true)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Lazy<Task<Session>> opening = _sessions.GetOrAdd(target, endPoint => new Lazy<Task<Session>>(() => Task.Run(() => Open(endPoint))));
            Session session;
            try
            {
                session = await opening.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or SocketException or ArgumentException)
            {
                _sessions.TryRemove(new KeyValuePair<IPEndPoint, Lazy<Task<Session>>>(target, opening));
                Log.SessionFailed(_logger, failure, target);
                throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"no DTLS session to '{target}': {failure.Message}", failure);
            }

            session.Opening ??= opening;
            if (!session.Closed)
            {
                session.Counted.Used();
                return session;
            }

            _sessions.TryRemove(new KeyValuePair<IPEndPoint, Lazy<Task<Session>>>(target, opening));   // closed before anyone asked
        }
    }

    // BouncyCastle's handshake is synchronous, with its own retransmission and timeout: it runs on a pool thread, once
    // per agent, and its socket is the session's from the moment it succeeds.
    private Session Open(IPEndPoint target)
    {
        using SnmpSessionTelemetry.Setup setup = _telemetry.Begin(target);
        Statistics.Count(SnmpTlstmStatistics.SessionOpens);
        var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Connect(target);
            var transport = new DtlsSocketTransport(socket);
            DtlsTransport dtls = new DtlsClientProtocol().Connect(new SnmpDtlsClient(DtlsCertificates.Crypto, _options(target), Statistics, target), transport);
            var session = new Session(socket, transport, dtls, setup.Opened());
            socket = null!;                                                    // the session owns it now
            Log.SessionOpened(_logger, target);
            session.Reading = Task.Factory.StartNew(() => Read(target, session), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return session;
        }
        catch (Exception failure)
        {
            setup.Failed(failure);
            Statistics.Count(SnmpTlstmStatistics.SessionOpenErrors);
            throw;
        }
        finally
        {
            socket?.Dispose();
        }
    }

    private void Read(IPEndPoint target, Session session)
    {
        var peek = new BerSnmpCodec();
        byte[] buffer = new byte[session.Dtls.GetReceiveLimit()];
        try
        {
            while (!session.Closed && !_stop.IsCancellationRequested)
            {
                int length = session.Dtls.Receive(buffer, 0, buffer.Length, 250);
                if (length < 0)
                {
                    if (session.Transport.IsClosed)                             // the agent said close_notify, or DTLS failed
                    {
                        session.PeerClosed = true;
                        break;
                    }

                    continue;
                }
                byte[] message = buffer.AsSpan(0, length).ToArray();
                if (peek.TryPeekRequestId(message, out int id) && session.Waiting.TryRemove(id, out TaskCompletionSource<ReadOnlyMemory<byte>>? waiting))
                    waiting.TrySetResult(message);
            }
        }
        catch (Exception failure) when (failure is IOException or SocketException or ObjectDisposedException)
        {
            if (!session.Closed && !_stop.IsCancellationRequested) Log.SessionFailed(_logger, failure, target);
        }

        Drop(target, session);
    }

    private void Drop(IPEndPoint target, Session session)
    {
        if (session.Closed) return;
        session.Closed = true;
        Statistics.Count(SnmpTlstmStatistics.SessionClientCloses);
        if (session.Opening is { } opening) _sessions.TryRemove(new KeyValuePair<IPEndPoint, Lazy<Task<Session>>>(target, opening));
        foreach (TaskCompletionSource<ReadOnlyMemory<byte>> waiting in session.Waiting.Values)
            waiting.TrySetException(new IOException($"the DTLS session to '{target}' closed"));
        session.Dispose();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        var reading = new List<Task>();
        foreach ((IPEndPoint target, Lazy<Task<Session>> opening) in _sessions)
            if (opening.IsValueCreated && opening.Value.IsCompletedSuccessfully)
            {
                Session session = await opening.Value.ConfigureAwait(false);
                if (session.Reading is { } read) reading.Add(read);
                Drop(target, session);
            }

        await Task.WhenAll(reading).ConfigureAwait(false);
        _sessions.Clear();
        _stop.Dispose();
    }

    private sealed class Session(Socket socket, DtlsSocketTransport transport, DtlsTransport dtls, SnmpSessionTelemetry.Open counted) : IDisposable
    {
        private readonly Lock _sending = new();

        public DtlsSocketTransport Transport { get; } = transport;

        public DtlsTransport Dtls { get; } = dtls;

        public SnmpSessionTelemetry.Open Counted { get; } = counted;

        public ConcurrentDictionary<int, TaskCompletionSource<ReadOnlyMemory<byte>>> Waiting { get; } = new();

        public Lazy<Task<Session>>? Opening { get; set; }

        public Task? Reading { get; set; }

        public volatile bool Closed;

        public volatile bool PeerClosed;

        // One record at a time: the record layer's sequence numbers and epoch state are not concurrent.
        public void Send(ReadOnlySpan<byte> message)
        {
            lock (_sending) Dtls.Send(message);
        }

        public void Dispose()
        {
            Counted.Dispose();
            try
            {
                lock (_sending) Dtls.Close();                                  // close_notify, best effort
            }
            catch (IOException)
            {
                // the peer is gone already
            }

            socket.Dispose();
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1309, Level = LogLevel.Debug, Message = "DTLS session to {Target} opened")]
        public static partial void SessionOpened(ILogger logger, IPEndPoint target);

        [LoggerMessage(EventId = 1310, Level = LogLevel.Warning, Message = "The DTLS session to {Target} failed; the next request opens another")]
        public static partial void SessionFailed(ILogger logger, Exception failure, IPEndPoint target);
    }
}
