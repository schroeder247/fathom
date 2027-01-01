// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using TlsContext = Org.BouncyCastle.Tls.TlsContext;
using HashAlgorithm = Org.BouncyCastle.Tls.HashAlgorithm;

namespace Fathom;

/// <summary>
/// <b>The bridge between .NET's certificates and BouncyCastle's DTLS.</b> The certificate a caller holds is an
/// <see cref="X509Certificate2"/> with its key, and its key signs where it lives: BouncyCastle is handed a signer that
/// calls the key's own <see cref="ECDsa"/> or <see cref="RSA"/>, so no private key is exported to another library. A
/// peer's certificate comes back as an <see cref="X509Certificate2"/> and is judged by .NET's own chain building and the
/// same callbacks and maps the TLS transport uses.
/// </summary>
internal static class DtlsCertificates
{
    /// <summary>BouncyCastle's form of <paramref name="certificate"/>, followed by the CA certificates it is sent with.</summary>
    public static Certificate Chain(TlsCrypto crypto, X509Certificate2 certificate, IEnumerable<X509Certificate2>? chain = null)
        => new([crypto.CreateCertificate(certificate.RawData), .. (chain ?? []).Select(issuer => crypto.CreateCertificate(issuer.RawData))]);

    /// <summary>
    /// The credentials that sign this end's handshake with <paramref name="certificate"/>'s own key and a mutually supported SHA-2 digest: ECDSA for
    /// an EC key, RSA PKCS#1 for an RSA key.
    /// </summary>
    /// <exception cref="ArgumentException">The certificate has no private key, or one neither ECDSA nor RSA.</exception>
    public static TlsCredentialedSigner Signer(TlsContext context, TlsCrypto crypto, X509Certificate2 certificate, IEnumerable<SignatureAndHashAlgorithm>? offered, IEnumerable<X509Certificate2>? issuers = null)
    {
        var parameters = new TlsCryptoParameters(context);
        Certificate chain = Chain(crypto, certificate, issuers);
        if (certificate.HasPrivateKey && IsEcdsa(certificate))
            return new DefaultTlsCredentialedSigner(parameters, new KeySigner(certificate), chain,
                SelectSignature(offered, SignatureAlgorithm.ecdsa));
        using RSA? rsa = certificate.GetRSAPublicKey();
        if (certificate.HasPrivateKey && rsa is not null)
            return new DefaultTlsCredentialedSigner(parameters, new KeySigner(certificate), chain,
                SelectSignature(offered, SignatureAlgorithm.rsa));
        throw new ArgumentException("the certificate has no ECDSA or RSA private key to sign the DTLS handshake with", nameof(certificate));
    }

    internal static SignatureAndHashAlgorithm SelectSignature(IEnumerable<SignatureAndHashAlgorithm>? offered, short key)
        => offered?.FirstOrDefault(pair => pair.Signature == key && pair.Hash is HashAlgorithm.sha256 or HashAlgorithm.sha384 or HashAlgorithm.sha512)
            ?? throw new TlsFatalAlert(AlertDescription.handshake_failure);

    /// <summary>Whether a certificate's key is ECDSA, so a server offers the ECDSA suites for it.</summary>
    public static bool IsEcdsa(X509Certificate2 certificate)
    {
        using ECDsa? key = certificate.GetECDsaPublicKey();
        return key is not null;
    }

    /// <summary>
    /// The peer's certificate chain as .NET sees it: the leaf, and a chain built from it with the rest as extra
    /// material, and whether that chain is valid by the platform's trust.
    /// </summary>
    /// <remarks>The caller owns the returned leaf and chain.</remarks>
    public static (X509Certificate2 Leaf, X509Chain Chain, SslPolicyErrors Errors) Judge(Certificate presented, X509RevocationMode revocationMode)
    {
        if (presented is null || presented.IsEmpty) throw new TlsFatalAlert(AlertDescription.bad_certificate);
        X509Certificate2 leaf = X509CertificateLoader.LoadCertificate(presented.GetCertificateAt(0).GetEncoded());
        var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = revocationMode;
        for (int i = 1; i < presented.Length; i++)
            chain.ChainPolicy.ExtraStore.Add(X509CertificateLoader.LoadCertificate(presented.GetCertificateAt(i).GetEncoded()));
        bool valid = chain.Build(leaf);
        return (leaf, chain, valid ? SslPolicyErrors.None : SslPolicyErrors.RemoteCertificateChainErrors);
    }

    /// <summary>
    /// Whether a certificate is <paramref name="host"/>'s: <see cref="SslPolicyErrors.RemoteCertificateNameMismatch"/>
    /// unless one of its subjectAltName entries (a DNS name, or an address for an address) matches, by the platform's
    /// own rules (<see cref="X509Certificate2.MatchesHostname"/>).
    /// </summary>
    public static SslPolicyErrors Named(X509Certificate2 leaf, string host)
        => leaf.MatchesHostname(host, allowWildcards: true, allowCommonName: false) ? SslPolicyErrors.None : SslPolicyErrors.RemoteCertificateNameMismatch;

    /// <summary>A signer over a .NET key: BouncyCastle hashes the handshake, and the key signs the hash.</summary>
    private sealed class KeySigner(X509Certificate2 certificate) : TlsSigner
    {
        public byte[] GenerateRawSignature(SignatureAndHashAlgorithm algorithm, byte[] hash)
        {
            using ECDsa? ecdsa = certificate.GetECDsaPrivateKey();
            if (ecdsa is not null) return ecdsa.SignHash(hash, DSASignatureFormat.Rfc3279DerSequence);
            HashAlgorithmName name = (algorithm?.Hash) switch
            {
                HashAlgorithm.sha384 => HashAlgorithmName.SHA384,
                HashAlgorithm.sha512 => HashAlgorithmName.SHA512,
                _ => HashAlgorithmName.SHA256,
            };
            using RSA? rsa = certificate.GetRSAPrivateKey();
            return rsa!.SignHash(hash, name, RSASignaturePadding.Pkcs1);
        }

        public TlsStreamSigner? GetStreamSigner(SignatureAndHashAlgorithm algorithm) => null;
    }

    /// <summary>One <see cref="BcTlsCrypto"/> per process: it holds a random source and nothing per session.</summary>
    public static BcTlsCrypto Crypto { get; } = new();
}
