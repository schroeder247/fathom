<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# 9. Keep history

The store is a sink: hand it any sample stream and it keeps every sample until the stream ends, in any
database EF Core reaches; read it back and it is the stream it was, typed as it was.

## Prerequisites

[Step 5](05-watch.md): `plane` or `monitor`; `mib` from [step 2](02-read-by-name.md). A project reference to
`src/Fathom.Snmp.Store/Fathom.Snmp.Store.csproj` and an EF Core provider (`Microsoft.EntityFrameworkCore.Sqlite` here), with
`using Microsoft.Data.Sqlite;` and `using Microsoft.EntityFrameworkCore;`.

## The store

A factory of database contexts over one connection, then the store over it:

<!-- snippet: tutorial-keep-history-factory -->
```csharp
sealed class Factory(SqliteConnection connection) : IDbContextFactory<FathomStoreDbContext>
{
    public FathomStoreDbContext CreateDbContext() => new(new DbContextOptionsBuilder<FathomStoreDbContext>().UseSqlite(connection).Options);
}
```

<!-- snippet: tutorial-keep-history-store -->
```csharp
using var connection = new SqliteConnection("Data Source=history.db");
IDbContextFactory<FathomStoreDbContext> databases = new Factory(connection);         // any IDbContextFactory: pooled from DI in a host
var store = new FathomSampleStore(databases, new FathomStoreOptions { BatchSize = 100, Retention = TimeSpan.FromDays(30) });
await store.EnsureCreatedAsync();
```

`FathomStoreDbContext` is an ordinary `DbContext` with one set, `Samples`, of `SampleRecord`: target, scope,
environment, OID, SMI type, the number or the bytes, and the instant. A host registers it with
`AddDbContextFactory<FathomStoreDbContext>(o => o.UseNpgsql(...))` and the store takes the factory.

## Keep a stream

<!-- snippet: tutorial-keep-history-keep -->
```csharp
await store.WriteAsync(plane.Take(50));                                                // any stream, until it ends
Console.WriteLine($"{store.Written} samples kept");
```

Output:

```text
50 samples kept
```

A filtered stream is kept filtered: `store.WriteAsync(plane.Where(s => s.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal)))`.
What was taken is kept even when the stream is cancelled. With a `Retention`, what is older than the window
is swept as new samples arrive; without one nothing is discarded.

## Read it back

The `where` reaches the database as SQL; the samples come back typed and described by the corpus.

<!-- snippet: tutorial-keep-history-read-back -->
```csharp
await foreach (SnmpVariableSample sample in store.ReadAsync(where: r => r.Target == "core-1" && r.Oid == "1.3.6.1.2.1.2.2.1.10.1", mib))
    Console.WriteLine($"{sample.At:HH:mm:ss} {sample.Target} {sample.Object.Name} = {sample.Value}");
```

Output:

```text
18:14:32 core-1 ifInOctets.1 = 18161
18:14:34 core-1 ifInOctets.1 = 18161
...
```

A counter written as a counter reads back as a counter: the SMI type is kept, so a `Counter32` is still the
thing you graph as a rate.

## History as a device

Feed the read stream into a twin ([step 6](06-serve-and-proxy.md)) and yesterday is a target in an
environment, read with every verb the live one has.

<!-- snippet: tutorial-keep-history-as-a-device -->
```csharp
await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") });
await twin.WriteAsync(store.ReadAsync(where: r => r.Target == "core-1", mib));
```

## Where you are

Nine steps, one engine: a channel over the exchange, names from the corpus, walks as streams and tables as
rows, one tree read with one verb, watched on a plan, served back out, exported, described in a file, and
kept. The [Cookbook](../cookbook.md) has every recipe with the output of a run; the how-to guides take one
task each.
