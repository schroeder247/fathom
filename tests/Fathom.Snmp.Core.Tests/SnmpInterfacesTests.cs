// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A port as an operator asks after it</b>: ifTable and ifXTable joined, and a rate only where two readings say one.
/// </summary>
public sealed class SnmpInterfacesTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));

    // A device whose answers are of the moment it is asked, by the test's clock: no socket, and no waiting.
    private sealed class Device(FakeTimeProvider clock, Func<TimeSpan, SnmpVariableSet> now) : ISnmpQueryable
    {
        private readonly DateTimeOffset _began = clock.GetUtcNow();

        private SnmpVariableSet Now => now(clock.GetUtcNow() - _began);

        private SnmpVariableSample Sample(Oid oid, SnmpValue value) => new(oid, value, clock.GetUtcNow());

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => objects.Select(one => one.Oid[^1] == 0 ? one.Oid : one.Oid.Append(0)).Where(Now.ContainsKey).Select(oid => Sample(oid, Now[oid])).ToAsyncEnumerable();

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => Now.Where(one => one.Key.StartsWith(root.Oid)).Select(one => Sample(one.Key, one.Value)).ToAsyncEnumerable();
    }

    private static SnmpVariableSet Up(TimeSpan uptime) => SnmpVariableSet.From([new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks((uint)(uptime.TotalMilliseconds / 10)))]);

    private static Varbind Cell(SnmpObjectReference column, SnmpValue value, uint index = 1) => new(column.Oid.Append(index), value);

    private static SnmpValue Text(string text) => SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(text));

    [Fact]
    public async Task A_port_is_the_two_tables_joined()
    {
        var device = new Device(_clock, _ => Up(TimeSpan.FromDays(10)).With(SnmpVariableSet.From(
        [
            Cell(IfMib.IfDescr, Text("TenGigabitEthernet1/0/1")), Cell(IfMib.IfAdminStatus, SnmpValue.Integer(1)), Cell(IfMib.IfOperStatus, SnmpValue.Integer(2)),
            Cell(IfMib.IfSpeed, SnmpValue.Gauge32(uint.MaxValue)), Cell(IfMib.IfLastChange, SnmpValue.TimeTicks((uint)TimeSpan.FromDays(7).TotalSeconds * 100)),
            Cell(IfMib.IfInErrors, SnmpValue.Counter32(3)), Cell(IfMib.IfOutErrors, SnmpValue.Counter32(4)),
            Cell(IfMib.IfName, Text("Te1/0/1")), Cell(IfMib.IfHighSpeed, SnmpValue.Gauge32(10_000)), Cell(IfMib.IfAlias, Text("uplink to core")),
        ])));

        SnmpInterface port = Assert.Single(await device.InterfacesAsync(cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal((1, "Te1/0/1", "uplink to core"), (port.Index, port.Name, port.Alias));
        Assert.Equal((IfMib.IfAdminStatusValue.Up, IfMib.IfOperStatusValue.Down), (port.AdminStatus, port.OperStatus));
        Assert.True(port.IsDown);
        Assert.Equal(10_000_000_000UL, port.Speed);                                           // ifSpeed is full at 4.29 Gb/s
        Assert.Equal(TimeSpan.FromDays(3), port.Since);
        Assert.Equal(7UL, port.Errors);
        Assert.True(port.HasErrors);
        Assert.Null(port.Discards);                                                           // not counted, which is not none
        Assert.Null(port.InRate);                                                             // not watched
        Assert.Null(port.Utilization);
    }

    /// <summary>A device with no ifXTable still has names, a speed and a status; one that says nothing of a thing leaves it unsaid.</summary>
    [Fact]
    public async Task A_port_of_an_older_device_is_read_from_ifTable()
    {
        var device = new Device(_clock, _ => Up(TimeSpan.FromMinutes(5)).With(SnmpVariableSet.From(
        [
            Cell(IfMib.IfDescr, Text("eth0"), 1), Cell(IfMib.IfAdminStatus, SnmpValue.Integer(1), 1), Cell(IfMib.IfOperStatus, SnmpValue.Integer(1), 1), Cell(IfMib.IfSpeed, SnmpValue.Gauge32(100_000_000), 1),
            Cell(IfMib.IfLastChange, SnmpValue.TimeTicks(uint.MaxValue), 1),                  // of before the clock wrapped
            Cell(IfMib.IfAdminStatus, SnmpValue.Integer(2), 20), Cell(IfMib.IfOperStatus, SnmpValue.Integer(2), 20), Cell(IfMib.IfSpeed, SnmpValue.Gauge32(0), 20),
        ])));

        IReadOnlyList<SnmpInterface> ports = await device.InterfacesAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["eth0", "20"], ports.Select(port => port.Name));
        Assert.Equal((100_000_000UL, null), (ports[0].Speed, ports[0].Since));
        Assert.Null(ports[1].Speed);
        Assert.False(ports[1].IsDown);                                                        // switched off, not down
        Assert.False(ports[1].HasErrors);
    }

    /// <summary>The rate is the change over the time between the readings, by the 64-bit counter where there is one, in bits.</summary>
    [Fact]
    public async Task A_port_watched_for_a_while_says_how_busy_it_is()
    {
        var device = new Device(_clock, at => Up(TimeSpan.FromDays(1) + at).With(SnmpVariableSet.From(
        [
            Cell(IfMib.IfOperStatus, SnmpValue.Integer(1)), Cell(IfMib.IfHighSpeed, SnmpValue.Gauge32(1000)),
            Cell(IfMib.IfHCInOctets, SnmpValue.Counter64(5_000_000_000 + (ulong)at.TotalSeconds * 100_000_000)), Cell(IfMib.IfInOctets, SnmpValue.Counter32(7)),
            Cell(IfMib.IfOutOctets, SnmpValue.Counter32(unchecked(uint.MaxValue - 1_000 + (uint)at.TotalSeconds * 1_000))),   // wraps on the way
            Cell(IfMib.IfInErrors, SnmpValue.Counter32(50)), Cell(IfMib.IfOutDiscards, SnmpValue.Counter32((uint)at.TotalSeconds * 2)),
        ])));

        ValueTask<IReadOnlyList<SnmpInterface>> watching = device.InterfacesAsync(TimeSpan.FromSeconds(10), _clock, TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromSeconds(10));
        SnmpInterface port = Assert.Single(await watching);

        Assert.Equal(800_000_000, port.InRate);
        Assert.Equal(8_000, port.OutRate);
        Assert.Equal(80, port.Utilization);
        Assert.Equal(2, port.ErrorRate);
        Assert.True(port.HasErrors);
    }

    /// <summary>Old errors on a port that lost nothing while it was watched are history; a device that started again meanwhile says no rate, not a wild one.</summary>
    [Fact]
    public async Task What_a_watched_port_did_before_does_not_count()
    {
        var device = new Device(_clock, at => Up(at > TimeSpan.Zero ? TimeSpan.FromSeconds(2) : TimeSpan.FromDays(1)).With(SnmpVariableSet.From(
        [
            Cell(IfMib.IfOperStatus, SnmpValue.Integer(1)), Cell(IfMib.IfSpeed, SnmpValue.Gauge32(1_000_000_000)), Cell(IfMib.IfInErrors, SnmpValue.Counter32(50)),
            Cell(IfMib.IfInOctets, SnmpValue.Counter32(at > TimeSpan.Zero ? 10u : 4_000_000_000)),
        ])));
        var steady = new Device(_clock, at => Up(TimeSpan.FromDays(1) + at).With(SnmpVariableSet.From([Cell(IfMib.IfOperStatus, SnmpValue.Integer(1)), Cell(IfMib.IfInErrors, SnmpValue.Counter32(50))])));

        ValueTask<IReadOnlyList<SnmpInterface>> restarted = device.InterfacesAsync(TimeSpan.FromSeconds(10), _clock, TestContext.Current.CancellationToken);
        ValueTask<IReadOnlyList<SnmpInterface>> watched = steady.InterfacesAsync(TimeSpan.FromSeconds(10), _clock, TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Null(Assert.Single(await restarted).InRate);
        SnmpInterface quiet = Assert.Single(await watched);
        Assert.Equal((50UL, 0d, false), (quiet.Errors, quiet.ErrorRate, quiet.HasErrors));
    }

    [Fact]
    public async Task A_watch_of_no_length_is_refused()
        => await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await new Device(_clock, _ => SnmpVariableSet.Empty()).InterfacesAsync(TimeSpan.Zero, cancellationToken: TestContext.Current.CancellationToken));

    [Theory]
    [InlineData(null, null)]
    [InlineData(0d, "0 bps")]
    [InlineData(9_600d, "9.6 kbps")]
    [InlineData(999_960d, "1 Mbps")]
    [InlineData(1e9, "1 Gbps")]
    [InlineData(4e14, "400 Tbps")]
    public void A_rate_is_said_in_the_unit_a_person_would_use(double? bits, string? said) => Assert.Equal(said, SnmpInterfaces.BitRate(bits));

    [Theory]
    [InlineData(null, null)]
    [InlineData("00:00:07", "7s")]
    [InlineData("00:12:05", "12m 5s")]
    [InlineData("05:00:59", "5h 0m")]
    [InlineData("3.04:05:06", "3d 4h")]
    public void A_length_of_time_is_said_in_its_two_largest_units(string? since, string? said)
        => Assert.Equal(said, SnmpInterfaces.Elapsed(since is null ? null : TimeSpan.Parse(since, System.Globalization.CultureInfo.InvariantCulture)));
}
