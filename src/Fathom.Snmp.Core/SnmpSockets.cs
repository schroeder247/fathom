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

    /// <summary>Why a server cannot listen, naming where: the operating system says only that an address is in use, and a configuration has several.</summary>
    /// <param name="failure">What the bind said.</param>
    /// <param name="bind">Where it was asked to listen.</param>
    public static SocketException CannotListen(SocketException failure, IPEndPoint bind)
        => new((int)failure.SocketErrorCode, $"cannot listen on {bind}: {failure.Message}");

    /// <summary>The unspecified address of a socket's family.</summary>
    public static IPAddress Any(Socket socket) => socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;

    /// <summary>The family the substrate speaks: IPv6 dual-mode where the platform has it, so IPv4 and IPv6 targets share one socket.</summary>
    public static AddressFamily Preferred => Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;

    /// <summary>An address as a peer would name itself: an IPv4 address that arrived mapped into IPv6 on a dual-mode socket, unmapped.</summary>
    /// <param name="address">The address.</param>
    public static IPAddress Unmapped(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
