// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Fathom.Snmp;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>How the substrate is sized. Every value is a bound the deployment chooses, never a constant.</summary>
public sealed record SnmpExchangeOptions
{
    /// <summary>The words a configuration says under <c>Fathom:Exchange</c>; a value in code (a registered <see cref="SnmpExchangeOptions"/>) wins over them.</summary>
    internal const string Section = "Exchange";

    /// <summary>
    /// Sockets per address family. More sockets spread receive-buffer pressure so a heavy walk cannot
    /// head-of-line-block light polling; they do not add throughput on their own, which was measured.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Range(1, 64)]
    public int Sockets { get; set; } = 2;

    /// <summary>
    /// Exchanges the process may have outstanding — a <b>memory</b> ceiling, since each holds a correlation
    /// entry and a waiter. Absent means <see cref="Environment.ProcessorCount"/> × 1024, so it grows with the
    /// machine rather than sitting at a number someone once typed.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)]
    public int? InFlight { get; set; }

    /// <summary>How many may wait for an in-flight slot before the bound refuses outright.</summary>
    [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)]
    public int Queue { get; set; } = 1024;

    /// <summary>
    /// The receive buffer asked of the kernel per socket, in bytes: what a burst of replies may pile up
    /// before the loops drain it. Four megabytes by default; the kernel caps it at its own maximum.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)]
    public int ReceiveBuffer { get; set; } = SnmpSockets.DefaultReceiveBuffer;

    /// <summary>
    /// The local address the sockets bind to — the interface that reaches this address space — or unset to
    /// bind to any. An environment behind its own VRF, VPN or management network says which of the host's
    /// addresses its sockets answer from here; a datagram to a device in that space then leaves by the right
    /// door, and two environments both holding <c>10.0.0.1</c> are two conversations on two sockets.
    /// </summary>
    public string? Bind { get; set; }

    /// <summary>The resolved in-flight ceiling, or <see langword="null"/> for unbounded.</summary>
    public int? ResolveInFlight() => InFlight switch
    {
        null => Environment.ProcessorCount * 1024,
        0 => null,
        var explicitly => explicitly,
    };
}

/// <summary>
/// <b>One socket set, many conversations.</b> Requests from every channel share these sockets and are
/// demultiplexed by request id, so a thousand targets do not cost a thousand sockets.
/// </summary>
/// <remarks>
/// <para>
/// <b>Correlation is by request id and source address together.</b> The id alone is not enough: a reply
/// from another address, or a late one from a conversation that already timed out, would otherwise be able to
/// satisfy the wrong waiter — and that failure reads as a correct value from the wrong target, which is the
/// worst kind because it looks like working software. It is also what lets one id be in flight to two targets
/// at once: ids are independent random draws, so across a thousand conversations two alike is a matter of
/// minutes, and the address tells their replies apart. Only the same id to the same address cannot be told
/// apart, and that one is refused (<see cref="SnmpRequestIdInUseException"/>) for the caller to draw again.
/// </para>
/// <para>
/// <b>The in-flight bound is a permit, and it refuses in Fathom's vocabulary.</b> Eleven filters across the
/// SDK read <c>is TimeoutException or SnmpException</c> to mean "this target is not answering"; the
/// limiter's own <c>RateLimiterRejectedException</c> is neither, and would escape every one of them and take
/// down a whole wide read. So the refusal is <see cref="SnmpOverloadedException"/>.
/// </para>
/// <para>
/// <b>Ephemeral binds never share a port.</b> <c>SO_REUSEPORT</c> makes the kernel willing to hand out a
/// port another sharing socket already holds, and the two then form a load-balancing group — two sockets
/// silently splitting one conversation. Nothing here asks for it.
/// </para>
/// </remarks>
public sealed class UdpSnmpExchange : ISnmpExchange, ISnmpVettedExchange, ISnmpTransport
{
    string ISnmpTransport.Transport => "udp";

    /// <summary>
    /// One request in flight: the address its reply must come from, and where a datagram from there goes — to
    /// the waiter that takes the first (<paramref name="reply"/>), or onto the queue of a waiter that judges
    /// each (<paramref name="arrived"/>).
    /// </summary>
    private sealed class Waiting(IPEndPoint from, TaskCompletionSource<ReadOnlyMemory<byte>>? reply, Channel<ReadOnlyMemory<byte>>? arrived)
    {
        public IPEndPoint From { get; } = from;
        public Task<ReadOnlyMemory<byte>>? Reply => reply?.Task;
        public Channel<ReadOnlyMemory<byte>>? Arrived => arrived;

