// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.Metrics;
using System.Globalization;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A reader that falls behind costs itself samples, and says how many.</b> Every live reader of a monitor holds its
/// own bounded buffer, and a full one gives its oldest sample up to the newest, so a slow consumer never makes a poll
/// wait -- the schedule is the contract (PHILOSOPHY-APPLIED §5.3). The same rule says the drop is counted. It was not:
/// the buffer was made without the channel's item-dropped callback, the one place a discard is seen, so a sink that fell
/// behind -- the history, the rules -- lost samples and nothing anywhere said so. Found by the server design's review
/// (design/SERVER-DESIGN.md §5).
/// </summary>
public sealed class ReaderDropTests
{
    private const int Flooded = 5_000;                                            // several times what the reader holds
    private const int Held = 1_024;

    /// <summary>
    /// A merge of two sources, so the reader is a live one on a buffer and not a replay read at its own pace: one sample
    /// to attach the reader by, then -- once the reader holds it and asks for no more -- a flood it cannot keep up with.
    /// Opening the flood returns once every sample of it has been written into the reader's buffer, kept or dropped.
    /// </summary>
    private sealed class Flood
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Flood() => Monitor = FathomMonitor.Merge(FathomMonitor.Over(First()), FathomMonitor.Over(Rest()));

        public FathomMonitor Monitor { get; }

        public async Task OpenAsync()
        {
            _open.SetResult();
            await _written.Task;
        }

        private static async IAsyncEnumerable<SnmpVariableSample> First()
        {
            yield return Sample(0);
            await Task.CompletedTask;
        }

        private async IAsyncEnumerable<SnmpVariableSample> Rest()
        {
            await _open.Task;
            for (int i = 1; i <= Flooded; i++) yield return Sample(i);
            _written.SetResult();                                                 // asked for one more: the last is written
        }

