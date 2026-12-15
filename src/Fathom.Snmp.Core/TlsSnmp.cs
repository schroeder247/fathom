// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// How a certificate's identity becomes a <c>tmSecurityName</c> (RFC 6353 <c>snmpTlstmCertToTSNMapType</c>).
/// </summary>
public enum SnmpTlsMapping
{
    /// <summary>The name the rule gives (<c>snmpTlstmCertSpecified</c>).</summary>
    Specified,

    /// <summary>The certificate's first rfc822Name subjectAltName (<c>snmpTlstmCertSANRFC822Name</c>).</summary>
    SanRfc822Name,

    /// <summary>The certificate's first dNSName subjectAltName, lower-cased (<c>snmpTlstmCertSANDNSName</c>).</summary>
    SanDnsName,

    /// <summary>The certificate's first iPAddress subjectAltName: dotted for IPv4, 32 lower-case hex digits for IPv6 (<c>snmpTlstmCertSANIpAddress</c>).</summary>
    SanIpAddress,

    /// <summary>The first of the three above the certificate carries, in that order (<c>snmpTlstmCertSANAny</c>).</summary>
    SanAny,

    /// <summary>The subject's CommonName (<c>snmpTlstmCertCommonName</c>).</summary>
    CommonName,
}

/// <summary>
/// One row of RFC 6353's <c>snmpTlstmCertToTSNTable</c>: the certificate it applies to, by fingerprint — the
/// presented certificate itself, or a CA it chains to — and how that certificate's identity is named.
/// </summary>
/// <param name="Fingerprint">The certificate's SHA-256 hash, as hex (colons or spaces between octets are ignored).</param>
/// <param name="Mapping">How the presented certificate is named.</param>
/// <param name="Name">The name, for <see cref="SnmpTlsMapping.Specified"/>.</param>
public sealed record SnmpTlsCertificateRule(string Fingerprint, SnmpTlsMapping Mapping, string? Name = null)
{
    internal byte[] Hash { get; } = Convert.FromHexString(Fingerprint.Replace(":", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal));
}

/// <summary>
/// <b>Who a TLS peer is</b>: the ordered rules that turn the certificate a client presents into the
/// <c>tmSecurityName</c> the Transport Security Model hands to access control (RFC 6353 §5.3.2,
/// <c>snmpTlstmCertToTSNTable</c>). The first rule whose fingerprint names the presented certificate, or a CA in its
/// validated chain, and whose mapping yields a name, decides; a certificate no rule names is refused.
/// <code>
/// new SnmpTlsCertificateMap()
///     .Add("4F:0A:…", SnmpTlsMapping.Specified, "ops")      // this certificate is "ops"
///     .Add("9C:21:…", SnmpTlsMapping.SanDnsName);           // anything the lab CA issued, by its DNS name
/// </code>
/// </summary>
public sealed class SnmpTlsCertificateMap : List<SnmpTlsCertificateRule>
{
    /// <summary>Add a rule, after those already held.</summary>
    /// <param name="fingerprint">The SHA-256 fingerprint of the certificate or its CA, as hex.</param>
    /// <param name="mapping">How the presented certificate is named.</param>
    /// <param name="name">The name, for <see cref="SnmpTlsMapping.Specified"/>.</param>
    public SnmpTlsCertificateMap Add(string fingerprint, SnmpTlsMapping mapping, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        if (mapping is SnmpTlsMapping.Specified && string.IsNullOrEmpty(name))
            throw new ArgumentException("a Specified mapping names the security name it gives", nameof(name));
        Add(new SnmpTlsCertificateRule(fingerprint, mapping, name));
        return this;
    }

    /// <summary>
    /// The <c>tmSecurityName</c> for a presented certificate, or <see langword="null"/> when no rule names it.
    /// A rule that names a CA applies only when the chain to it validated; one that names the certificate itself
    /// needs no chain, which is how a self-signed device certificate is admitted.
    /// </summary>
    /// <param name="presented">The peer's certificate.</param>
    /// <param name="chain">The chain built for it, when one was.</param>
    /// <param name="chainValid">Whether that chain validated.</param>
    public string? NameOf(X509Certificate2 presented, X509Chain? chain = null, bool chainValid = false)
    {
        ArgumentNullException.ThrowIfNull(presented);
        byte[] own = presented.GetCertHash(HashAlgorithmName.SHA256);
        byte[][] issuers = chainValid && chain is not null
            ? [.. chain.ChainElements.Skip(1).Select(element => element.Certificate.GetCertHash(HashAlgorithmName.SHA256))]
            : [];
        foreach (SnmpTlsCertificateRule rule in this)
        {
            if (!rule.Hash.AsSpan().SequenceEqual(own) && !issuers.Any(issuer => rule.Hash.AsSpan().SequenceEqual(issuer))) continue;
            if (Named(presented, rule) is { Length: > 0 } name) return name;
        }

        return null;
    }

