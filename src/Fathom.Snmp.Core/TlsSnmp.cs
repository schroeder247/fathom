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

    /// <summary>The first supported name in certificate order (<c>snmpTlstmCertSANAny</c>).</summary>
    SanAny,

    /// <summary>The subject's CommonName (<c>snmpTlstmCertCommonName</c>).</summary>
    CommonName,
}

/// <summary>
/// One row of RFC 6353's <c>snmpTlstmCertToTSNTable</c>: the certificate it applies to, by fingerprint — the
/// presented certificate itself, or a CA it chains to — and how that certificate's identity is named.
/// </summary>
/// <param name="Fingerprint">
/// The certificate's hash, as hex (colons or spaces between octets are ignored): SHA-256 as <see cref="SnmpTlsCertificateMap.FingerprintOf"/>
/// gives it, or SHA-384 or SHA-512, which a fingerprint's length tells apart (RFC 6353 <c>SnmpTLSFingerprint</c>).
/// </param>
/// <param name="Mapping">How the presented certificate is named.</param>
/// <param name="Name">The name, for <see cref="SnmpTlsMapping.Specified"/>.</param>
public sealed record SnmpTlsCertificateRule(string Fingerprint, SnmpTlsMapping Mapping, string? Name = null)
{
    internal byte[] Hash { get; } = Convert.FromHexString(Fingerprint.Replace(":", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal));

    /// <summary>The hash <see cref="Hash"/> was made with, by its length; <see langword="null"/> for a length no algorithm the BCL has makes.</summary>
    internal HashAlgorithmName? Algorithm => SnmpTlsFingerprint.AlgorithmOf(Hash.Length);
}

/// <summary>
/// RFC 6353's <c>SnmpTLSFingerprint</c>: a hash, preceded by the octet naming its algorithm in the TLS HashAlgorithm registry
/// (RFC 5246 §7.4.1.4.1). The algorithms a certificate can be hashed with here are told apart by length alone.
/// </summary>
internal static class SnmpTlsFingerprint
{
    /// <summary>
    /// Whether <paramref name="certificate"/> is inside its validity period now. A pin replaces the trust anchor, not the
    /// certificate's own dates: RFC 6353 §5.3 still asks the presented certificate to be valid (beta SEC-004).
    /// </summary>
    public static bool Current(X509Certificate2 certificate, TimeProvider? clock = null)
    {
        DateTime now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return certificate.NotBefore.ToUniversalTime() <= now && now <= certificate.NotAfter.ToUniversalTime();
    }

    /// <summary>The algorithm a hash of <paramref name="length"/> octets was made with, as a certificate's hash is taken.</summary>
    public static HashAlgorithmName? AlgorithmOf(int length) => length switch
    {
        32 => HashAlgorithmName.SHA256,
        48 => HashAlgorithmName.SHA384,
        64 => HashAlgorithmName.SHA512,
        _ => null,
    };

    /// <summary>The registry's octet for a hash of <paramref name="length"/> octets: sha256(4), sha384(5), sha512(6).</summary>
    public static byte Code(int length) => length switch { 48 => 5, 64 => 6, _ => 4 };

    /// <summary>The hash a fingerprint carries, once its algorithm octet agrees with its length; <see langword="null"/> otherwise.</summary>
    public static byte[]? HashOf(ReadOnlySpan<byte> fingerprint)
        => fingerprint.Length > 1 && AlgorithmOf(fingerprint.Length - 1) is not null && Code(fingerprint.Length - 1) == fingerprint[0]
            ? fingerprint[1..].ToArray()
            : null;
}

