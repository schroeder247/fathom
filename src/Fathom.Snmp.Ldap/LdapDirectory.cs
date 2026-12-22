// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Net;

namespace Fathom;

/// <summary>How much of the tree a search covers — the LDAPv3 scopes (RFC 4511 §4.5.1.2).</summary>
public enum LdapSearchScope
{
    /// <summary>The base entry alone.</summary>
    Base,

    /// <summary>The base entry's immediate children.</summary>
    OneLevel,

    /// <summary>The base entry and everything beneath it.</summary>
    Subtree,
}

/// <summary>
/// One entry as the directory returned it: its distinguished name, and its attributes as text.
/// </summary>
/// <remarks>
/// A small record rather than the BCL's <see cref="SearchResultEntry"/>, for one reason that is worth stating:
/// <see cref="SearchResultEntry"/> and <see cref="SearchResponse"/> have no public constructors, so a test
/// could never produce one and the whole rendering below would be unreachable without a live directory. This
/// is the minimal adapter that seam requires, and it carries nothing the LDAP response did not.
/// </remarks>
/// <param name="Dn">The entry's distinguished name.</param>
/// <param name="Attributes">Its attributes, by name (case-insensitive, as LDAP attribute descriptors are), each with every value it holds.</param>
public sealed record LdapEntry(string Dn, IReadOnlyDictionary<string, IReadOnlyList<string>> Attributes)
{
    /// <summary>The first value of an attribute, or <see langword="null"/> when the entry does not carry it.</summary>
    /// <param name="attribute">The attribute's name.</param>
    public string? Value(string? attribute)
        => attribute is { Length: > 0 } && Attributes.TryGetValue(attribute, out IReadOnlyList<string>? values) && values.Count > 0 ? values[0] : null;

    /// <summary>The first value any of these attributes carries, in the order given — how a word falls back from one spelling to the next.</summary>
    /// <param name="attributes">The attribute names, most preferred first.</param>
    public string? Value(IEnumerable<string> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        foreach (string attribute in attributes)
            if (Value(attribute) is { Length: > 0 } found) return found;
        return null;
    }

    /// <summary>Every value of an attribute; empty when the entry does not carry it.</summary>
    /// <param name="attribute">The attribute's name.</param>
    public IReadOnlyList<string> Values(string? attribute)
        => attribute is { Length: > 0 } && Attributes.TryGetValue(attribute, out IReadOnlyList<string>? values) ? values : [];

    /// <summary>Whether the entry is of an object class, as <c>objectClass</c> reports it.</summary>
    /// <param name="objectClass">The class name.</param>
    public bool Is(string objectClass)
        => Values("objectClass").Contains(objectClass, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The relative distinguished names above this entry and below <paramref name="baseDn"/>, outermost first
    /// — the entry's place in the tree, which is the place Fathom composes it at.
    /// </summary>
    /// <param name="baseDn">The search base the path is relative to.</param>
    public IReadOnlyList<string> PathUnder(string baseDn) => LdapNames.PathUnder(Dn, baseDn);

    /// <summary>The value of this entry's own relative distinguished name — the <c>core-1</c> of <c>CN=core-1,OU=dc-a</c>.</summary>
    public string Rdn => LdapNames.RdnValue(Dn);
}

/// <summary>
/// <b>Somewhere to search.</b> One method, because that is all rendering a configuration needs, and synchronous
/// because both consumers are: <see cref="Microsoft.Extensions.Configuration.ConfigurationProvider.Load"/> and
/// <see cref="Fathom.Snmp.IUsmUserStore.GetUsers"/> are synchronous contracts, and an async shim over a
/// synchronous LDAP call would be a lie about where the waiting happens.
/// </summary>
public interface ILdapDirectory : IDisposable
{
    /// <summary>Search, following the server's paging until every entry has been read.</summary>
    /// <param name="baseDn">Where to search from.</param>
    /// <param name="filter">The LDAP filter (RFC 4515), e.g. <c>(objectClass=*)</c>.</param>
    /// <param name="scope">How much of the tree the search covers.</param>
    /// <param name="attributes">Which attributes to return; every non-operational one when empty.</param>
    IReadOnlyList<LdapEntry> Search(string baseDn, string filter, LdapSearchScope scope, IReadOnlyList<string> attributes);
}

/// <summary>Reading a distinguished name without a parser: the pieces Fathom needs are the RDNs and where they sit.</summary>
public static class LdapNames
{
    /// <summary>
    /// The relative distinguished names of <paramref name="dn"/> above the entry itself and below
    /// <paramref name="baseDn"/>, outermost first. <c>CN=core-1,OU=dc-a,OU=east,OU=acme,DC=x</c> under
    /// <c>OU=acme,DC=x</c> is <c>[east, dc-a]</c> — the scopes the device sits in, in the order the tree nests them.
    /// </summary>
    /// <param name="dn">The entry's distinguished name.</param>
    /// <param name="baseDn">The search base.</param>
    public static IReadOnlyList<string> PathUnder(string dn, string baseDn)
    {
        ArgumentNullException.ThrowIfNull(dn);
        ArgumentNullException.ThrowIfNull(baseDn);
        string[] parts = Split(dn);
        string[] under = Split(baseDn);
        if (parts.Length <= under.Length) return [];
        // Everything between the entry's own RDN and the base, read outermost first.
        return [.. parts[1..^under.Length].Reverse().Select(Value)];
    }

