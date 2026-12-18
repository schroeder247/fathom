// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>Who Fathom is to the directory.</summary>
public enum LdapAuthentication
{
    /// <summary>The account the process runs as — Negotiate, which is Kerberos on a domain. Simple, when a <see cref="LdapDirectoryOptions.BindDn"/> is given.</summary>
    Integrated,

    /// <summary>A distinguished name and a password.</summary>
    Simple,

    /// <summary>Nobody. Some directories publish an estate to anonymous readers; most should not.</summary>
    Anonymous,

    /// <summary>
    /// A client certificate, through SASL EXTERNAL: the TLS handshake proves who Fathom is and the directory
    /// maps the certificate to an identity. The one bind with no password anywhere, which is why it is here.
    /// </summary>
    Certificate,
}

/// <summary>How the connection is made private.</summary>
public enum LdapTls
{
    /// <summary>StartTLS on the plain port, the default — AD LDS and Active Directory both offer it.</summary>
    StartTls,

    /// <summary>TLS from the first byte, on the LDAPS port; implied by an <c>ldaps://</c> server.</summary>
    Ldaps,

    /// <summary>None. Refused when a bind password is set, unless <see cref="LdapDirectoryOptions.AllowCleartextPassword"/> says otherwise.</summary>
    None,
}

/// <summary>
/// <b>Where the directory is, and what its attributes mean.</b> These are the words of the <i>source</i>, not
/// of the configuration — a JSON file's path is not inside the JSON, and a directory's address is not inside the
/// estate it describes.
/// </summary>
public sealed class LdapDirectoryOptions
{
    /// <summary>The server: <c>adlds.example</c>, <c>adlds.example:389</c>, <c>ldaps://adlds.example:636</c>.</summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>Where the estate starts: <c>OU=Fathom,DC=acme,DC=local</c>. Everything beneath it is the tree.</summary>
    public string BaseDn { get; set; } = string.Empty;

    /// <summary>Who Fathom is; a <see cref="BindDn"/> makes it <see cref="LdapAuthentication.Simple"/> whatever this says.</summary>
    public LdapAuthentication Authentication { get; set; } = LdapAuthentication.Integrated;

    /// <summary>Who to bind as; an integrated bind (the machine or the logged-on account) when unset.</summary>
    public string? BindDn { get; set; }

    /// <summary>The bind password. Never written to the configuration; held only for the bind.</summary>
    public string? BindPassword { get; set; }

    /// <summary>How the connection is made private; StartTLS by default.</summary>
    public LdapTls Tls { get; set; } = LdapTls.StartTls;

    /// <summary>Whether a bind password may cross a cleartext socket. Off, and it should stay off outside a test.</summary>
    public bool AllowCleartextPassword { get; set; }

    /// <summary>
    /// The certificate authority the server's certificate must chain to — a PEM or DER file. Set it and the
    /// host's own trust store is not consulted for this connection, which is what a directory behind a
    /// private CA needs: the CA is named where the server is named, rather than installed machine-wide.
    /// </summary>
    public string? CaCertificateFile { get; set; }

    /// <summary>
    /// Whether a server certificate that does not validate is accepted anyway. Off, and it should stay off
    /// outside a lab — it accepts <em>any</em> certificate, so the connection is encrypted against a passive
    /// listener and against nothing else. <see cref="CaCertificateFile"/> is the answer for a private CA;
    /// this is the answer for a directory whose certificate is self-signed and not worth naming.
    /// </summary>
    /// <remarks>
    /// The same shape as <see cref="AllowCleartextPassword"/>, and for the same reason: the safe thing is
    /// what composes, and an operator who needs the other thing says so in one word that reads as what it is.
    /// </remarks>
    public bool AllowUntrustedServerCertificate { get; set; }

    /// <summary>
    /// The last word on the server's certificate, for a caller that has one — a pinned thumbprint, a
    /// corporate chain policy. Consulted before <see cref="CaCertificateFile"/> and
    /// <see cref="AllowUntrustedServerCertificate"/>; a configuration cannot carry a delegate, so this is the
    /// code-side seam and those two are the configuration-side ones.
    /// </summary>
    public Func<System.Security.Cryptography.X509Certificates.X509Certificate2, bool>? ValidateServerCertificate { get; set; }

    /// <summary>The client certificate to bind with, for <see cref="LdapAuthentication.Certificate"/>.</summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? ClientCertificate { get; set; }

