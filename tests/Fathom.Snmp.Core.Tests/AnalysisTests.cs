// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What only the SDK can do to the stream, done once.</b> The MIB says which value is a counter and what
/// its unit is; the wire says when a counter wrapped; a window is cut by the sample's own clock. Rates,
/// quantities with units and per-window summaries are the SDK's; from there the stream is
/// <see cref="IAsyncEnumerable{T}"/> and LINQ, Channels or ML.NET take it.
/// </summary>
public sealed class AnalysisTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly Oid InOctets = Oid.Parse("1.3.6.1.2.1.2.2.1.10.1");
    private static readonly Oid UpTime = Oid.Parse("1.3.6.1.2.1.1.3.0");
    private static readonly Oid StorageUnits = Oid.Parse("1.3.6.1.2.1.25.2.3.1.4.1");

    private static SnmpVariableSample Sample(Oid oid, SnmpValue value, double seconds, string target = "core-1")
        => new SnmpVariableSample(oid, value, T0.AddSeconds(seconds)) { Target = target, Scope = "dc-a", Environment = "lab" }.Deserialized(SnmpMib.Default);

    [Fact]
    public async Task A_measurement_is_a_quantity_with_the_modules_unit()
    {
        SnmpVariableSample[] stream =
        [
            Sample(StorageUnits, SnmpValue.Integer(4096), 0),
            Sample(UpTime, SnmpValue.TimeTicks(360000), 0),                                   // an hour of ticks
            Sample(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()), 0),   // text: not a quantity
        ];

        List<FathomMeasurement> measured = await stream.ToAsyncEnumerable().Measurements().ToListAsync();

        Assert.Equal(2, measured.Count);
        Assert.Equal((4096, "Bytes"), (measured[0].Value, measured[0].Unit));
        Assert.Equal((3600, "s"), (measured[1].Value, measured[1].Unit));
        Assert.Equal("lab/dc-a/core-1/hrStorageAllocationUnits.1", measured[0].Series);
    }

    /// <summary>A counter is a rate: the change per second since the sample before, in the object's unit per second, wrap included.</summary>
    [Fact]
    public async Task A_counter_becomes_a_rate_and_a_decrease_yields_none()
    {
        SnmpVariableSample[] stream =
        [
            Sample(InOctets, SnmpValue.Counter32(1000), 0),
            Sample(InOctets, SnmpValue.Counter32(2500), 10),                                   // +1500 in 10s
            Sample(InOctets, SnmpValue.Counter32(uint.MaxValue - 99), 20),
            Sample(InOctets, SnmpValue.Counter32(900), 30),                                    // wrapped: 100 to the top, then 900
            Sample(InOctets, SnmpValue.Counter32(50), 0, target: "core-2"),                    // another series: its own first sample
            Sample(InOctets, SnmpValue.Counter32(150), 5, target: "core-2"),
        ];

        List<FathomMeasurement> rates = await stream.ToAsyncEnumerable().Rates().ToListAsync();

        // Three, not four. A series' first sample yields nothing -- and so does the decrease at t=30, because
        // a wrap and a reset are the same thing on the wire and only the device knows which (E1, RFC 2578
        // §7.1.6). This test previously asserted the wrap was "counted through", which ratified the heuristic
        // E1 removed: it read a decrease from the counter's upper half as a wrap and reported a rate, so a
        // rebooted device produced a fabricated 43 M/s that the spike sink alarmed on.
        Assert.Equal(3, rates.Count);
        Assert.Equal(150, rates[0].Value);
        Assert.Equal("1/s", rates[0].Unit);                                                    // ifInOctets carries no UNITS clause
        Assert.Equal(("core-2", 20.0), (rates[2].Target, rates[2].Value));   // the second series is unaffected
    }

    /// <summary>A counter that went down from low in its range did not wrap, it reset: no rate is invented, and the series starts again.</summary>
    [Fact]
    public async Task A_counter_reset_is_not_a_wrap()
    {
        SnmpVariableSample[] stream =
        [
            Sample(InOctets, SnmpValue.Counter32(5_000_000), 0),
            Sample(InOctets, SnmpValue.Counter32(100), 60),                                     // a reboot: not 71 M/s
            Sample(InOctets, SnmpValue.Counter32(700), 70),
        ];

        List<FathomMeasurement> rates = await stream.ToAsyncEnumerable().Rates().ToListAsync();

        FathomMeasurement after = Assert.Single(rates);
        Assert.Equal(60, after.Value);
    }

    /// <summary>Windows are cut by the measurements' own clock, per series; a window is yielded once a later measurement has passed it.</summary>
    [Fact]
    public async Task Summaries_fold_each_series_per_window_by_the_samples_own_clock()
    {
        SnmpVariableSample[] stream =
        [
            Sample(StorageUnits, SnmpValue.Integer(10), 1),
            Sample(StorageUnits, SnmpValue.Integer(30), 20),
            Sample(StorageUnits, SnmpValue.Integer(20), 50),
            Sample(StorageUnits, SnmpValue.Integer(7), 3, target: "core-2"),
            Sample(StorageUnits, SnmpValue.Integer(100), 61),                                  // the next window: the first is done
            Sample(StorageUnits, SnmpValue.Integer(1), 62, target: "core-2"),
        ];

        List<FathomSeriesSummary> summaries = await stream.ToAsyncEnumerable().Measurements().Summaries(TimeSpan.FromMinutes(1)).ToListAsync();

        Assert.Equal(4, summaries.Count);
        FathomSeriesSummary first = summaries.Single(s => s.Target == "core-1" && s.Start == T0);
        Assert.Equal((3, 10.0, 30.0, 20.0, 20.0), (first.Count, first.Min, first.Max, first.Mean, first.Last));
        Assert.Equal(T0.AddMinutes(1), first.End);
        Assert.Equal("Bytes", first.Unit);
        Assert.Equal(1, summaries.Single(s => s.Target == "core-2" && s.Start == T0).Count);
        Assert.Equal(100, summaries.Single(s => s.Target == "core-1" && s.Start == T0.AddMinutes(1)).Last);
    }

    /// <summary>The plane's own windows summarise the same way, so a replay from history and the live plane agree.</summary>
    [Fact]
    public async Task The_planes_windows_summarise_the_same_way()
    {
        SnmpVariableSample[] stream =
        [
            Sample(StorageUnits, SnmpValue.Integer(10), 0.5),
            Sample(StorageUnits, SnmpValue.Integer(30), 1.5),
            Sample(StorageUnits, SnmpValue.Integer(5), 2.5),
            Sample(StorageUnits, SnmpValue.Integer(5), 4.5),
        ];

        List<FathomSeriesSummary> summaries = await stream.ToAsyncEnumerable().Windows(TimeSpan.FromSeconds(2)).Summaries().ToListAsync();

        Assert.Equal((2, 20.0), (summaries[0].Count, summaries[0].Mean));
        Assert.Equal(5, summaries[1].Last);
    }
}
