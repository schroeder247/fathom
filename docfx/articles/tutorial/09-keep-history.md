# 9. Keep history

The store is a sink: hand it any sample stream and it keeps every sample until the stream ends, in any
database EF Core reaches; read it back and it is the stream it was, typed as it was.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines, then [step 2](02-the-environment.md#the-configuration)'s
configuration and context blocks, which make `context` and `environment`. The store is a project of its
own, and it takes an EF Core provider, SQLite here:

```bash
dotnet add reference ../fathom/src/Fathom.Snmp.Store/Fathom.Snmp.Store.csproj
dotnet add package Microsoft.EntityFrameworkCore.Sqlite
```

<!-- snippet: tutorial-keep-history-usings -->
```csharp
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
```

What it keeps is [step 5](05-watch.md#the-plane)'s plane, described by the context's MIB:

<!-- snippet: tutorial-keep-history-start -->
```csharp
SnmpMib mib = context.Mib;
await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)) { IntervalFixed = true });
```

## The store

A factory of database contexts over one connection; the class goes at the end of `Program.cs`, after every statement:

<!-- snippet: tutorial-keep-history-factory -->
```csharp
sealed class Factory(SqliteConnection connection) : IDbContextFactory<FathomStoreDbContext>
{
    public FathomStoreDbContext CreateDbContext() => new(new DbContextOptionsBuilder<FathomStoreDbContext>().UseSqlite(connection).Options);
}
```

The store over it:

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

Feed the read stream into a twin ([step 7](07-serve-and-proxy.md)) and yesterday is a target in an
environment, read with every verb the live one has.

<!-- snippet: tutorial-keep-history-as-a-device -->
```csharp
await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") });
await twin.WriteAsync(store.ReadAsync(where: r => r.Target == "core-1", mib));
```

## Where you are

Nine steps, one engine: a device read by name through the context, one tree read with one verb, walks as
streams and tables as rows, watched on a plan, described in a file, named by the MIB, served back out, exported and
kept. [Step 10](10-channels-by-hand.md) opens the layer underneath — channels, OIDs and the exchange — for when you
build on it directly. The [Cookbook](../cookbook.md) has every recipe with the output of a run; the how-to guides take one
task each.
