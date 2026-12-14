// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Snippets.Reference;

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

        builder.Services.AddFathom(builder.Configuration);
        #endregion
        return builder;
    }

    [ConfigurationExample("directory-tree")]
    public static FathomConfiguration Tree()
    {
        #region directory-tree
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme
                .Scope("east", east => east
                    .Target("core-1", "10.40.0.1", core1 => core1.WithTags("ou=dc-a"))));
        #endregion
        return configuration;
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

    [ConfigurationExample("directory-user")]
    public static FathomConfiguration User()
    {
        #region directory-user
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme.WithVersion(SnmpVersion.V3).WithUser("ops"));   // who to be
        #endregion
        return configuration;
    }

    public static void VacmFromGroups(HostApplicationBuilder builder, SnmpTwin twin)
    {
        #region directory-vacm-from-groups
        builder.Services.AddSnmpAgent("sim", _ => new SnmpAgent(twin)).AddDirectoryVacm(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = "OU=Fathom,DC=acme,DC=local"; });
        #endregion
    }

    [ConfigurationExample("directory-agent")]
    public static FathomConfiguration Agent()
    {
        #region directory-agent
        FathomConfiguration configuration = new FathomConfiguration()
            .Agent("sim", sim => sim.WithBind("0.0.0.0:161").WithEngineId("80001F88046F7073"));   // or EngineIdFile, minted once and kept
        #endregion
        return configuration;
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
