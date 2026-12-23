// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.HowTo;

// docfx/articles/how-to/durability.md: the EF Core store as a sink of the plane and a source of it again.
internal static class Durability
{
    [ConfigurationExample("durability-configuration")]
    public static FathomConfig Configuration()
    {
        #region durability-configuration
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab
                .Variable("ifInOctets.1", octets => octets.WithInterval(TimeSpan.FromMilliseconds(500)))
                .Target("core-1", "10.0.0.1", target => target.WithCommunity("public")));
        #endregion
        return config;
    }

    public static async Task<FathomHost> CreateAsync(FathomConfig config)
    {
        #region durability-create
        FathomHost fathom = FathomHost.From(config, services => services.AddFathomStore(
            database => database.UseSqlite("Data Source=fathom.db"),
            store => { store.BatchSize = 500; store.Retention = TimeSpan.FromDays(30); }));

        FathomSampleStore store = fathom.Services.GetRequiredService<FathomSampleStore>();
        await store.EnsureCreatedAsync();
        #endregion
        return fathom;
    }

    public static async Task KeepAsync(FathomHost fathom, FathomSampleStore store)
    {
        #region durability-keep
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await store.WriteAsync(fathom.Plane!, stop.Token);
        Console.WriteLine($"{store.Written} samples kept");
        #endregion
    }

    public static async Task ReadAsync(FathomHost fathom, FathomSampleStore store)
    {
        #region durability-read
        DateTimeOffset since = DateTimeOffset.UtcNow.AddHours(-1);
        await foreach (SnmpVariableSample sample in store.ReadAsync(row => row.Target == "core-1" && row.At > since, fathom.Mib))
            Console.WriteLine($"{sample.At:HH:mm:ss} {sample.Target} {sample}");
        #endregion
    }

    public static async Task AsADeviceAsync(FathomHost fathom, FathomSampleStore store)
    {
        #region durability-as-a-device
        await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161") }, fathom.Mib);
        await foreach (SnmpVariableSample sample in store.ReadAsync(row => row.Target == "core-1", fathom.Mib))
            await twin.WriteAsync(sample);

        await using FathomDataPlane replay = FathomDataPlane.Over(store.ReadAsync(mib: fathom.Mib).Paced());
        #endregion
    }
}
