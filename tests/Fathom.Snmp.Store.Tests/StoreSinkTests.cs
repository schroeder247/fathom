// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Store.Tests;

/// <summary>History is a sink the config names: <c>Sinks: { history: { Kind: store } }</c>, and the plane's samples are kept.</summary>
public sealed class StoreSinkTests
{
    [Fact]
    public async Task The_store_is_a_sink_the_configuration_names()
    {
        var clock = new FakeTimeProvider();
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1", SysUpTime = TimeSpan.FromMinutes(1) }).Serve();
        await using FathomHost fathom = FathomHost.From(
            new FathomConfig()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithObjects("sysUpTime.0").WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("system", w => w.WithSinks("history"))
                .Sink("history", s => s.WithKind("store").Where("Object.Name == \"sysName.0\"")),
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddFathomStore(db => db.UseSqlite(connection), store => store.BatchSize = 1);
            });
        await fathom.StartAsync();
        FathomSampleStore store = fathom.Services.GetRequiredService<FathomSampleStore>();

        Assert.True(await Eventually.TrueAsync(() => fathom.Plane?.Readers >= 1), "The sink never subscribed.");
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Eventually.TrueAsync(() => store.Written > 0), "The store received no samples.");

        Assert.Equal(1, store.Written);                                                        // sysName only: the Where held
        SnmpVariableSample kept = Assert.Single(await store.ReadAsync().ToListAsync());
        Assert.Equal("core-1", kept.Value.As<string>());
        Assert.Equal("core-1", kept.Target);
    }
}
