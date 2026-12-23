# Analysis and sinks

**The SDK does to the stream what only it can do, once; the rest is LINQ.** The MIB says which value is a
counter and what its unit is; the wire says when a counter wrapped; a window is cut by the sample's own
clock, never a timer. Rates, quantities with units and per-window summaries are the SDK's. From there the
stream is `IAsyncEnumerable<T>`, and anything that reads one — async LINQ, Channels, TPL Dataflow, ML.NET —
takes it from there.

## The operators

`plane` is any `FathomDataPlane`: `fathom.Plane`, or one over a stream ([Build a pipeline over the plane](../how-to/dataflow.md)).

<!-- snippet: analysis-operators -->
```csharp
IAsyncEnumerable<FathomMeasurement> quantities = plane.Measurements();            // integers, gauges, counters; ticks as seconds; text left out
IAsyncEnumerable<FathomMeasurement> rates = plane.Rates();                        // counters as change per second, wrap-aware; the rest unchanged
IAsyncEnumerable<FathomSeriesSummary> summaries = plane.Rates().Summaries(TimeSpan.FromMinutes(1));   // per series, per window: count, min, max, mean, last
IAsyncEnumerable<FathomSeriesSummary> same = plane.Windows(TimeSpan.FromMinutes(1)).Summaries();
```

A `FathomMeasurement` is a number with a unit and a `Series` (`environment/scope/target/object`). A replay from
the store (`store.ReadAsync()`) goes through the same operators as the live plane and summarises identically,
because nothing here reads a clock.

## Anomalies, with ML.NET

`Fathom.Snmp.Analysis` scores measurements per series as they flow, with ML.NET's IID spike and change-point
detectors, one engine per series in constant memory:

<!-- snippet: analysis-spikes -->
```csharp
await foreach (FathomAnomaly spike in plane.Rates().Spikes(new FathomAnomalyOptions(Confidence: 99)))
    Console.WriteLine(spike);                                   // spike at lab/dc-a/core-1/ifInOctets.3 = 9200000 1/s @ 10:42:07 (p = 0)
```

ML.NET is a consumer of the plane, not a member of it. Anything ML.NET does — `LoadFromEnumerable` over
`FathomMeasurement`, a forecast, a model of your own — starts from these streams.

## Sinks: where the data goes, in the config

A sink is a class with a `Kind`, registered in code and named in the config. The host feeds every declared
sink from the plane at start, filtered by its `Where`, and the sink reads what it wants of the stream:

# [C#](#tab/csharp)

<!-- snippet: analysis-sinks-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .Watch("interfaces", interfaces => interfaces.WithSinks("history", "odd"))   // what feeds them
    .Sink("history", history => history.WithKind("store").Where("Object.Name.StartsWith(\"if\")"))
    .Sink("odd", odd => odd.WithKind("spikes").WithSetting("Confidence", "99").WithSetting("Rates", true).WithSetting("Level", "Warning"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: analysis-sinks-configuration -->
```yaml
Fathom:
  Watches:
    interfaces: { Sinks: [history, odd] }   # what feeds them
  Sinks:
    history: { Kind: store,  Where: 'Object.Name.StartsWith("if")' }
    odd:     { Kind: spikes, Settings: { Confidence: 99, Rates: true, Level: Warning } }
```

---

The kinds are registered in code, on the host's `builder` (a `HostApplicationBuilder`):

<!-- snippet: analysis-sinks -->
```csharp
builder.Services.AddFathomStore(db => db.UseSqlite("Data Source=history.db"));   // registers the store kind
builder.Services.AddFathomAnalysis();                                            // registers the spikes kind
```

<!-- illustrative: a type you would write, shown for its shape -->
```csharp
public sealed class ParquetSink(string name, FathomSinkOptions options, IHostEnvironment env) : IFathomSink, IFathomSinkKind
{
    public static string Kind => "parquet";
    public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken stop)
    {
        await foreach (FathomSeriesSummary summary in samples.Rates().Summaries(TimeSpan.FromMinutes(5)).WithCancellation(stop))
            ...
    }
}
```

Registered, its `Kind` is a name the config's `Sinks:` can use:

<!-- snippet: analysis-register-sink -->
```csharp
builder.Services.AddFathomSink<ParquetSink>();
```

The built-in `log` sink writes every admitted sample as a structured log entry, `file` writes each as a line of JSON, and
`webhook` posts alerts. A sink that takes alerts implements `IFathomAlertSink`: it is fed what the rules of its watches
raise and clear, as `FathomAlert`. See
[the config file](config-file.md#sinks) for the keys.

## Next

- [The config file: `Api`](config-file.md#api) — the same host over HTTP, where the config says.