    /// <summary>A file to load <see cref="ClientCertificate"/> from — a PKCS#12 bundle, or a PEM pair.</summary>
    public string? ClientCertificateFile { get; set; }

    /// <summary>The password protecting <see cref="ClientCertificateFile"/>, when it has one.</summary>
    public string? ClientCertificatePassword { get; set; }

    /// <summary>The certificate this will bind with: the one given, or the one the file holds.</summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate()
        => ClientCertificate ?? (ClientCertificateFile is { Length: > 0 } file
            ? System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(file, ClientCertificatePassword)
            : null);

    /// <summary>How long a search may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many entries a page holds; AD LDS answers at most a thousand at a time.</summary>
    public int PageSize { get; set; } = 500;

    /// <summary>
    /// How often the directory is read again. A change fires the configuration's reload token, and the tree
    /// composes over it exactly as a saved file's would; nothing fires when nothing changed. Never, when unset.
    /// </summary>
    public TimeSpan? Refresh { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The configuration section the estate is rendered into; <c>Fathom</c>, as every other source writes.</summary>
    public string Root { get; set; } = FathomConfiguration.Section;

    /// <summary>The filter every entry must match; every entry by default.</summary>
    public string Filter { get; set; } = "(objectClass=*)";

    /// <summary>What the attributes mean.</summary>
    public LdapAttributeMap Attributes { get; } = new();

    /// <summary>What group membership means.</summary>
    public LdapGroupMap Groups { get; } = new();

    /// <summary>The clock the refresh period is measured on.</summary>
    public TimeProvider? Clock { get; set; }

    /// <summary>Where the source says what it read, and what it could not; silent when unset.</summary>
    public ILoggerFactory? Loggers { get; set; }

    /// <summary>How the directory is reached; the BCL's client over <see cref="Server"/> when unset — a test substitutes here.</summary>
    public Func<LdapDirectoryOptions, ILdapDirectory>? Directory { get; set; }

    /// <summary>
    /// The directory these options describe, open and bound: what <see cref="Directory"/> says, or the BCL's
    /// own client over <see cref="Server"/>. The caller owns it and disposes it.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "ownership transfers to the caller, which disposes it; that is what the summary says and what every caller does")]
    public ILdapDirectory Open() => Directory?.Invoke(this) ?? new LdapConnectionDirectory(this);

    /// <summary>The host, port and whether it is LDAPS, from a server written any of the ways an operator writes one.</summary>
    /// <param name="server">The server.</param>
    public static (string Host, int Port, bool Ldaps) Endpoint(string server)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        bool ldaps = server.StartsWith("ldaps://", StringComparison.OrdinalIgnoreCase);
        string rest = server.Contains("://", StringComparison.Ordinal) ? server[(server.IndexOf("://", StringComparison.Ordinal) + 3)..] : server;
        rest = rest.TrimEnd('/');
        int colon = rest.AsSpan().LastIndexOf(':');
        // A colon inside brackets is IPv6, not a port.
        if (colon > 0 && rest.AsSpan().LastIndexOf(']') < colon && int.TryParse(rest[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port))
            return (rest[..colon].Trim('[', ']'), port, ldaps);
        return (rest.Trim('[', ']'), ldaps ? 636 : 389, ldaps);
    }
}

/// <summary>
/// <b>Which attribute means which word.</b> Every directory spells things its own way, so the mapping is
/// declared once here rather than guessed everywhere. The defaults are AD LDS with the schema this package
/// ships (<c>schema/fathom-adlds.ldif</c>), falling back to the standard names a directory already has.
/// </summary>
public sealed class LdapAttributeMap
{
    /// <summary>The object classes an entry must carry to be a device; any entry with an address when empty.</summary>
    public IList<string> DeviceClasses { get; } = ["fathomDevice", "ipHost"];

    /// <summary>The object classes that make an entry a level of the tree — an environment at the top, a scope below.</summary>
    public IList<string> ContainerClasses { get; } = ["organizationalUnit", "container", "fathomScope"];

    /// <summary>
    /// The class a <b>watch</b> is: the objects to collect and how often, as an object of its own rather than
    /// a word about a device. A device refers to one by name with <see cref="Watches"/>; this is what that
    /// name resolves to.
    /// </summary>
    /// <remarks>
    /// Structural, and deliberately not called <c>fathomWatch</c>: an <c>lDAPDisplayName</c> is unique across
    /// attributes <i>and</i> classes, <c>fathomWatch</c> is already the reference attribute, and renaming a
    /// reference that directories already carry in order to free up a name is the expensive way round.
    /// </remarks>
    public string? WatchClass { get; set; } = "fathomWatchDefinition";

