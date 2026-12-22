# 4. Decorators

What a channel does is changed by wrapping it in another channel, as `DelegatingHandler` wraps an `HttpClient`'s
handler. Fathom ships the common wrappers as extension methods, and a wrapper of your own is one class.

## Prerequisites

The `engine` and `target` from [step 2](02-engine-and-channel.md). The code needs `using Fathom;` and
`using Fathom.Snmp;`.

## The built-in wrappers

<!-- snippet: parts-decorators-built-in -->
```csharp
await using ISnmpChannel careful = engine.CreateChannel(target)
    .WithMib(SnmpMib.Default)
    .WithinSubtree("system")
    .AsReadOnly();

Console.WriteLine((await careful.GetVariablesAsync(["sysName"])).Get<string>("sysName"));
try
{
    await careful.GetVariablesAsync(["ifNumber"]);
}
catch (SnmpRefusedException refused)
{
    Console.WriteLine(refused.Message);
}
```

Output:

```text
core-1
'core-1' is confined to system; 'ifNumber' is outside it
```

`WithinSubtree` refuses anything outside the subtrees it names, and `AsReadOnly` refuses `SET`. Both throw
`SnmpRefusedException` before a packet leaves. The wrappers read in the order they run: the outermost is the last
written.

## A wrapper of your own

Derive from `SnmpChannelDecorator` and override what you change. Everything else passes through to the inner channel.

<!-- snippet: parts-decorators-type -->
```csharp
public sealed class Counted(ISnmpChannel inner) : SnmpChannelDecorator(inner)
{
    public int Requests { get; private set; }

    public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        Requests++;
        return base.GetAsync(objects, cancellationToken);
    }
}
```

Wrap any channel with it:

<!-- snippet: parts-decorators-use -->
```csharp
await using var counted = new Counted(engine.CreateChannel(target).WithMib(SnmpMib.Default));
await counted.GetVariablesAsync(["sysName", "sysUpTime"]);
await counted.GetVariablesAsync(["ifNumber"]);
Console.WriteLine(counted.Requests);
```

Output:

```text
2
```

Two reads, two requests: each `GetVariablesAsync` is one GET however many objects it carries.

## Next steps

- [5. AddSnmp and keyed clients](05-add-snmp.md): let a container compose these parts.
- [Write handlers and decorators](../how-to/handlers-and-decorators.md): decorators in depth, and what a handler is.
