// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Snippets.Reference;

namespace Snippets.HowTo;

// docfx/articles/how-to/inject-devices.md: the tree, its channels and its module clients as services.
internal static class InjectDevices
{
    public static WebApplicationBuilder FromAppSettings(string[] args)
    {
        #region inject-devices-appsettings
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Services.AddFathom();                                    // the tree: appsettings.json's Fathom section
        builder.Services.AddSnmpClient<AcmeFanMib.Client>();           // ACME-FAN-MIB's client, keyed by any device's name
        #endregion
        return builder;
    }

    public static void InCode(IServiceCollection services)
    {
        #region inject-devices-in-code
        services.AddFathom(snmp => snmp.Environment("lab", lab => lab
            .Scope("dallas", dallas => dallas
                .Target("fan-1", "10.0.0.5")
                .Target("fan-2", "10.0.0.6"))
            .Target("core-1", "10.0.0.1", core => core.WithCommunity("private"))));
        services.AddSnmpClient<AcmeFanMib.Client>();
        #endregion
    }

    #region inject-devices-client
    public sealed class FanMonitor([FromKeyedServices("fan-1")] AcmeFanMib.Client fan)
    {
        public async Task<uint> SpeedAsync(int tray, int slot) => (await fan.GetAcmeFanEntryAsync(tray, slot)).AcmeFanSpeed;
    }
    #endregion

    #region inject-devices-channel
    public sealed class Inventory([FromKeyedServices("core-1")] ISnmpChannel core)
    {
        public async Task<string> NameAsync() => (await core.GetVariablesAsync(["sysName"])).Get<string>("sysName");
    }
    #endregion

    #region inject-devices-node
    public sealed class FanWatch([FromKeyedServices("fan-1")] IFathomTargetNode fan)
    {
        public IAsyncEnumerable<SnmpRowSample<AcmeFanMib.AcmeFanEntry>> Speeds() => fan.Watch(AcmeFanMib.AcmeFanTable);   // what its Variables poll
    }
    #endregion

    #region inject-devices-site
    public sealed class SiteReport([FromKeyedServices("lab")] IFathomEnvironment lab)
    {
        public async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry>>> FansAsync()
            => await lab["dallas"].GetAsync(AcmeFanMib.AcmeFanTable);                                       // one read, one answer per fan

        public Dictionary<string, AcmeFanMib.Client> Clients()
            => lab["dallas"].ToDictionary(target => target.Name, target => target.GetClient<AcmeFanMib.Client>());   // a client per fan
    }
    #endregion

    #region inject-devices-everything
    public sealed class Estate(FathomEnvironments environments)
    {
        public async Task<IReadOnlyDictionary<string, string>> NamesAsync() => await environments.GetAsync(SnmpV2Mib.SysName);   // every target, by name
    }
    #endregion

    public static void Outside(IServiceCollection services)
    {
        #region inject-devices-outside
        services.AddSnmpClient<AcmeFanMib.Client>("bench", "10.9.0.5")     // [FromKeyedServices("bench")] AcmeFanMib.Client
            .AddDecorator(channel => channel.AsReadOnly());
        services.AddSnmpTarget("uplink", "10.0.0.254");                      // [FromKeyedServices("uplink")] ISnmpChannel
        #endregion
    }

    public static void Endpoints(WebApplicationBuilder builder)
    {
        #region inject-devices-endpoints
        WebApplication app = builder.Build();
        app.MapFathom();                                               // the built-in tree, reads and data plane

        app.MapGet("/core/name", async ([FromKeyedServices("core-1")] ISnmpChannel core) =>
            (await core.GetVariablesAsync(["sysName"])).Get<string>("sysName"));

        app.MapGet("/fans/{name}/{tray:int}/{slot:int}", async (string name, int tray, int slot, FathomEnvironments environments) =>
            environments.Targets.TryGetValue(name, out IFathomTargetNode? node)
                ? Results.Ok((await node.GetClient<AcmeFanMib.Client>().GetAcmeFanEntryAsync(tray, slot)).AcmeFanSpeed)
                : Results.NotFound());

        app.MapGet("/sites/{site}/speeds", async (string site, [FromKeyedServices("lab")] IFathomEnvironment lab) =>
            lab.TryGetValue(site, out IFathomScope? scope)
                ? Results.Ok((await scope.GetAsync(AcmeFanMib.AcmeFanTable)).ToDictionary(fan => fan.Key, fan => fan.Value.Values.Select(row => row.AcmeFanSpeed).ToArray()))
                : Results.NotFound());

        app.Run();
        #endregion
    }
}