    /// <summary>What a watch collects, by name or OID.</summary>
    public string Objects { get; set; } = "fathomObject";

    /// <summary>Which targets a watch collects from, as a predicate over the target.</summary>
    public string Selector { get; set; } = "fathomWhere";

    /// <summary>How wide to spread a watch's first ticks across the targets it reaches.</summary>
    public string Stagger { get; set; } = "fathomStagger";

    /// <summary>
    /// The class a <b>rule</b> of a watch is. A rule sits <i>under</i> the watch it belongs to, so containment
    /// says which watch it is a rule of — the same way it says which scope a device is in.
    /// </summary>
    public string? RuleClass { get; set; } = "fathomRule";

    /// <summary>A rule's predicate over the <b>sample</b>; not <see cref="Selector"/>, which chooses targets.</summary>
    public string When { get; set; } = "fathomWhen";

    /// <summary>At what level a rule's match is logged.</summary>
    public string Level { get; set; } = "fathomLevel";

    /// <summary>What a rule says when it matches.</summary>
    public string Message { get; set; } = "fathomMessage";

    /// <summary>The object class of a USM user entry.</summary>
    public string UserClass { get; set; } = "fathomUsmUser";

    /// <summary>What the device is called; its own relative name when none of these is carried.</summary>
    public IList<string> Name { get; } = ["fathomName", "cn"];

    /// <summary>Where the device is, most preferred spelling first.</summary>
    public IList<string> Address { get; } = ["fathomAddress", "ipHostNumber", "dNSHostName"];

    /// <summary>The community string, for v1 and v2c.</summary>
    public string? Community { get; set; } = "fathomCommunity";

    /// <summary>Which protocol version — <c>V1</c>, <c>V2c</c>, <c>V3</c>.</summary>
    public string? Version { get; set; } = "fathomSnmpVersion";

    /// <summary>The USM user's name, for v3.</summary>
    public string? User { get; set; } = "fathomUsmUserName";

    /// <summary>How often to poll, as a duration (<c>00:00:30</c> or <c>30s</c>).</summary>
    public string? Interval { get; set; } = "fathomInterval";

    /// <summary>How long to wait for an answer.</summary>
    public string? Timeout { get; set; } = "fathomTimeout";

    /// <summary>How many times to ask again.</summary>
    public string? Retries { get; set; } = "fathomRetries";

    /// <summary>Labels, one per value: <c>role=core</c>, or a bare <c>poe</c>.</summary>
    public string? Tags { get; set; } = "fathomTag";

    /// <summary>Watch definitions pulled at the entry, by name, one per value: each becomes a variable with the definition's objects and pace.</summary>
    public string? Watches { get; set; } = "fathomWatch";

    /// <summary>Policies assigned to the device, by name, one per value.</summary>
    public string? Policies { get; set; } = "fathomPolicy";

    /// <summary>The groups an entry belongs to; the back-link AD LDS and Active Directory both maintain.</summary>
    public string MemberOf { get; set; } = "memberOf";

    /// <summary>
    /// The membership link as the <i>group</i> keeps it — the other direction from <see cref="MemberOf"/>,
    /// and the one that is actually standard.
    /// </summary>
    /// <remarks>
    /// <b>Both are read, because only one of them is usually there.</b> <c>memberOf</c> is an Active Directory
    /// back-link that AD and AD LDS maintain for you; it is not in RFC 4519 and OpenLDAP does not populate it
    /// unless the <c>memberof</c> overlay is switched on, which it is not by default. <c>member</c> (and
    /// <c>uniqueMember</c>, for <c>groupOfUniqueNames</c>) is what a group stores everywhere.
    /// <para>
    /// Reading only the back-link meant that on a stock OpenLDAP every group assignment silently did nothing:
    /// no watch, no policy, no tag, and — worse — no VACM membership, so every v3 user was denied everything
    /// with no error to read. Found by composing all three consumers against a real OpenLDAP; the views were
    /// built correctly and simply had nobody in them.
    /// </para>
    /// </remarks>
    public IList<string> Member { get; } = ["member", "uniqueMember"];