        public void Offer(ReadOnlyMemory<byte> datagram)
        {
            if (arrived is not null) arrived.Writer.TryWrite(datagram);
            else reply!.TrySetResult(datagram);
        }

        public void Fail(Exception failure)
        {
            arrived?.Writer.TryComplete(failure);
            reply?.TrySetException(failure);
        }
    }

    // What a waiter that judges its datagrams may have queued and unjudged: a bound, so a flood under one id
    // cannot grow without limit, and the first in are the first judged.
    private static readonly BoundedChannelOptions Unjudged = new(16) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true };

    private readonly Socket[] _sockets;                    // IPv4: where nearly every target is
    private readonly Lazy<Socket[]>? _sockets6;            // IPv6, opened by the first IPv6 target
    private readonly ConcurrentQueue<Task> _receivers = new();

    // The id selects, the address decides. Keyed by the id alone, with every waiter under it beside each other,
    // because that is what the receive loop can ask without making an object of each datagram's source: a
    // stray's id finds nothing and is dropped at no cost, and a reply from the wrong address is still known to
    // be one somebody was waiting for, which is worth a warning. The waiters under one id are an immutable
    // array swapped whole (almost always one of them), so the loops read it without a lock.
    private readonly ConcurrentDictionary<int, ImmutableArray<Waiting>> _pending = new();
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly ConcurrencyLimiter? _inFlight;
    private readonly ISnmpCodec _codec;
    private readonly CancellationTokenSource _stop = new();
    private int _disposed;

    /// <summary>Create the substrate.</summary>
    /// <param name="options">How to size it; the defaults suit a single machine.</param>
    /// <param name="codec">
    /// Used only to peek a datagram's request id. The loop deliberately does not decode further: parsing here
    /// would put one malformed datagram between an agent and every other conversation on the socket.
    /// </param>
    /// <param name="logger">Where dropped datagrams and timeouts are reported; silent when <see langword="null"/>.</param>
    /// <param name="clock">The clock a request's timeout runs on; the system clock by default, a fake one in a test.</param>
    public UdpSnmpExchange(SnmpExchangeOptions? options = null, ISnmpCodec? codec = null, ILogger? logger = null, TimeProvider? clock = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
        options ??= new SnmpExchangeOptions();
        _codec = codec ?? new BerSnmpCodec();

        // A socket array per family, each on ports its own family's allocator reserved. One dual-mode socket used to
        // speak to both, IPv4 targets as IPv4-mapped addresses, but on Windows its port is held only among IPv6
        // sockets: an IPv4 socket bound later -- another agent, another process -- could be handed the same number, and
        // every reply to it went there instead, a read that timed out now and then on a loaded machine whichever test
        // or poll it was. An IPv4 socket's port is the IPv4 allocator's own, and so is every later IPv4 socket's choice.
        // Ephemeral ports, and deliberately not shared. The environment's own door when it names one (see
        // SnmpExchangeOptions.Bind) is the one family that address is; any address of each family otherwise.
        (IPAddress? local4, IPAddress? local6) = Locals(options.Bind);
        int count = Math.Max(1, options.Sockets);
        _sockets = local4 is null ? [] : Open(AddressFamily.InterNetwork, local4, count, options.ReceiveBuffer);
        if (local6 is not null)
            _sockets6 = new Lazy<Socket[]>(() => Open(AddressFamily.InterNetworkV6, local6, count, options.ReceiveBuffer), LazyThreadSafetyMode.ExecutionAndPublication);

        if (options.ResolveInFlight() is { } permits)
        {
            _inFlight = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = permits,
                QueueLimit = options.Queue,
                // Oldest first: every queued exchange is running down a timeout, so newest-first would
                // starve the ones closest to giving up and turn a queue into a timeout generator.
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            });
        }

        foreach (Socket socket in _sockets) _receivers.Enqueue(Task.Run(() => ReceiveAsync(socket, _stop.Token)));
    }

    // The addresses each family binds: the one Exchange:Bind names, in its own family (an IPv4-mapped one is IPv4),
    // or every address of each family the host has.
    private static (IPAddress? V4, IPAddress? V6) Locals(string? bind)
    {
        if (bind is not { Length: > 0 })
            return (Socket.OSSupportsIPv4 ? IPAddress.Any : null, Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : null);
        if (!IPAddress.TryParse(bind, out IPAddress? parsed)) throw new InvalidOperationException($"Exchange:Bind: '{bind}' is not an IP address");
        return parsed.AddressFamily == AddressFamily.InterNetwork ? (parsed, null)
            : parsed.IsIPv4MappedToIPv6 ? (parsed.MapToIPv4(), null)
            : (null, parsed);
    }

    // The sockets of one family, bound to ports its allocator chooses, an IPv6 one for IPv6 alone, each read by a loop.
    private Socket[] Open(AddressFamily family, IPAddress local, int count, int receiveBuffer)
    {
        var opened = new Socket[count];
        for (int i = 0; i < count; i++)
        {
            // Exclusive: on Windows a socket bound later to one address of this port would take its replies otherwise.
            Socket socket = SnmpSockets.Datagram(family, receiveBuffer, exclusive: true);
            if (family == AddressFamily.InterNetworkV6) socket.DualMode = false;
            socket.Bind(new IPEndPoint(local, 0));
            opened[i] = socket;
        }

        if (family == AddressFamily.InterNetworkV6)
            foreach (Socket socket in opened) _receivers.Enqueue(Task.Run(() => ReceiveAsync(socket, _stop.Token)));
        return opened;
    }

    /// <summary>How many exchanges are outstanding. Zero once the callers are done, or something leaked.</summary>
    public int Pending => _pending.Sum(static waiting => waiting.Value.Length);

    /// <summary>How many sockets this substrate holds: its IPv4 ones, and its IPv6 ones once an IPv6 target opened them.</summary>
    public int Sockets => _sockets.Length + (_sockets6 is { IsValueCreated: true } six ? six.Value.Length : 0);

    /// <inheritdoc/>
    /// <exception cref="SnmpUnreachableException">Nothing came back within <paramref name="timeout"/>, or this host could not send; its <see cref="SnmpUnreachableException.Reason"/> says which.</exception>
    /// <exception cref="SnmpRequestIdInUseException">A request under <paramref name="requestId"/> is already waiting on <paramref name="target"/>'s address; nothing was sent.</exception>
    public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request,
        int requestId,
        IPEndPoint target,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => ExchangeAsync(request, requestId, target, timeout, vet: null, cancellationToken);

    /// <inheritdoc/>
    ValueTask<ReadOnlyMemory<byte>> ISnmpVettedExchange.ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, Func<ReadOnlyMemory<byte>, bool> vet, CancellationToken cancellationToken)
        => ExchangeAsync(request, requestId, target, timeout, vet ?? throw new ArgumentNullException(nameof(vet)), cancellationToken);

    private async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request,
        int requestId,
        IPEndPoint target,
        TimeSpan timeout,
        Func<ReadOnlyMemory<byte>, bool>? vet,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // The permit comes BEFORE the correlation slot, so a cancellation between them cannot orphan an
        // entry in the table. RateLimitLease releases on every path, including the throw below.
        using RateLimitLease lease = await AcquireAsync(target, cancellationToken).ConfigureAwait(false);

        // The address as the agent names itself, so a reply on a dual-mode socket from an IPv4 agent, which
        // arrives IPv4-mapped, is compared like with like.
        var waiting = vet is null
            ? new Waiting(new IPEndPoint(SnmpSockets.Unmapped(target.Address), target.Port), new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously), null)
            : new Waiting(new IPEndPoint(SnmpSockets.Unmapped(target.Address), target.Port), null, Channel.CreateBounded<ReadOnlyMemory<byte>>(Unjudged));

        if (!TryRegister(requestId, waiting)) throw new SnmpRequestIdInUseException(requestId, target);

        try
        {
            await SendToAsync(request, target, cancellationToken).ConfigureAwait(false);

            Task<ReadOnlyMemory<byte>> reply = vet is null ? waiting.Reply! : AcceptedAsync(waiting.Arrived!.Reader, vet);
            return await reply.WaitAsync(timeout, _clock, cancellationToken).ConfigureAwait(false);   // the injected clock's timeout
        }
        catch (TimeoutException)
        {
            // RFC 3413's one failure signal. Translated because "not answering" is what every caller filters
            // on, and a raw TimeoutException from WaitAsync says nothing about which target went quiet.
            _logger.NoAnswer(target, timeout.TotalSeconds, requestId);
            throw new SnmpUnreachableException(
                SnmpUnreachableReason.NoAnswer, target, $"'{target}' did not answer within {timeout.TotalSeconds:0.##}s");
        }
        finally
        {
            Release(requestId, waiting);
            waiting.Arrived?.Writer.TryComplete();
        }
    }

    /// <summary>
    /// The wait of an exchange whose caller judges each datagram: the first it takes is the reply, and one it
    /// refuses is discarded as though it had never arrived, the wait going on inside the same timeout.
    /// </summary>
    /// <remarks>
    /// Judged here, on the waiter's side, and never in the receive loop: judging is a decode and a MAC, and
    /// doing that in the loop would put one conversation's datagram between an agent and every other.
    /// </remarks>
    private static async Task<ReadOnlyMemory<byte>> AcceptedAsync(ChannelReader<ReadOnlyMemory<byte>> arrived, Func<ReadOnlyMemory<byte>, bool> vet)
    {
        await foreach (ReadOnlyMemory<byte> datagram in arrived.ReadAllAsync().ConfigureAwait(false))
            if (vet(datagram)) return datagram;
        return default;                                 // the wait ended first, and nobody is left to read this
    }

    /// <summary>Put a waiter beside the others under its id, unless one of them already waits on the same address.</summary>
    private bool TryRegister(int requestId, Waiting waiting)
    {
        ImmutableArray<Waiting> now = _pending.AddOrUpdate(
            requestId,
            static (_, mine) => [mine],
            static (_, others, mine) => others.Any(other => other.From.Equals(mine.From)) ? others : others.Add(mine),
            waiting);
        return now.Contains(waiting);
    }

    /// <summary>Take a waiter out from under its id, and the id with it when it was the last.</summary>
    private void Release(int requestId, Waiting waiting)
    {
        // Compare and swap, because another request under the same id may be arriving or leaving at this moment.
        while (_pending.TryGetValue(requestId, out ImmutableArray<Waiting> held))
        {
            ImmutableArray<Waiting> rest = held.Remove(waiting);
            if (rest.Length == held.Length) return;
            if (rest.IsEmpty
                    ? _pending.TryRemove(new KeyValuePair<int, ImmutableArray<Waiting>>(requestId, held))
                    : _pending.TryUpdate(requestId, rest, held))
                return;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// No permit and no correlation slot: nothing is outstanding, because nothing is expected back. The
    /// in-flight bound exists to cap what is <i>waiting</i>, and a trap waits for nothing.
    /// </remarks>
    public async ValueTask SendAsync(
        ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await SendToAsync(datagram, target, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The one place a datagram leaves. The lane is chosen by the target, so one conversation always leaves by
    /// one socket — which is what keeps a reply's source address a meaningful check rather than a coincidence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A datagram the host will not send (<see cref="SocketError.MessageSize"/>: past 65,507 bytes over IPv4,
    /// or past a smaller per-host ceiling such as macOS's <c>net.inet.udp.maxdgram</c>) is translated into
    /// <see cref="SnmpMessageSizeException"/>. Raw, the socket's exception was outside every
    /// <c>SnmpException</c> filter in the SDK and the shell, so one oversized GET terminated a whole run; and
    /// it is not <see cref="SnmpUnreachableException"/>, because nothing is wrong with the target and sending
    /// the same bytes again — a retry, or a breaker counting it — would only be refused again.
    /// </para>
    /// <para>
    /// Every other refusal is about reaching the target — no route to its network or host, the interface
    /// down, an address this host may not send to — and is <see cref="SnmpUnreachableException"/> with
    /// <see cref="SnmpUnreachableReason.SendFailed"/>: the same thing to a caller as silence, so the
    /// retransmit asks again and the breaker counts it, and the socket's own word is the inner exception.
    /// </para>
    /// </remarks>
    private async ValueTask SendToAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken)
    {
        // An IPv4-mapped address is an IPv4 target, and goes from an IPv4 socket.
        IPEndPoint to = target.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(target.Address.MapToIPv4(), target.Port) : target;
        Socket[] sockets = to.AddressFamily == AddressFamily.InterNetwork ? _sockets : _sockets6?.Value ?? [];
        if (sockets.Length == 0)
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target,
                $"'{target}' is an {(to.AddressFamily == AddressFamily.InterNetwork ? "IPv4" : "IPv6")} address, and this exchange has no socket of that family (the host has none, or Exchange:Bind names the other)");
        Socket socket = sockets[(uint)to.GetHashCode() % (uint)sockets.Length];
        try
        {
            await socket.SendToAsync(datagram, SocketFlags.None, to, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException refused) when (refused.SocketErrorCode == SocketError.MessageSize)
        {
            throw new SnmpMessageSizeException(datagram.Length, target, refused);
        }
        catch (SocketException refused)
        {
            if (_logger.IsEnabled(LogLevel.Warning)) _logger.SendFailed(refused, target, refused.SocketErrorCode);
            throw new SnmpUnreachableException(
                SnmpUnreachableReason.SendFailed, target, $"'{target}' could not be sent to from this host: {refused.Message} ({refused.SocketErrorCode})", refused);
        }
    }

    private async ValueTask<RateLimitLease> AcquireAsync(IPEndPoint target, CancellationToken cancellationToken)
    {
        if (_inFlight is null) return UnboundedLease.Instance;

        RateLimitLease lease = await _inFlight.AcquireAsync(1, cancellationToken).ConfigureAwait(false);
        if (lease.IsAcquired) return lease;

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);              // the limiter, disposed, lets its queue go unserved
        lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter);
        lease.Dispose();
        throw new SnmpOverloadedException(
            "inFlight", target, retryAfter == default ? null : retryAfter);
    }

    /// <summary>
    /// One receive loop per socket. It never decodes: it peeks the request id, finds the waiter that asked the
    /// address the reply came from, and hands over the bytes. Parsing is the channel's job and
    /// doing it here would put a malformed datagram between an agent and every other conversation.
    /// </summary>
    private async Task ReceiveAsync(Socket socket, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65535);
        // One address for the loop's life, filled in place by the .NET 8 overload of ReceiveFromAsync: a datagram
        // nobody is waiting for -- a scan, a late reply, a malformed one -- costs no allocation. An endpoint is
        // made from it only for a reply that is about to be claimed, or for a log line that is enabled.
        // An endpoint is read back from it in the ADDRESS's family, not the socket's: a dual-mode socket bound to an
        // IPv4 address is told an IPv4 peer in IPv4 form on some platforms (macOS), and an IPv6 template refuses that
        // size -- the EndPoint overload this replaced made the same choice inside the framework.
        var address = new SocketAddress(socket.AddressFamily);
        int capacity = address.Size;                    // a receive shrinks it to what it filled; the next needs it whole again
        IPEndPoint anyV4 = new(IPAddress.Any, 0), anyV6 = new(IPAddress.IPv6Any, 0);
        IPEndPoint Peer() => (IPEndPoint)(address.Family == AddressFamily.InterNetworkV6 ? anyV6 : anyV4).Create(address);
        try
        {
            while (!token.IsCancellationRequested)
            {
                int received;
                try
                {
                    address.Size = capacity;
                    received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, address, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (SocketException failure)                 // one bad datagram is not the end of the socket
                {
                    if (_logger.IsEnabled(LogLevel.Warning)) _logger.ReceiveFailed(failure, socket.LocalEndPoint?.ToString() ?? "?");
                    continue;
                }

                if (!_codec.TryPeekRequestId(buffer.AsMemory(0, received), out int id))
                {
                    if (_logger.IsEnabled(LogLevel.Debug)) _logger.DatagramUndecodable(Peer().ToString(), received);
                    continue;
                }

                if (!_pending.TryGetValue(id, out ImmutableArray<Waiting> asked))
                {
                    if (_logger.IsEnabled(LogLevel.Debug)) _logger.ReplyUnmatched(id, Peer().ToString());   // nobody waiting: drop it
                    continue;
                }

                // A reply on a dual-mode socket from an IPv4 agent arrives IPv4-mapped; compared as the agent names itself.
                IPEndPoint source = Peer();
                var from = new IPEndPoint(SnmpSockets.Unmapped(source.Address), source.Port);
                Waiting? waiting = null;
                foreach (Waiting candidate in asked)
                {
                    if (!candidate.From.Equals(from)) continue;
                    waiting = candidate;
                    break;
                }

                if (waiting is null)
                {
                    if (_logger.IsEnabled(LogLevel.Warning)) _logger.ReplyFromWrongSource(id, source.ToString(), asked[0].From);
                    continue;
                }

                // The waiter leaves the table itself, when its exchange ends: one that judges its datagrams is
                // still waiting after the first, and one that takes the first ignores a second.
                waiting.Offer(buffer.AsSpan(0, received).ToArray());
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);                // the last datagram read, community and all
        }
    }

    /// <summary>The unbounded case still hands back a lease, so the caller's <c>using</c> pairs structurally.</summary>
    private sealed class UnboundedLease : RateLimitLease
    {
        public static readonly UnboundedLease Instance = new();
        public override bool IsAcquired => true;
        public override IEnumerable<string> MetadataNames => [];
        public override bool TryGetMetadata(string metadataName, out object? metadata) { metadata = null; return false; }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        await _stop.CancelAsync().ConfigureAwait(false);
        // The loops end before their sockets go (see UdpSnmpListener.DisposeAsync for the race the other order has).
        try { await Task.WhenAll(_receivers).ConfigureAwait(false); } catch (OperationCanceledException) { /* stopping */ }
        foreach (Socket socket in _sockets) socket.Dispose();
        if (_sockets6 is { IsValueCreated: true } six) foreach (Socket socket in six.Value) socket.Dispose();

        // Failed and not cancelled: a cancellation nobody asked for reads as a device that did not answer, and a scope's read
        // came back short instead of saying what happened to it (beta BRK-008).
        foreach (Waiting waiting in _pending.Values.SelectMany(static held => held)) waiting.Fail(new ObjectDisposedException(nameof(UdpSnmpExchange)));
        _pending.Clear();
        _inFlight?.Dispose();
        _stop.Dispose();
    }
}

