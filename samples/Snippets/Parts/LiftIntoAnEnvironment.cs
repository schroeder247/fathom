// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Snippets.Parts;

// docfx/articles/parts/06-lift-into-an-environment.md: the same devices, grouped into a tree with AddFathom.
internal static class LiftIntoAnEnvironment
{
    // The region builds a container; the pair is the configuration that container holds. Run off the caller's
    // synchronization context, since the region awaits.
    [ConfigurationExample("parts-lift")]
    public static FathomConfiguration Container() => Task.Run(ContainerAsync).GetAwaiter().GetResult();

    private static async Task<FathomConfiguration> ContainerAsync()
    {
        #region parts-lift
        var services = new ServiceCollection();
        services.AddFathom(snmp => snmp.Environment("lab", lab => lab
            .Scope("core", core => core
                .Target("core-1", "127.0.0.1:17161")
                .Target("core-2", "127.0.0.1:17162"))
            .Target("edge-1", "127.0.0.1:17163")));
        services.AddSnmp().AddClient<SnmpV2Mib.Client>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        #endregion
        return provider.GetRequiredService<IOptions<FathomConfiguration>>().Value;
    }

    public static async Task ReadAsync(IServiceProvider provider)
    {
        #region parts-lift-read
        SnmpV2Mib.Client core1 = provider.GetRequiredKeyedService<SnmpV2Mib.Client>("core-1");   // the tree's channel now
        Console.WriteLine(await core1.GetSysNameAsync());

        FathomEnvironments environments = provider.GetRequiredService<FathomEnvironments>();
        foreach ((string name, string sysName) in await environments["lab"]["core"].GetValueAsync(SnmpV2Mib.SysName))
            Console.WriteLine($"{name}: {sysName}");
        #endregion
    }
}
