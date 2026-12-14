// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// Opt-in, against a real LDAP server: set <c>FATHOM_LDAP_SERVER</c> (and the bind words) and these run.
/// A directory of one's own is what proves the BCL's client, the paged search and the rendering; the unit
/// tests prove the shape.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two directories, because they prove different halves.</b> <c>FATHOM_LDAP_SCHEMA</c> says which:
/// </para>
/// <para>
/// <c>openldap</c> (the default) is a rootless container whose stock schema names things its own way —
/// a device is an <c>ipHost</c>, its address is <c>ipHostNumber</c> — so it proves the <b>attribute map</b>:
/// <code>
/// podman run -d --name fathom-ldap -p 3890:389 -e LDAP_ORGANISATION=Acme -e LDAP_DOMAIN=acme.local \
///   -e LDAP_ADMIN_PASSWORD=fathom docker.io/osixia/openldap:1.5.0
/// </code>
/// seeded with <c>tests/Fathom.Snmp.Integration.Tests/lab/estate.ldif</c>.
/// </para>
/// <para>
/// <c>fathom</c> is an AD LDS instance carrying <c>src/Fathom.Snmp.Ldap/schema/fathom-adlds.ldif</c>, so it
/// proves the other half: the <b>shipped schema and the shipped defaults agree</b>. Nothing is mapped —
/// <see cref="LdapAttributeMap"/> is left exactly as it composes, and the directory answers to it. That is
/// the only thing that can catch a schema file whose attribute names have drifted from the options that
/// read them, and it caught one: the classes failed to import because the file refreshed the schema cache
/// only at the end, after the classes that name the new attributes. See <c>lab/README.md</c>.
/// </para>
/// </remarks>
public sealed class LdapFactAttribute : FactAttribute
{
    /// <summary>Skip unless a directory is configured.</summary>
    public LdapFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FATHOM_LDAP_SERVER")))
            Skip = "no directory: set FATHOM_LDAP_SERVER (see the remarks on LdapFactAttribute for the container)";
    }
}

/// <summary><b>A real directory, read.</b> The estate the OU tree describes, through the BCL's own LDAP client.</summary>
public sealed class DirectoryLabTests(ITestOutputHelper output)
{
    private static string Server => Environment.GetEnvironmentVariable("FATHOM_LDAP_SERVER") ?? "127.0.0.1:3890";
    private static string BaseDn => Environment.GetEnvironmentVariable("FATHOM_LDAP_BASE") ?? "ou=Fathom,dc=acme,dc=local";
    /// <summary>
    /// Who to bind as, or <see langword="null"/> for an integrated bind. Explicitly empty is how a caller asks
    /// for the integrated one, because a <c>BindDn</c> makes the bind Simple whatever <c>Authentication</c>
    /// says — which is the right rule and the one that has to be said out loud here.
    /// </summary>
    private static string? BindDn => Environment.GetEnvironmentVariable("FATHOM_LDAP_BIND") switch
    {
        null => "cn=admin,dc=acme,dc=local",                    // the container's admin, the default lab
        { Length: 0 } => null,                                  // FATHOM_LDAP_BIND= means "bind as me"
        { } named => named,
    };

    private static string? BindPassword => Environment.GetEnvironmentVariable("FATHOM_LDAP_PASSWORD") ?? "fathom";

    /// <summary>Which directory answers: <c>openldap</c> proves the map, <c>fathom</c> proves the defaults.</summary>
    private static string Schema => Environment.GetEnvironmentVariable("FATHOM_LDAP_SCHEMA") ?? "openldap";

    private static void Configure(LdapDirectoryOptions ldap)
    {
        ldap.Server = Server;
        ldap.BaseDn = BaseDn;
        ldap.BindDn = BindDn;
        ldap.BindPassword = BindDn is null ? null : BindPassword;
        ldap.Tls = LdapTls.None;

        // An integrated bind carries no password, so there is nothing for a cleartext socket to expose and
        // nothing to allow. AD LDS refuses a simple bind by a Windows principal outright — Negotiate is the
        // only way in, and on Linux that means a Kerberos ticket (see lab/README.md).
        ldap.AllowCleartextPassword = BindDn is not null;       // a container on the loopback; never a deployment
        ldap.Refresh = null;
        ldap.PageSize = 25;                                     // three pages of the sixty, so paging is exercised

        // A directory carrying Fathom's own schema is read by the map as it composes: no line here, because
        // the absence of one IS the assertion. Anything set below would hide a drift between the schema file
        // and the defaults that read it.
        if (string.Equals(Schema, "fathom", StringComparison.OrdinalIgnoreCase)) return;

        // OpenLDAP's stock schema names things its own way, which is the case the attribute map exists for:
        // a device is an ipHost, its address is ipHostNumber, and the words Fathom would read from fathom*
        // attributes are read from the ones this directory actually has.
        ldap.Attributes.DeviceClasses.Clear();
        ldap.Attributes.DeviceClasses.Add("ipHost");
        ldap.Attributes.Address.Clear();
        ldap.Attributes.Address.Add("ipHostNumber");
        ldap.Attributes.Community = "description";
        ldap.Attributes.Tags = "l";
    }

    [LdapFact]
    public void The_estate_the_directory_describes_is_read_through_the_bcls_own_client()
    {
        var options = new LdapDirectoryOptions();
        Configure(options);

        using ILdapDirectory directory = options.Open();
        IReadOnlyList<LdapEntry> entries = directory.Search(BaseDn, "(objectClass=*)", LdapSearchScope.Subtree, options.Attributes.Wanted());

        output.WriteLine($"{entries.Count} entries from {Server}, {options.PageSize} to a page");
        Assert.True(entries.Count >= 66, $"the seeded estate is 66 entries; the search returned {entries.Count} — every page of it is what this proves");
        Assert.Contains(entries, e => e.Rdn == "core-60" && e.Value(options.Attributes.Address) == "10.40.0.60");
        Assert.Equal(["acme", "east", "dc-a"], entries.Single(e => e.Rdn == "core-01").PathUnder(BaseDn));
    }

    [LdapFact]
    public void The_configuration_it_renders_is_the_estate_and_composes_with_a_plan()
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""{ "Fathom": { "Watches": { "system": { "Objects": [ "sysName.0" ] } } } }""")))
            .AddFathomDirectory(Configure)
            .Build();

        FathomConfiguration bound = FathomConfiguration.Bind(configuration.GetSection(FathomConfiguration.Section));

        Assert.Equal(["acme", "globex"], bound.Environments.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(60, bound.Environments["acme"].Scopes["east"].Scopes["dc-a"].Targets.Count);
        Assert.Equal("acme-ro", bound.Environments["acme"].Community);                     // the OU's description, cascading
        Assert.Equal("globex-ro", bound.Environments["globex"].Community);
        Assert.Equal("rtr-ro", Assert.Single(bound.Environments["globex"].Targets).Community);   // its own word beats the level's

        SnmpTarget core = FathomConfiguration.Targets(bound).Single(target => target.Name == "core-01");
        Assert.Equal("10.40.0.1", core.ResolvedEndPoint.Address.ToString());
        Assert.Equal("acme-ro", core.Community.Reveal());                                     // two levels up, through the tree
        Assert.Equal("core", core.Tag("role"));
        Assert.Equal("dc-a", core.Tag("site"));
        output.WriteLine($"{FathomConfiguration.Targets(bound).Count()} devices, {bound.Environments.Count} environments");
    }
}
