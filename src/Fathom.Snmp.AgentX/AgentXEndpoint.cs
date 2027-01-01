// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Where AgentX listens and connects</b>, in net-snmp's <c>agentXSocket</c> words, so an administrator writes
/// what snmpd.conf already says: <c>unix:/var/agentx/master</c> (or the bare path), <c>tcp:localhost:705</c>,
/// <c>tcp:[::1]:705</c>. The two transports RFC 2741 §8 maps are both the BCL's: a stream <see cref="Socket"/> over a
/// <see cref="UnixDomainSocketEndPoint"/> or an IP endpoint.
/// </summary>
internal static class AgentXEndpoint
{
    /// <summary>AgentX's well-known TCP port (RFC 2741 §8.1).</summary>
    public const int Port = 705;

    /// <summary>The Unix-domain endpoint RFC 2741 §8.2 names, and net-snmp's default.</summary>
    public const string MasterSocket = "/var/agentx/master";

    /// <summary>
    /// Where a master listens, and a subagent connects, when nothing says: net-snmp's own defaults, so a subagent built for
    /// snmpd finds Fathom's master unconfigured — the Unix socket, and on Windows (where net-snmp has none) loopback TCP.
    /// </summary>
    public static string Default => OperatingSystem.IsWindows() ? $"tcp:127.0.0.1:{Port}" : $"unix:{MasterSocket}";