/// <summary>
/// <b>Who a TLS peer is</b>: the ordered rules that turn the certificate a client presents into the
/// <c>tmSecurityName</c> the Transport Security Model hands to access control (RFC 6353 §5.3.2,
/// <c>snmpTlstmCertToTSNTable</c>). The first rule whose fingerprint names the presented certificate, or a CA it chains
/// to, and whose mapping yields a name, decides; a certificate no rule names is refused.
/// <code>
/// new SnmpTlsCertificateMap()
///     .Add("4F:0A:…", SnmpTlsMapping.Specified, "ops")      // this certificate is "ops"
///     .Add("9C:21:…", SnmpTlsMapping.SanDnsName);           // anything the lab CA issued, by its DNS name
/// </code>
/// </summary>
/// <remarks>
/// <see cref="ServeOn"/> hands the map to an agent: its rules become <c>snmpTlstmCertToTSNTable</c> rows the agent holds,
/// and from then on the map <i>is</i> those rows — a manager that creates, changes or destroys one with a SET changes
/// who the next session is, with no restart (RFC 6353 §7).
/// </remarks>
public sealed class SnmpTlsCertificateMap : IReadOnlyList<SnmpTlsCertificateRule>
{
    /// <summary>Revocation checking for platform and custom CA chains. Defaults to the offline lab's NoCheck policy. Direct leaf pins do not build a chain.</summary>
    public X509RevocationMode RevocationMode { get; init; } = X509RevocationMode.NoCheck;

    private readonly List<SnmpTlsCertificateRule> _rules = [];
    private SnmpTwin? _served;

    /// <summary>The rule tried <paramref name="index"/>th.</summary>
    public SnmpTlsCertificateRule this[int index] => Rules[index];

    /// <summary>How many rules there are.</summary>
    public int Count => Rules.Count;

    /// <summary>The rules, in the order they are tried.</summary>
    public IEnumerator<SnmpTlsCertificateRule> GetEnumerator() => Rules.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Whether the map is served (<see cref="ServeOn"/>), and so is changed by a manager's SET rather than by code.</summary>
    public bool IsReadOnly => _served is not null;

    /// <summary>The rules as they stand: the map's own, or once served, the active rows of the table the agent holds, by ID.</summary>
    private IReadOnlyList<SnmpTlsCertificateRule> Rules => _served is { } twin ? Served(twin) : _rules;

    /// <summary>Add a rule, after those already held.</summary>
    /// <param name="rule">The rule.</param>
    /// <exception cref="InvalidOperationException">The map is served.</exception>
    public SnmpTlsCertificateMap Add(SnmpTlsCertificateRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (_served is not null) throw new InvalidOperationException("this certificate map is served: a manager changes it with a SET of snmpTlstmCertToTSNTable");
        _rules.Add(rule);
        return this;
    }

    /// <summary>Add a rule, after those already held.</summary>
    /// <param name="fingerprint">The fingerprint of the certificate or its CA, as hex: SHA-256, or SHA-384 or SHA-512.</param>
    /// <param name="mapping">How the presented certificate is named.</param>
    /// <param name="name">The name, for <see cref="SnmpTlsMapping.Specified"/>.</param>
    /// <exception cref="InvalidOperationException">The map is served.</exception>
    public SnmpTlsCertificateMap Add(string fingerprint, SnmpTlsMapping mapping, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        if (mapping is SnmpTlsMapping.Specified && string.IsNullOrEmpty(name))
            throw new ArgumentException("a Specified mapping names the security name it gives", nameof(name));
        var rule = new SnmpTlsCertificateRule(fingerprint, mapping, name);
        if (rule.Algorithm is null)
            throw new ArgumentException($"a fingerprint is a SHA-256, SHA-384 or SHA-512 hash: {rule.Hash.Length} octets is none of them", nameof(fingerprint));
        return Add(rule);
    }

    /// <summary>
    /// CA certificates a rule may name that a client need not send: the trust anchor its fingerprint pins, as
    /// <see cref="X509ChainPolicy.CustomTrustStore"/> is for a chain. A private CA works without being trusted by the
    /// whole host (beta SEC-009); a CA the client sends in its chain needs no entry here.
    /// </summary>
    public X509Certificate2Collection Anchors { get; } = [];

