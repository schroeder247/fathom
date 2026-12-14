// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Store.Tests;

/// <summary>History is a sink the configuration names: <c>Sinks: { history: { Kind: store } }</c>, and the plane's samples are kept.</summary>
public sealed class StoreSinkTests
{
    [Fact]
    public async Task The_store_is_a_sink_the_configuration_names()
    {
        var clock = new FakeTimeProvider();
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1", SysUpTime = TimeSpan.FromMinutes(1) }).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Watch("system", w => w.WithObjects("sysName.0", "sysUpTime.0").WithInterval(TimeSpan.FromSeconds(10)))
                .Sink("history", s => s.WithKind("store").Where("Object.Name == \"sysName.0\"")),
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddFathomStore(db => db.UseSqlite(connection), store => store.BatchSize = 1);
            });
        await context.StartAsync();
        FathomSampleStore store = context.Services.GetRequiredService<FathomSampleStore>();

        for (int i = 0; i < 300 && (context.Plane?.Readers ?? 0) < 1; i++) await Task.Delay(10);
        clock.Advance(TimeSpan.FromSeconds(10));
        for (int i = 0; i < 500 && store.Written == 0; i++) await Task.Delay(10);

        Assert.Equal(1, store.Written);                                                        // sysName only: the Where held
        SnmpVariableSample kept = Assert.Single(await store.ReadAsync().ToListAsync());
        Assert.Equal("core-1", kept.Value.As<string>());
        Assert.Equal("core-1", kept.Target);
    }
}
