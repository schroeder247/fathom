// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using BenchmarkDotNet.Attributes;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.Benchmarks;

/// <summary>
/// A whole column walked from a device served on loopback: GETBULK pages over the shared UDP substrate, decoded
/// into samples. Measures the manager side end to end, including the in-process agent's answer.
/// </summary>
[MemoryDiagnoser]
public class WalkBenchmarks
{
    private static readonly Oid Column = Oid.Parse("1.3.6.1.2.1.2.2.1.10");
    private ServiceProvider _services = null!;
    private ISnmpListener _device = null!;
    private ISnmpChannel _channel = null!;

    /// <summary>Rows in the column.</summary>
    [Params(1_000, 10_000)]
    public int Rows { get; set; }

    /// <summary>The device and a channel to it.</summary>
    [GlobalSetup]
    public void Setup()
    {
        SnmpVariableSet values = SnmpVariableSet.From(
            [.. Enumerable.Range(1, Rows).Select(i => new Varbind(Column.Append((uint)i), SnmpValue.Counter32((uint)i)))]);
        _device = values.Serve();
        var services = new ServiceCollection();
        services.AddFathom();
        _services = services.BuildServiceProvider();
        _channel = _services.GetRequiredService<ISnmpChannelFactory>()
            .Create(new SnmpTarget { Name = "bench", EndPoint = _device.EndPoint, Community = "public" });
    }

    /// <summary>The device, the channel and the container, disposed.</summary>
    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        await _channel.DisposeAsync();
        await _device.DisposeAsync();
        await _services.DisposeAsync();
    }

    /// <summary>Walk the column to its end.</summary>
    [Benchmark]
    public async Task<int> WalkAsync()
    {
        int count = 0;
        await foreach (SnmpVariableSample _ in _channel.WalkAsync(Column))
            count++;
        return count;
    }
}
