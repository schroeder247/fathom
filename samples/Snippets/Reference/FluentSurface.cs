// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.Samples.Snippets.Reference;

// docfx/articles/reference/fluent-surface.md: every chain writes the configuration a file binds.
internal static class FluentSurface
{
    public static void Configuration(IServiceCollection services)
    {
        #region fluent-surface-configuration
        services.AddSnmp(snmp =>
        {
            snmp.AddUser("ops", AuthProtocol.HmacSha256, "auth-pass", PrivProtocol.Aes128, "priv-pass");
            snmp.Environments.Add("acme", acme => acme
                .WithTimeout(TimeSpan.FromSeconds(2))
                .Scope("hq", hq => hq
                    .WithCommunity("hq-ro")
                    .Assign("v3-for-core")
                    .Target("core-1", "10.40.1.1", t => t.WithTags("role=core", "vendor=cisco"))));
            snmp.Watches.Add("core-ifs", w => w.WithInterval(TimeSpan.FromSeconds(30)).WithObjects("ifTable").Where(t => t.Tag("role") == "core"));
            snmp.Policies.Add("v3-for-core", p => p.Where(t => t.Tag("role") == "core").Modify(s => s.WithUser("ops")));
        });
        #endregion
    }
}
