// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
    public static FathomConfiguration Configuration()
    {
        #region durability-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1", target => target.WithCommunity("public")))
            .Watch("octets", octets => octets.WithInterval(TimeSpan.FromMilliseconds(500)).WithObjects("ifInOctets.1"));
        #endregion
        return configuration;
    }

    public static async Task<FathomContext> CreateAsync(FathomConfiguration configuration)
    {
        #region durability-create
        FathomContext context = FathomContext.From(configuration, services => services.AddFathomStore(
            database => database.UseSqlite("Data Source=fathom.db"),
            store => { store.BatchSize = 500; store.Retention = TimeSpan.FromDays(30); }));

        FathomSampleStore store = context.Services.GetRequiredService<FathomSampleStore>();
        await store.EnsureCreatedAsync();
        #endregion
        return context;
    }

    public static async Task KeepAsync(FathomContext context, FathomSampleStore store)
    {
        #region durability-keep
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await store.WriteAsync(context.Plane!, stop.Token);
        Console.WriteLine($"{store.Written} samples kept");
        #endregion
    }

    public static async Task ReadAsync(FathomContext context, FathomSampleStore store)
    {
        #region durability-read
        DateTimeOffset since = DateTimeOffset.UtcNow.AddHours(-1);
        await foreach (SnmpVariableSample sample in store.ReadAsync(row => row.Target == "core-1" && row.At > since, context.Mib))
            Console.WriteLine($"{sample.At:HH:mm:ss} {sample.Target} {sample}");
        #endregion
    }

    public static async Task AsADeviceAsync(FathomContext context, FathomSampleStore store)
    {
        #region durability-as-a-device
        await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161") }, context.Mib);
        await foreach (SnmpVariableSample sample in store.ReadAsync(row => row.Target == "core-1", context.Mib))
            await twin.WriteAsync(sample);

        await using FathomDataPlane replay = FathomDataPlane.Over(store.ReadAsync(mib: context.Mib).Paced());
        #endregion
    }
}