    /// <summary>
    /// This map as an agent serves it (RFC 6353 §7), read-only: <c>snmpTlstmCertToTSNCount.0</c> and a
    /// <c>snmpTlstmCertToTSNTable</c> row per rule, numbered from 1 in the order the rules are tried. A fingerprint is
    /// an <c>SnmpTLSFingerprint</c> (the TLS hash algorithm, 4 for SHA-256, then the hash), the map type the
    /// <c>snmpTlstmCertToTSNMIdentities</c> identity for <see cref="SnmpTlsCertificateRule.Mapping"/>, and the data
    /// the <see cref="SnmpTlsCertificateRule.Name"/> a <see cref="SnmpTlsMapping.Specified"/> rule gives; each row is
    /// <c>readOnly</c> and <c>active</c>.
    /// </summary>
    public IEnumerable<Varbind> ToVarbinds()
    {
        var bindings = new List<Varbind>(1 + (Count * 5)) { new(Tlstm.CertToTsnCount, SnmpValue.Gauge32((uint)Count)) };
        for (uint column = 2; column <= 6; column++)
        {
            for (int i = 0; i < Count; i++)
            {
                SnmpTlsCertificateRule rule = this[i];
                SnmpValue value = column switch
                {
                    2 => SnmpValue.OctetString([Tlstm.Sha256, .. rule.Hash]),
                    3 => SnmpValue.ObjectIdentifier(Tlstm.MapTypes.Append((uint)rule.Mapping + 1)),
                    4 => SnmpValue.OctetString(rule.Mapping is SnmpTlsMapping.Specified ? rule.Name ?? string.Empty : string.Empty),
                    5 => SnmpValue.Integer(5),     // readOnly: the map is configuration, not rows a manager created
                    _ => SnmpValue.Integer(1),     // active
                };
                bindings.Add(new Varbind(Tlstm.CertToTsnEntry.Append(column).Append((uint)i + 1), value));
            }
        }

        return bindings;
    }

    private static class Tlstm
    {
        public const byte Sha256 = 4;   // the TLS HashAlgorithm registry's sha256 (RFC 5246 §7.4.1.4.1)
        public static readonly Fathom.Snmp.Oid CertToTsnCount = Fathom.Snmp.Oid.Parse("1.3.6.1.2.1.198.2.2.1.1.0");
        public static readonly Fathom.Snmp.Oid CertToTsnEntry = Fathom.Snmp.Oid.Parse("1.3.6.1.2.1.198.2.2.1.3.1");
        public static readonly Fathom.Snmp.Oid MapTypes = Fathom.Snmp.Oid.Parse("1.3.6.1.2.1.198.1.1");
    }

    /// <summary>The SHA-256 fingerprint of <paramref name="certificate"/>, as colon-separated hex — the form a rule takes.</summary>
    /// <param name="certificate">The certificate.</param>
    public static string FingerprintOf(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)).Chunk(2).Select(pair => new string(pair)).Aggregate((a, b) => a + ":" + b);
    }

    private static string? Named(X509Certificate2 certificate, SnmpTlsCertificateRule rule)
    {
        X509SubjectAlternativeNameExtension? san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        string? Email() => certificate.GetNameInfo(X509NameType.EmailName, forIssuer: false) is { Length: > 0 } email && san is not null ? email : null;
#pragma warning disable CA1308 // RFC 6353 snmpTlstmCertSANDNSName: "the DNS name ... converted to lowercase" -- the RFC's rule, not a normalisation choice
        string? Dns() => san?.EnumerateDnsNames().FirstOrDefault()?.ToLowerInvariant();
#pragma warning restore CA1308
        string? Ip() => san?.EnumerateIPAddresses().FirstOrDefault() is { } address
            ? address.AddressFamily is AddressFamily.InterNetwork ? address.ToString() : Convert.ToHexStringLower(address.GetAddressBytes())
            : null;
        return rule.Mapping switch
        {
            SnmpTlsMapping.Specified => rule.Name,
            SnmpTlsMapping.SanRfc822Name => Email(),
            SnmpTlsMapping.SanDnsName => Dns(),
            SnmpTlsMapping.SanIpAddress => Ip(),
            SnmpTlsMapping.SanAny => Email() ?? Dns() ?? Ip(),
            SnmpTlsMapping.CommonName => certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
            _ => null,
        };
    }
}

