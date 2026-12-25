// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// The processing boundary: windows keyed by the sample's own clock, and the batch each window becomes.
/// No timer is involved, so nothing here waits — the stream's timestamps are the whole story.
/// </summary>
public class DataPlaneTests
{
    /// <summary>
    /// <b>A reader that fails is said, and ends alone.</b> When what the plane reads throws -- a replay whose store went
    /// away -- the rules reading it stop with their failure logged (1031), and the plane's disposal is quiet: the fault
    /// used to surface there, before the polls beneath were stopped.
    /// </summary>
    [Fact]
    public async Task A_reader_whose_source_fails_is_logged_and_the_plane_still_disposes()
    {
        static async IAsyncEnumerable<SnmpVariableSample> Failing()
        {
            yield return new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(1), DateTimeOffset.UnixEpoch);
            await Task.Yield();
            throw new IOException("the store went away");
        }

        var logger = new Microsoft.Extensions.Logging.Testing.FakeLogger();
        var plane = FathomDataPlane.Over(Failing());
        using IDisposable rules = plane.Log(logger, new FathomLogRule(_ => true, Microsoft.Extensions.Logging.LogLevel.Information, "every"));

        Assert.True(await Eventually.TrueAsync(() => logger.Collector.GetSnapshot().Any(record => record.Id.Id == 1031), TimeSpan.FromSeconds(10)),
            "the reader's failure is logged");
        await plane.DisposeAsync();
    }

    /// <summary>
    /// <b>A reader about to stop waits for the rules.</b> The rules read the plane beside every other reader, so a sample is
    /// shown before they have said anything of it; what follows them returns when they have.
    /// </summary>
    [Fact]
    public async Task What_the_rules_say_of_a_sample_is_said_when_the_wait_for_it_returns()
    {
        static async IAsyncEnumerable<SnmpVariableSample> Samples()
        {
            yield return new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(1), DateTimeOffset.UnixEpoch);
            await Task.CompletedTask;
        }

        var logger = new Microsoft.Extensions.Logging.Testing.FakeLogger();
        using var hold = new ManualResetEventSlim();
        await using var plane = FathomDataPlane.Over(Samples());
        using IDisposable rules = plane.Log(logger, new FathomLogRule(_ => hold.Wait(TimeSpan.FromSeconds(30)), Microsoft.Extensions.Logging.LogLevel.Warning, "slow"));
        using FathomJudged judged = plane.Judging();
        SnmpVariableSample shown = await plane.FirstAsync(TestContext.Current.CancellationToken);

        Task said = judged.WaitAsync(shown, TestContext.Current.CancellationToken);
        Assert.False(said.IsCompleted, "the rule is still judging it");
        hold.Set();
        await said;

        Assert.Contains(logger.Collector.GetSnapshot(), record => record.Id.Id == 1010);
    }

    /// <summary>
    /// <b>A rule that throws is that rule's failure, not every rule's.</b> A text rule asking a number of a string throws
    /// for some samples; it used to end the one reader all the rules share, silently, and its fault then escaped the
    /// plane's disposal before the polls were stopped. Now the rule beside it matches every sample, the failing rule is
    /// reported once (1030) and still asked of the rest, and disposing the plane is quiet.
    /// </summary>
    [Fact]
    public async Task A_rule_that_throws_neither_stops_nor_silences_the_rules_beside_it()
    {
        static async IAsyncEnumerable<SnmpVariableSample> Samples()
        {
            for (int i = 0; i < 20; i++)
                yield return new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks((uint)i), DateTimeOffset.UnixEpoch.AddSeconds(i));
            await Task.CompletedTask;
        }

        var logger = new Microsoft.Extensions.Logging.Testing.FakeLogger();
        var plane = FathomDataPlane.Over(Samples());
        using (plane.Log(logger,
            new FathomLogRule(sample => sample.Value.AsInt64() % 2 == 0 ? throw new FormatException("not a number") : false, Microsoft.Extensions.Logging.LogLevel.Warning, "odd"),
            new FathomLogRule(_ => true, Microsoft.Extensions.Logging.LogLevel.Information, "every") { Repeat = TimeSpan.Zero }))
        {
            Assert.True(await Eventually.TrueAsync(() => logger.Collector.GetSnapshot().Count(record => record.Id.Id == 1010) == 20, TimeSpan.FromSeconds(10)),
                "the rule beside the failing one matched every sample");
        }

        Assert.Single(logger.Collector.GetSnapshot(), record => record.Id.Id == 1030);
        await plane.DisposeAsync();
    }

    /// <summary>
    /// <b>A replay through the plane loses nothing.</b> A monitor over one finite source -- a store's history, a
    /// recording -- is read at the reader's pace. It used to be pumped into the live readers' latest-wins buffer, so a
    /// replay longer than that buffer, read slower than it was produced, lost its middle and counted none of it.
    /// </summary>
    [Fact]
    public async Task A_replay_longer_than_the_live_buffer_arrives_whole_however_slowly_it_is_read()
    {
        const int Replayed = 5_000;                                                   // several times the live buffer
        static async IAsyncEnumerable<SnmpVariableSample> History()
        {
            for (int i = 0; i < Replayed; i++)
                yield return new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks((uint)i), DateTimeOffset.UnixEpoch.AddSeconds(i));
            await Task.CompletedTask;
        }

        var plane = FathomDataPlane.Over(History());
        var seen = new List<uint>();
        await using IAsyncEnumerator<SnmpVariableSample> reading = plane.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await reading.MoveNextAsync());
        seen.Add((uint)reading.Current.Value.AsInt64());
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);   // a reader that falls behind
        while (await reading.MoveNextAsync()) seen.Add((uint)reading.Current.Value.AsInt64());

        Assert.Equal(Enumerable.Range(0, Replayed).Select(i => (uint)i), seen);
    }

    private static readonly DateTimeOffset T0 = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid InOctets = Oid.Parse("1.3.6.1.2.1.2.2.1.10.1");

    // Deserialized the way a channel would deliver it: named and defined by the MIB.
    private static SnmpVariableSample Sample(string target, Oid oid, long value, double secondsAfterT0)
        => new SnmpVariableSample(oid, SnmpValue.Integer(value), T0.AddSeconds(secondsAfterT0)) { Target = target, Scope = "dc-a", Environment = "lab" }
            .Deserialized(SnmpMib.Default);

    [Fact]
    public async Task Windows_are_cut_by_the_samples_own_clock_and_delivered_once_the_stream_has_moved_on()
    {
        SnmpVariableSample[] stream =
        [
            Sample("core-1", SysName, 1, 0.5),
            Sample("core-2", SysName, 2, 1.5),
            Sample("core-1", SysName, 3, 2.5),   // second window
            Sample("core-1", SysName, 4, 4.5),   // third: the first may now be delivered
            Sample("core-1", SysName, 5, 6.5),   // fourth: the second may now be delivered
        ];

        List<SnmpVariableSampleBatch> windows = await stream.ToAsyncEnumerable().Windows(TimeSpan.FromSeconds(2)).ToListAsync();

        Assert.Equal([T0, T0.AddSeconds(2), T0.AddSeconds(4), T0.AddSeconds(6)], windows.Select(w => w.Start));
        Assert.Equal([2, 1, 1, 1], windows.Select(w => w.Count));
        Assert.Equal(T0.AddSeconds(2), windows[0].End);
    }

    [Fact]
    public async Task A_sample_late_by_less_than_a_window_still_lands_in_its_own()
    {
        SnmpVariableSample[] stream =
        [
            Sample("core-1", SysName, 1, 0.5),
            Sample("core-1", SysName, 2, 2.5),   // second window opens ...
            Sample("core-2", SysName, 3, 1.9),   // ... and a straggler for the first arrives after it
            Sample("core-1", SysName, 4, 4.5),
        ];

        List<SnmpVariableSampleBatch> windows = await stream.ToAsyncEnumerable().Windows(TimeSpan.FromSeconds(2)).ToListAsync();

        Assert.Equal([2, 1, 1], windows.Select(w => w.Count));
        Assert.Equal(["core-1", "core-2"], windows[0].Targets);
    }

    [Fact]
    public async Task A_window_folds_to_the_latest_state_per_target_and_two_windows_diff()
    {
        SnmpVariableSample[] stream =
        [
            Sample("core-1", InOctets, 100, 0.2),
            Sample("core-1", InOctets, 150, 0.7),   // the same object again within the window: the later one is the state
            Sample("core-1", SysName, 7, 0.9),
            Sample("core-1", InOctets, 400, 2.2),
            Sample("core-1", InOctets, 400, 4.2),
        ];

        List<SnmpVariableSampleBatch> windows = await stream.ToAsyncEnumerable().Windows(TimeSpan.FromSeconds(2)).ToListAsync();

        Assert.Equal(2, windows[0].Latest.Count);
        Assert.Equal(150, windows[0].For("core-1")["ifInOctets.1"].As<int>());
        SnmpVariableDiff change = windows[0].For("core-1").Diff(windows[1].For("core-1"));
        Assert.Single(change.Changed);
        Assert.Equal("ifInOctets.1", change.Changed[0].Name);
        Assert.Equal(2, windows[0].Subtree("ifTable").Count);                       // narrowed, not folded: both readings stay
    }

    /// <summary>
    /// The hub parses a predicate written as text, once, for whichever presentation layer handed it over —
    /// a cmdlet parameter, a query string, an alert rule. Values are read through their typed conversions.
    /// </summary>
    [Fact]
    public async Task A_predicate_written_as_text_filters_the_stream_at_the_plane()
    {
        SnmpVariableSample[] stream =
        [
            Sample("core-1", InOctets, 500, 0.1),
            Sample("core-2", InOctets, 2500, 0.2),
            Sample("core-2", SysName, 7, 0.3),
            Sample("core-1", InOctets, 3000, 0.4),
        ];
        await using var plane = new FathomDataPlane(FathomMonitor.Over(stream.ToAsyncEnumerable()));

        List<SnmpVariableSample> heavy = await plane.Where("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 1000").ToListAsync();
        List<SnmpVariableSample> named = await plane.Where("Target == \"core-2\" && Scope == \"dc-a\"").ToListAsync();

        Assert.Equal([2500, 3000], heavy.Select(s => s.Value.As<int>()));
        Assert.Equal(2, named.Count);
    }

    [Fact]
    public async Task A_predicate_that_is_not_one_says_so_before_anything_streams()
    {
        await using var plane = new FathomDataPlane(FathomMonitor.Over(AsyncEnumerable.Empty<SnmpVariableSample>()));

        ArgumentException refused = Assert.Throws<ArgumentException>(() => plane.Where("Value.ToInt64() >"));
        Assert.Contains("not a predicate", refused.Message, StringComparison.Ordinal);
        Assert.Empty(await plane.Where("   ").ToListAsync());                                // blank means everything
    }

    /// <summary>
    /// A replay paced by its own timestamps waits the recorded gap between samples, on an injected clock —
    /// so a day replays in a fake second and a live consumer cannot tell it from the day itself.
    /// </summary>
    [Fact]
    public async Task A_replay_paced_by_its_own_clock_waits_the_recorded_gaps()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(T0);
        SnmpVariableSample[] history = [Sample("core-1", SysName, 1, 0), Sample("core-1", SysName, 2, 1), Sample("core-1", SysName, 3, 3)];
        var arrivals = new List<(long Value, DateTimeOffset ClockAt)>();
        Task replaying = Task.Run(async () =>
        {
            await foreach (SnmpVariableSample sample in history.ToAsyncEnumerable().Paced(clock))
                lock (arrivals) arrivals.Add((sample.Value.As<long>(), clock.GetUtcNow()));
        });

        for (int i = 0; i < 100 && !replaying.IsCompleted; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(100));                          // a tenth of a second at a time, never a settle
            await Task.Delay(1);
        }
        await replaying;

        Assert.Equal([1, 2, 3], arrivals.Select(a => a.Value));
        Assert.True(arrivals[1].ClockAt - arrivals[0].ClockAt >= TimeSpan.FromSeconds(1), "the second sample waited its gap");
        Assert.True(arrivals[2].ClockAt - arrivals[1].ClockAt >= TimeSpan.FromSeconds(2), "the third sample waited its gap");
    }

    [Fact]
    public async Task The_root_stamps_the_environment_so_the_record_is_flat_all_the_way_up()
    {
        await using var environment = new FathomEnvironment([FathomScope.Of("dc-a", [new FathomTargetNode(new SnmpTarget { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") }, new Wire())])], name: "lab");

        SnmpVariableSample sample = await environment.GetAsync(["sysName.0"]).FirstAsync();

        Assert.Equal(("lab", "dc-a", "core-1", "sysName.0"), (sample.Environment, sample.Scope, sample.Target, sample.Object.Name));
    }

    /// <summary>
    /// <b>The target's tags travel with what it answered</b>, on a read and on a poll, so a watch selects by them as a
    /// policy selects targets -- and a channel that named its target as it read is stamped all the same.
    /// </summary>
    [Fact]
    public async Task A_target_stamps_its_tags_on_what_it_read_and_what_it_polled()
    {
        var core = new SnmpTarget { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1"), Tags = System.Collections.Immutable.ImmutableDictionary<string, string>.Empty.Add("role", "core") };
        await using var environment = new FathomEnvironment([FathomScope.Of("dc-a", [new FathomTargetNode(core, new Wire(named: "core-1"))])], name: "lab");

        SnmpVariableSample read = await environment.GetAsync(["sysName.0"]).FirstAsync();
        await using FathomMonitor monitor = environment.Watch(new FathomPollPlan(["sysName.0"], TimeSpan.FromMinutes(1)));
        SnmpVariableSample polled = await monitor.FirstAsync();

        Assert.Equal("core", read.Tag("role"));
        Assert.Equal("core", polled.Tag("role"));
        Assert.Null(read.Tag("site"));                                                          // absent reads as no match
        Assert.True(await new[] { read }.ToAsyncEnumerable().Where("Tag(\"role\") == \"core\"").AnyAsync());
    }

    /// <summary>
    /// The host owns the polls a monitor it handed out reads, so disposing it ends every reader's <c>await foreach</c>
    /// (beta DEV-001), as disposing the monitor does: a reader with no token of its own no longer waits forever.
    /// </summary>
    [Fact]
    public async Task Disposing_the_host_ends_the_readers_of_every_monitor_it_handed_out()
    {
        await using ISnmpListener agent = IdentityTests.Twin("core-1").Serve();
        FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        FathomMonitor monitor = fathom.Environments.Watch(new FathomPollPlan(["sysName.0"], TimeSpan.FromMilliseconds(100)));
        var first = new TaskCompletionSource();
        Task<int> reader = Task.Run(async () =>
        {
            int read = 0;
            await foreach (SnmpVariableSample _ in monitor)
            {
                read++;
                first.TrySetResult();
            }

            return read;
        }, TestContext.Current.CancellationToken);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await fathom.DisposeAsync();

        Assert.Same(reader, await Task.WhenAny(reader, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
        Assert.True(await reader > 0);
    }

    /// <summary>A monitor already disposed refuses a reader at once (beta DEV-002), where the reader used to wait forever.</summary>
    [Fact]
    public async Task Reading_a_disposed_monitor_is_refused_at_once()
    {
        var core = new SnmpTarget { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") };
        await using var environment = new FathomEnvironment([FathomScope.Of("dc-a", [new FathomTargetNode(core, new Wire(named: "core-1"))])], name: "lab");
        await using var root = new FathomEnvironments([environment]);
        FathomMonitor monitor = root.Watch(new FathomPollPlan(["sysName.0"], TimeSpan.FromMilliseconds(100)));
        _ = await monitor.FirstAsync(TestContext.Current.CancellationToken);
        await monitor.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await monitor.FirstAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    private sealed class Wire(string? named = null) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.Integer(1), DateTimeOffset.UnixEpoch) { Target = named };
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }
}

/// <summary>
/// <b>A watch is a read repeated on an interval, so a query written as text belongs to neither.</b> It
/// belongs to the stream of samples both of them produce, which is why filtering a one-time read, a walk and
/// a live watch is one piece of code rather than three.
/// </summary>
public sealed class SampleQueryTests
{
    /// <summary>Two devices, answered once — the shape a one-time read across a tree produces.</summary>
    private static async IAsyncEnumerable<SnmpVariableSample> Read()
    {
        await Task.Yield();
        yield return new SnmpVariableSample("sysDescr.0", SnmpValue.OctetString("Linux core-1"u8.ToArray()), DateTimeOffset.UnixEpoch) { Target = "core-1" };
        yield return new SnmpVariableSample("sysDescr.0", SnmpValue.OctetString("JUNOS edge-1"u8.ToArray()), DateTimeOffset.UnixEpoch) { Target = "edge-1" };
        yield return new SnmpVariableSample("ifInOctets.1", SnmpValue.Counter32(5000), DateTimeOffset.UnixEpoch) { Target = "core-1" };
    }

    /// <summary>The predicate that used to work only against a watch now works against a single read.</summary>
    [Fact]
    public async Task A_one_time_read_takes_the_same_text_query_a_watch_does()
    {
        List<SnmpVariableSample> linux = await Read().Where("Value.ToString(null).Contains(\"Linux\")").ToListAsync();

        Assert.Equal("core-1", Assert.Single(linux).Target);
    }

    /// <summary>And the fields a rule would name — the target, the object, the value — are all reachable.</summary>
    [Fact]
    public async Task A_query_reaches_the_target_the_object_and_the_value()
    {
        Assert.Equal(2, await Read().Where("Target == \"core-1\"").CountAsync());
        Assert.Equal(1, await Read().Where("Object.Name == \"ifInOctets.1\"").CountAsync());
        Assert.Equal(1, await Read().Where("Value > 1000").CountAsync());
    }

    /// <summary>
    /// A conversion is asked of one value and answers for it: over a stream that holds a string, <c>Value.ToInt64()</c>
    /// says the string is no number rather than counting it as 0 (design review API-01). <c>Value &gt; 1000</c> is the
    /// comparison that holds for no string.
    /// </summary>
    [Fact]
    public async Task A_conversion_in_a_query_refuses_a_value_that_is_no_number()
        => await Assert.ThrowsAsync<InvalidCastException>(async () => await Read().Where("Value.ToInt64() > 1000").CountAsync());

    /// <summary>A rule says <c>Value &gt; 1000</c>: a numeric value compares as a number, and a string's never matches.</summary>
    [Fact]
    public async Task A_predicate_compares_a_value_with_a_number_as_written()
    {
        Assert.Equal("ifInOctets.1", Assert.Single(await Read().Where("Value > 1000").ToListAsync()).Object.Name);
        Assert.Equal(1, await Read().Where("Value == 5000").CountAsync());
        Assert.Equal(1, await Read().Where("Value >= 4999.5").CountAsync());
    }

    /// <summary>
    /// A blank filter keeps everything. A query string a caller left empty means "no filter", never
    /// "nothing" — the opposite would silently drop every reading for a missing parameter.
    /// </summary>
    [Fact]
    public async Task A_blank_query_keeps_everything()
        => Assert.Equal(3, await Read().Where("   ").CountAsync());

    /// <summary>
    /// A projection works on the same stream, by the same grammar. A member selector is what the parser is
    /// configured for; the <c>new(…)</c> anonymous-shape form needs a parameter constructor the projection
    /// deliberately does not enable, which is a limit of the config rather than of the grammar.
    /// </summary>
    [Fact]
    public async Task A_one_time_read_projects_by_text_too()
    {
        List<object?> shaped = await Read().Where("Target == \"edge-1\"").Select("Target").ToListAsync();

        Assert.Equal("edge-1", Assert.Single(shaped));
    }

    /// <summary>Text that is not a predicate says so, naming what went wrong rather than returning nothing.</summary>
    [Fact]
    public async Task Text_that_is_not_a_predicate_is_refused()
        => await Assert.ThrowsAsync<ArgumentException>(async () => await Read().Where("Target ==== nonsense").CountAsync());
}