/// <summary>
/// An exchange whose caller can refuse a datagram and go on waiting for its reply.
/// </summary>
/// <remarks>
/// <para>
/// The msgID of an SNMPv3 message travels in the clear, so whoever can see a request can answer it first.
/// RFC 3412 §7.2 and RFC 3414 §3.2 step 6 have a message that fails its checks <i>discarded</i> — the request
/// stays outstanding — and only the channel, which holds the keys, can make those checks. So the channel
/// judges and the exchange keeps waiting: the first datagram <c>vet</c> takes is the reply.
/// </para>
/// <para>
/// A capability beside <see cref="ISnmpExchange"/>, as <see cref="IFathomCircuit"/> is, so an exchange that
/// cannot keep waiting owes nothing: a caller that finds it absent takes the first datagram and judges it
/// afterwards.
/// </para>
/// </remarks>
internal interface ISnmpVettedExchange
{
    /// <summary>Send <paramref name="request"/> and wait for the first datagram carrying <paramref name="requestId"/> that <paramref name="vet"/> takes.</summary>
    /// <param name="request">The encoded message.</param>
    /// <param name="requestId">The id the reply must echo.</param>
    /// <param name="target">Where to send it.</param>
    /// <param name="timeout">How long to wait, refused datagrams included, before this attempt is spent.</param>
    /// <param name="vet">Whether a datagram is the reply; one it refuses is discarded and the wait goes on.</param>
    /// <param name="cancellationToken">A cancellation token, which aborts the socket operation.</param>
    ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, Func<ReadOnlyMemory<byte>, bool> vet, CancellationToken cancellationToken);
}

