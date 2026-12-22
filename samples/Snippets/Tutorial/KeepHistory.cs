// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
#region tutorial-keep-history-usings
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
#endregion

namespace Snippets.Tutorial;

// docfx/articles/tutorial/09-keep-history.md: the store as a sink, read back as the stream it was, and fed to a twin.
internal static class KeepHistory
{
    #region tutorial-keep-history-factory
    sealed class Factory(SqliteConnection connection) : IDbContextFactory<FathomStoreDbContext>
    {
        public FathomStoreDbContext CreateDbContext() => new(new DbContextOptionsBuilder<FathomStoreDbContext>().UseSqlite(connection).Options);
    }
    #endregion

    public static async Task StartAsync(FathomContext context, FathomEnvironment environment, Func<SnmpMib, FathomDataPlane, Task> steps)
    {
        #region tutorial-keep-history-start
        SnmpMib mib = context.Mib;
        await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)) { IntervalFixed = true });
        #endregion
        await steps(mib, plane);
    }

    public static async Task<FathomSampleStore> StoreAsync()
    {
        #region tutorial-keep-history-store
        using var connection = new SqliteConnection("Data Source=history.db");
        IDbContextFactory<FathomStoreDbContext> databases = new Factory(connection);         // any IDbContextFactory: pooled from DI in a host
        var store = new FathomSampleStore(databases, new FathomStoreOptions { BatchSize = 100, Retention = TimeSpan.FromDays(30) });
        await store.EnsureCreatedAsync();
        #endregion
        return store;
    }

    public static async Task KeepAsync(FathomDataPlane plane, FathomSampleStore store)
    {
        #region tutorial-keep-history-keep
        await store.WriteAsync(plane.Take(50));                                                // any stream, until it ends
        Console.WriteLine($"{store.Written} samples kept");
        #endregion
    }

    public static async Task ReadBackAsync(FathomSampleStore store, SnmpMib mib)
    {
        #region tutorial-keep-history-read-back
        await foreach (SnmpVariableSample sample in store.ReadAsync(where: r => r.Target == "core-1" && r.Oid == "1.3.6.1.2.1.2.2.1.10.1", mib))
            Console.WriteLine($"{sample.At:HH:mm:ss} {sample.Target} {sample.Object.Name} = {sample.Value}");
        #endregion
    }

    public static async Task AsADeviceAsync(FathomSampleStore store, SnmpMib mib)
    {
        #region tutorial-keep-history-as-a-device
        await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") });
        await twin.WriteAsync(store.ReadAsync(where: r => r.Target == "core-1", mib));
        #endregion
    }
}
