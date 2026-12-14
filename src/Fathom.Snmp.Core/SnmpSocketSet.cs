// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>One address, one socket; every address, one socket each.</b> What a listener and a receiver bind:
/// a concrete address is one socket, and an unspecified one (<c>0.0.0.0</c>, <c>[::]</c>) is one socket per
/// unicast address the host has of that family — followed through <see cref="NetworkChange"/>, so an
/// address that appears gets its socket and one that leaves loses it. Every datagram arrives with the
/// socket it came in on, and a reply leaves by that socket, so on a multi-homed host it leaves from the
/// address it was asked on — the only way a manager will accept it, and the only way .NET can arrange it:
/// <see cref="Socket.ReceiveMessageFromAsync(Memory{byte}, EndPoint, CancellationToken)"/> can say which
/// address a datagram arrived on, but <see cref="Socket.SendToAsync(ReadOnlyMemory{byte}, SocketFlags, EndPoint, CancellationToken)"/>
/// has no way to choose which it leaves from, so the socket has to be the address.
/// </summary>
internal sealed class SnmpSocketSet : IAsyncDisposable
{
    /// <summary>A datagram, where it came from, and the socket it arrived on.</summary>
    public readonly record struct Received(Socket Via, ReadOnlyMemory<byte> Datagram, IPEndPoint From);

    private readonly IPEndPoint _bind;
    private readonly ILogger? _logger;
    private readonly Channel<Received> _received;
    private readonly Dictionary<IPAddress, Bound> _sockets = [];
    private readonly System.Threading.Lock _gate = new();
    private readonly bool _following;
    private readonly int _receiveBuffer;
    private int _port;
    private int _disposed;

    /// <summary>Bind, and start receiving.</summary>
    /// <param name="bind">The address, or the unspecified address of a family, and the port (0 for any free one).</param>
    /// <param name="capacity">How many datagrams may wait for a consumer before the sockets stop reading.</param>
    /// <param name="logger">Where binding is said; silent when <see langword="null"/>.</param>
    /// <param name="receiveBuffer">The receive buffer asked of the kernel per socket.</param>
    public SnmpSocketSet(IPEndPoint bind, int capacity = 1024, ILogger? logger = null, int receiveBuffer = SnmpSockets.DefaultReceiveBuffer)
    {
        _bind = bind ?? throw new ArgumentNullException(nameof(bind));
        _logger = logger;
        _receiveBuffer = receiveBuffer;
        // Many writers (a receive loop per socket) and many readers (a listener's workers): neither single-reader
        // nor single-writer is a promise this queue can make, so it makes neither.
        _received = Channel.CreateBounded<Received>(new BoundedChannelOptions(Math.Max(1, capacity)) { FullMode = BoundedChannelFullMode.Wait });
        _port = bind.Port;

        if (Unspecified(bind.Address))
        {
            foreach (IPAddress address in Addresses()) Open(address);
            // A host with no address of the family at all: bind the unspecified address itself, so a listener
            // exists, and let the follow add sockets as addresses arrive.
            if (_sockets.Count == 0) Open(bind.Address);
            NetworkChange.NetworkAddressChanged += OnAddressChanged;
            _following = true;
        }
        else
        {
            Open(bind.Address);
        }

        EndPoint = new IPEndPoint(bind.Address, _port);
        SocketSetLog.Bound(_logger, EndPoint, _sockets.Count);
    }

    /// <summary>What was asked for, with the port actually bound.</summary>
    public IPEndPoint EndPoint { get; }

    /// <summary>Every address bound right now.</summary>
    public IReadOnlyList<IPEndPoint> EndPoints
    {
        get { lock (_gate) return [.. _sockets.Values.Select(bound => (IPEndPoint)bound.Socket.LocalEndPoint!)]; }
    }

    /// <summary>What arrives, in the order it arrived, with the socket it arrived on.</summary>
    public ChannelReader<Received> Datagrams => _received.Reader;

    /// <summary>Send by a given socket — the one a request arrived on, so the reply leaves from the address it was asked on.</summary>
    /// <param name="via">The socket.</param>
    /// <param name="datagram">The bytes.</param>
    /// <param name="to">Where.</param>
    /// <param name="cancellationToken">Aborts the send.</param>
    public static ValueTask<int> SendAsync(Socket via, ReadOnlyMemory<byte> datagram, IPEndPoint to, CancellationToken cancellationToken)
        => via.SendToAsync(datagram, SocketFlags.None, to, cancellationToken);