/// <summary>The one place a channel asks for a judged exchange, whatever exchange it was given.</summary>
internal static class SnmpVettedExchange
{
    /// <summary>
    /// <see cref="ISnmpVettedExchange.ExchangeAsync"/> where <paramref name="exchange"/> offers it; otherwise one
    /// plain exchange, whose first datagram comes back unjudged for the caller to judge.
    /// </summary>
    public static ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        this ISnmpExchange exchange, ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, Func<ReadOnlyMemory<byte>, bool> vet, CancellationToken cancellationToken)
        => exchange is ISnmpVettedExchange vetted
            ? vetted.ExchangeAsync(request, requestId, target, timeout, vet, cancellationToken)
            : exchange.ExchangeAsync(request, requestId, target, timeout, cancellationToken);
}

/// <summary>What the socket layer has to say for itself: every datagram it dropped, and why.</summary>
internal static partial class ExchangeLog
{
    // Debug: an attempt that goes unanswered is retransmitted, and a read that fails is said once at Warning by the node
    // that read it (1002, 1006); at Warning this was a line per attempt per target per tick (beta PERF-004).
    [LoggerMessage(EventId = 1300, Level = LogLevel.Debug, Message = "'{Target}' did not answer within {Timeout:0.##}s (request-id {RequestId})")]
    public static partial void NoAnswer(this ILogger logger, IPEndPoint target, double timeout, int requestId);

