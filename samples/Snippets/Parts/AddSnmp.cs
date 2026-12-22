// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Snippets.Parts;

// docfx/articles/parts/05-add-snmp.md: the same parts, composed by a container from a graph that names devices.
internal static class AddSnmp
{
    // The region builds a container; the pair is the configuration that container holds. Run off the caller's
    // synchronization context, since the region awaits.
    [ConfigurationExample("parts-add-snmp")]
    public static FathomConfiguration Container() => Task.Run(ContainerAsync).GetAwaiter().GetResult();

    private static async Task<FathomConfiguration> ContainerAsync()
    {
        #region parts-add-snmp
        var services = new ServiceCollection();
        services.AddSnmp(snmp => snmp
                .Target("core-1", "127.0.0.1:17161")
                .Target("core-2", "127.0.0.1:17162"))
            .AddClient<SnmpV2Mib.Client>()
            .ConfigureChannelDefaults(channel => channel.AsReadOnly());
        await using ServiceProvider provider = services.BuildServiceProvider();
        #endregion
        return provider.GetRequiredService<IOptions<FathomConfiguration>>().Value;
    }

    public static async Task ReadAsync(IServiceProvider provider)
    {
        #region parts-add-snmp-read
        SnmpV2Mib.Client core2 = provider.GetRequiredKeyedService<SnmpV2Mib.Client>("core-2");
        Console.WriteLine(await core2.GetSysNameAsync());
        #endregion
    }

    #region parts-add-snmp-inject
    public sealed class Inventory([FromKeyedServices("core-1")] SnmpV2Mib.Client core, [FromKeyedServices("core-2")] ISnmpChannel edge)
    {
        public async Task<string> NamesAsync()
            => $"{await core.GetSysNameAsync()}, {(await edge.GetVariablesAsync(["sysName"])).Get<string>("sysName")}";
    }
    #endregion

    public static async Task InjectAsync(IServiceCollection services)
    {
        #region parts-add-snmp-resolve
        services.AddSingleton<Inventory>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        Console.WriteLine(await provider.GetRequiredService<Inventory>().NamesAsync());
        #endregion
    }
}
