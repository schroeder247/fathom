// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;

namespace Fathom.Snmp;

/// <summary>
/// The one place a textual endpoint becomes a validated <see cref="IPEndPoint"/>. It reimplements no parsing or
/// resolution: <see cref="IPEndPoint"/> parses IP-literal endpoints, <see cref="Uri"/> parses and validates a
/// <c>host:port</c> with a DNS name (rejecting a bad port or host itself), and <see cref="Dns"/> resolves the
/// name — the BCL wrote all three. What lives here is only the SNMP <em>policy</em> the four hosts of this SDK
/// (the PowerShell module, the file-config binder, the CLI) each used to repeat: prefer IPv4 when a name offers
/// both families, default the port to <see cref="DefaultPort"/>, and turn a <b>malformed or unresolvable
/// endpoint into a throw</b> where the address is formed, not a timeout at the first request.
/// </summary>
public static class SnmpAddress
{
    /// <summary>The default SNMP port (UDP/161) applied when an endpoint names no port.</summary>
    public const int DefaultPort = 161;

    /// <summary>The port a manager receives traps and informs on (UDP/162, RFC 3417 §3), when an endpoint names no port.</summary>
    public const int NotificationPort = 162;

    /// <summary>
    /// Parse an endpoint to an <see cref="EndPoint"/> <b>without</b> resolving it — a literal becomes an
    /// <see cref="IPEndPoint"/>, a DNS name becomes a <see cref="DnsEndPoint"/> (host + port, unresolved). This
    /// is the lazy face a builder uses: it does no I/O, so a target is pure data until a resolving policy runs.
    /// Validation of the <c>host:port</c> shape (via <see cref="Uri"/>) still happens here — a malformed
    /// endpoint throws — only the DNS lookup is deferred.
    /// </summary>
    /// <exception cref="FormatException">The endpoint is malformed (bad <c>host:port</c> shape or port range).</exception>
    public static EndPoint Parse(string endpoint, int defaultPort = DefaultPort)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (string.IsNullOrWhiteSpace(endpoint)) throw new FormatException("an endpoint must not be empty");
        if (IPEndPoint.TryParse(endpoint, out IPEndPoint? literal))
            return literal.Port == 0 ? new IPEndPoint(literal.Address, defaultPort) : literal;
        if (!Uri.TryCreate($"snmp://{endpoint}", UriKind.Absolute, out Uri? uri) || uri.HostNameType == UriHostNameType.Unknown)
            throw new FormatException($"'{endpoint}' is not a valid host:port");
        return new DnsEndPoint(uri.IdnHost, uri.IsDefaultPort ? defaultPort : uri.Port);
    }

    /// <summary>Render an endpoint as <c>host:port</c> — an IP literal directly, a name unwrapped from its
    /// <see cref="DnsEndPoint"/> (so a target's default name and its export keep the host, not the family-prefixed form).</summary>
    public static string Describe(EndPoint endpoint) => endpoint switch
    {
        IPEndPoint ip => ip.ToString(),
        DnsEndPoint dns => $"{dns.Host}:{dns.Port}",
        _ => endpoint.ToString() ?? string.Empty,
    };

    /// <summary>
    /// Resolve a target's <see cref="DnsEndPoint"/> to an <see cref="IPEndPoint"/> (IPv4 preferred), or pass
    /// it through when it is already a literal or already resolved. Idempotent, so re-running costs nothing.
    /// </summary>
    /// <remarks>
    /// The wire offers the OPERATION; the policy that applies it at ingestion is composition and lives with
    /// the tree. Keeping the delegate out of here is what stops the wire depending on the shape above it.
    /// </remarks>
    /// <param name="target">The target to resolve.</param>
    public static SnmpTarget Resolve(SnmpTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.EndPoint is not DnsEndPoint dns || target.Resolved is not null) return target;
        try { return target with { Resolved = new IPEndPoint(ResolveHost(dns.Host), dns.Port) }; }
        catch (FormatException ex) { throw new FormatException($"target '{target.Name}': {ex.Message}", ex); }
    }

    /// <summary>Resolve a bare host (name or IP literal) to a single address, IPv4 preferred.</summary>
    /// <exception cref="FormatException">The name resolves to no address.</exception>
    public static IPAddress ResolveHost(string host)
    {
        if (IPAddress.TryParse(host, out IPAddress? literal)) return literal;
        try
        {
            IPAddress[] addresses = Dns.GetHostAddresses(host);
            return Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault()
                ?? throw new FormatException($"'{host}' resolved to no addresses");
        }
        catch (SocketException ex)
        {
            throw new FormatException($"could not resolve host '{host}' — {ex.Message}", ex);
        }
    }
}
