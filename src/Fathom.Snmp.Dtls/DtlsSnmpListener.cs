// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Tls;

namespace Fathom;

/// <summary>
/// <b>Hosts an <see cref="ISnmpAgent"/> on DTLS</b> (RFC 6353 §5), under the Transport Security Model (RFC 5591): one
/// UDP socket, a DTLS 1.2 session per peer, each client certificate named by an <see cref="SnmpTlsCertificateMap"/>,
/// and every record answered exactly as the TLS listener answers a message — security model 4, that name, the
/// request's level and context. Compose VACM over the agent as for TLS (<c>vacm.AddPrincipal(TsmCodec.SecurityModel, name, group)</c>).
/// </summary>
/// <remarks>
/// <para>
/// A peer must prove its address before it costs the listener anything: its first ClientHello is answered with a
/// stateless HelloVerifyRequest cookie (RFC 6347 §4.2.1), and only a hello that returns it starts a handshake. A
/// certificate no rule names ends the handshake (event 1620); a session idle past <c>idle</c> is closed.
/// </para>
/// <para>
/// The handshake and the records are BouncyCastle's, run on a thread per peer, since its DTLS is synchronous; the
/// certificates, the trust decision and the keys stay .NET's.
/// </para>
/// </remarks>
public sealed partial class DtlsSnmpListener : ISnmpListener
{
    private readonly Socket _socket;
    private readonly X509Certificate2 _certificate;
    private readonly SnmpTlsCertificateMap _clients;
    private readonly SnmpTsmAnswerer _answerer;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly SnmpSessionTelemetry _telemetry;
    private readonly TimeSpan _idle;
    private readonly DtlsVerifier _verifier = new(DtlsCertificates.Crypto);
    private readonly ConcurrentDictionary<IPEndPoint, Peer> _peers = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SnmpServerLimits _limits;
    private readonly Task _receiving;
    private int _disposed;

    /// <summary>Bind and begin serving.</summary>
    /// <param name="agent">What answers the requests.</param>
    /// <param name="bind">Where to listen; <see cref="SnmpTls.AgentPort"/> is the IANA port, for DTLS as for TLS.</param>
    /// <param name="certificate">The agent's certificate, with its private key.</param>
    /// <param name="clients">Who may connect, and the security name each is.</param>
    /// <param name="logger">Where a refused handshake, a closed session or an undecodable message is said.</param>
    /// <param name="idle">How long a session may be silent before it is closed; five minutes by default.</param>
    /// <param name="clock">The clock idleness is measured on.</param>
    /// <param name="limits">
    /// How many sessions it holds, and how many from one address; <see cref="SnmpServerLimits.Default"/> when not
    /// given. A session here is a handshake as well: each takes a thread and the server's signature, before the
    /// client has shown who it is.
    /// </param>
    /// <param name="metrics">Where each request is measured; the package's own meter when <see langword="null"/>.</param>
    public DtlsSnmpListener(
        ISnmpAgent agent, IPEndPoint bind, X509Certificate2 certificate, SnmpTlsCertificateMap clients,
        ILogger? logger = null, TimeSpan? idle = null, TimeProvider? clock = null, SnmpServerLimits? limits = null, FathomMetrics? metrics = null)
    {
        _limits = (limits ?? SnmpServerLimits.Default).Validated();
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(bind);
        _certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _logger = logger ?? NullLogger.Instance;
        var telemetry = new SnmpServerTelemetry(metrics, "udp", clock);
        _answerer = new SnmpTsmAnswerer(agent, "DTLS", _logger, telemetry);
        _idle = idle ?? TimeSpan.FromMinutes(5);
        _clock = clock ?? TimeProvider.System;
        _telemetry = new SnmpSessionTelemetry(metrics, "DTLS", client: false, _clock);
        _socket = new Socket(bind.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.Bind(bind);
        }
        catch (SocketException failure)
        {
            _socket.Dispose();
            throw SnmpSockets.CannotListen(failure, bind);
        }
        catch
        {
            _socket.Dispose();
            throw;
        }

        telemetry.EndPoint = EndPoint = (IPEndPoint)_socket.LocalEndPoint!;
        // It listens for longer than whatever is starting it, so it leaves that caller's span.
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();
        _receiving = Task.Run(() => ReceiveAsync(_stop.Token));
    }