    /// <summary>A subtree a VACM group may read, on the group's own entry; one per value.</summary>
    public string View { get; set; } = "fathomView";

    /// <summary>A subtree carved out of what a VACM group may read; one per value.</summary>
    public string ViewExclude { get; set; } = "fathomViewExclude";

    /// <summary>Whether a VACM group may write as well as read: <c>TRUE</c> or <c>FALSE</c>.</summary>
    public string VacmWrite { get; set; } = "fathomVacmWrite";

    /// <summary>The authentication protocol of a USM user entry: <c>HmacSha256</c>, <c>Md5</c>, …</summary>
    public string UserAuth { get; set; } = "fathomAuthProtocol";

    /// <summary>The authentication passphrase. Give the attribute an ACL, and mark it confidential.</summary>
    public string UserAuthPassword { get; set; } = "fathomAuthPassword";

    /// <summary>The privacy protocol of a USM user entry: <c>Aes128</c>, <c>Des</c>, …</summary>
    public string UserPriv { get; set; } = "fathomPrivProtocol";

    /// <summary>The privacy passphrase.</summary>
    public string UserPrivPassword { get; set; } = "fathomPrivPassword";

    /// <summary>The authentication key as hex, held instead of the passphrase. Preferred over it where both are there.</summary>
    public string UserAuthKey { get; set; } = "fathomAuthKey";

    /// <summary>The privacy key as hex, held instead of the passphrase.</summary>
    public string UserPrivKey { get; set; } = "fathomPrivKey";

    /// <summary>Every attribute the mapping names, which is what a search asks the directory for.</summary>
    public IReadOnlyList<string> Wanted() =>
    [
        "objectClass", MemberOf, .. Member, .. Name, .. Address, Objects, Selector, Stagger, When, Level, Message,
        View, ViewExclude, VacmWrite, UserAuthKey, UserPrivKey,
        .. new[] { Community, Version, User, Interval, Timeout, Retries, Tags, Watches, Policies, UserAuth, UserAuthPassword, UserPriv, UserPrivPassword }
            .OfType<string>()
            .Where(attribute => attribute.Length > 0),
    ];
}

/// <summary>
/// <b>What a group means.</b> A directory already says who belongs to what; a group whose name starts with one
/// of these prefixes assigns the rest of its name. <c>fathom-watch-ports</c> assigns the <c>ports</c> watch to
/// every member (its objects become a variable each member pulls), <c>fathom-policy-v3-only</c> the <c>v3-only</c> policy,
/// <c>fathom-tag-core</c> the label <c>core</c> — the same assignment a node's <c>Variables:</c> and <c>Policies:</c> make, said where the organisation already says it.
/// </summary>
public sealed class LdapGroupMap
{
    /// <summary>A group named with this prefix assigns the watch its name ends with.</summary>
    public string WatchPrefix { get; set; } = "fathom-watch-";

    /// <summary>A group named with this prefix assigns the policy its name ends with.</summary>
    public string PolicyPrefix { get; set; } = "fathom-policy-";

    /// <summary>A group named with this prefix adds the label its name ends with.</summary>
    public string TagPrefix { get; set; } = "fathom-tag-";

    /// <summary>
    /// A group named with this prefix is a VACM group of the name it ends with: what its members may read
    /// when they ask <i>this</i> process, which is the one question a directory genuinely owns the answer to.
    /// </summary>
    public string VacmPrefix { get; set; } = "fathom-vacm-";

    /// <summary>What a group's name assigns, or nothing when it is not one of Fathom's.</summary>
    /// <param name="group">The group's name — the value of its relative distinguished name.</param>
    public (string Kind, string Value)? Means(string group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (WatchPrefix is { Length: > 0 } && group.StartsWith(WatchPrefix, StringComparison.OrdinalIgnoreCase)) return ("watch", group[WatchPrefix.Length..]);
        if (PolicyPrefix is { Length: > 0 } && group.StartsWith(PolicyPrefix, StringComparison.OrdinalIgnoreCase)) return ("policy", group[PolicyPrefix.Length..]);
        if (TagPrefix is { Length: > 0 } && group.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)) return ("tag", group[TagPrefix.Length..]);
        if (VacmPrefix is { Length: > 0 } && group.StartsWith(VacmPrefix, StringComparison.OrdinalIgnoreCase)) return ("vacm", group[VacmPrefix.Length..]);
        return null;
    }
}