    private static bool Unspecified(IPAddress address) => address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);

    // Every unicast address on an interface that is up -- loopback included, because "snmpwalk localhost" is
    // the first thing anyone does. An unspecified IPv6 bind ([::]) means every address of both families, the
    // way a dual-mode wildcard socket would; an unspecified IPv4 bind (0.0.0.0) means IPv4 alone.
    private IEnumerable<IPAddress> Addresses()
        => NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .Where(address => address.AddressFamily == _bind.AddressFamily
                || (_bind.AddressFamily == AddressFamily.InterNetworkV6 && address.AddressFamily == AddressFamily.InterNetwork))
            .Distinct();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the socket and its stop are held by the Bound record until CloseAsync disposes them")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2025:Ensure tasks using IDisposable instances complete before the instances are disposed", Justification = "CloseAsync awaits the loop before it disposes the socket")]
    private void Open(IPAddress address)
    {
        // A socket of the address's own family, so a reply's source is the address exactly as the request named it.
        Socket socket = SnmpSockets.Datagram(address.AddressFamily, _receiveBuffer, exclusive: true);
        try
        {
            socket.Bind(new IPEndPoint(address, _port));
        }
        catch (SocketException failure)
        {
            // An address that will not take the port (another process, a stale address) is left out and said;
            // the rest still serve. The first bind, though, must succeed: a listener on nothing is no listener.
            socket.Dispose();
            if (_sockets.Count == 0 && !Unspecified(address)) throw;
            SocketSetLog.BindFailed(_logger, failure, new IPEndPoint(address, _port));
            return;
        }

        if (_port == 0) _port = ((IPEndPoint)socket.LocalEndPoint!).Port;                 // the first socket picks the port for all
        var stop = new CancellationTokenSource();
        _sockets[address] = new Bound(socket, stop, Task.Run(() => ReceiveAsync(socket, stop.Token)));
    }

    private void OnAddressChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        List<Bound> gone = [];
        int added = 0;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            HashSet<IPAddress> now = [.. Addresses()];
            foreach (IPAddress address in _sockets.Keys.Where(address => !Unspecified(address) && !now.Contains(address)).ToArray())
            {
                gone.Add(_sockets[address]);
                _sockets.Remove(address);
            }

            foreach (IPAddress address in now.Where(address => !_sockets.ContainsKey(address)))
            {
                Open(address);
                added++;
            }
        }

        foreach (Bound bound in gone) _ = bound.CloseAsync();
        if (added > 0 || gone.Count > 0) SocketSetLog.AddressesChanged(_logger, EndPoint, added, gone.Count);
    }

    private async Task ReceiveAsync(Socket socket, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65535);
        EndPoint any = new IPEndPoint(SnmpSockets.Any(socket), 0);
        try
        {
            while (!token.IsCancellationRequested)
            {
                SocketReceiveFromResult from;
                try
                {
                    from = await socket.ReceiveFromAsync(buffer, any, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException failure)                                          // one bad datagram is not the end of the socket
                {
                    // Said, as the exchange says its own (1304): an agent whose receives fail is deaf, and silence
                    // here would look from the manager's side like a host that is down.
                    if (_logger?.IsEnabled(LogLevel.Warning) == true) SocketSetLog.ReceiveFailed(_logger, failure, socket.LocalEndPoint?.ToString() ?? "?");
                    continue;
                }

                ReadOnlyMemory<byte> datagram = buffer.AsMemory(0, from.ReceivedBytes).ToArray();
                await _received.Writer.WriteAsync(new Received(socket, datagram, (IPEndPoint)from.RemoteEndPoint), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
        catch (ChannelClosedException)
        {
            // the set is disposed
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);                // the last datagram read, community and all
        }
    }

    private sealed record Bound(Socket Socket, CancellationTokenSource Stop, Task Loop)
    {
        // Cancel, wait for the loop that uses the socket to end, THEN dispose the socket: a receive loop between
        // its token check and its ReceiveFromAsync would otherwise see a disposed handle.
        public async Task CloseAsync()
        {
            await Stop.CancelAsync().ConfigureAwait(false);
            try { await Loop.ConfigureAwait(false); } catch (OperationCanceledException) { /* stopping */ }
            Socket.Dispose();
            Stop.Dispose();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_following) NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        Bound[] all;
        lock (_gate)
        {
            all = [.. _sockets.Values];
            _sockets.Clear();
        }

        foreach (Bound bound in all) await bound.CloseAsync().ConfigureAwait(false);
        _received.Writer.TryComplete();
    }
}

/// <summary>What a socket set has to say for itself.</summary>
internal static partial class SocketSetLog
{
    [LoggerMessage(EventId = 1610, Level = LogLevel.Information, Message = "listening on {EndPoint}: {Sockets} socket(s), one per address")]
    public static partial void Bound(ILogger? logger, IPEndPoint endPoint, int sockets);

    [LoggerMessage(EventId = 1611, Level = LogLevel.Information, Message = "the host's addresses changed; {EndPoint} now has {Added} more socket(s) and {Removed} fewer")]
    public static partial void AddressesChanged(ILogger? logger, IPEndPoint endPoint, int added, int removed);

    [LoggerMessage(EventId = 1612, Level = LogLevel.Warning, Message = "{EndPoint} could not be bound and is left out; the other addresses still serve")]
    public static partial void BindFailed(ILogger? logger, Exception failure, IPEndPoint endPoint);

    [LoggerMessage(EventId = 1613, Level = LogLevel.Warning, Message = "Receiving on {Socket} failed; that datagram is lost, and the socket stays open")]
    public static partial void ReceiveFailed(ILogger? logger, Exception failure, string socket);
}
