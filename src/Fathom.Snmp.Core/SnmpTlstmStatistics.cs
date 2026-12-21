// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Net.Security;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The snmpTlstmSession counters</b> (SNMP-TLS-TM-MIB, RFC 6353 §10, <c>snmpTlstmSession = 1.3.6.1.2.1.198.2.1</c>) as
/// a TLS or DTLS listener or exchange has counted them, keyed by instance OID as <see cref="UsmEngine.Stats"/> is. A
/// client counts the opens, the closes and why an agent was not trusted; a server counts the accepts, the closes and
/// the clients its map named no one. <see cref="ToVarbinds"/> is the group as an agent serves it.
/// </summary>
public sealed class SnmpTlstmStatistics
{
    /// <summary>snmpTlstmSessionOpens.0: sessions this client began to open, whether or not they opened.</summary>
    public static readonly Oid SessionOpens = Oid.Parse("1.3.6.1.2.1.198.2.1.1.0");
    /// <summary>snmpTlstmSessionClientCloses.0: sessions this client closed.</summary>
    public static readonly Oid SessionClientCloses = Oid.Parse("1.3.6.1.2.1.198.2.1.2.0");
    /// <summary>snmpTlstmSessionOpenErrors.0: sessions this client could not open, for any reason.</summary>
    public static readonly Oid SessionOpenErrors = Oid.Parse("1.3.6.1.2.1.198.2.1.3.0");
    /// <summary>snmpTlstmSessionAccepts.0: sessions this server accepted from a client its map names.</summary>
    public static readonly Oid SessionAccepts = Oid.Parse("1.3.6.1.2.1.198.2.1.4.0");
    /// <summary>snmpTlstmSessionServerCloses.0: accepted sessions this server saw end.</summary>
    public static readonly Oid SessionServerCloses = Oid.Parse("1.3.6.1.2.1.198.2.1.5.0");
    /// <summary>snmpTlstmSessionNoSessions.0: outgoing messages dropped for want of a session. Never counted here: a session is opened on demand.</summary>
    public static readonly Oid SessionNoSessions = Oid.Parse("1.3.6.1.2.1.198.2.1.6.0");
    /// <summary>snmpTlstmSessionInvalidClientCertificates.0: clients refused because no rule of the map names their certificate.</summary>
    public static readonly Oid SessionInvalidClientCertificates = Oid.Parse("1.3.6.1.2.1.198.2.1.7.0");
    /// <summary>snmpTlstmSessionUnknownServerCertificate.0: agents whose certificate is valid but not the one expected (a pin that does not match).</summary>
    public static readonly Oid SessionUnknownServerCertificate = Oid.Parse("1.3.6.1.2.1.198.2.1.8.0");
    /// <summary>snmpTlstmSessionInvalidServerCertificates.0: agents whose certificate failed validation and was not trusted.</summary>
    public static readonly Oid SessionInvalidServerCertificates = Oid.Parse("1.3.6.1.2.1.198.2.1.9.0");
    /// <summary>snmpTlstmSessionInvalidCaches.0: outgoing messages whose session state was gone. Never counted here: a reply goes on the session it came in on.</summary>
    public static readonly Oid SessionInvalidCaches = Oid.Parse("1.3.6.1.2.1.198.2.1.10.0");

    // The table IS the group: names and the served set come from it, not from a switch that forgets a row.
    private static readonly FrozenDictionary<Oid, string> Names = new Dictionary<Oid, string>
    {
        [SessionOpens] = "snmpTlstmSessionOpens",
        [SessionClientCloses] = "snmpTlstmSessionClientCloses",
        [SessionOpenErrors] = "snmpTlstmSessionOpenErrors",
        [SessionAccepts] = "snmpTlstmSessionAccepts",
        [SessionServerCloses] = "snmpTlstmSessionServerCloses",
        [SessionNoSessions] = "snmpTlstmSessionNoSessions",
        [SessionInvalidClientCertificates] = "snmpTlstmSessionInvalidClientCertificates",
        [SessionUnknownServerCertificate] = "snmpTlstmSessionUnknownServerCertificate",
        [SessionInvalidServerCertificates] = "snmpTlstmSessionInvalidServerCertificates",
        [SessionInvalidCaches] = "snmpTlstmSessionInvalidCaches",
    }.ToFrozenDictionary();

    private readonly ConcurrentDictionary<Oid, long> _counts = new();

    /// <summary>The counters counted so far, by instance OID; one never counted is absent, and <see cref="CountOf"/> reads it as zero.</summary>
    public IReadOnlyDictionary<Oid, long> Stats => _counts;

    /// <summary>One counter's value; zero when it was never counted.</summary>
    /// <param name="counter">The counter's instance OID, one of this type's fields.</param>
    public long CountOf(Oid counter) => _counts.GetValueOrDefault(counter);

    /// <summary>The SNMP-TLS-TM-MIB name of a counter's instance, or null for an OID outside the group.</summary>
    /// <param name="counter">The instance OID.</param>
    public static string? NameOf(Oid counter) => Names.GetValueOrDefault(counter);

    /// <summary>
    /// Every counter of the group as Counter32 varbinds, in OID order: what an agent serves for snmpTlstmSession. Sum the
    /// statistics of several listeners and exchanges first when one engine runs them all.
    /// </summary>
    public IEnumerable<Varbind> ToVarbinds()
        => Names.Keys.Order().Select(counter => new Varbind(counter, SnmpValue.Counter32(unchecked((uint)CountOf(counter)))));

    internal void Count(Oid counter) => _counts.AddOrUpdate(counter, 1, (_, count) => count + 1);

    /// <summary>
    /// Wrap a client's trust decision so that an agent it refuses is counted (RFC 6353 §5.3.1): a certificate that
    /// validates but is not the one expected is unknown; one that does not validate is invalid.
    /// </summary>
    internal RemoteCertificateValidationCallback Judging(RemoteCertificateValidationCallback? judge)
        => (sender, certificate, chain, errors) =>
        {
            bool trusted = judge is null ? errors == SslPolicyErrors.None : judge(sender, certificate, chain, errors);
            if (!trusted) Count(errors == SslPolicyErrors.None ? SessionUnknownServerCertificate : SessionInvalidServerCertificates);
            return trusted;
        };
}
