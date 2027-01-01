// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Oid = Fathom.Snmp.Oid;

namespace Fathom;

/// <summary>
/// How this engine opens a (D)TLS session to one target (RFC 6353 §5.3.1): the certificate it presents
/// (<c>snmpTlstmParamsClientFingerprint</c>) and how it knows the target is the one it meant — by the fingerprint of the
/// certificate the target must present (<c>snmpTlstmAddrServerFingerprint</c>), or by the identity a certificate whose
/// chain validates must carry (<c>snmpTlstmAddrServerIdentity</c>, <c>*</c> only with a fingerprint).
/// </summary>
/// <param name="ClientFingerprint">The hash of the certificate to present, as hex; <see langword="null"/> to present any the map holds.</param>
/// <param name="ServerFingerprint">The hash of the certificate the target must present, as hex: pinned, chain or no chain.</param>
/// <param name="ServerIdentity">The DNS name (or the subject's common name) a validated target certificate must carry; <c>*</c> requires a pinned server certificate.</param>
public sealed record SnmpTlsTarget(string? ClientFingerprint = null, string? ServerFingerprint = null, string? ServerIdentity = null)
{
    internal byte[]? ClientHash { get; } = Hex(ClientFingerprint);

    internal byte[]? ServerHash { get; } = Hex(ServerFingerprint);

    private static byte[]? Hex(string? fingerprint)
        => string.IsNullOrEmpty(fingerprint) ? null : Convert.FromHexString(fingerprint.Replace(":", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal));
}

/// <summary>
/// <b>How this engine opens TLS sessions, target by target</b> — RFC 6353's outgoing tables, <c>snmpTlstmParamsTable</c>
/// (which certificate to present) and <c>snmpTlstmAddrTable</c> (how the target is known), by target name. The other half
/// of <see cref="SnmpTlsCertificateMap"/>, which says who a peer that connects is.
/// <code>
/// var tls = new SnmpTlsTargetMap([managerCertificate])
///     .Add("nms-a", new SnmpTlsTarget(ServerFingerprint: "4F:0A:…"))          // a self-signed receiver, pinned
///     .Add("nms-b", new SnmpTlsTarget(ServerIdentity: "nms-b.example.net"));  // a receiver a trusted CA issued
/// var exchange = new TlsSnmpExchange(tls.Options(targets));
/// </code>
/// </summary>
/// <remarks>
/// A target with no entry is held to the platform's validation alone: a chain that validates, to the name the target is
/// reached by. <see cref="ServeOn"/> serves the map from an agent writable, as <see cref="SnmpTlsCertificateMap.ServeOn"/>
/// does: from then on a manager's SET of either table decides the next session opened.
/// </remarks>
public sealed class SnmpTlsTargetMap : IReadOnlyDictionary<string, SnmpTlsTarget>
{
    private readonly Dictionary<string, SnmpTlsTarget> _targets = new(StringComparer.Ordinal);
    private readonly X509Certificate2[] _certificates;
    private SnmpTwin? _served;

    /// <summary>A map whose sessions present one of <paramref name="certificates"/>.</summary>
    /// <param name="certificates">The certificates this engine may present, each with its private key; an entry picks one by fingerprint.</param>
    public SnmpTlsTargetMap(IEnumerable<X509Certificate2> certificates)
    {
        ArgumentNullException.ThrowIfNull(certificates);
        _certificates = [.. certificates];
    }

    /// <summary>Whether the map is served (<see cref="ServeOn"/>), and so is changed by a manager's SET rather than by code.</summary>
    public bool IsReadOnly => _served is not null;

    private IReadOnlyDictionary<string, SnmpTlsTarget> Targets => _served is { } twin ? Served(twin) : _targets;

    /// <summary>The entry for a target, by its name.</summary>
    /// <param name="key">The target's name.</param>
    public SnmpTlsTarget this[string key] => Targets[key];

    /// <summary>The names of the targets that have an entry.</summary>
    public IEnumerable<string> Keys => Targets.Keys;

    /// <summary>The entries.</summary>
    public IEnumerable<SnmpTlsTarget> Values => Targets.Values;

    /// <summary>How many targets have an entry.</summary>
    public int Count => Targets.Count;

    /// <summary>Whether <paramref name="key"/> has an entry.</summary>
    /// <param name="key">The target's name.</param>
    public bool ContainsKey(string key) => Targets.ContainsKey(key);

    /// <summary>The entry for a target, if it has one.</summary>
    /// <param name="key">The target's name.</param>
    /// <param name="value">Its entry.</param>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out SnmpTlsTarget value) => Targets.TryGetValue(key, out value);

