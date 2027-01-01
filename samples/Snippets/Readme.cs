// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#region readme-usings
using Fathom;
using Fathom.Mibs;
using Microsoft.Extensions.Configuration;
#endregion

namespace Snippets;

// README.md: the quickstart's C# -- the lab's config read from its file, and the same config in code.
internal static class Readme
{
    public static async Task FromTheFileAsync()
    {
        #region readme-from-the-file
        IConfiguration file = new ConfigurationBuilder().AddYamlFile(Path.GetFullPath("../fathom/samples/Lab/lab.yaml")).Build();
        await using FathomHost fathom = FathomHost.From(file);

        IFathomTargetNode core1 = fathom.Environments.Targets["core-1"];
        string name = await core1.GetAsync(SnmpV2Mib.SysName);                                  // SNMPv2-MIB's sysName: a string
        TimeSpan up = await core1.GetAsync(SnmpV2Mib.SysUpTime);
        Console.WriteLine($"{name} up {up}");

        foreach ((string device, var ports) in await fathom.Environments["lab"].GetAsync(IfMib.IfTable))   // the same verb, every device
            Console.WriteLine($"{device}: {ports[1].IfDescr} is {ports[1].IfOperStatus}");
        #endregion
    }

    [ConfigurationExample("readme-code-first")]
    public static FathomConfig CodeFirst()
    {
        #region readme-code-first
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab.WithCommunity("public").WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1)
                .Scope("dc-a", site => site
                    .Target("core-1", "127.0.0.1:1161")
                    .Target("core-2", "127.0.0.1:1162")));
        #endregion
        return config;
    }
}
