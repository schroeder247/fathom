// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>How a listener is sized.</summary>
public sealed record SnmpListenerOptions
{
    /// <summary>How many requests may be handled at once.</summary>
    public int Concurrency { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// How many may wait to be handled. Bounded on purpose: under a flood the bound back-pressures the
    /// receive loop and the OS drops datagrams, which is what a UDP queue is for — an unbounded queue would
    /// answer the flood by growing until the process died.
    /// </summary>
    public int Queue { get; init; } = 1024;

    /// <summary>The receive buffer asked of the kernel per socket, in bytes; four megabytes by default.</summary>
    public int ReceiveBuffer { get; init; } = SnmpSockets.DefaultReceiveBuffer;
}

/// <summary>
/// Hosts an <see cref="ISnmpAgent"/> on a UDP port — the server-side mirror of the client's exchange.
/// </summary>
/// <remarks>
/// <para>
/// The receive loop decodes and hands off, then goes straight back to the socket. Handling happens on a
/// bounded set of workers, so one slow request never stops the port being read — and a handler fault is
/// caught per request, because letting it escape would retire the agent over one bad question.
/// </para>
/// <para>
/// A request that cannot be decoded, or that the agent answers with silence, produces no datagram at all.
/// That is the RFC's behaviour and it is also the safe one: replying to a bad community confirms the port
/// is an agent.
/// </para>
/// </remarks>
public sealed class UdpSnmpListener : ISnmpListener
{
    private readonly SnmpSocketSet _sockets;
    private readonly ISnmpAgent _agent;
    private readonly ISnmpCodec _codec;
    private readonly ILogger? _logger;
    private readonly UsmEngine? _usm;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _workers;
    private int _disposed;