    /// <summary>The endpoint an address names.</summary>
    /// <exception cref="FormatException">The text names no endpoint, with what was expected.</exception>
    public static EndPoint Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string address = text.Trim();
        if (address.StartsWith("unix:", StringComparison.OrdinalIgnoreCase)) return Unix(address[5..], text);
        if (address is ['/', ..]) return Unix(address, text);
        if (address.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) return Tcp(address[4..], text);
        throw Unreadable(text);
    }

    /// <summary>The local endpoint an AgentX master may listen on.</summary>
    /// <exception cref="FormatException">
    /// The text names no endpoint, or names one reachable beyond this host where unauthenticated AgentX is unsafe.
    /// </exception>
    public static EndPoint ParseListener(string text)
    {
        EndPoint endpoint = Parse(text);
        RequireLocal(endpoint);
        return endpoint;
    }

    /// <summary>Whether <paramref name="text"/> names an endpoint; the reason it does not, when it does not.</summary>
    public static bool TryParse(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? error)
    {
        try
        {
            _ = Parse(text ?? string.Empty);
            error = null;
            return true;
        }
        catch (FormatException unreadable)
        {
            error = unreadable.Message;
            return false;
        }
    }

    /// <summary>Whether <paramref name="text"/> names a local master listener; the reason it does not, when it does not.</summary>
    public static bool TryParseListener(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? error)
    {
        try
        {
            _ = ParseListener(text ?? string.Empty);
            error = null;
            return true;
        }
        catch (FormatException unreadable)
        {
            error = unreadable.Message;
            return false;
        }
    }

    private static UnixDomainSocketEndPoint Unix(string path, string text)
        => path.Length > 0 ? new UnixDomainSocketEndPoint(path) : throw Unreadable(text);

    private static EndPoint Tcp(string rest, string text)
    {
        if (rest.Length == 0) throw Unreadable(text);
        // A port alone is loopback: AgentX has no authentication (RFC 2741 §9), so an address that does not say where
        // listens where only this host can reach it.
        if (ushort.TryParse(rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ushort only))
            return new IPEndPoint(IPAddress.Loopback, only);
        if (IPAddress.TryParse(rest.Trim('[', ']'), out IPAddress? bare)) return new IPEndPoint(bare, Port);
        if (IPEndPoint.TryParse(rest, out IPEndPoint? literal)) return literal;

        int colon = rest.AsSpan().LastIndexOf(':');
        string host = colon < 0 ? rest : rest[..colon];
        int port = Port;
        if (colon >= 0 && !int.TryParse(rest.AsSpan(colon + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port))
            throw Unreadable(text);
        if (host.Length == 0 || port > ushort.MaxValue) throw Unreadable(text);
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            ? new IPEndPoint(IPAddress.Loopback, port)
            : new DnsEndPoint(host, port);
    }

    private static FormatException Unreadable(string text)
        => new($"'{text}' is not an AgentX address: write unix:/path (or the bare /path), or tcp:host:port (tcp:localhost:{Port}, tcp:[::1]:{Port})");

    /// <summary>The endpoint in the grammar <see cref="Parse"/> reads.</summary>
    public static string Describe(EndPoint endpoint) => endpoint switch
    {
        UnixDomainSocketEndPoint unix => $"unix:{unix}",
        IPEndPoint { AddressFamily: AddressFamily.InterNetworkV6 } ip => $"tcp:[{ip.Address}]:{ip.Port}",
        IPEndPoint ip => $"tcp:{ip.Address}:{ip.Port}",
        DnsEndPoint dns => $"tcp:{dns.Host}:{dns.Port}",
        _ => SnmpAddress.Describe(endpoint),
    };

    /// <summary>Whether listening here reaches only this host: a Unix socket, or a loopback address.</summary>
    public static bool Local(EndPoint endpoint) => endpoint switch
    {
        UnixDomainSocketEndPoint => true,
        IPEndPoint ip => IPAddress.IsLoopback(ip.Address),
        DnsEndPoint dns => dns.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static void RequireLocal(EndPoint endpoint)
    {
        if (!Local(endpoint))
            throw new FormatException($"'{Describe(endpoint)}' is not an allowed AgentX master listener: AgentX masters can listen only on a Unix socket or loopback because AgentX authenticates no peers (RFC 2741 §9); use a mutually authenticated tunnel for remote subagents");
    }

    /// <summary>
    /// A listening socket. A Unix socket's file is created with <paramref name="mode"/> — AgentX authenticates no one, so
    /// who may open the file is who may register with the master — and a stale file a previous master left is replaced,
    /// while one a live master is listening on is not.
    /// </summary>
    /// <exception cref="FormatException">The endpoint is reachable beyond this host.</exception>
    /// <exception cref="IOException">Another master is listening on that socket.</exception>
    public static Socket Listen(EndPoint endpoint, UnixFileMode mode)
    {
        // Keep the trust boundary at the bind itself: callers that already hold an EndPoint cannot bypass the
        // master-address parser, and localhost must still resolve to a loopback address below.
        RequireLocal(endpoint);
        if (endpoint is UnixDomainSocketEndPoint unix)
        {
            string path = unix.ToString();
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory && !Directory.Exists(directory))
            {
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
                else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            if (File.Exists(path))
            {
                if (Answering(unix)) throw new IOException($"an AgentX master is already listening at {path}");
                File.Delete(path);
            }

            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                socket.Bind(unix);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
                socket.Listen();
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        EndPoint bind = endpoint is DnsEndPoint named
            ? new IPEndPoint(Dns.GetHostAddresses(named.Host)[0], named.Port)
            : endpoint;
        RequireLocal(bind);
        var tcp = new Socket(bind.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            tcp.Bind(bind);
            tcp.Listen();
            return tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    // Whether a live master answers at this socket file -- the difference between a stale file and a running snmpd.
    private static bool Answering(UnixDomainSocketEndPoint unix)
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(unix);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>A connected socket to a master.</summary>
    public static async ValueTask<Socket> ConnectAsync(EndPoint endpoint, CancellationToken cancellationToken)
    {
        Socket socket = endpoint is UnixDomainSocketEndPoint
            ? new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
            : endpoint is IPEndPoint ip
                ? new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                : new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            if (socket.ProtocolType == ProtocolType.Tcp) socket.NoDelay = true;
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The transport domain the AgentX MIB reports a connection in (RFC 2742 <c>agentxConnTransportDomain</c>, a
    /// <c>TDomain</c>): RFC 3419's <c>transportDomainTcpIpv4</c>, <c>transportDomainTcpIpv6</c> or
    /// <c>transportDomainLocal</c>.
    /// </summary>
    public static Oid Domain(EndPoint endpoint) => endpoint switch
    {
        UnixDomainSocketEndPoint => TransportDomains.Append(13),
        IPEndPoint { AddressFamily: AddressFamily.InterNetworkV6, Address.ScopeId: > 0 } => TransportDomains.Append(8),
        { AddressFamily: AddressFamily.InterNetworkV6 } => TransportDomains.Append(6),
        _ => TransportDomains.Append(5),
    };

    /// <summary>
    /// The peer's address as <c>agentxConnTransportAddress</c> carries it: RFC 3419's TransportAddressIPv4/IPv6 (the
    /// address, then the port in network order), or for a Unix socket the peer's path — empty, as RFC 2742 allows,
    /// for the unnamed socket a subagent usually connects from.
    /// </summary>
    public static byte[] Address(EndPoint? peer) => peer switch
    {
        IPEndPoint ip => [.. new Fathom.Snmp.SnmpInetAddress(ip.Address).Octets, (byte)(ip.Port >> 8), (byte)ip.Port],
        UnixDomainSocketEndPoint unix when unix.ToString() is { Length: > 0 } path => System.Text.Encoding.UTF8.GetBytes(path),
        _ => [],
    };

    // RFC 3419 transportDomains: 1.3.6.1.2.1.100.1.
    private static readonly Oid TransportDomains = new([1, 3, 6, 1, 2, 1, 100, 1]);
}
