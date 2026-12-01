// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;

namespace Fathom;

/// <summary>
/// <b>How every socket in the SDK is prepared</b>, said once: a receive buffer sized for a burst rather than
/// the kernel's default, the Windows control that stops an ICMP port-unreachable from surfacing as a receive
/// error on the socket that sent the datagram, exclusive address use where the platform honours it, and
/// dual-mode IPv6 where the platform has it, so one socket speaks to both families.
/// </summary>
internal static class SnmpSockets
{
    /// <summary>Four megabytes: a burst of twenty thousand replies at the largest datagram, on a socket the kernel would otherwise give a few hundred kilobytes.</summary>
    public const int DefaultReceiveBuffer = 4 * 1024 * 1024;

    // SIO_UDP_CONNRESET: _WSAIOW(IOC_VENDOR, 12). Off, a UDP socket on Windows keeps receiving after a peer
    // answered a datagram with ICMP port unreachable; on, the next receive throws ConnectionReset.
    private const int UdpConnectionReset = unchecked((int)0x9800000C);

    /// <summary>A datagram socket for <paramref name="family"/>: dual-mode when IPv6 is asked for and the platform has it.</summary>
    /// <param name="family">The family; <see cref="AddressFamily.InterNetworkV6"/> is dual-mode.</param>
    /// <param name="receiveBuffer">The receive buffer to ask the kernel for.</param>
    /// <param name="exclusive">Whether the port is this socket's alone -- a server's socket; a client's ephemeral port needs nothing.</param>
    public static Socket Datagram(AddressFamily family, int receiveBuffer, bool exclusive)
    {
        var socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (family == AddressFamily.InterNetworkV6) socket.DualMode = true;
            if (exclusive && OperatingSystem.IsWindows()) socket.ExclusiveAddressUse = true;   // SO_EXCLUSIVEADDRUSE: no hijacking; Linux is exclusive by default
            if (receiveBuffer > 0) socket.ReceiveBufferSize = receiveBuffer;                      // capped by the kernel (rmem_max); a hint, never an error
            if (OperatingSystem.IsWindows()) socket.IOControl(UdpConnectionReset, [0, 0, 0, 0], null);
        }
        catch (SocketException)
        {
            // A platform that refuses an option keeps the socket: the options are tuning, not correctness.
        }

        return socket;
    }

    /// <summary>Bind a client's socket to a port of <paramref name="local"/> the kernel chooses -- on macOS and Windows, one it has also checked against IPv4.</summary>
    /// <param name="socket">The socket, unbound.</param>
    /// <param name="local">The address; the unspecified one of the socket's family, or an address it can bind.</param>
    /// <remarks>
    /// <para>
    /// macOS chooses an IPv6 socket's ephemeral port without asking whether an IPv4 socket holds it. Beside three thousand
    /// IPv4 sockets on <c>127.0.0.1</c>, a dual-mode socket bound to <c>[::]:0</c> was given one of their ports 569 times
    /// in three thousand -- the odds of drawing at random -- and a datagram to <c>127.0.0.1:port</c> then went to the IPv4
    /// socket. For the exchange that is a reply delivered to whichever agent, twin or other process holds its port, and a
    /// read that times out. The IPv4 allocator does ask (none in three thousand), and so does a bind that names the port:
    /// a dual-mode socket is refused <see cref="SocketError.AddressAlreadyInUse"/> on a port any IPv4 socket holds. So on
    /// macOS the IPv4 allocator chooses the port and the dual-mode socket binds it by name; one taken in between is
    /// refused, and another is chosen.
    /// </para>
    /// <para>
    /// Windows does the same: beside two thousand IPv4 sockets on <c>127.0.0.1</c>, a dual-mode socket bound to
    /// <c>[::]:0</c> lost a reply to one of them within forty exchanges on the CI's Windows runner, and agents and twins
    /// served on loopback in the same process timed reads out now and then the same way. So Windows chooses through the
    /// IPv4 allocator too. Linux checks both families when it chooses a dual-mode socket's port, so there the kernel's own
    /// choice stands; <c>AddressFamilyTests</c> holds every platform the gate runs on to that.
    /// </para>
    /// </remarks>
    public static void BindEphemeral(Socket socket, IPAddress local)
    {
        // A socket that cannot receive IPv4 cannot have an IPv4 reply taken from it: v6-only, or bound to an IPv6 address.
        bool receivesIPv4 = Socket.OSSupportsIPv4 && socket.AddressFamily == AddressFamily.InterNetworkV6 && socket.DualMode
            && (local.Equals(IPAddress.IPv6Any) || local.IsIPv4MappedToIPv6);
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()) || !receivesIPv4)
        {
            socket.Bind(new IPEndPoint(local, 0));
            return;
        }

        IPAddress v4 = local.Equals(IPAddress.IPv6Any) ? IPAddress.Any : local.MapToIPv4();
        // Windows lets a socket bind every address of a port that another socket holds on one address; exclusive, the bind
        // is refused instead, so a port an IPv4 socket takes between the choice and the bind is chosen again, and none
        // can take it after.
        if (OperatingSystem.IsWindows())
        {
            try { socket.ExclusiveAddressUse = true; }
            catch (SocketException) { }                                                       // tuning, as in Datagram
        }

        for (int attempt = 1; ; attempt++)
        {
            int port;
            using (var chooser = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                chooser.Bind(new IPEndPoint(v4, 0));
                port = ((IPEndPoint)chooser.LocalEndPoint!).Port;
            }

            try
            {
                socket.Bind(new IPEndPoint(local, port));
                return;
            }
            catch (SocketException taken) when (taken.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied && attempt < ChoosingAttempts)
            {
                // Taken between the choice and the bind; choose again. Windows says AccessDenied for a port another socket
                // holds with SO_EXCLUSIVEADDRUSE, as the SDK's own listeners do.
            }
        }
    }

    // A port is taken between the choice and the bind only by a bind racing this one; a handful of attempts outlasts that,
    // and past them the refusal is the caller's, as an ordinary bind's would be.
    private const int ChoosingAttempts = 8;

    /// <summary>The unspecified address of a socket's family.</summary>
    public static IPAddress Any(Socket socket) => socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;

    /// <summary>The family the substrate speaks: IPv6 dual-mode where the platform has it, so IPv4 and IPv6 targets share one socket.</summary>
    public static AddressFamily Preferred => Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;

    /// <summary>An address as a peer would name itself: an IPv4 address that arrived mapped into IPv6 on a dual-mode socket, unmapped.</summary>
    /// <param name="address">The address.</param>
    public static IPAddress Unmapped(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