    [LoggerMessage(EventId = 1301, Level = LogLevel.Debug, Message = "A reply with request-id {RequestId} from {Source} matched no request in flight and was dropped")]
    public static partial void ReplyUnmatched(this ILogger logger, int requestId, string source);

    [LoggerMessage(EventId = 1302, Level = LogLevel.Warning, Message = "A reply with request-id {RequestId} came from {Source}, not from {Expected}, and was dropped")]
    public static partial void ReplyFromWrongSource(this ILogger logger, int requestId, string source, IPEndPoint expected);

    [LoggerMessage(EventId = 1303, Level = LogLevel.Debug, Message = "A datagram of {Bytes} byte(s) from {Source} could not be read as an SNMP message and was dropped")]
    public static partial void DatagramUndecodable(this ILogger logger, string source, int bytes);

    [LoggerMessage(EventId = 1304, Level = LogLevel.Warning, Message = "Receiving on {Socket} failed; the socket stays open")]
    public static partial void ReceiveFailed(this ILogger logger, Exception failure, string socket);

    [LoggerMessage(EventId = 1050, Level = LogLevel.Warning, Message = "A datagram to '{Target}' could not be sent from this host ({Error})")]
    public static partial void SendFailed(this ILogger logger, Exception failure, IPEndPoint target, SocketError error);