    /// <summary>
    /// Which of Fathom's groups each entry belongs to, read from the <i>groups</i> — the forward link every
    /// directory keeps, for the directories that do not keep the back-link.
    /// </summary>
    /// <param name="entries">Everything the search returned.</param>
    /// <param name="map">Which attributes hold the forward link.</param>
    /// <param name="groups">What a group's name means; only Fathom's own groups are indexed.</param>
    /// <returns>A member's distinguished name, to the relative names of the groups holding it.</returns>
    /// <remarks>
    /// The other half of <see cref="LdapAttributeMap.MemberOf"/>. An entry's membership is the union of the
    /// two, so an estate works whether the directory maintains <c>memberOf</c> (Active Directory and AD LDS),
    /// only <c>member</c> (a stock OpenLDAP), or both.
    /// </remarks>
    internal static ILookup<string, string> Membership(
        IReadOnlyList<LdapEntry> entries, LdapAttributeMap map, LdapGroupMap groups)
        => entries
            .Where(group => groups.Means(group.Rdn) is not null)
            .SelectMany(
                group => map.Member.SelectMany(group.Values),
                (group, member) => (Member: member, Group: group.Rdn))
            .ToLookup(pair => pair.Member, pair => pair.Group, StringComparer.OrdinalIgnoreCase);

    /// <summary>The value of a distinguished name's own relative name: the <c>core-1</c> of <c>CN=core-1,OU=dc-a</c>.</summary>
    /// <param name="dn">The distinguished name.</param>
    public static string RdnValue(string dn)
    {
        ArgumentNullException.ThrowIfNull(dn);
        string[] parts = Split(dn);
        return parts.Length == 0 ? string.Empty : Value(parts[0]);
    }

    /// <summary>Split a distinguished name into its relative names, honouring the backslash escape (RFC 4514 §3).</summary>
    /// <param name="dn">The distinguished name.</param>
    public static string[] Split(string dn)
    {
        ArgumentNullException.ThrowIfNull(dn);
        List<string> parts = [];
        var part = new System.Text.StringBuilder();
        for (int i = 0; i < dn.Length; i++)
        {
            if (dn[i] == '\\' && i + 1 < dn.Length) { part.Append(dn[i]).Append(dn[i + 1]); i++; continue; }
            if (dn[i] == ',') { parts.Add(part.ToString().Trim()); part.Clear(); continue; }
            part.Append(dn[i]);
        }

        if (part.Length > 0) parts.Add(part.ToString().Trim());
        return [.. parts.Where(p => p.Length > 0)];
    }

