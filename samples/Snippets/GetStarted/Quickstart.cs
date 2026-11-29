// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Fathom.Samples.Snippets.GetStarted;

// docfx/articles/get-started/quickstart.md: serve a device, read it by name, walk a table, watch it, host it.
internal static class Quickstart
{
    public static async Task DeviceAsync(Func<Task> steps)
    {
        #region quickstart-device
        await using ISnmpListener device = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(18161)),
        ], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
        #endregion
        await steps();
    }

    public static async Task ReadByNameAsync(Func<FathomContext, Task> steps)
    {
        #region quickstart-read-by-name
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));

        using FathomContext context = FathomContext.From(configuration);
        SnmpVariableSet read = await context.Environments.Targets["core-1"].ReadAsync(["sysName.0"]);
        Console.WriteLine(read.Get<string>("sysName.0"));
        #endregion
        await steps(context);
    }

    public static async Task WalkATableAsync(FathomContext context)
    {
        #region quickstart-walk-a-table
        SnmpTable ifTable = await context.Environments.Targets["core-1"].TableAsync("ifTable");
        Console.WriteLine($"{ifTable.Count} row(s); first ifDescr = {ifTable[0]["ifDescr"].As<string>()}");
        #endregion
    }

    public static async Task WatchAsync(FathomContext context)
    {
        #region quickstart-watch
        await using SnmpMonitor monitor = context.Environments.Observe(new SnmpPollPlan(["sysName.0", "ifInOctets.1"], TimeSpan.FromSeconds(2)));
        await foreach (SnmpVariableSample sample in monitor.Take(2))
            Console.WriteLine($"{sample.Environment}/{sample.Target} {sample.Object.Name} = {sample.Value}");
        Console.WriteLine(monitor.Status);
        #endregion
    }

    public static async Task HostAsync(string[] args)
    {
        #region quickstart-host
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddSnmp();
        using IHost host = builder.Build();
        await host.StartAsync();
        SnmpEnvironments environments = host.Services.GetRequiredService<SnmpEnvironments>();
        #endregion
    }
}