    /// <summary>
    /// The <c>tmSecurityName</c> for a presented certificate, or <see langword="null"/> when no rule names it.
    /// A rule that names the certificate itself needs no chain, which is how a self-signed device certificate is admitted.
    /// A rule that names a CA applies when the certificate chains to that CA: through the platform's trust, or with the CA
    /// as the only anchor, whether the client sent it or <see cref="Anchors"/> holds it, so the fingerprint pins the CA as
    /// it pins a certificate. Either way a certificate outside its validity period is named by no rule.
    /// </summary>
    /// <param name="presented">The peer's certificate.</param>
    /// <param name="chain">The chain built for it, when one was.</param>
    /// <param name="chainValid">Whether that chain validated.</param>
    public string? NameOf(X509Certificate2 presented, X509Chain? chain = null, bool chainValid = false)
    {
        ArgumentNullException.ThrowIfNull(presented);
        if (!SnmpTlsFingerprint.Current(presented)) return null;
        X509Certificate2[] validated = chainValid && chain is not null ? [.. chain.ChainElements.Skip(1).Select(element => element.Certificate)] : [];
        X509Certificate2[] candidates = [.. validated,
            .. chain?.ChainElements.Skip(1).Select(element => element.Certificate) ?? [],
            .. chain?.ChainPolicy.ExtraStore ?? [],
            .. Anchors];
        foreach (SnmpTlsCertificateRule rule in Rules)
        {
            if (rule.Algorithm is not { } algorithm) continue;
            bool Names(X509Certificate2 certificate) => rule.Hash.AsSpan().SequenceEqual(certificate.GetCertHash(algorithm));
            bool admitted = Names(presented)
                || validated.Any(Names)
                || (candidates.FirstOrDefault(Names) is { } ca && !ca.RawDataMemory.Span.SequenceEqual(presented.RawDataMemory.Span) && Anchored(presented, ca, candidates));
            if (!admitted) continue;
            if (Named(presented, rule) is { Length: > 0 } name && System.Text.Encoding.UTF8.GetByteCount(name) <= 32) return name;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="leaf"/> chains to <paramref name="ca"/> taken as the only trust anchor: signatures, dates and
    /// CA constraints checked as for any chain. A CA that is not a root ends the chain where it stands, which the platform
    /// calls a partial chain; that is the pin, and is accepted once the CA is in the chain built.
    /// </summary>
    private bool Anchored(X509Certificate2 leaf, X509Certificate2 ca, X509Certificate2[] material)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.ExtraStore.AddRange(material);
        chain.ChainPolicy.RevocationMode = RevocationMode;
        if (chain.Build(leaf)) return true;
        return chain.ChainStatus.All(status => status.Status is X509ChainStatusFlags.PartialChain or X509ChainStatusFlags.UntrustedRoot)
            && chain.ChainElements.Skip(1).Any(element => element.Certificate.RawDataMemory.Span.SequenceEqual(ca.RawDataMemory.Span));
    }

    /// <summary>
    /// This map as an agent serves it (RFC 6353 §7), read-only: <c>snmpTlstmCertToTSNCount.0</c> and a
    /// <c>snmpTlstmCertToTSNTable</c> row per rule, numbered from 1 in the order the rules are tried. A fingerprint is
    /// an <c>SnmpTLSFingerprint</c> (the TLS hash algorithm, 4 for SHA-256, then the hash), the map type the
    /// <c>snmpTlstmCertToTSNMIdentities</c> identity for <see cref="SnmpTlsCertificateRule.Mapping"/>, and the data
    /// the <see cref="SnmpTlsCertificateRule.Name"/> a <see cref="SnmpTlsMapping.Specified"/> rule gives; each row is
    /// <c>readOnly</c> and <c>active</c>.
    /// </summary>
    public IEnumerable<Varbind> ToVarbinds() => ToVarbinds(SnmpStorageType.ReadOnly);

    /// <summary>This map as an agent serves it, as <see cref="ToVarbinds()"/> does, each row of <paramref name="storage"/>.</summary>
    /// <param name="storage">The rows' storage type: <see cref="SnmpStorageType.ReadOnly"/> keeps a manager from changing them.</param>
    public IEnumerable<Varbind> ToVarbinds(SnmpStorageType storage)
    {
        IReadOnlyList<SnmpTlsCertificateRule> rules = Rules;
        var bindings = new List<Varbind>(2 + (rules.Count * 5))
        {
            new(Tlstm.CertToTsnCount, SnmpValue.Gauge32((uint)rules.Count)),
            new(SnmpServedTables.CertificatesChanged, SnmpServedTables.LastChange(_served, SnmpServedTables.CertificatesChanged)),
        };
        for (uint column = Tlstm.Fingerprint; column <= Tlstm.Status; column++)
        {
            for (int i = 0; i < rules.Count; i++)
            {
                SnmpTlsCertificateRule rule = rules[i];
                SnmpValue value = column switch
                {
                    Tlstm.Fingerprint => SnmpValue.OctetString([SnmpTlsFingerprint.Code(rule.Hash.Length), .. rule.Hash]),
                    Tlstm.MapType => SnmpValue.ObjectIdentifier(Tlstm.MapTypes.Append((uint)rule.Mapping + 1)),
                    Tlstm.Data => SnmpValue.OctetString(rule.Mapping is SnmpTlsMapping.Specified ? rule.Name ?? string.Empty : string.Empty),
                    Tlstm.Storage => SnmpValue.Integer((int)storage),
                    _ => SnmpValue.Integer(1),     // active
                };
                bindings.Add(new Varbind(Tlstm.CertToTsnEntry.Append(column).Append((uint)i + 1), value));
            }
        }

        return bindings;
    }

    /// <summary>
    /// <b>Serve this map from <paramref name="agent"/>, writable</b>: its rules become the agent's
    /// <c>snmpTlstmCertToTSNTable</c> rows (and <c>snmpTlstmCertToTSNCount</c>), and from then on the map reads those
    /// rows — the active ones, in the order of their <c>snmpTlstmCertToTSNID</c> — wherever it is used. A manager with
    /// write access makes a rule with a <c>createAndGo</c> row, retires one with <c>notInService</c> or <c>destroy</c>,
    /// and the next session a listener accepts is named by the table as it then stands.
    /// </summary>
    /// <remarks>
    /// A row whose fingerprint names no algorithm a certificate can be hashed with here, or whose map type is not one of
    /// RFC 6353's six, names no one and is passed over, as is a <c>specified</c> row with no data. The count follows
    /// every SET the agent applies.
    /// </remarks>
    /// <param name="agent">The agent that serves the table, and whose SETs change it.</param>
    /// <param name="storage">The storage type the map's own rules are served with: <see cref="SnmpStorageType.NonVolatile"/> lets a manager change and destroy them, <see cref="SnmpStorageType.Permanent"/> only change them.</param>
    /// <returns>This map, served.</returns>
    /// <exception cref="InvalidOperationException">The map is already served.</exception>
    public SnmpTlsCertificateMap ServeOn(SnmpAgent agent, SnmpStorageType storage = SnmpStorageType.NonVolatile)
    {
        ArgumentNullException.ThrowIfNull(agent);
        if (_served is not null) throw new InvalidOperationException("this certificate map is already served");
        SnmpTwin twin = agent.Twin;
        SnmpServedTables.Write(twin, ToVarbinds(storage));
        twin.Set += () => SnmpServedTables.Write(twin,
            [new Varbind(Tlstm.CertToTsnCount, SnmpValue.Gauge32((uint)SnmpServedTables.RowCount(twin, Tlstm.CertToTsnEntry, Tlstm.Status)))]);
        _served = twin;
        return this;
    }

    /// <summary>The rules the twin's active rows hold, in the order of their IDs.</summary>
    private static List<SnmpTlsCertificateRule> Served(SnmpTwin twin)
    {
        var rules = new List<SnmpTlsCertificateRule>();
        foreach ((_, IReadOnlyDictionary<uint, SnmpValue> row) in SnmpServedTables.ActiveRows(twin, Tlstm.CertToTsnEntry, Tlstm.Status))
        {
            if (!row.TryGetValue(Tlstm.Fingerprint, out SnmpValue fingerprint) || fingerprint.Type is not SmiType.OctetString
                || SnmpTlsFingerprint.HashOf(fingerprint.AsBytes()) is not { } hash)
                continue;
            if (!row.TryGetValue(Tlstm.MapType, out SnmpValue type) || type.Type is not SmiType.ObjectIdentifier) continue;
            Fathom.Snmp.Oid identity = (Fathom.Snmp.Oid)type;
            if (identity.Length != Tlstm.MapTypes.Length + 1 || !identity.StartsWith(Tlstm.MapTypes)
                || identity[^1] is < 1 or > (uint)SnmpTlsMapping.CommonName + 1)
                continue;
            var mapping = (SnmpTlsMapping)(identity[^1] - 1);
            string data = SnmpServedTables.Text(row, Tlstm.Data);
            if (mapping is SnmpTlsMapping.Specified && data.Length == 0) continue;
            rules.Add(new SnmpTlsCertificateRule(Convert.ToHexString(hash), mapping, mapping is SnmpTlsMapping.Specified ? data : null));
        }

        return rules;
    }

    private static class Tlstm
    {
        public const uint Fingerprint = 2, MapType = 3, Data = 4, Storage = 5, Status = 6;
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
        string? Email() => san is null ? null : SnmpTlsNames.Rfc822Name(san);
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
            SnmpTlsMapping.SanAny => san is null ? null : SnmpTlsNames.FirstKind(san) switch
            {
                1 => Email(),
                2 => Dns(),
                7 => Ip(),
                _ => null,
            },
            SnmpTlsMapping.CommonName => SnmpTlsNames.CommonName(certificate),
            _ => null,
        };
    }
}