    /// <summary>The value half of one relative name: the <c>core-1</c> of <c>CN=core-1</c>, unescaped.</summary>
    /// <param name="rdn">One relative distinguished name.</param>
    public static string Value(string rdn)
    {
        ArgumentNullException.ThrowIfNull(rdn);
        int equals = rdn.IndexOf('=', StringComparison.Ordinal);
        string value = equals < 0 ? rdn : rdn[(equals + 1)..];
        return Unescape(value.Trim());
    }

    // \\XX is one OCTET of the value's UTF-8 (RFC 4514 §2.4, §3), so a run of them is gathered and decoded together:
    // \\C3\\A9 is "é", where reading each pair as a character of its own gave "Ã©". \\, \\+ \\" and the rest are the
    // character itself.
    private static string Unescape(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal)) return value;
        var text = new System.Text.StringBuilder(value.Length);
        var octets = new List<byte>();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 2 < value.Length && Uri.IsHexDigit(value[i + 1]) && Uri.IsHexDigit(value[i + 2]))
            {
                octets.Add(byte.Parse(value.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 2;
                continue;
            }

            Decode();
            text.Append(value[i] == '\\' && i + 1 < value.Length ? value[++i] : value[i]);
        }

        Decode();
        return text.ToString();

        void Decode()
        {
            if (octets.Count == 0) return;
            text.Append(System.Text.Encoding.UTF8.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(octets)));
            octets.Clear();
        }
    }
}

/// <summary>
/// <b>A real directory, through the BCL's own LDAP client.</b> <see cref="LdapConnection"/> is what Microsoft
/// ships for LDAP on every platform — wldap32 on Windows, libldap elsewhere — so AD LDS, Active Directory and
/// OpenLDAP are all just LDAPv3 servers to it. Paging is followed to the end, because AD LDS answers at most
/// a thousand entries at a time and an estate is bigger than that.
/// </summary>
public sealed class LdapConnectionDirectory : ILdapDirectory
{
    private readonly LdapConnection _connection;
    private readonly int _pageSize;

    /// <summary>Connect and bind as the options say.</summary>
    /// <param name="options">Where the directory is, and who to be.</param>
    public LdapConnectionDirectory(LdapDirectoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        (string host, int port, bool ldaps) = LdapDirectoryOptions.Endpoint(options.Server);
        _pageSize = options.PageSize;
        LdapAuthentication authentication = options.BindDn is { Length: > 0 } && options.Authentication is not LdapAuthentication.Certificate
            ? LdapAuthentication.Simple
            : options.Authentication;
        _connection = new LdapConnection(new LdapDirectoryIdentifier(host, port))
        {
            AuthType = authentication switch
            {
                LdapAuthentication.Simple => AuthType.Basic,
                LdapAuthentication.Anonymous => AuthType.Anonymous,
                LdapAuthentication.Certificate => AuthType.External,
                _ => AuthType.Negotiate,
            },
            Timeout = options.Timeout,
        };
        _connection.SessionOptions.ProtocolVersion = 3;
        // How the server's certificate is judged, when the caller has said. Wired before TLS is turned on,
        // because StartTLS performs the handshake on the spot and an unwired callback would be too late.
        // The callback hands out the base type; every judgement below asks a question only the v3 one answers,
        // so it is widened once here rather than in each of them.
        if (Judge(options, host) is { } judge)
            _connection.SessionOptions.VerifyServerCertificate =
                (_, certificate) => judge(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));

