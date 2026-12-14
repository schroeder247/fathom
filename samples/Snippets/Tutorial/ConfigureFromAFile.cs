// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/08-configure-from-a-file.md: the configuration of step 4, the same words in a file.
internal static class ConfigureFromAFile
{
    [ConfigurationExample("tutorial-configure-from-a-file-the-file")]
    public static FathomConfiguration TheFile()
    {
        #region tutorial-configure-from-a-file-the-file
        FathomConfiguration configuration = new FathomConfiguration()
            .Watch("counters", counters => counters.WithInterval(TimeSpan.FromSeconds(1)).WithObjects("sysUpTime", "ifInOctets.1"))
            .Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromSeconds(10))         // the environment's word
                .WithStagger(TimeSpan.FromSeconds(4))
                .WithTimeout(TimeSpan.FromSeconds(2))
                .WithRetries(1)
                .Scope("dc-a", dc => dc
                    .WithInterval(TimeSpan.FromSeconds(5))
                    .WithStagger(TimeSpan.FromSeconds(2))
                    .Variable("system")
                    .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromSeconds(2)))   // the deepest word wins
                    .Target("core-1", "127.0.0.1:17161", core1 => core1.WithCommunity("public"))
                    .Target("core-2", "127.0.0.1:17162", core2 => core2
                        .WithCommunity("public")
                        .WithChannel(channel => channel.WithTimeout(TimeSpan.FromSeconds(1)))))
                .Scope("dc-b", dc => dc
                    .Target("edge-1", "127.0.0.1:17163", edge1 => edge1.WithCommunity("public").Variable("system"))));
        #endregion
        return configuration;
    }

    [ConfigurationExample("tutorial-configure-from-a-file-discovery")]
    public static FathomConfiguration Discovery()
    {
        #region tutorial-configure-from-a-file-discovery
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Scope("switches", switches => switches
                    .Discover("snmp://switches", service => service.WithCommunity("public")))   // Services:switches:snmp: [ ... ] in configuration
                .Scope("campus", campus => campus
                    .Discover("10.20.0.0/24", sweep => sweep.WithCommunity("public"))));        // a sweep: a target per host address
        #endregion
        return configuration;
    }

    public static async Task<int> BindItAsync()
    {
        #region tutorial-configure-from-a-file-bind-it
        IConfiguration configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddYamlFile("fathom.yaml", optional: false, reloadOnChange: true).Build();

        await using FathomContext context = FathomContext.From(configuration);   // a context over its Fathom section
        // or, in a container:
        await using ServiceProvider provider = new ServiceCollection().AddFathom(configuration).BuildServiceProvider();
        FathomEnvironment environment = provider.GetRequiredService<FathomEnvironments>()["lab"];
        #endregion
        return environment.Targets.Count;
    }
}