/// <summary>
/// <b>The names a certificate itself states, and no other.</b> <see cref="X509Certificate2.GetNameInfo"/> answers a
/// question with the nearest thing it finds: asked for an e-mail name it reads the subject's <c>emailAddress</c> when
/// the subjectAltName has none, and asked for the simple name it falls back from the common name to the organizational
/// unit, the organization and the e-mail. RFC 6353's snmpTlstmCertToTSN rules name one field each, and a rule that
/// reads a neighbouring field lets whoever chose that field choose the securityName (design review TLS-02).
/// </summary>
internal static class SnmpTlsNames
{
    private static readonly System.Formats.Asn1.Asn1Tag Rfc822 = new(System.Formats.Asn1.TagClass.ContextSpecific, 1);

    internal static int FirstKind(X509SubjectAlternativeNameExtension san)
    {
        try
        {
            var names = new System.Formats.Asn1.AsnReader(san.RawData, System.Formats.Asn1.AsnEncodingRules.DER).ReadSequence();
            while (names.HasData)
            {
                if (names.PeekTag() is { TagClass: System.Formats.Asn1.TagClass.ContextSpecific, TagValue: 1 or 2 or 7 } tag)
                    return tag.TagValue;
                names.ReadEncodedValue();
            }
        }
        catch (System.Formats.Asn1.AsnContentException) { }
        return 0;
    }