    [LoggerMessage(EventId = 1305, Level = LogLevel.Debug, Message = "'{Target}' did not answer; retransmitting ({Attempt} of {Retries})")]
    public static partial void Retransmitting(ILogger logger, IPEndPoint target, int attempt, int retries);

    // The target as structured state, each word a tag of the event: the framework's generator writes the
    // event and asks the tag provider for the words, so what is said about a target is decided once, here --
    // and its secrets are not among them.
    [LoggerMessage(EventId = 1311, Level = LogLevel.Warning, Message = "The circuit for '{Target}' opened: it is left alone for {Break:0.#}s, and each request meanwhile fails at once without being sent")]
    public static partial void CircuitOpened(ILogger logger, string target, double @break);

    [LoggerMessage(EventId = 1312, Level = LogLevel.Information, Message = "The circuit for '{Target}' is half-open: one request goes through to see whether it answers")]
    public static partial void CircuitHalfOpened(ILogger logger, string target);

    [LoggerMessage(EventId = 1313, Level = LogLevel.Information, Message = "The circuit for '{Target}' closed: it answered, and is asked as usual")]
    public static partial void CircuitClosed(ILogger logger, string target);

    [LoggerMessage(EventId = 1306, Level = LogLevel.Debug, Message = "opened a channel to '{Name}'")]
    public static partial void Opened(ILogger logger, string name, [TagProvider(typeof(SnmpTargetTags), nameof(SnmpTargetTags.Collect))] SnmpTarget target);
}

/// <summary>The words an event says about a target: its wire words, never its credentials.</summary>
internal static class SnmpTargetTags
{
    public static void Collect(ITagCollector tags, SnmpTarget target)
    {
        tags.Add("target.endpoint", target.EndPoint.ToString());
        tags.Add("target.version", target.Version.ToString());
        tags.Add("target.timeout", target.Timeout);
        tags.Add("target.retries", target.Retries);
        if (target.User is { } user) tags.Add("target.user", user.UserName);
    }
}
