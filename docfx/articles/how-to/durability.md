# Keep a durable store

Samples are a stream; a store is a sink for that stream and a source of it again. `Fathom.Store` keeps
samples in any database Entity Framework Core reaches, writes them in batches, sweeps them by age, and reads
them back as the same `SnmpVariableSample` records everything above the environment already works with.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites), its `FathomConfiguration` named
`configuration` and given a `Watches:` section so `context.Plane` exists, plus the `Fathom.Store` package, an EF
Core provider (`Microsoft.EntityFrameworkCore.Sqlite` here), `using Microsoft.EntityFrameworkCore;`,
`using Microsoft.Extensions.DependencyInjection;` and `using System.Net;`.

- **Minimum:** `new SnmpSampleStore(factory)` over an `IDbContextFactory<SnmpStoreDbContext>`.
- **Fits into:** the data plane as the source, a twin or a plane as the reader, and a hosted service that
  runs the write — see [Run as a service](run-as-a-service.md).

## 1. Create the store

<!-- snippet: durability-create -->
```csharp
FathomContext context = FathomContext.From(configuration, services => services
    .AddDbContextFactory<SnmpStoreDbContext>(options => options.UseSqlite("Data Source=fathom.db"))
    .AddSingleton(provider => new SnmpSampleStore(
        provider.GetRequiredService<IDbContextFactory<SnmpStoreDbContext>>(),
        new SnmpStoreOptions { BatchSize = 500, Retention = TimeSpan.FromDays(30) })));

SnmpSampleStore store = context.Services.GetRequiredService<SnmpSampleStore>();
await store.EnsureCreatedAsync();
```

`EnsureCreatedAsync` makes the one table, `snmp_samples` (the context's `Samples` set), when it does not exist. A migration-managed schema
works the same way; the context is an ordinary `DbContext`.

## 2. Keep the plane

`WriteAsync` takes any `IAsyncEnumerable<SnmpVariableSample>` and runs until the stream ends or the token
stops it; what was taken by then is flushed, never lost to the cancellation.

<!-- snippet: durability-keep -->
```csharp
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
await store.WriteAsync(context.Plane!, stop.Token);
Console.WriteLine($"{store.Written} samples kept");
```

Output:

```text
600 samples kept
```

Every `BatchSize` samples is one `SaveChanges`, and so is every `FlushInterval` (10 seconds by default) with
a partial batch waiting — a slow plane's samples reach the database in seconds, not when a hundred have
gathered. Each flush sweeps rows older than `Retention`, so retention needs no timer of its own. As a sink in
the configuration, `Settings: { BatchSize: 500, FlushInterval: 30s }` overrides both for that sink; a value that is
not a positive count or duration is refused at start, naming its key.

## 3. Read the history

`ReadAsync` is the stream again, oldest first. The filter is an expression over `SampleRecord` and reaches
the database as SQL; the MIB deserializes each row into a named sample.

<!-- snippet: durability-read -->
```csharp
DateTimeOffset since = DateTimeOffset.UtcNow.AddHours(-1);
await foreach (SnmpVariableSample sample in store.ReadAsync(row => row.Target == "core-1" && row.At > since, context.Mib))
    Console.WriteLine($"{sample.At:HH:mm:ss} {sample.Target} {sample}");
```

Output:

```text
18:08:59 core-1 ifInOctets.1 = 18161
18:08:59 core-1 ifInOctets.1 = 18161
...
```

`SampleRecord` carries `Target`, `Scope`, `Environment`, `Oid`, `Type`, `Number` or `Bytes`, and `At`.

## 4. History as a device

A twin fed from the store is yesterday's device, and a plane over the read is yesterday's poll:

<!-- snippet: durability-as-a-device -->
```csharp
await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161") }, context.Mib);
await foreach (SnmpVariableSample sample in store.ReadAsync(row => row.Target == "core-1", context.Mib))
    await twin.WriteAsync(sample);

await using SnmpDataPlane replay = SnmpDataPlane.Over(store.ReadAsync(mib: context.Mib).Paced());
```

`Paced()` releases each sample at the moment its `At` says, so a detector written against the live plane runs
against the replay unchanged. The twin served is a lab device that answers as the real one did — see
[Serve an agent](serve-an-agent.md#2-serve-a-twin-that-changes) and the [Cookbook](../cookbook.md), recipe 23.

## Next steps

- [Serve an agent](serve-an-agent.md)
- [Run as a service](run-as-a-service.md)