    /// <summary>The entries, by target name.</summary>
    public IEnumerator<KeyValuePair<string, SnmpTlsTarget>> GetEnumerator() => Targets.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Say how sessions to <paramref name="target"/> are opened.</summary>
    /// <param name="target">The target's name.</param>
    /// <param name="tls">Its entry.</param>
    /// <exception cref="InvalidOperationException">The map is served.</exception>
    public SnmpTlsTargetMap Add(string target, SnmpTlsTarget tls)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        ArgumentNullException.ThrowIfNull(tls);
        if (_served is not null) throw new InvalidOperationException("this TLS target map is served: a manager changes it with a SET of snmpTlstmParamsTable and snmpTlstmAddrTable");
        foreach (byte[]? hash in (byte[]?[])[tls.ClientHash, tls.ServerHash])
            if (hash is not null && SnmpTlsFingerprint.AlgorithmOf(hash.Length) is null)
                throw new ArgumentException($"a fingerprint is a SHA-256, SHA-384 or SHA-512 hash: {hash.Length} octets is none of them", nameof(tls));
        if (tls.ServerHash is null && tls.ServerIdentity == "*")
            throw new ArgumentException("A wildcard server identity requires a pinned server fingerprint (RFC 6353 §7)", nameof(tls));
        _targets[target] = tls;
        return this;
    }

    /// <summary>
    /// The TLS client options for a session to <paramref name="target"/>, as its entry says (RFC 6353 §5.3.1): the
    /// certificate whose fingerprint the entry names (every certificate the map holds, for the platform to choose, when it
    /// names none), and a validation that pins the target's certificate or holds a validated one to the entry's identity.
    /// </summary>
    /// <param name="target">The target.</param>
    /// <exception cref="InvalidOperationException">The entry names a client certificate the map does not hold.</exception>
    public SslClientAuthenticationOptions OptionsFor(SnmpTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        SnmpTlsTarget? tls = Targets.GetValueOrDefault(target.Name);
        X509Certificate2[] present = tls?.ClientHash is { } wanted
            ? [_certificates.FirstOrDefault(certificate => Hashes(certificate, wanted))
                ?? throw new InvalidOperationException($"no certificate this map holds has the fingerprint snmpTlstmParamsClientFingerprint names for target '{target.Name}'")]
            : _certificates;
        // The name the certificate is held to: the host the target was named by, or its address, which the platform
        // matches against the certificate's iPAddress names (RFC 6125 §6; an empty name matched nothing).
        string host = target.EndPoint switch
        {
            DnsEndPoint named => named.Host,
            IPEndPoint literal => literal.Address.ToString(),
            _ => string.Empty,
        };
        return new SslClientAuthenticationOptions
        {
            TargetHost = host,
            ClientCertificates = [.. present],
            RemoteCertificateValidationCallback = tls is null ? null : (_, certificate, _, errors) => Trusted(tls, certificate, errors),
        };
    }

    /// <summary>
    /// What a <see cref="TlsSnmpExchange"/> asks for: the options for whichever of <paramref name="targets"/> an endpoint
    /// is, enumerated afresh per session so a sequence that changes is followed.
    /// </summary>
    /// <param name="targets">The targets sessions are opened to.</param>
    /// <exception cref="InvalidOperationException">A session is opened to an endpoint no target is.</exception>
    public Func<IPEndPoint, SslClientAuthenticationOptions> Options(IEnumerable<SnmpTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return endPoint => OptionsFor(
            targets.FirstOrDefault(target => target.TryGetResolvedEndPoint(out IPEndPoint? at) && at.Equals(endPoint))
            ?? throw new InvalidOperationException($"no target is {endPoint}, so no TLS entry says how to open a session to it"));
    }

    /// <summary>Whether the target's certificate is the one its entry means (RFC 6353 §5.3.1 step 3).</summary>
    private static bool Trusted(SnmpTlsTarget tls, X509Certificate? presented, SslPolicyErrors errors)
    {
        if (presented is null) return false;
        using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(presented.GetRawCertData());
        if (tls.ServerHash is { } pinned) return SnmpTlsFingerprint.Current(certificate) && Hashes(certificate, pinned);
        // The entry names the identity itself, so the platform's check against the name the target was reached by is not the test.
        if ((errors & ~SslPolicyErrors.RemoteCertificateNameMismatch) != SslPolicyErrors.None) return false;
        if (string.IsNullOrEmpty(tls.ServerIdentity)) return errors is SslPolicyErrors.None;
        if (tls.ServerIdentity == "*") return false;
        try
        {
            string host = new System.Globalization.IdnMapping().GetAscii(tls.ServerIdentity);
            return certificate.MatchesHostname(host, allowWildcards: true, allowCommonName: true);
        }
        catch (ArgumentException) { return false; }
    }

    private static bool Hashes(X509Certificate2 certificate, byte[] hash)
        => SnmpTlsFingerprint.AlgorithmOf(hash.Length) is { } algorithm && hash.AsSpan().SequenceEqual(certificate.GetCertHash(algorithm));

    /// <summary>
    /// This map as an agent serves it (RFC 6353 §7): <c>snmpTlstmParamsCount</c> and a <c>snmpTlstmParamsTable</c> row for
    /// each entry that names a client certificate, <c>snmpTlstmAddrCount</c> and a <c>snmpTlstmAddrTable</c> row for each that
    /// says how its target is known, both by target name (as <see cref="SnmpNotifyConfiguration"/> names a target's
    /// parameters), each row of <paramref name="storage"/> and <c>active</c>.
    /// </summary>
    /// <param name="storage">The rows' storage type: <see cref="SnmpStorageType.ReadOnly"/> keeps a manager from changing them.</param>
    public IEnumerable<Varbind> ToVarbinds(SnmpStorageType storage = SnmpStorageType.ReadOnly)
    {
        IReadOnlyDictionary<string, SnmpTlsTarget> targets = Targets;
        var bindings = new List<Varbind>();
        int parameters = 0, addresses = 0;
        foreach ((string name, SnmpTlsTarget tls) in targets)
        {
            Oid row = MibValues.JoinIndex([SnmpValue.OctetString(name)], implied: true);
            if (tls.ClientHash is { } client)
            {
                parameters++;
                bindings.Add(new(Tlstm.ParamsEntry.Append(1).Concat(row), SnmpValue.OctetString([SnmpTlsFingerprint.Code(client.Length), .. client])));
                bindings.Add(new(Tlstm.ParamsEntry.Append(2).Concat(row), SnmpValue.Integer((int)storage)));
                bindings.Add(new(Tlstm.ParamsEntry.Append(3).Concat(row), SnmpValue.Integer(1)));
            }

            if (tls.ServerHash is not null || !string.IsNullOrEmpty(tls.ServerIdentity))
            {
                addresses++;
                byte[] server = tls.ServerHash is { } pinned ? [SnmpTlsFingerprint.Code(pinned.Length), .. pinned] : [];
                bindings.Add(new(Tlstm.AddrEntry.Append(1).Concat(row), SnmpValue.OctetString(server)));
                bindings.Add(new(Tlstm.AddrEntry.Append(2).Concat(row), SnmpValue.OctetString(tls.ServerIdentity ?? string.Empty)));
                bindings.Add(new(Tlstm.AddrEntry.Append(3).Concat(row), SnmpValue.Integer((int)storage)));
                bindings.Add(new(Tlstm.AddrEntry.Append(4).Concat(row), SnmpValue.Integer(1)));
            }
        }

        bindings.Add(new(SnmpServedTables.ParametersChanged, SnmpServedTables.LastChange(_served, SnmpServedTables.ParametersChanged)));
        bindings.Add(new(SnmpServedTables.AddressesChanged, SnmpServedTables.LastChange(_served, SnmpServedTables.AddressesChanged)));
        bindings.Add(new(Tlstm.ParamsCount, SnmpValue.Gauge32((uint)parameters)));
        bindings.Add(new(Tlstm.AddrCount, SnmpValue.Gauge32((uint)addresses)));
        bindings.Sort((a, b) => a.Oid.CompareTo(b.Oid));
        return bindings;
    }

    /// <summary>
    /// <b>Serve this map from <paramref name="agent"/>, writable</b>: its entries become the agent's <c>snmpTlstmParamsTable</c>
    /// and <c>snmpTlstmAddrTable</c> rows, and from then on the map reads those rows — the active ones — whenever a session
    /// is opened. A manager pins a target with an address row, or moves it to another certificate with a parameters row,
    /// and the next session follows. The counts follow every SET the agent applies.
    /// </summary>
    /// <remarks>
    /// An address row is a target's by its name. Its parameters row is the one the agent's <c>snmpTargetAddrParams</c> for
    /// that target names, when the agent serves SNMP-TARGET-MIB (<see cref="SnmpNotifyConfiguration.ServeOn"/>), and the one
    /// of the target's own name otherwise. A fingerprint row whose algorithm octet does not match its length names nothing.
    /// </remarks>
    /// <param name="agent">The agent that serves the tables, and whose SETs change them.</param>
    /// <param name="storage">The storage type the map's own rows are served with.</param>
    /// <returns>This map, served.</returns>
    /// <exception cref="InvalidOperationException">The map is already served.</exception>
    public SnmpTlsTargetMap ServeOn(SnmpAgent agent, SnmpStorageType storage = SnmpStorageType.NonVolatile)
    {
        ArgumentNullException.ThrowIfNull(agent);
        if (_served is not null) throw new InvalidOperationException("this TLS target map is already served");
        SnmpTwin twin = agent.Twin;
        SnmpServedTables.Write(twin, ToVarbinds(storage));
        twin.Set += () => SnmpServedTables.Write(twin,
        [
            new Varbind(Tlstm.ParamsCount, SnmpValue.Gauge32((uint)SnmpServedTables.RowCount(twin, Tlstm.ParamsEntry, 3))),
            new Varbind(Tlstm.AddrCount, SnmpValue.Gauge32((uint)SnmpServedTables.RowCount(twin, Tlstm.AddrEntry, 4))),
        ]);
        _served = twin;
        return this;
    }

    /// <summary>The entries the twin's active rows describe, by target name.</summary>
    private static Dictionary<string, SnmpTlsTarget> Served(SnmpTwin twin)
    {
        Dictionary<string, string> clients = Named(twin, Tlstm.ParamsEntry, 3)
            .Select(row => (row.Name, Hash: Fingerprint(row.Columns, 1)))
            .Where(row => row.Hash is not null)
            .ToDictionary(row => row.Name, row => row.Hash!, StringComparer.Ordinal);
        Dictionary<string, (string? Server, string Identity)> addresses = Named(twin, Tlstm.AddrEntry, 4)
            .ToDictionary(row => row.Name, row => (Fingerprint(row.Columns, 1), SnmpServedTables.Text(row.Columns, 2)), StringComparer.Ordinal);

        var targets = new Dictionary<string, SnmpTlsTarget>(StringComparer.Ordinal);
        foreach (string name in addresses.Keys.Union(clients.Keys))
        {
            string parameters = twin.TryGet(Tlstm.TargetAddrParams.Concat(MibValues.JoinIndex([SnmpValue.OctetString(name)], implied: true)), out SnmpVariableSample? named)
                && named.Value.Type is SmiType.OctetString ? System.Text.Encoding.UTF8.GetString(named.Value.AsBytes()) : name;
            (string? server, string? identity) = addresses.TryGetValue(name, out var address) ? address : (null, null);
            if (server is null && identity == "*")
                throw new InvalidOperationException("An active wildcard TLS target needs a server fingerprint");
            targets[name] = new SnmpTlsTarget(clients.GetValueOrDefault(parameters), server, identity is { Length: > 0 } ? identity : null);
        }

        return targets;
    }

    private static IEnumerable<(string Name, IReadOnlyDictionary<uint, SnmpValue> Columns)> Named(SnmpTwin twin, Oid entry, uint status)
        => SnmpServedTables.ActiveRows(twin, entry, status)
            .Select(row => (Name: SnmpServedTables.Name(row.Index), row.Columns))
            .Where(row => row.Name is not null)
            .Select(row => (row.Name!, row.Columns));

    /// <summary>A fingerprint column's hash as hex, or <see langword="null"/> when it is empty or names no algorithm its length fits.</summary>
    private static string? Fingerprint(IReadOnlyDictionary<uint, SnmpValue> columns, uint column)
        => columns.TryGetValue(column, out SnmpValue value) && value.Type is SmiType.OctetString && SnmpTlsFingerprint.HashOf(value.AsBytes()) is { } hash
            ? Convert.ToHexString(hash)
            : null;

    private static class Tlstm
    {
        public static readonly Oid ParamsCount = Oid.Parse("1.3.6.1.2.1.198.2.2.1.4.0");
        public static readonly Oid ParamsEntry = Oid.Parse("1.3.6.1.2.1.198.2.2.1.6.1");
        public static readonly Oid AddrCount = Oid.Parse("1.3.6.1.2.1.198.2.2.1.7.0");
        public static readonly Oid AddrEntry = Oid.Parse("1.3.6.1.2.1.198.2.2.1.9.1");
        public static readonly Oid TargetAddrParams = Oid.Parse("1.3.6.1.6.3.12.1.2.1.7");
    }
}
