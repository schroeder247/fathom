// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// <b>An <see cref="ISnmpExchange"/> over TCP</b> (RFC 3430): one connection per agent, opened on the first request
/// and kept, each message framed by its own BER length. Every codec and channel works over it unchanged — v1 and v2c
/// with <see cref="BerSnmpCodec"/>, v3 under USM with <see cref="V3SnmpChannel"/>:
/// <code>new SnmpChannel(target, new TcpSnmpExchange(), new BerSnmpCodec())</code>
/// </summary>
/// <remarks>
/// TCP delivers or fails, so a target over it wants no retransmissions (<c>Retries = 0</c>, RFC 3430 §2.3): a timeout
/// is an agent that did not answer, not a datagram that was lost.
/// </remarks>
public sealed class TcpSnmpExchange : ISnmpExchange, ISnmpTransport
{
    string ISnmpTransport.Transport => "tcp";

    private readonly SnmpStreamExchange _sessions;

    /// <summary>An exchange that opens a TCP connection per agent.</summary>
    /// <param name="logger">Where a connection that fails is said.</param>
    /// <param name="clock">The clock a request's timeout runs on.</param>
    /// <param name="metrics">Where the sessions are measured; the package's own meter when <see langword="null"/>.</param>
    public TcpSnmpExchange(ILogger<TcpSnmpExchange>? logger = null, TimeProvider? clock = null, FathomMetrics? metrics = null)
        => _sessions = new SnmpStreamExchange("TCP", (_, network, _) => Task.FromResult<(Stream, string)>((network, "RFC 3430")), logger, clock, metrics: metrics);

    /// <inheritdoc/>
    public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        => _sessions.ExchangeAsync(request, requestId, target, timeout, cancellationToken);

    /// <inheritdoc/>
    public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
        => _sessions.SendAsync(datagram, target, cancellationToken);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _sessions.DisposeAsync();
}

/// <summary>
/// <b>Hosts an <see cref="ISnmpAgent"/> on TCP</b> (RFC 3430): each connection's messages are read one at a time and
/// answered in order on the same connection, exactly as <see cref="UdpSnmpListener"/> answers a datagram — v1 and v2c
/// through the codec, v3 through the <see cref="UsmEngine"/> beside it.
/// </summary>
/// <remarks>
/// A message that cannot be decoded, or that the agent declines, is not answered, and the connection stays open; a
/// stream that stops framing (anything but a SEQUENCE, or past the size bound) is closed. RFC 3430's port is the
/// agent's UDP port, 161.
/// </remarks>
public sealed class TcpSnmpListener : ISnmpListener
{
    private readonly SnmpStreamListener _connections;

    /// <summary>Bind and begin serving.</summary>
    /// <param name="agent">What answers the requests.</param>
    /// <param name="bind">Where to listen.</param>
    /// <param name="codec">How a v1 or v2c message is read; BER by default.</param>
    /// <param name="logger">Where a bad message, a faulting agent and each connection are said.</param>
    /// <param name="usm">The USM engine that makes this listener speak v3, or <see langword="null"/> for v1 and v2c only.</param>
    /// <param name="timeProvider">The clock a connection's admission deadline runs on: a client that has sent no message
    /// within ten seconds of connecting is closed.</param>
    /// <param name="limits">How many connections it holds, how many from one address, and how long each may say nothing;
    /// <see cref="SnmpServerLimits.Default"/> when <see langword="null"/>.</param>
    /// <param name="metrics">Where each request is measured; the package's own meter when <see langword="null"/>.</param>
    public TcpSnmpListener(
        ISnmpAgent agent, IPEndPoint bind, ISnmpCodec? codec = null, ILogger? logger = null, UsmEngine? usm = null, TimeProvider? timeProvider = null,
        SnmpServerLimits? limits = null, FathomMetrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(bind);
        ILogger log = logger ?? NullLogger.Instance;
        var telemetry = new SnmpServerTelemetry(metrics, "tcp", timeProvider);
        var answerer = new SnmpRequestAnswerer(agent, codec ?? new BerSnmpCodec(), usm, log, telemetry, timeProvider, Math.Max(484, limits?.MaxMessageSize ?? SnmpStreamFraming.MaxMessage));
        _connections = new SnmpStreamListener(
            bind,
            "TCP",
            (network, _, _) => Task.FromResult<(Stream, string)>((network, string.Empty)),
            async (message, from, _, token) =>
            {
                try
                {
                    return await answerer.AnswerAsync(message, from, token).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // isolation per request, as UdpSnmpListener: an agent may throw anything, and one bad question must not end the connection. Logged as 1601.
                catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    log.RequestFailed(failure, from.ToString());
                    return null;
                }
            },
            log,
            clock: timeProvider,
            limits: limits,
            metrics: metrics);
        telemetry.EndPoint = EndPoint = _connections.EndPoint;
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint { get; }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _connections.DisposeAsync();
}