    /// <summary>The first rfc822Name the subjectAltName carries (RFC 5280 §4.2.1.6, GeneralName [1]), or <see langword="null"/>.</summary>
    public static string? Rfc822Name(X509SubjectAlternativeNameExtension san)
    {
        try
        {
            var names = new System.Formats.Asn1.AsnReader(san.RawData, System.Formats.Asn1.AsnEncodingRules.DER).ReadSequence();
            while (names.HasData)
            {
                if (names.PeekTag().HasSameClassAndValue(Rfc822))
                {
                    string name = names.ReadCharacterString(System.Formats.Asn1.UniversalTagNumber.IA5String, Rfc822);
                    int domain = name.AsSpan().LastIndexOf('@') + 1;
#pragma warning disable CA1308 // RFC 6353 lowercases the domain only.
                    return domain > 1 && domain < name.Length ? name[..domain] + name[domain..].ToLowerInvariant() : null;
#pragma warning restore CA1308
                }
                names.ReadEncodedValue();
            }
        }
        catch (System.Formats.Asn1.AsnContentException)
        {
            // An extension that is not a GeneralNames names nobody.
        }

        return null;
    }

    /// <summary>The subject's own common name (the most specific CN attribute, OID 2.5.4.3), or <see langword="null"/> when it has none.</summary>
    public static string? CommonName(X509Certificate2 certificate)
    {
        string? found = null;
        foreach (X500RelativeDistinguishedName name in certificate.SubjectName.EnumerateRelativeDistinguishedNames(reversed: false))
            if (!name.HasMultipleElements && name.GetSingleElementType().Value == "2.5.4.3" && name.GetSingleElementValue() is { Length: > 0 } value)
                found = value;
        return found;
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
public sealed class TlsSnmpExchange : ISnmpSecureExchange, ISnmpTransport
{
    string ISnmpTransport.Transport => "tcp";

    private readonly SnmpStreamExchange _sessions;

    // Each options instance's own trust decision, kept once: the counting wrapper goes on the instance the caller hands
    // back, and an instance handed back again must not be wrapped around its own wrapper.
    private readonly ConditionalWeakTable<SslClientAuthenticationOptions, StrongBox<RemoteCertificateValidationCallback?>> _judges = new();

    /// <summary>An exchange that opens TLS sessions with <paramref name="options"/>, asked per agent.</summary>
    /// <param name="options">The TLS client options for an agent: its client certificate, and how the agent's certificate is judged.</param>
    /// <param name="logger">Where a session that fails is said.</param>
    /// <param name="clock">The clock a request's timeout runs on.</param>
    /// <param name="metrics">Where the sessions are measured; the package's own meter when <see langword="null"/>.</param>
    public TlsSnmpExchange(Func<IPEndPoint, SslClientAuthenticationOptions> options, ILogger<TlsSnmpExchange>? logger = null, TimeProvider? clock = null, FathomMetrics? metrics = null)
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
                SnmpTls.RequirePrivacy(tls);
                return (tls, tls.SslProtocol.ToString());
            }
            catch
            {
                await tls.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }, logger, clock, Statistics, metrics);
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
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5398", Justification = "The OS negotiates the version. RFC 9456 sets a minimum for the resulting session.")]
    internal static void RequirePrivacy(SslStream session)
    {
        if (!session.IsAuthenticated || !session.IsEncrypted || !session.IsSigned || session.SslProtocol < System.Security.Authentication.SslProtocols.Tls12)
            throw new System.Security.Authentication.AuthenticationException("TSM requires an authenticated and encrypted TLS 1.2 or 1.3 session");
    }