        private static SnmpVariableSample Sample(int i)
            => new(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks((uint)i), DateTimeOffset.UnixEpoch.AddSeconds(i));
    }

    /// <summary>Attach a reader, open the flood while it holds its first sample, then read what it was left.</summary>
    private static async Task<List<long>> FallBehindAsync(FathomDataPlane plane, Flood flood)
    {
        await using IAsyncEnumerator<SnmpVariableSample> reading = plane.WithBuffer(Held).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await reading.MoveNextAsync());                               // attached, and holding the one sample
        Assert.Equal(0, plane.DroppedCount);                                      // nothing lost while it kept up
        await flood.OpenAsync();                                                  // the flood, written while it reads nothing
        List<long> delivered = [];
        while (await reading.MoveNextAsync()) delivered.Add(reading.Current.Value.AsInt64());
        return delivered;
    }

    [Fact]
    public async Task A_reader_that_falls_behind_is_left_the_newest_and_every_sample_it_lost_is_counted()
    {
        var flood = new Flood();
        await using var plane = new FathomDataPlane(flood.Monitor);

        List<long> delivered = await FallBehindAsync(plane, flood);

        Assert.True(plane.DroppedCount > 0, "the flood was more than a reader's buffer holds");
        Assert.Equal(Flooded, delivered.Count + plane.DroppedCount);              // each sample delivered, or counted
        Assert.Equal(Enumerable.Range(Flooded - delivered.Count + 1, delivered.Count).Select(i => (long)i), delivered);   // the newest, in order
        Assert.Equal(plane.DroppedCount, flood.Monitor.DroppedCount);            // the plane's count is its monitor's
    }

    /// <summary>
    /// A reader that says nothing is not left short by one burst: the samples of a large switch's one table are several
    /// thousand, and at the 1,024 every reader used to hold, most of them never reached the history (beta round 3).
    /// </summary>
    [Fact]
    public async Task A_reader_that_says_nothing_holds_a_burst_whole()
    {
        var flood = new Flood();
        await using var plane = new FathomDataPlane(flood.Monitor);
        await using IAsyncEnumerator<SnmpVariableSample> reading = plane.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await reading.MoveNextAsync());
        await flood.OpenAsync();                                                  // written while it reads nothing

        List<long> delivered = [];
        while (await reading.MoveNextAsync()) delivered.Add(reading.Current.Value.AsInt64());

        Assert.Equal(Enumerable.Range(1, Flooded).Select(i => (long)i), delivered);
        Assert.Equal(0, plane.DroppedCount);
    }

    /// <summary>Every rule's match in a burst is logged, and stopping the rules judges what had already arrived.</summary>
    [Fact]
    public async Task Rules_judge_every_sample_of_a_burst_though_they_are_stopped_while_it_waits()
    {
        var flood = new Flood();
        await using var plane = new FathomDataPlane(flood.Monitor);
        using var logger = new HeldLogger();

        IDisposable rules = plane.Log(logger, new FathomLogRule(_ => true, LogLevel.Warning, "seen") { Repeat = TimeSpan.Zero });
        await logger.Holding.WaitAsync(TestContext.Current.CancellationToken);    // the first match, held in the logger
        await flood.OpenAsync();
        rules.Dispose();
        logger.Release();

        Assert.True(await Eventually.TrueAsync(() => logger.Logged == Flooded + 1), $"logged {logger.Logged}");
        Assert.Equal(0, plane.DroppedCount);
    }

    /// <summary>A logger whose first entry waits until it is let go, as a slow console or disk does.</summary>
    private sealed class HeldLogger : ILogger, IDisposable
    {
        private readonly TaskCompletionSource _holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();
        private int _logged;

        public Task Holding => _holding.Task;

        public int Logged => Volatile.Read(ref _logged);

        public void Release() => _released.Set();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _holding.TrySetResult();
            _released.Wait(TimeSpan.FromSeconds(30));
            Interlocked.Increment(ref _logged);
        }

        public void Dispose() => _released.Dispose();
    }

    /// <summary>
    /// Said on the reader's side, once a stretch of drops begins and once it ends, never once a sample: a reader that has
    /// fallen behind drops as fast as the polls write, and a log line each time would be a second flood.
    /// </summary>
    [Fact]
    public async Task A_reader_that_falls_behind_says_so_once_and_how_many_it_lost_once_it_has_caught_up()
    {
        var flood = new Flood();
        var logger = new FakeLogger();
        await using var plane = new FathomDataPlane(flood.Monitor, logger);

        List<long> delivered = await FallBehindAsync(plane, flood);

        List<FakeLogRecord> records = [.. logger.Collector.GetSnapshot()];
        FakeLogRecord fell = Assert.Single(records, record => record.Id.Id == 1032);
        Assert.Equal(LogLevel.Warning, fell.Level);
        FakeLogRecord caughtUp = Assert.Single(records, record => record.Id.Id == 1033);
        string lost = (Flooded - delivered.Count).ToString(CultureInfo.InvariantCulture);   // what the reader never saw
        Assert.Contains(caughtUp.StructuredState!, pair => pair.Key == "Dropped" && pair.Value == lost);
        Assert.True(records.IndexOf(fell) < records.IndexOf(caughtUp), "it fell behind before it caught up");
    }

    [Fact]
    public async Task What_the_planes_readers_lose_is_a_counter_an_exporter_reads()
    {
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meters = services.GetRequiredService<IMeterFactory>();
        using var dropped = new MetricCollector<long>(meters, FathomEnvironmentMetrics.MeterName, "fathom.plane.dropped");
        var flood = new Flood();
        await using var plane = new FathomDataPlane(flood.Monitor);
        new FathomEnvironmentMetrics(meters).Dropped(() => plane.DroppedCount);

        List<long> delivered = await FallBehindAsync(plane, flood);
        dropped.RecordObservableInstruments();

        Assert.Equal(Flooded - delivered.Count, dropped.LastMeasurement?.Value);  // what the reader never saw, as an exporter sees it
    }

    /// <summary>The hosted plane reports to the host's meter, as its reader count does; no poll ticks, so nothing is lost.</summary>
    [Fact]
    public async Task The_hosted_plane_hands_its_count_to_the_hosts_meter()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Variables:0:Objects:0"] = "sysUpTime.0",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:core-1:Address"] = "10.0.0.1",
        }).Build();
        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton<TimeProvider>(new FakeTimeProvider())                   // the polls never tick
            .AddFathom(configuration.GetSection("Fathom"))
            .BuildServiceProvider();
        using var dropped = new MetricCollector<long>(services.GetRequiredService<IMeterFactory>(), FathomEnvironmentMetrics.MeterName, "fathom.plane.dropped");

        _ = services.GetRequiredService<FathomDataPlane>();
        dropped.RecordObservableInstruments();

        Assert.Equal(0, dropped.LastMeasurement?.Value);
    }
}