    /// <summary>Bind and begin serving.</summary>
    /// <param name="agent">What answers the requests.</param>
    /// <param name="bind">Where to listen; port 161 is the RFC 3417 default for an agent.</param>
    /// <param name="codec">How a datagram becomes a message.</param>
    /// <param name="options">How to size it.</param>
    /// <param name="logger">Where a bad datagram or a faulting handler is reported.</param>
    /// <param name="usm">
    /// The USM engine that makes this listener speak v3, or <see langword="null"/> for v1/v2c only. It is
    /// the authoritative side: it answers engine discovery, verifies and decrypts, hands the inner scoped
    /// PDU to the same <paramref name="agent"/>, and re-encodes the response under the same credentials —
    /// so an agent never learns which version reached it.
    /// </param>
    public UdpSnmpListener(
        ISnmpAgent agent,
        IPEndPoint bind,
        ISnmpCodec? codec = null,
        SnmpListenerOptions? options = null,
        ILogger? logger = null,
        UsmEngine? usm = null)
    {
        _usm = usm;
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(bind);

        _agent = agent;
        _codec = codec ?? new BerSnmpCodec();
        _logger = logger;
        options ??= new SnmpListenerOptions();

        // One socket per address the bind names (every address, for an unspecified one), so a reply leaves
        // from the address the request arrived on; the queue between the sockets and the workers is the set's.
        _sockets = new SnmpSocketSet(bind, options.Queue, logger, options.ReceiveBuffer);
        EndPoint = _sockets.EndPoint;

        _workers =
        [
            .. Enumerable.Range(0, Math.Max(1, options.Concurrency))
                .Select(_ => Task.Run(() => ServeAsync(_stop.Token))),
        ];
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint { get; }

    /// <inheritdoc/>
    public SnmpTarget Target => new() { EndPoint = EndPoint };

    private async Task ServeAsync(CancellationToken token)
    {
        await foreach (SnmpSocketSet.Received received in _sockets.Datagrams.ReadAllAsync(token).ConfigureAwait(false))
        {
            IPEndPoint from = received.From;
            try
            {
                ReadOnlyMemory<byte> answer;

                // A v3 datagram is not decoded here: its scoped PDU is authenticated and possibly encrypted, so
                // only the engine can open it. Peeking the version is all this loop may do.
                if (_codec.TryPeekVersion(received.Datagram, out SnmpVersion version) && version is SnmpVersion.V3)
                {
                    // The engine's, or nobody's. The version is a field the sender wrote: handed to the community
                    // codec, a datagram that says 3 would reach the agent under whatever its community field
                    // spelled, at the security model whose principals an agent takes as already authenticated.
                    if (_usm is null)
                    {
                        _logger?.RequestUndecodable(from.ToString(), "an SNMPv3 message, and this listener has no USM engine to open it");
                        continue;
                    }

                    // v3: the engine owns the envelope end to end -- it verifies, decrypts, hands the inner
                    // PDU to the same agent, and re-encodes under the same credentials.
                    UsmEngine.UsmOutcome outcome = await _usm.ReceiveAsync(received.Datagram, _agent, sendersEngines: false, token).ConfigureAwait(false);

                    // Counted in the engine's usmStats AND said here, as the notification receiver says its own
                    // (1506): a v3 scan, a wrong passphrase or a skewed clock is otherwise invisible to anyone not
                    // polling usmStats. The reason is the counter's name -- never a key, never a passphrase.
                    if (outcome.Refusal is { } refusal) _logger?.RequestRefused(from.ToString(), refusal);
                    if (outcome.Answer is not { } encoded) continue;
                    answer = encoded;
                }
                else
                {
                    SnmpMessage request;
                    try
                    {
                        request = _codec.Parse(received.Datagram);
                    }
                    catch (Exception failure) when (failure is SnmpException or Fathom.Asn.BerException)
                    {
                        // One malformed datagram is one sender's problem, not the end of the agent.
                        _logger?.RequestUndecodable(from.ToString(), failure.Message);
                        continue;
                    }

                    SnmpMessage? reply = await _agent
                        .HandleAsync(request, Context(request, from), token)
                        .ConfigureAwait(false);

                    // No reply is an answer: a bad community earns silence, because an error would confirm
                    // the port is an agent. Silence on the wire, not in the log: at Debug the agent says it declined.
                    if (reply is null)
                    {
                        _logger?.RequestDeclined(request.Pdu.Type, from, request.Pdu.RequestId);
                        continue;
                    }

                    var buffer = new ArrayBufferWriter<byte>();
                    _codec.Encode(reply, buffer);
                    answer = buffer.WrittenMemory;
                    _logger?.RequestAnswered(request.Pdu.Type, from, request.Pdu.Varbinds.Count, request.Pdu.RequestId, reply.Pdu.Status);
                }

                // By the socket it arrived on: from the address it was asked on.
                await SnmpSocketSet.SendAsync(received.Via, answer, from, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
#pragma warning disable CA1031 // isolation per request: a user's ISnmpAgent may throw anything, and letting it escape would end this worker — enough bad questions would retire the agent entirely. Logged as 1601 with the exception attached.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _logger?.RequestFailed(failure, from.ToString());
            }
        }
    }

    /// <summary>
    /// What the agent is told about the asker. v1 and v2c carry a community and nothing else, so the
    /// security name IS the community and the model is the version's community model (RFC 3411 §5: 1 for
    /// SNMPv1, 2 for SNMPv2c). Never 3: that is USM's, and only the engine, having authenticated a message,
    /// says it — whatever version a codec reports for what it parsed.
    /// </summary>
    private static SnmpRequestContext Context(SnmpMessage request, IPEndPoint from) => new()
    {
        Source = from,
        SecurityModel = request.Version is SnmpVersion.V1 ? 1 : 2,
        SecurityName = request.Community ?? string.Empty,
        SecurityLevel = SnmpSecurityLevel.NoAuthNoPriv,
        // v1/v2c carry no msgMaxSize, so the budget is RFC 3417 §3's recommended UDP payload. Stated rather
        // than left to the property's default: a responder that silently inherits a bound it never mentions
        // is how A3 came to be -- the value existed and nothing read or wrote it.
        MaxResponseSize = SnmpResponseBudget.Bindings(request, SnmpRequestContext.RecommendedMaxResponseSize),
    };

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // Cancel, close the sockets (which completes their queue and so ends the workers), then wait for the
        // workers: a worker mid-request finishes or is cancelled, never left holding a disposed socket.
        await _stop.CancelAsync().ConfigureAwait(false);
        await _sockets.DisposeAsync().ConfigureAwait(false);
        try { await Task.WhenAll(_workers).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* stopping */ }

        _stop.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>What a listener has to say for itself.</summary>
internal static partial class ListenerLog
{
    [LoggerMessage(EventId = 1600, Level = LogLevel.Warning, Message = "A datagram from {Source} could not be decoded as a request and was dropped: {Reason}")]
    public static partial void RequestUndecodable(this ILogger logger, string source, string reason);

    [LoggerMessage(EventId = 1601, Level = LogLevel.Error, Message = "The agent failed handling a request from {Source} and it went unanswered")]
    public static partial void RequestFailed(this ILogger logger, Exception failure, string source);

    // The agent's end of the client's 1100/1101, at Debug as theirs are: what was asked, by whom, and how it was
    // answered -- or that it was declined, which is how an agent refuses a community. Never the community itself.
    [LoggerMessage(EventId = 1604, Level = LogLevel.Debug, Message = "{Operation} from {Source}: {Count} varbind(s), request-id {RequestId}; answered {Status}")]
    public static partial void RequestAnswered(this ILogger logger, PduType operation, IPEndPoint source, int count, int requestId, SnmpErrorStatus status);

    [LoggerMessage(EventId = 1605, Level = LogLevel.Debug, Message = "{Operation} from {Source} (request-id {RequestId}) was declined and not answered, as a request in a community the agent does not accept is")]
    public static partial void RequestDeclined(this ILogger logger, PduType operation, IPEndPoint source, int requestId);

    [LoggerMessage(EventId = 1603, Level = LogLevel.Warning, Message = "An SNMPv3 request from {Source} was refused by USM: {Reason}")]
    public static partial void RequestRefused(this ILogger logger, string source, string reason);

    [LoggerMessage(EventId = 1602, Level = LogLevel.Warning,
        Message = "Agent '{Agent}' serves v1 and v2c only: there are USM users, but no engine identity to serve them under. Set Fathom:Agents:{Agent}:EngineId to a stable hex identity, or Fathom:Agents:{Agent}:EngineIdFile to a path where one is minted and kept, to serve v3")]
    public static partial void NoEngineIdentity(this ILogger logger, string agent);
}
