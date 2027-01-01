// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#region quickstart-usings
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
#endregion
#region quickstart-host-usings
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
#endregion

namespace Snippets.GetStarted;

// docfx/articles/get-started/quickstart.md: serve a device, read it by name, walk a table, watch it, host it.
internal static class Quickstart
{
    public static async Task DeviceAsync(Func<Task> steps)
    {
        #region quickstart-device
        await using ISnmpListener device = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(123456)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0")),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(18161)),
        ], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
        #endregion
        await steps();
    }

    [ConfigurationExample("quickstart-configuration")]
    public static FathomConfig Configuration()
    {
        #region quickstart-configuration
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab
                .Variable("sysUpTime", up => up.WithInterval(TimeSpan.FromSeconds(2)))
                .Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));
        #endregion
        return config;
    }

    public static async Task ReadByNameAsync(FathomConfig config, Func<FathomHost, Task> steps)
    {
        #region quickstart-read-by-name
        await using FathomHost fathom = FathomHost.From(config);
        IFathomTargetNode core1 = fathom.Environments.Targets["core-1"];
        string name = await core1.GetAsync(SnmpV2Mib.SysName);
        Console.WriteLine(name);
        #endregion
        await steps(fathom);
    }

    public static async Task WalkATableAsync(FathomHost fathom)
    {
        #region quickstart-walk-a-table
        IReadOnlyDictionary<int, IfMib.IfEntry> ports = await fathom.Environments.Targets["core-1"].GetAsync(IfMib.IfTable);
        Console.WriteLine($"{ports.Count} row(s); port 1 is {ports[1].IfDescr}, {ports[1].IfInOctets} octets in");
        #endregion
    }

    public static async Task WatchAsync(FathomHost fathom)
    {
        #region quickstart-watch
        await foreach (SnmpValueSample<TimeSpan> up in fathom.Environments.Watch(SnmpV2Mib.SysUpTime).Take(2))
            Console.WriteLine($"{up.Environment}/{up.Target} has been up {up.Value}");
        #endregion
    }

    public static async Task HostAsync(string[] args)
    {
        #region quickstart-host
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        await host.StartAsync();
        try
        {
            FathomEnvironments environments = host.Services.GetRequiredService<FathomEnvironments>();
            Console.WriteLine(await environments.Targets["core-1"].GetAsync(SnmpV2Mib.SysName));
        }
        finally
        {
            await host.StopAsync();
        }
        #endregion
    }
}
