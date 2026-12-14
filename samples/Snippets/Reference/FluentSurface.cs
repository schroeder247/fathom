// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Snippets.Reference;

// docfx/articles/reference/fluent-surface.md: every chain writes the configuration a file binds.
internal static class FluentSurface
{
    [ConfigurationExample("fluent-surface-configuration")]
    public static FathomConfiguration Configuration()
    {
        IServiceCollection services = new ServiceCollection();
        #region fluent-surface-configuration
        services.AddFathom(snmp =>
        {
            snmp.AddUser("ops", AuthProtocol.HmacSha256, "auth-pass", PrivProtocol.Aes128, "priv-pass");
            snmp.Environments.Add("acme", acme => acme
                .WithTimeout(TimeSpan.FromSeconds(2))
                .Scope("hq", hq => hq
                    .WithCommunity("hq-ro")
                    .Assign("v3-for-core")
                    .Target("core-1", "10.40.1.1", t => t.WithTags("role=core", "vendor=cisco"))));
            snmp.Watches.Add("core-ifs", w => w.WithInterval(TimeSpan.FromSeconds(30)).WithObjects("ifTable").Where("Tag(\"role\") == \"core\""));
            snmp.Policies.Add("v3-for-core", p => p.Where("Tag(\"role\") == \"core\"").Modify(s => s.WithUser("ops")));
        });
        #endregion

        // The graph the container holds is the one the region wrote: what AddFathom's Configure layered into the options.
        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<FathomConfiguration>>().Value;
    }
}