/// <summary>
/// <b>An <see cref="ISnmpExchange"/> over TLS</b> (RFC 6353): one TLS session per agent, opened on the first
/// request and kept, every request written to it and every reply read back and matched by its <c>msgID</c>. Give it a
/// <see cref="TsmCodec"/> and the ordinary channel speaks SNMPv3 under the Transport Security Model:
/// <code>new SnmpChannel(target, new TlsSnmpExchange(_ => tls), new TsmCodec())</code>
/// </summary>
/// <remarks>
/// The TLS options decide who the client is (its certificate) and whom it trusts (the validation callback —
/// <see cref="SnmpTls.Expect(string)"/> pins an agent by fingerprint, as RFC 6353's <c>snmpTlstmAddrServerFingerprint</c>
/// does). A session that fails is dropped with everything waiting on it, and the next request opens another.
/// </remarks>
public sealed class TlsSnmpExchange : ISnmpExchange
{
    private readonly SnmpStreamExchange _sessions;

    // Each options instance's own trust decision, kept once: the counting wrapper goes on the instance the caller hands
    // back, and an instance handed back again must not be wrapped around its own wrapper.
    private readonly ConditionalWeakTable<SslClientAuthenticationOptions, StrongBox<RemoteCertificateValidationCallback?>> _judges = new();

    /// <summary>An exchange that opens TLS sessions with <paramref name="options"/>, asked per agent.</summary>
    /// <param name="options">The TLS client options for an agent: its client certificate, and how the agent's certificate is judged.</param>
    /// <param name="logger">Where a session that fails is said.</param>
    /// <param name="clock">The clock a request's timeout runs on.</param>
    public TlsSnmpExchange(Func<IPEndPoint, SslClientAuthenticationOptions> options, ILogger<TlsSnmpExchange>? logger = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _sessions = new SnmpStreamExchange("TLS", async (target, network, token) =>
        {
            SslClientAuthenticationOptions client = options(target);
            RemoteCertificateValidationCallback? judge = _judges.GetValue(client, made => new(made.RemoteCertificateValidationCallback)).Value;
            client.RemoteCertificateValidationCallback = Statistics.Judging(judge);
            var tls = new SslStream(network, leaveInnerStreamOpen: false);
            try
            {
                await tls.AuthenticateAsClientAsync(client, token).ConfigureAwait(false);
                return (tls, tls.SslProtocol.ToString());
            }
            catch
            {
                await tls.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }, logger, clock, Statistics);
    }

    /// <summary>This exchange's snmpTlstmSession counters (RFC 6353 §10): the sessions it opened, closed and failed to open, and the agents it did not trust.</summary>
    public SnmpTlstmStatistics Statistics { get; } = new();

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

/// <summary>Helpers that shape the BCL's TLS options to RFC 6353.</summary>
public static class SnmpTls
{
    /// <summary>The IANA port for SNMP over TLS: commands to an agent (RFC 6353 §10).</summary>
    public const int AgentPort = 10161;

    /// <summary>The IANA port for SNMP over TLS: notifications to a manager (RFC 6353 §10).</summary>
    public const int NotificationPort = 10162;

    /// <summary>
    /// A validation callback that trusts the peer whose certificate has this SHA-256 fingerprint, chain or no
    /// chain — RFC 6353's <c>snmpTlstmAddrServerFingerprint</c>, and how a self-signed agent is pinned.
    /// </summary>
    /// <param name="fingerprint">The peer certificate's SHA-256 fingerprint, as hex.</param>
    public static RemoteCertificateValidationCallback Expect(string fingerprint)
    {
        var rule = new SnmpTlsCertificateRule(fingerprint, SnmpTlsMapping.Specified, "peer");
        return (_, certificate, _, _) => certificate is not null
            && X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()).GetCertHash(HashAlgorithmName.SHA256).AsSpan().SequenceEqual(rule.Hash);
    }

    /// <summary>
    /// TLS client options for an agent: present <paramref name="certificate"/>, and trust the agent by
    /// <paramref name="validation"/>, at the TLS versions the operating system allows (1.2 and 1.3 on every supported one).
    /// </summary>
    /// <param name="certificate">The manager's certificate, with its private key.</param>
    /// <param name="validation">How the agent's certificate is judged; <see cref="Expect(string)"/> pins one.</param>
    /// <param name="targetHost">The name the agent is reached by, for SNI and name checks; empty to send none.</param>
    public static SslClientAuthenticationOptions Client(X509Certificate2 certificate, RemoteCertificateValidationCallback? validation = null, string targetHost = "")
        => new()
        {
            TargetHost = targetHost,
            ClientCertificates = [certificate],
            RemoteCertificateValidationCallback = validation,
        };
}

/// <summary>
/// <b>Hosts an <see cref="ISnmpAgent"/> on TLS</b> (RFC 6353), under the Transport Security Model (RFC 5591):
/// each connection's client certificate is named by an <see cref="SnmpTlsCertificateMap"/>, and every message it
/// sends reaches the agent as security model 4, that name, at <c>authPriv</c> — a TLS session authenticates and
/// encrypts, so that is the level it gives (RFC 5591 §5.2). Compose VACM over the agent as for any other model
/// (<c>vacm.AddPrincipal(TsmCodec.SecurityModel, name, group)</c>).
/// </summary>
/// <remarks>
/// A connection whose certificate no rule names is closed during the handshake; a message under another security
/// model, or that asks for more than the session gives, is dropped and logged. Each connection is read by its own
/// loop and answered in order, as RFC 6353 asks of a stream.
/// </remarks>
public sealed class TlsSnmpListener : ISnmpListener
{
    private readonly SnmpStreamListener _connections;