    /// <summary>The IANA port for SNMP over TLS: commands to an agent (RFC 6353 §10).</summary>
    public const int AgentPort = 10161;

    /// <summary>The IANA port for SNMP over TLS: notifications to a manager (RFC 6353 §10).</summary>
    public const int NotificationPort = 10162;

    /// <summary>
    /// A validation callback that trusts the peer whose certificate has this SHA-2 fingerprint, chain or no
    /// chain — RFC 6353's <c>snmpTlstmAddrServerFingerprint</c>, and how a self-signed agent is pinned. The certificate
    /// must still be inside its validity period.
    /// </summary>
    /// <param name="fingerprint">The peer certificate's SHA-2 fingerprint, as hex.</param>
    public static RemoteCertificateValidationCallback Expect(string fingerprint)
    {
        var rule = new SnmpTlsCertificateRule(fingerprint, SnmpTlsMapping.Specified, "peer");
        if (rule.Algorithm is not { } algorithm) throw new ArgumentException("Expected a SHA-256, SHA-384 or SHA-512 fingerprint", nameof(fingerprint));
        return (_, certificate, _, _) =>
        {
            if (certificate is null) return false;
            using X509Certificate2 presented = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            return SnmpTlsFingerprint.Current(presented) && presented.GetCertHash(algorithm).AsSpan().SequenceEqual(rule.Hash);
        };
    }

