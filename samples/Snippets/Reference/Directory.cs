// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Cli;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Fathom.Samples.Snippets.Reference;

// docfx/articles/reference/directory.md: the estate, the identities and the VACM groups, read out of a directory.
// DirectoryPage, not Directory: the namespace is shared, and System.IO.Directory keeps its name in the other pages.
internal static class DirectoryPage
{
    public static HostApplicationBuilder Estate(string[] args)
    {
        #region directory-estate
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        builder.Configuration
            .AddFathomDirectory(ldap =>                    // the estate: environments, scopes, devices — the organisation's
            {
                ldap.Server = "adlds.example";             // or ldaps://adlds.example:636
                ldap.BaseDn = "OU=Fathom,DC=acme,DC=local";
            })
            .AddYamlFile("fathom.yaml")                      // the ask: watches, policies — the monitoring team's
            .AddCommandLine(args);                         // and on the fly

        // Later wins, so this reads: the directory is the base, the file refines it, an argument settles it.
        // Put the directory LAST instead and it overrides the file — which is what a site wants when the
        // directory is authoritative for everything. Both are legitimate; the order is the decision.

        builder.Services.AddSnmp(builder.Configuration.GetSection("Fathom"));
        #endregion
        return builder;
    }

    public static void Identities(HostApplicationBuilder builder)
    {
        #region directory-identities
        // 1. Rendered into Security:Users:, as a JSON file would carry them.
        builder.Configuration.AddFathomDirectory(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = "OU=Fathom,DC=acme,DC=local"; });

        // 2. Read at use, by the engine, and never written into the configuration.
        builder.Services.AddSnmpDirectoryUsers(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = "OU=Fathom,DC=acme,DC=local"; });
        #endregion
    }

    public static void DescribedOnce(HostApplicationBuilder builder, SnmpTwin twin)
    {
        #region directory-described-once
        var directory = new LdapDirectoryOptions
        {
            Server = "adlds.example",
            BaseDn = "OU=Fathom,DC=acme,DC=local",
            // and the bind, the TLS mode, the CA, the attribute map — once
        };

        builder.Configuration.AddFathomDirectory(directory);
        builder.Services.AddSnmpDirectoryUsers(directory);
        builder.Services.AddSnmpAgent("sim", _ => new SnmpAgent(twin)).AddDirectoryVacm(directory);
        #endregion
    }

    public static void VacmFromGroups(HostApplicationBuilder builder, SnmpTwin twin)
    {
        #region directory-vacm-from-groups
        builder.Services.AddSnmpAgent("sim", _ => new SnmpAgent(twin)).AddDirectoryVacm(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = "OU=Fathom,DC=acme,DC=local"; });
        #endregion
    }

    public static void ServerCertificate(LdapDirectoryOptions ldap)
    {
        #region directory-server-certificate
        ldap.Tls = LdapTls.Ldaps;
        ldap.CaCertificateFile = "/etc/fathom/lab-ca.cer";      // or: ldap.AllowUntrustedServerCertificate = true;
        #endregion
    }

    public static void ClientCertificate(LdapDirectoryOptions ldap)
    {
        #region directory-client-certificate
        ldap.Authentication = LdapAuthentication.Certificate;
        ldap.ClientCertificateFile = "/etc/fathom/fathom.pfx";
        #endregion
    }
}