        try
        {
            // Confidentiality first, and by default: a bind that carries a password, or a search that returns a
            // passphrase, over a cleartext socket is the one mistake this package must not make quietly.
            if (authentication is LdapAuthentication.Certificate)
            {
                // SASL EXTERNAL takes the identity from the TLS handshake, so without TLS there is no identity
                // to take and the bind would silently be anonymous.
                if (!ldaps && options.Tls is LdapTls.None)
                    throw new InvalidOperationException("a certificate bind proves who you are through the TLS handshake; Tls = None leaves nothing to prove it with");
                _connection.ClientCertificates.Add(options.Certificate()
                    ?? throw new InvalidOperationException("Authentication is Certificate but neither ClientCertificate nor ClientCertificateFile is set"));
            }

            if (ldaps || options.Tls is LdapTls.Ldaps) _connection.SessionOptions.SecureSocketLayer = true;
            else if (options.Tls is LdapTls.StartTls) _connection.SessionOptions.StartTransportLayerSecurity(null);
            else if (options.BindPassword is { Length: > 0 } && !options.AllowCleartextPassword)
                throw new InvalidOperationException(
                    "Tls is None and a BindPassword is set, which would put the password on the wire in the clear. Use the default "
                    + "Tls = StartTls, an ldaps:// server, or an integrated bind (no BindDn) — or set AllowCleartextPassword when the "
                    + "socket is already private (a unix socket, a tunnel, a test).");

            _connection.Bind(authentication is LdapAuthentication.Simple ? new NetworkCredential(options.BindDn, options.BindPassword) : null);
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// What says whether the server's certificate is acceptable, or <see langword="null"/> to leave the
    /// platform's own answer alone — which is the default, and the only one that consults the host's trust
    /// store. A caller's delegate wins; then a named CA, which replaces the trust store rather than adding
    /// to it and still holds the certificate to the server's name; then the blanket accept, which is a lab's word and says so where it is written.
    /// </summary>
    private static Func<System.Security.Cryptography.X509Certificates.X509Certificate2, bool>? Judge(LdapDirectoryOptions options, string host)
    {
        if (options.ValidateServerCertificate is { } caller) return caller;

        if (options.CaCertificateFile is { Length: > 0 } file)
        {
            // Loaded once, here, rather than per handshake: the file is the operator's word about the CA and
            // does not change while a connection lives.
            var authority = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(file);
            return certificate =>
            {
                using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
                chain.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(authority);
                chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
                // The CA says who issued it; the name says it is this server's. Without the second, any certificate
                // the CA ever issued could stand in for the directory that supplies the credentials (design review TLS-03).
                return chain.Build(certificate) && certificate.MatchesHostname(host);
            };
        }

        return options.AllowUntrustedServerCertificate ? static _ => true : null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<LdapEntry> Search(string baseDn, string filter, LdapSearchScope scope, IReadOnlyList<string> attributes)
    {
        ArgumentNullException.ThrowIfNull(baseDn);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(attributes);

        List<LdapEntry> entries = [];
        var paging = new PageResultRequestControl(_pageSize);
        while (true)
        {
            var request = new SearchRequest(baseDn, filter, Scope(scope), [.. attributes]);
            request.Controls.Add(paging);
            var response = (SearchResponse)_connection.SendRequest(request);
            foreach (SearchResultEntry entry in response.Entries) entries.Add(Read(entry));

            PageResultResponseControl? next = response.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
            if (next is null || next.Cookie.Length == 0) return entries;
            paging.Cookie = next.Cookie;
        }
    }

    private static LdapEntry Read(SearchResultEntry entry)
    {
        var attributes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in entry.Attributes.AttributeNames.OfType<string>())
        {
            DirectoryAttribute attribute = entry.Attributes[name];
            // As text: every word a configuration carries is text, and a value that is not (a certificate, a GUID)
            // is not one of them. GetValues(string) decodes UTF-8, which is what LDAPv3 says the wire is.
            attributes[name] = [.. attribute.GetValues(typeof(string)).OfType<string>()];
        }

        return new LdapEntry(entry.DistinguishedName, attributes);
    }

    private static System.DirectoryServices.Protocols.SearchScope Scope(LdapSearchScope scope) => scope switch
    {
        LdapSearchScope.Base => System.DirectoryServices.Protocols.SearchScope.Base,
        LdapSearchScope.OneLevel => System.DirectoryServices.Protocols.SearchScope.OneLevel,
        _ => System.DirectoryServices.Protocols.SearchScope.Subtree,
    };

    /// <inheritdoc/>
    public void Dispose() => _connection.Dispose();
}
