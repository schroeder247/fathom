// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Authentication;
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
/// The stream framing RFC 6353 §5.1.1 gives SNMP over TLS: none. A message is one BER SEQUENCE, so its own
/// length octets say where it ends; this reads exactly one, through them.
/// </summary>
internal static class SnmpStreamFraming
{
    /// <summary>The largest message accepted from a stream: far past any agent's msgMaxSize, short of a memory attack.</summary>
    public const int MaxMessage = 1 << 20;

    /// <summary>One whole message, or <see langword="null"/> when the stream ended cleanly between messages.</summary>
    public static async ValueTask<byte[]?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] head = new byte[6];
        if (await stream.ReadAtLeastAsync(head.AsMemory(0, 2), 2, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < 2)
            return null;
        if (head[0] != Fathom.Asn.AsnIdentifiers.Sequence) throw new InvalidDataException($"a stream message begins with a SEQUENCE, not 0x{head[0]:x2}");

        int lengthOctets = head[1] < 0x80 ? 0 : head[1] & 0x7F;
        if (lengthOctets is > 4) throw new InvalidDataException("a stream message's length does not fit four octets");
        await stream.ReadExactlyAsync(head.AsMemory(2, lengthOctets), cancellationToken).ConfigureAwait(false);
        long length = lengthOctets == 0 ? head[1] : 0;
        for (int i = 0; i < lengthOctets; i++) length = (length << 8) | head[2 + i];
        if (length > MaxMessage) throw new InvalidDataException($"a stream message of {length} octets is past the {MaxMessage}-octet bound");

        int header = 2 + lengthOctets;
        byte[] message = new byte[header + (int)length];
        head.AsSpan(0, header).CopyTo(message);
        await stream.ReadExactlyAsync(message.AsMemory(header), cancellationToken).ConfigureAwait(false);
        return message;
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
public sealed partial class TlsSnmpExchange : ISnmpExchange
{
    private readonly Func<IPEndPoint, SslClientAuthenticationOptions> _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<IPEndPoint, Lazy<Task<Session>>> _sessions = new();
    private readonly CancellationTokenSource _stop = new();

    /// <summary>An exchange that opens TLS sessions with <paramref name="options"/>, asked per agent.</summary>
    /// <param name="options">The TLS client options for an agent: its client certificate, and how the agent's certificate is judged.</param>
    /// <param name="logger">Where a session that fails is said.</param>
    /// <param name="clock">The clock a request's timeout runs on.</param>
    public TlsSnmpExchange(Func<IPEndPoint, SslClientAuthenticationOptions> options, ILogger<TlsSnmpExchange>? logger = null, TimeProvider? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        Session session = await SessionAsync(target, cancellationToken).ConfigureAwait(false);
        var reply = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!session.Waiting.TryAdd(requestId, reply)) throw new SnmpRequestIdInUseException(requestId, target);
        try
        {
            // Closed between being handed out and the wait going up: nothing would ever answer the wait.
            if (session.Closed) throw new IOException($"the TLS session to '{target}' closed");
            await session.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            return await reply.Task.WaitAsync(timeout, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new SnmpUnreachableException(
                SnmpUnreachableReason.NoAnswer, target, $"'{target}' did not answer within {timeout.TotalSeconds:0.##}s over TLS");
        }
        catch (Exception failure) when (failure is IOException or AuthenticationException or SocketException or ObjectDisposedException)
        {
            Drop(target, session);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"the TLS session to '{target}' failed", failure);
        }
        finally
        {
            session.Waiting.TryRemove(requestId, out _);
        }
    }

    /// <inheritdoc/>
    public async ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        Session session = await SessionAsync(target, cancellationToken).ConfigureAwait(false);
        try
        {
            await session.WriteAsync(datagram, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or SocketException or ObjectDisposedException)
        {
            Drop(target, session);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"the TLS session to '{target}' failed", failure);
        }
    }

    private async Task<Session> SessionAsync(IPEndPoint target, CancellationToken cancellationToken)
    {
        Lazy<Task<Session>> opening = _sessions.GetOrAdd(target, endPoint => new Lazy<Task<Session>>(() => OpenAsync(endPoint)));
        try
        {
            Session session = await opening.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            session.Opening ??= opening;
            return session;
        }
        catch (Exception failure) when (failure is IOException or AuthenticationException or SocketException)
        {
            _sessions.TryRemove(new KeyValuePair<IPEndPoint, Lazy<Task<Session>>>(target, opening));
            Log.SessionFailed(_logger, failure, target);
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, $"no TLS session to '{target}': {failure.Message}", failure);
        }
    }

    private async Task<Session> OpenAsync(IPEndPoint target)
    {
        TcpClient? client = null;
        SslStream? tls = null;
        try
        {
            client = new TcpClient(target.AddressFamily) { NoDelay = true };
            await client.ConnectAsync(target, _stop.Token).ConfigureAwait(false);
#pragma warning disable CA2000 // disposed in the finally until the session takes it, then the session's to dispose (Drop, DisposeAsync)
            tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(_options(target), _stop.Token).ConfigureAwait(false);
            var session = new Session(client, tls);
#pragma warning restore CA2000
            (client, tls) = (null, null);                                      // the session owns them now
            Log.SessionOpened(_logger, target, session.Tls.SslProtocol);
            _ = ReadAsync(target, session);
            return session;
        }
        finally
        {
            if (tls is not null) await tls.DisposeAsync().ConfigureAwait(false);
            client?.Dispose();
        }
    }

    private async Task ReadAsync(IPEndPoint target, Session session)
    {
        await Task.Yield();                                                    // off the opener's stack: the loop runs for the session's life
        var peek = new BerSnmpCodec();
        try
        {
            while (await SnmpStreamFraming.ReadAsync(session.Tls, _stop.Token).ConfigureAwait(false) is { } message)
                if (peek.TryPeekRequestId(message, out int id) && session.Waiting.TryRemove(id, out TaskCompletionSource<ReadOnlyMemory<byte>>? waiting))
                    waiting.TrySetResult(message);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or SocketException or ObjectDisposedException)
        {
            Log.SessionFailed(_logger, failure, target);
        }

        Drop(target, session);
    }

    private void Drop(IPEndPoint target, Session session)
    {
        session.Closed = true;
        if (session.Opening is { } opening) _sessions.TryRemove(new KeyValuePair<IPEndPoint, Lazy<Task<Session>>>(target, opening));
        foreach (TaskCompletionSource<ReadOnlyMemory<byte>> waiting in session.Waiting.Values)
            waiting.TrySetException(new IOException($"the TLS session to '{target}' closed"));
        session.Dispose();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        foreach (Lazy<Task<Session>> opening in _sessions.Values)
            if (opening.IsValueCreated && opening.Value.IsCompletedSuccessfully)
                (await opening.Value.ConfigureAwait(false)).Dispose();
        _sessions.Clear();
        _stop.Dispose();
    }

    private sealed class Session(TcpClient client, SslStream tls) : IDisposable
    {
        private readonly SemaphoreSlim _writing = new(1, 1);

        public SslStream Tls { get; } = tls;

        public ConcurrentDictionary<int, TaskCompletionSource<ReadOnlyMemory<byte>>> Waiting { get; } = new();

        public Lazy<Task<Session>>? Opening { get; set; }

        public volatile bool Closed;

        // One writer at a time: TLS records of two messages must not interleave.
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
        {
            await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Tls.WriteAsync(message, cancellationToken).ConfigureAwait(false);
                await Tls.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
        }

        public void Dispose()
        {
            Tls.Dispose();
            client.Dispose();
            _writing.Dispose();
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1307, Level = LogLevel.Debug, Message = "TLS session to {Target} opened ({Protocol})")]
        public static partial void SessionOpened(ILogger logger, IPEndPoint target, SslProtocols protocol);

        [LoggerMessage(EventId = 1308, Level = LogLevel.Warning, Message = "The TLS session to {Target} failed; the next request opens another")]
        public static partial void SessionFailed(ILogger logger, Exception failure, IPEndPoint target);
    }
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
public sealed partial class TlsSnmpListener : ISnmpListener
{
    private readonly TcpListener _listener;
    private readonly ISnmpAgent _agent;
    private readonly X509Certificate2 _certificate;
    private readonly SnmpTlsCertificateMap _clients;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly ConcurrentDictionary<Task, byte> _connections = new();
    private int _disposed;

