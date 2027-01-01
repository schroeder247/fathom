// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
#region tutorial-configure-from-a-file-usings
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
#endregion

namespace Snippets.Tutorial;

// docfx/articles/tutorial/06-configure-from-a-file.md: the config of step 2, the same words in a file.
internal static class ConfigureFromAFile
{
    [ConfigurationExample("tutorial-configure-from-a-file-the-file")]
    public static FathomConfig TheFile()
    {
        #region tutorial-configure-from-a-file-the-file
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab
                .Variable("sysUpTime", counters => counters.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromSeconds(1)))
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
        return config;
    }

    [ConfigurationExample("tutorial-configure-from-a-file-discovery")]
    public static FathomConfig Discovery()
    {
        #region tutorial-configure-from-a-file-discovery
        FathomConfig discovered = new FathomConfig()
            .Environment("lab", lab => lab
                .Scope("switches", switches => switches
                    .Discover("snmp://switches", service => service.WithCommunity("public")))   // Services:switches:snmp: [ ... ] in config
                .Scope("campus", campus => campus
                    .Discover("10.20.0.0/24", sweep => sweep.WithCommunity("public"))));        // a sweep: a target per host address
        #endregion
        return discovered;
    }

    public static async Task<int> BindItAsync()
    {
        #region tutorial-configure-from-a-file-bind-it
        using var file = new ConfigurationManager();
        file.AddYamlFile(Path.GetFullPath("fathom.yaml"), optional: false, reloadOnChange: true);

        await using FathomHost fathom = FathomHost.From(file);   // a host over its Fathom section
        // or, in a container:
        await using ServiceProvider provider = new ServiceCollection().AddFathom(file).BuildServiceProvider();
        FathomEnvironment environment = provider.GetRequiredService<FathomEnvironments>()["lab"];

        Console.WriteLine(fathom.Environments["lab"].Targets["core-1"].Target.EndPoint);
        Console.WriteLine("Save the new address in fathom.yaml, wait for reload, then press Enter.");
        await System.Console.In.ReadLineAsync();
        Console.WriteLine(fathom.Environments["lab"].Targets["core-1"].Target.EndPoint);
        #endregion
        return environment.Targets.Count;
    }
}
