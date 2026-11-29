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
        builder.Services.AddSnmp();                                    // the tree: appsettings.json's Fathom section
        builder.Services.AddSnmpClient<AcmeFanMib.Client>();           // ACME-FAN-MIB's client, keyed by any device's name
        #endregion
        return builder;
    }

    public static void InCode(IServiceCollection services)
    {
        #region inject-devices-in-code
        services.AddSnmp(snmp => snmp.Environment("lab", lab => lab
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
        public async Task<string> NameAsync() => (await core.ReadAsync(["sysName.0"])).Get<string>("sysName.0");
    }
    #endregion

    #region inject-devices-node
    public sealed class FanWatch([FromKeyedServices("fan-1")] ISnmpTargetNode fan)
    {
        public SnmpMonitor Observe() => fan.Observe(new SnmpPollPlan([AcmeFanMib.AcmeFanTable], TimeSpan.FromSeconds(30)));
    }
    #endregion

    #region inject-devices-site
    public sealed class SiteReport([FromKeyedServices("lab")] ISnmpEnvironment lab)
    {
        public async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry>>> FansAsync()
            => await lab["dallas"].TableAsync(AcmeFanMib.AcmeFanTable);                                       // one read, one answer per fan

        public Dictionary<string, AcmeFanMib.Client> Clients()
            => lab["dallas"].ToDictionary(target => target.Name, target => target.GetClient<AcmeFanMib.Client>());   // a client per fan
    }
    #endregion

    #region inject-devices-everything
    public sealed class Estate(SnmpEnvironments environments)
    {
        public async Task<IReadOnlyDictionary<string, string>> NamesAsync() => await environments.GetValueAsync(SnmpV2Mib.SysName);   // every target, by name
    }
    #endregion

    public static void Outside(IServiceCollection services)
    {
        #region inject-devices-outside
        services.AddSnmpClient<AcmeFanMib.Client>("bench", target => target.Address = "10.9.0.5")   // [FromKeyedServices("bench")] AcmeFanMib.Client
            .AddDecorator(channel => channel.AsReadOnly());
        services.AddSnmpChannel("uplink", target => target.Address = "10.0.0.254");                  // [FromKeyedServices("uplink")] ISnmpChannel
        #endregion
    }

    public static void Endpoints(WebApplicationBuilder builder)
    {
        #region inject-devices-endpoints
        WebApplication app = builder.Build();
        app.MapFathom();                                               // the built-in tree, reads and data plane

        app.MapGet("/core/name", async ([FromKeyedServices("core-1")] ISnmpChannel core) =>
            (await core.ReadAsync(["sysName.0"])).Get<string>("sysName.0"));

        app.MapGet("/fans/{name}/{tray:int}/{slot:int}", async (string name, int tray, int slot, SnmpEnvironments environments) =>
            environments.Targets.TryGetValue(name, out ISnmpTargetNode? node)
                ? Results.Ok((await node.GetClient<AcmeFanMib.Client>().GetAcmeFanEntryAsync(tray, slot)).AcmeFanSpeed)
                : Results.NotFound());

        app.MapGet("/sites/{site}/speeds", async (string site, [FromKeyedServices("lab")] ISnmpEnvironment lab) =>
            lab.TryGetValue(site, out ISnmpScope? scope)
                ? Results.Ok((await scope.TableAsync(AcmeFanMib.AcmeFanTable)).ToDictionary(fan => fan.Key, fan => fan.Value.Values.Select(row => row.AcmeFanSpeed).ToArray()))
                : Results.NotFound());

        app.Run();
        #endregion
    }
}
