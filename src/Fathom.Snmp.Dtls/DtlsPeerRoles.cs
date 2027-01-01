// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using CertificateRequest = Org.BouncyCastle.Tls.CertificateRequest;

namespace Fathom;

/// <summary>
/// <b>The manager's end of a DTLS 1.2 handshake</b>, configured by the same <see cref="SslClientAuthenticationOptions"/>
/// the TLS transport takes: its first client certificate is presented, and its validation callback judges the agent's
/// certificate (<see cref="SnmpTls.Expect(string)"/> pins it), with the platform's chain verdict when there is none.
/// </summary>
internal sealed class SnmpDtlsClient(TlsCrypto crypto, SslClientAuthenticationOptions options, SnmpTlstmStatistics statistics, System.Net.IPEndPoint target) : DefaultTlsClient(crypto)
{
    /// <summary>How long a handshake may take before it is given up, in milliseconds.</summary>
    public const int HandshakeTimeout = 10_000;

    protected override int[] GetSupportedCipherSuites()
        => TlsUtilities.GetSupportedCipherSuites(Crypto, [.. SnmpDtlsServer.EcdsaSuites, .. SnmpDtlsServer.RsaSuites]);

    protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

    public override int GetHandshakeTimeoutMillis() => HandshakeTimeout;

    public override TlsAuthentication GetAuthentication() => new Authentication(this);

    private sealed class Authentication(SnmpDtlsClient owner) : TlsAuthentication
    {
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
            (X509Certificate2 leaf, X509Chain chain, SslPolicyErrors errors) = DtlsCertificates.Judge(serverCertificate.Certificate, owner.Options.CertificateRevocationCheckMode);
            using (leaf)
            using (chain)
            {
                // The name too, as SslStream judges it for the TLS transport: a chain the platform trusts says who
                // issued the certificate, not that it is this agent's (design review TLS-01). A callback that pins
                // the certificate or names its identity is handed the mismatch and may overlook it, as with TLS.
                errors |= DtlsCertificates.Named(leaf, owner.Options.TargetHost is { Length: > 0 } host ? host : owner.Target.Address.ToString());
                bool trusted = owner.Statistics.Judging(owner.Options.RemoteCertificateValidationCallback)(owner, leaf, chain, errors);
                if (!trusted) throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
        }

        // The context, when the options carry one, is the certificate with the chain it is sent with (beta PROTO-003).
        public TlsCredentials? GetClientCredentials(CertificateRequest certificateRequest)
            => owner.Options.ClientCertificateContext is { } context
                ? DtlsCertificates.Signer(owner.m_context, owner.Crypto, context.TargetCertificate, certificateRequest.SupportedSignatureAlgorithms, context.IntermediateCertificates)
                : owner.Options.ClientCertificates is { Count: > 0 } presented && presented[0] is X509Certificate2 certificate
                    ? DtlsCertificates.Signer(owner.m_context, owner.Crypto, certificate, certificateRequest.SupportedSignatureAlgorithms)
                    : null;
    }

    private SslClientAuthenticationOptions Options => options;

    private System.Net.IPEndPoint Target => target;

    private SnmpTlstmStatistics Statistics => statistics;
}

/// <summary>
/// <b>The agent's end of a DTLS 1.2 handshake</b>: it presents <c>certificate</c>, requires the client's, and names the
/// client through the same <see cref="SnmpTlsCertificateMap"/> the TLS listener uses; a certificate no rule names ends
/// the handshake with <c>bad_certificate</c> (RFC 6353 §5.3.2).
/// </summary>
internal sealed class SnmpDtlsServer(TlsCrypto crypto, X509Certificate2 certificate, SnmpTlsCertificateMap clients, SnmpTlstmStatistics statistics) : DefaultTlsServer(crypto)
{
    internal static readonly int[] EcdsaSuites =
    [
        CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
        CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        CipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256,
    ];

    internal static readonly int[] RsaSuites =
    [
        CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
        CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
        CipherSuite.TLS_ECDHE_RSA_WITH_CHACHA20_POLY1305_SHA256,
    ];

    /// <summary>The client's <c>tmSecurityName</c>, once its certificate has been named.</summary>
    public string? SecurityName { get; private set; }

    protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

    // The suites this end's key can sign for: offering an RSA suite with an EC key would fail the handshake late.
    protected override int[] GetSupportedCipherSuites()
        => TlsUtilities.GetSupportedCipherSuites(Crypto, DtlsCertificates.IsEcdsa(certificate) ? EcdsaSuites : RsaSuites);

    public override int GetHandshakeTimeoutMillis() => SnmpDtlsClient.HandshakeTimeout;

    public override CertificateRequest GetCertificateRequest()
        => new([ClientCertificateType.ecdsa_sign, ClientCertificateType.rsa_sign], TlsUtilities.GetDefaultSupportedSignatureAlgorithms(m_context), null);

    public override void NotifyClientCertificate(Certificate clientCertificate)
    {
        (X509Certificate2 leaf, X509Chain chain, SslPolicyErrors errors) = DtlsCertificates.Judge(clientCertificate, clients.RevocationMode);
        using (leaf)
        using (chain)
        {
            SecurityName = clients.NameOf(leaf, chain, errors is SslPolicyErrors.None);
            if (SecurityName is not null) return;
            statistics.Count(SnmpTlstmStatistics.SessionInvalidClientCertificates);
            throw new TlsFatalAlert(AlertDescription.bad_certificate);
        }
    }

    protected override TlsCredentialedSigner GetECDsaSignerCredentials() => DtlsCertificates.Signer(m_context, Crypto, certificate, m_context.SecurityParameters.ClientSigAlgs);

    protected override TlsCredentialedSigner GetRsaSignerCredentials() => DtlsCertificates.Signer(m_context, Crypto, certificate, m_context.SecurityParameters.ClientSigAlgs);
}
