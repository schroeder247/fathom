// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Org.BouncyCastle.Tls;

namespace Fathom;

/// <summary>
/// <b>BouncyCastle's datagram seam over a connected UDP socket</b>: the manager's side, one socket per agent. A receive
/// that waits out its time answers -1, as the seam asks.
/// </summary>
internal sealed class DtlsSocketTransport(Socket socket) : DatagramTransport
{
    /// <summary>The largest UDP payload: a DTLS record is never more, and BouncyCastle subtracts its own overhead.</summary>
    public const int Limit = 65507;

    // Leave space for IPv6 and UDP headers within the minimum IPv6 link MTU.
    internal const int SendLimit = 1232;

    public int GetReceiveLimit() => Limit;

    public int GetSendLimit() => SendLimit;

    public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        try
        {
            if (!socket.Poll(Microseconds(waitMillis), SelectMode.SelectRead)) return -1;
            return socket.Receive(buffer, SocketFlags.None);
        }
        catch (SocketException refused) when (refused.SocketErrorCode is SocketError.ConnectionRefused or SocketError.ConnectionReset)
        {
            return -1;   // an ICMP port-unreachable from an earlier send: the handshake's own retransmission decides
        }
    }

    public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

    public void Send(ReadOnlySpan<byte> buffer) => socket.Send(buffer, SocketFlags.None);

    /// <summary>Whether DTLS has closed this transport: the peer's close_notify, or a fatal alert either way.</summary>
    public bool IsClosed { get; private set; }

    // The socket is the session's, and the session closes it; this only marks that DTLS is done with it.
    public void Close() => IsClosed = true;

    internal static int Microseconds(int waitMillis) => waitMillis <= 0 ? 0 : (int)Math.Min(waitMillis * 1000L, int.MaxValue);
}

/// <summary>
/// <b>BouncyCastle's datagram seam for one peer of a listening socket</b>: the agent's side. The listener reads every
/// datagram off its one socket and hands each to its peer's queue; this receives from that queue, and sends from the
/// shared socket to the peer.
/// </summary>
internal sealed class DtlsPeerTransport(Socket socket, IPEndPoint peer) : DatagramTransport, IDisposable
{
    private readonly BlockingCollection<byte[]> _inbox = new(boundedCapacity: 256);

    /// <summary>A datagram from the peer; false when the session is closed, and dropped when the queue is full, as the socket would have.</summary>
    public bool Deliver(byte[] datagram)
    {
        try
        {
            if (_inbox.IsAddingCompleted) return false;
            _inbox.TryAdd(datagram);
            return true;
        }
        catch (Exception closed) when (closed is InvalidOperationException or ObjectDisposedException)
        {
            return false;   // closed between the look and the add
        }
    }

    public int GetReceiveLimit() => DtlsSocketTransport.Limit;

    public int GetSendLimit() => DtlsSocketTransport.SendLimit;

    public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        try
        {
            if (!_inbox.TryTake(out byte[]? datagram, Math.Max(0, waitMillis))) return -1;
            int length = Math.Min(datagram.Length, buffer.Length);
            datagram.AsSpan(0, length).CopyTo(buffer);
            return length;
        }
        catch (ObjectDisposedException)
        {
            return -1;
        }
    }

    public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

    public void Send(ReadOnlySpan<byte> buffer) => socket.SendTo(buffer, SocketFlags.None, peer);

    /// <summary>Whether DTLS (or the listener) has closed this peer's transport.</summary>
    public bool IsClosed => _inbox.IsAddingCompleted;

    public void Close() => _inbox.CompleteAdding();

    public void Dispose() => _inbox.Dispose();
}

/// <summary>Sends a stateless HelloVerifyRequest to a peer that has not yet proved its address (RFC 6347 §4.2.1).</summary>
internal sealed class DtlsCookieSender(Socket socket, IPEndPoint peer) : DatagramSender
{
    public int GetSendLimit() => DtlsSocketTransport.SendLimit;

    public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

    public void Send(ReadOnlySpan<byte> buffer) => socket.SendTo(buffer, SocketFlags.None, peer);
}