    /// <summary>
    /// TLS client options for an agent: present <paramref name="certificate"/>, and trust the agent by
    /// <paramref name="validation"/>, at the TLS versions the operating system allows (1.2 and 1.3 on every supported one).
    /// </summary>
    /// <param name="certificate">The manager's certificate, with its private key.</param>
    /// <param name="validation">How the agent's certificate is judged; <see cref="Expect(string)"/> pins one.</param>
    /// <param name="targetHost">The name the agent is reached by, for SNI and name checks; empty to send none.</param>
    /// <param name="chain">
    /// The CA certificates between <paramref name="certificate"/> and its root, sent with it (RFC 5246 §7.4.6), so an agent
    /// that maps clients by an issuing CA's fingerprint, as net-snmp's <c>certSecName … --ca</c> does, can match it
    /// (beta PROTO-003). The platform builds the chain from them and leaves out a self-signed root. On Windows the handshake
    /// is the operating system's, which sends only the CA certificates it finds in the Windows certificate stores: there
    /// they belong in the user's or machine's intermediate store, or the agent holds the CA in
    /// <see cref="SnmpTlsCertificateMap.Anchors"/>.
    /// </param>
    public static SslClientAuthenticationOptions Client(
        X509Certificate2 certificate, RemoteCertificateValidationCallback? validation = null, string targetHost = "", X509Certificate2Collection? chain = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return new()
        {
            TargetHost = targetHost,
            ClientCertificates = [certificate],
            ClientCertificateContext = chain is { Count: > 0 } ? SslStreamCertificateContext.Create(certificate, chain, offline: true) : null,
            RemoteCertificateValidationCallback = validation,
        };
    }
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
    /// <param name="timeProvider">The clock a connection's admission deadline runs on: a client that has not finished its
    /// handshake and sent a message within ten seconds is closed.</param>
    /// <param name="limits">How many connections it holds, how many from one address, and how long each may say nothing;
    /// <see cref="SnmpServerLimits.Default"/> when <see langword="null"/>.</param>
    /// <param name="metrics">Where each request is measured; the package's own meter when <see langword="null"/>.</param>
    public TlsSnmpListener(
        ISnmpAgent agent, IPEndPoint bind, X509Certificate2 certificate, SnmpTlsCertificateMap clients, ILogger? logger = null, TimeProvider? timeProvider = null,
        SnmpServerLimits? limits = null, FathomMetrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(clients);
        ILogger log = logger ?? NullLogger.Instance;
        var telemetry = new SnmpServerTelemetry(metrics, "tcp", timeProvider);
        var answerer = new SnmpTsmAnswerer(agent, "TLS", log, telemetry);
        _connections = new SnmpStreamListener(
            bind, "TLS", (network, _, token) => AdmitAsync(network, certificate, clients, Statistics, token),
            (message, from, name, token) => answerer.AnswerAsync(message, from, name, limits?.MaxMessageSize ?? SnmpStreamFraming.MaxMessage, token), log, Statistics, timeProvider, limits, metrics);
        telemetry.EndPoint = EndPoint = _connections.EndPoint;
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
                    CertificateRevocationCheckMode = clients.RevocationMode,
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
            SnmpTls.RequirePrivacy(tls);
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