    /// <summary>Bind and begin serving.</summary>
    /// <param name="agent">What answers the requests.</param>
    /// <param name="bind">Where to listen; <see cref="SnmpTls.AgentPort"/> is the IANA port.</param>
    /// <param name="certificate">The agent's certificate, with its private key.</param>
    /// <param name="clients">Who may connect, and the security name each is.</param>
    /// <param name="logger">Where a refused connection or an undecodable message is said.</param>
    public TlsSnmpListener(ISnmpAgent agent, IPEndPoint bind, X509Certificate2 certificate, SnmpTlsCertificateMap clients, ILogger<TlsSnmpListener>? logger = null)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        ArgumentNullException.ThrowIfNull(bind);
        _certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _listener = new TcpListener(bind);
        _listener.Start();
        EndPoint = (IPEndPoint)_listener.LocalEndpoint;
        _accepting = Task.Run(() => AcceptAsync(_stop.Token));
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint { get; }

    private async Task AcceptAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (token.IsCancellationRequested) { return; }

            Task connection = Task.Run(() => ServeAsync(client, token), CancellationToken.None);
            _connections[connection] = 0;
            _ = connection.ContinueWith(done => _connections.TryRemove(done, out _), TaskScheduler.Default);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        IPEndPoint from = (IPEndPoint)client.Client.RemoteEndPoint!;
        string? name = null;
        using (client)
        {
            var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await using (tls.ConfigureAwait(false))
            {
                try
                {
                    await tls.AuthenticateAsServerAsync(
                        new SslServerAuthenticationOptions
                        {
                            ServerCertificate = _certificate,
                            ClientCertificateRequired = true,
                            // RFC 6353 §5.3.2: the client is whoever the map says its certificate is, and no one otherwise.
                            RemoteCertificateValidationCallback = (_, presented, chain, errors) =>
                            {
                                if (presented is null) return false;
                                using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(presented.GetRawCertData());
                                name = _clients.NameOf(certificate, chain, errors is SslPolicyErrors.None);
                                return name is not null;
                            },
                        },
                        token).ConfigureAwait(false);
                }
                catch (Exception refused) when (refused is AuthenticationException or IOException)
                {
                    Log.Refused(_logger, from, refused.Message);
                    return;
                }

                Log.Accepted(_logger, from, name!);
                try
                {
                    while (await SnmpStreamFraming.ReadAsync(tls, token).ConfigureAwait(false) is { } message)
                        if (await AnswerAsync(message, from, name!, token).ConfigureAwait(false) is { } answer)
                        {
                            await tls.WriteAsync(answer, token).ConfigureAwait(false);
                            await tls.FlushAsync(token).ConfigureAwait(false);
                        }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ended) when (ended is IOException or InvalidDataException or SocketException)
                {
                    Log.Closed(_logger, from, ended.Message);
                }
            }
        }
    }

    private async ValueTask<byte[]?> AnswerAsync(byte[] message, IPEndPoint from, string name, CancellationToken token)
    {
        V3Message request;
        try
        {
            request = TsmCodec.Decode(message);
        }
        catch (Exception undecodable) when (undecodable is FormatException or Fathom.Asn.BerException or SnmpException)
        {
            Log.Undecodable(_logger, from, undecodable.Message);
            return null;
        }

        ScopedPdu scoped = request.ScopedPdu!;
        try
        {
            SnmpMessage? reply = await _agent.HandleAsync(
                new SnmpMessage { Version = SnmpVersion.V3, Community = string.Empty, Pdu = scoped.Pdu },
                new SnmpRequestContext
                {
                    Source = from,
                    SecurityModel = TsmCodec.SecurityModel,
                    SecurityName = name,
                    // RFC 5591 §5.2: the level the message asks for, never more than the session gives -- and a
                    // TLS session gives authPriv, so every level a message can ask for is met.
                    SecurityLevel = request.SecurityLevel,
                    ContextName = scoped.ContextName,
                    MaxResponseSize = Math.Min(request.MaxSize, SnmpStreamFraming.MaxMessage) - 64,
                    PrincipalVetted = true,
                },
                token).ConfigureAwait(false);
            if (reply is null) return null;

            // RFC 3412 §7.1 step 3: the response carries the request's context and its level back.
            return TsmCodec.Encode(new V3Message
            {
                MessageId = request.MessageId,
                Reportable = false,
                SecurityLevel = request.SecurityLevel,
                MaxSize = SnmpStreamFraming.MaxMessage,
                ScopedPdu = scoped with { Pdu = reply.Pdu.Type is PduType.Report ? reply.Pdu : reply.Pdu with { Type = PduType.Response } },
            });
        }
#pragma warning disable CA1031 // isolation per request, as UdpSnmpListener: an agent may throw anything, and one bad question must not end the session
        catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Log.Failed(_logger, failure, from);
            return null;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        try { await Task.WhenAll([_accepting, .. _connections.Keys]).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* stopping */ }
        _listener.Dispose();
        _stop.Dispose();
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1614, Level = LogLevel.Debug, Message = "TLS connection from {Source} accepted as {SecurityName}")]
        public static partial void Accepted(ILogger logger, IPEndPoint source, string securityName);

        [LoggerMessage(EventId = 1615, Level = LogLevel.Warning, Message = "TLS connection from {Source} refused: {Reason}")]
        public static partial void Refused(ILogger logger, IPEndPoint source, string reason);

        [LoggerMessage(EventId = 1616, Level = LogLevel.Warning, Message = "A message from {Source} over TLS could not be decoded as TSM and was dropped: {Reason}")]
        public static partial void Undecodable(ILogger logger, IPEndPoint source, string reason);

        [LoggerMessage(EventId = 1617, Level = LogLevel.Error, Message = "The agent failed handling a TLS request from {Source} and it went unanswered")]
        public static partial void Failed(ILogger logger, Exception failure, IPEndPoint source);

        [LoggerMessage(EventId = 1618, Level = LogLevel.Debug, Message = "TLS connection from {Source} closed: {Reason}")]
        public static partial void Closed(ILogger logger, IPEndPoint source, string reason);
    }
}