    /// <summary>This listener's snmpTlstmSession counters (RFC 6353 §10): the sessions it accepted and saw end, and the clients its map named no one.</summary>
    public SnmpTlstmStatistics Statistics { get; } = new();

    /// <inheritdoc/>
    public IPEndPoint EndPoint { get; }

    /// <summary>How many peers hold a session (or are in a handshake) right now.</summary>
    public int Sessions => _peers.Count;

    private async Task ReceiveAsync(CancellationToken token)
    {
        byte[] buffer = new byte[DtlsSocketTransport.Limit];
        EndPoint any = new IPEndPoint(EndPoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        while (!token.IsCancellationRequested)
        {
            SocketReceiveFromResult received;
            try
            {
                received = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, any, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (token.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }   // an ICMP error for an earlier send: that peer's, not the socket's

            var from = (IPEndPoint)received.RemoteEndPoint;
            byte[] datagram = buffer.AsSpan(0, received.ReceivedBytes).ToArray();
            // A closed session's address starts again with a cookie, as a new peer does.
            if (_peers.TryGetValue(from, out Peer? peer) && peer.Transport.Deliver(datagram)) continue;

            // RFC 6347 §4.2.1: a stateless cookie first, so a spoofed address costs one datagram, never a session.
            DtlsRequest? request;
            try
            {
                request = _verifier.VerifyRequest(ClientId(from), datagram, 0, datagram.Length, new DtlsCookieSender(_socket, from));
            }
#pragma warning disable CA1031 // one datagram's fault is that datagram's: escaping here would end the only receive loop and leave the listener deaf
            catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
            {
                Log.Refused(_logger, from, failure.Message);
                continue;
            }

            if (request is null) continue;

            // The cookie proves the sender receives at its address and nothing more, so a hello that carries one
            // still has to find room: a session is a thread and a private-key signature before the client has
            // shown a certificate, and one host has sixty-four thousand ports to say hello from.
            if (peer is null && Full(from) is { } full)
            {
                Log.Refused(_logger, from, full);
                continue;
            }

#pragma warning disable CA2000 // the peer's transport is disposed when the peer is forgotten (Forget), which its serving thread always reaches
            var started = new Peer(new DtlsPeerTransport(_socket, from));
#pragma warning restore CA2000
            if (peer is not null) _peers.TryRemove(new KeyValuePair<IPEndPoint, Peer>(from, peer));
            if (!_peers.TryAdd(from, started))
            {
                started.Transport.Dispose();
                continue;
            }

            started.Serving = Task.Factory.StartNew(() => Serve(from, started, request, token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    // Why a new peer finds no room, or null when it does. Counted over the peers held: at most MaxConnections of them.
    private string? Full(IPEndPoint from)
    {
        if (_peers.Count >= _limits.MaxConnections)
            return $"the listener holds {_limits.MaxConnections} sessions, the most it serves at once";
        int shared = 0;
        foreach (IPEndPoint held in _peers.Keys)
            if (held.Address.Equals(from.Address)) shared++;
        return shared >= _limits.MaxConnectionsPerAddress
            ? $"{from.Address} holds {_limits.MaxConnectionsPerAddress} sessions, the most one address may"
            : null;
    }

    // The cookie binds the hello to the address it came from.
    private static byte[] ClientId(IPEndPoint from) => [.. from.Address.GetAddressBytes(), (byte)(from.Port >> 8), (byte)from.Port];

    // Whatever ends a session, the peer is forgotten: a peer left behind held its slot, and its address, for ever.
    private void Serve(IPEndPoint from, Peer peer, DtlsRequest request, CancellationToken token)
    {
        try
        {
            Session(from, peer, request, token);
        }
#pragma warning disable CA1031 // a session's thread has no caller to fault: what ends it is said, and the slot is given back
        catch (Exception fault)
#pragma warning restore CA1031
        {
            Log.Refused(_logger, from, fault.Message);
        }
        finally
        {
            Forget(from, peer);
        }
    }

    private void Session(IPEndPoint from, Peer peer, DtlsRequest request, CancellationToken token)
    {
        var server = new SnmpDtlsServer(DtlsCertificates.Crypto, _certificate, _clients, Statistics);
        using SnmpSessionTelemetry.Setup setup = _telemetry.Begin(from);
        DtlsTransport dtls;
        try
        {
            dtls = new DtlsServerProtocol().Accept(server, peer.Transport, request);
        }
        catch (Exception refused) when (refused is IOException or CryptographicException or ArgumentException)
        {
            setup.Failed(refused);
            Log.Refused(_logger, from, refused.Message);
            return;
        }

        using SnmpSessionTelemetry.Open open = setup.Opened();
        string name = server.SecurityName!;
        Log.Accepted(_logger, from, name);
        bool accepted = false;
        byte[] buffer = new byte[dtls.GetReceiveLimit()];
        long heard = _clock.GetTimestamp();
        string reason = "the listener stopped";
        try
        {
            while (!token.IsCancellationRequested)
            {
                int length = dtls.Receive(buffer, 0, buffer.Length, 250);
                if (length < 0)
                {
                    if (peer.Transport.IsClosed)
                    {
                        reason = "the peer closed it";
                        break;
                    }

                    if (_clock.GetElapsedTime(heard) <= _idle) continue;
                    reason = $"idle for {_idle.TotalSeconds:0.#}s";
                    break;
                }

                if (!accepted)
                {
                    Statistics.Count(SnmpTlstmStatistics.SessionAccepts);
                    accepted = true;
                }
                heard = _clock.GetTimestamp();
                ReadOnlyMemory<byte>? answer = _answerer.AnswerAsync(buffer.AsMemory(0, length).ToArray(), from, name, dtls.GetSendLimit(), token).AsTask().GetAwaiter().GetResult();
                if (answer is { } reply) dtls.Send(reply.Span);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ended) when (ended is IOException or SocketException or ObjectDisposedException)
        {
            reason = ended.Message;
        }

        try { dtls.Close(); }
        catch (Exception closing) when (closing is IOException or SocketException or ObjectDisposedException) { /* the peer is gone already */ }
        Log.Closed(_logger, from, reason);
        Statistics.Count(SnmpTlstmStatistics.SessionServerCloses);
    }

    private void Forget(IPEndPoint from, Peer peer)
    {
        _peers.TryRemove(new KeyValuePair<IPEndPoint, Peer>(from, peer));
        peer.Transport.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        Task[] serving = [.. _peers.Values.Select(peer => peer.Serving).OfType<Task>()];
        foreach (Peer peer in _peers.Values) peer.Transport.Close();
        try { await Task.WhenAll([.. serving]).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* stopping */ }
        _socket.Dispose();
        try { await _receiving.ConfigureAwait(false); }
        catch (OperationCanceledException) { /* stopping */ }
        _stop.Dispose();
    }

    private sealed class Peer(DtlsPeerTransport transport)
    {
        public DtlsPeerTransport Transport { get; } = transport;

        public Task? Serving { get; set; }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1619, Level = LogLevel.Debug, Message = "DTLS session with {Source} accepted as {SecurityName}")]
        public static partial void Accepted(ILogger logger, IPEndPoint source, string securityName);

        [LoggerMessage(EventId = 1620, Level = LogLevel.Warning, Message = "DTLS handshake from {Source} refused: {Reason}")]
        public static partial void Refused(ILogger logger, IPEndPoint source, string reason);

        [LoggerMessage(EventId = 1621, Level = LogLevel.Debug, Message = "DTLS session with {Source} closed: {Reason}")]
        public static partial void Closed(ILogger logger, IPEndPoint source, string reason);
    }
}