    /// <summary>Bind and begin serving.</summary>
    /// <param name="agent">What answers the requests.</param>
    /// <param name="bind">Where to listen; <see cref="SnmpTls.AgentPort"/> is the IANA port.</param>
    /// <param name="certificate">The agent's certificate, with its private key.</param>
    /// <param name="clients">Who may connect, and the security name each is.</param>
    /// <param name="logger">Where a refused connection or an undecodable message is said.</param>
    public TlsSnmpListener(ISnmpAgent agent, IPEndPoint bind, X509Certificate2 certificate, SnmpTlsCertificateMap clients, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(clients);
        ILogger log = logger ?? NullLogger.Instance;
        var answerer = new SnmpTsmAnswerer(agent, "TLS", log);
        _connections = new SnmpStreamListener(
            bind, "TLS", (network, _, token) => AdmitAsync(network, certificate, clients, Statistics, token), answerer.AnswerAsync, log, Statistics);
        EndPoint = _connections.EndPoint;
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint { get; }

    /// <summary>This listener's snmpTlstmSession counters (RFC 6353 §10): the sessions it accepted and saw end, and the clients its map named no one.</summary>
    public SnmpTlstmStatistics Statistics { get; } = new();

    private static async Task<(Stream Stream, string Name)> AdmitAsync(
        NetworkStream network, X509Certificate2 certificate, SnmpTlsCertificateMap clients, SnmpTlstmStatistics statistics, CancellationToken token)
    {
        string? name = null;
        var tls = new SslStream(network, leaveInnerStreamOpen: false);
        try
        {
            await tls.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    ClientCertificateRequired = true,
                    // RFC 6353 §5.3.2: the client is whoever the map says its certificate is, and no one otherwise.
                    RemoteCertificateValidationCallback = (_, presented, chain, errors) =>
                    {
                        if (presented is not null)
                        {
                            using X509Certificate2 client = X509CertificateLoader.LoadCertificate(presented.GetRawCertData());
                            name = clients.NameOf(client, chain, errors is SslPolicyErrors.None);
                        }

                        if (name is null) statistics.Count(SnmpTlstmStatistics.SessionInvalidClientCertificates);
                        return name is not null;
                    },
                },
                token).ConfigureAwait(false);
            return (tls, name!);
        }
        catch
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _connections.DisposeAsync();
}
