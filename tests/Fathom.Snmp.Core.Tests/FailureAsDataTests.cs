// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A failure is an answer.</b> A read across targets used to end on the first target's failure, so every answer
/// after it was lost and five callers hand-rolled the fan-out to keep the rest; a poll tick that failed wrote nothing,
/// so a reader could not tell a device that failed from one that had nothing to say. Both break the rule that a faulted
/// source ends that source only (PHILOSOPHY-APPLIED §6.1). Now a failure is a sample: one for each object the read
/// asked, its <see cref="SnmpVariableSample.Failure"/> the reason, stamped like any other, in the same stream as the
/// values (§7.3, decided 2026-12-01). A read of one target is request and reply, and still throws.
/// </summary>
public sealed class FailureAsDataTests
{
    private static readonly SnmpObjectReference SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly SnmpObjectReference SysUpTime = Oid.Parse("1.3.6.1.2.1.1.3.0");

    private sealed class Wire(bool failing = false, Func<Exception>? mistake = null) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            if (failing) throw new SnmpUnreachableException("silent");
            if (mistake is not null) throw mistake();
            foreach (SnmpObjectReference o in objects) yield return new SnmpVariableSample(o, SnmpValue.Integer(1), DateTimeOffset.UnixEpoch);
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    private static FathomTargetNode Target(string name, bool failing, TimeProvider clock, int port)
        => new(new SnmpTarget { Name = name, EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port) }, new Wire(failing), clock: clock);

    /// <summary>
    /// <b>Only what a device or the network can cause is an answer</b> (design review API-04). A disposed object, a bad
    /// argument or a null is a mistake in the program: said as samples, a typed read across the scope would leave the
    /// device out and the mistake would look like a device that did not answer. It is thrown to the reader.
    /// </summary>
    [Fact]
    public async Task A_mistake_in_the_program_beneath_a_scope_is_thrown_and_not_said_as_samples()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(1));
        await using FathomTargetNode up = Target("up-1", failing: false, clock, 161);
        await using var broken = new FathomTargetNode(
            new SnmpTarget { Name = "broken-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 163) },
            new Wire(mistake: () => new ObjectDisposedException("a decorator's own resource")), clock: clock);
        var rack = new FathomScope("rack", [broken, up]);

        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await rack.GetAsync([SysName], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>The one question a reader of a stream across devices asks of each sample: is there a value to compute with.</summary>
    [Fact]
    public async Task A_sample_says_whether_it_is_a_failure_and_gives_its_value_only_when_it_has_one()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(1));
        await using FathomTargetNode up = Target("up-1", failing: false, clock, 161), down = Target("down-1", failing: true, clock, 162);
        var rack = new FathomScope("rack", [down, up]);

        List<SnmpVariableSample> read = await rack.GetAsync([SysName], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        SnmpVariableSample failed = Assert.Single(read, sample => sample.IsFailure);
        Assert.False(failed.TryGetValue(out _));
        SnmpVariableSample answered = Assert.Single(read, sample => !sample.IsFailure);
        Assert.True(answered.TryGetValue(out SnmpValue value));
        Assert.Equal(1, value.ToInt32());
        Assert.False(new SnmpVariableSample(SysName, SnmpValue.Exception(SmiType.NoSuchInstance), DateTimeOffset.UnixEpoch).TryGetValue(out _));   // SNMP's own "not there" is no value either
    }

    [Fact]
    public async Task A_read_across_targets_answers_for_every_target_and_says_which_could_not_be_read()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(1));
        await using FathomTargetNode up = Target("up-1", failing: false, clock, 161), down = Target("down-1", failing: true, clock, 162);
        var rack = new FathomScope("rack", [down, up]);

        List<SnmpVariableSample> read = await rack.GetAsync([SysName, SysUpTime], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, read.Count(sample => sample.Target == "up-1" && sample.Failure is null));        // the read went on past the failure
        List<SnmpVariableSample> failed = [.. read.Where(sample => sample.Failure is not null)];
        Assert.Equal([SysName.Oid, SysUpTime.Oid], failed.Select(sample => sample.Object.Oid));         // one for each object asked
        Assert.All(failed, sample =>
        {
            Assert.IsType<SnmpUnreachableException>(sample.Failure);
            Assert.Equal("down-1", sample.Target);                                                      // stamped like any answer
            Assert.Equal("rack", sample.Scope);
            Assert.Equal(SnmpValue.Null, sample.Value);
            Assert.Equal(clock.GetUtcNow(), sample.At);                                                 // by the clock of the target that failed
        });
    }

    [Fact]
    public async Task A_walk_across_targets_says_which_target_could_not_be_walked()
    {
        var clock = new FakeTimeProvider();
        await using FathomTargetNode up = Target("up-1", failing: false, clock, 161), down = Target("down-1", failing: true, clock, 162);
        var rack = new FathomScope("rack", [up, down]);

        List<SnmpVariableSample> walked = await rack.WalkAsync(SysName, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        SnmpVariableSample failed = Assert.Single(walked, sample => sample.Failure is not null);
        Assert.Equal(("down-1", SysName.Oid), (failed.Target, failed.Object.Oid));                      // the root it was asked to walk
        Assert.Single(walked, sample => sample.Target == "up-1");
    }

    [Fact]
    public async Task A_read_of_one_target_is_request_and_reply_and_still_throws()
    {
        await using FathomTargetNode down = Target("down-1", failing: true, new FakeTimeProvider(), 162);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await down.GetAsync([SysName], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A tick that fails says so for each object it asked, through the same reader as the values, and the cadence asks
    /// again on the next tick -- where it used to contribute nothing, and silence and failure looked alike.
    /// </summary>
    [Fact]
    public async Task A_tick_that_fails_says_so_for_each_object_it_asked_and_the_cadence_goes_on()
    {
        var clock = new FakeTimeProvider();
        await using FathomTargetNode down = Target("down-1", failing: true, clock, 162);
        await using FathomMonitor monitor = down.Watch(new FathomPollPlan([SysName, SysUpTime], TimeSpan.FromSeconds(5)));
        await using IAsyncEnumerator<SnmpVariableSample> reading = monitor.GetAsyncEnumerator(TestContext.Current.CancellationToken);

        foreach (int tick in (int[])[1, 2])
        {
            Task<bool> next = reading.MoveNextAsync().AsTask();                                          // attached before the tick
            clock.Advance(TimeSpan.FromSeconds(5));
            List<SnmpVariableSample> said = [];
            Assert.True(await next.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken)); // a tick that says nothing fails here, not hangs
            said.Add(reading.Current);
            Assert.True(await reading.MoveNextAsync().AsTask().WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken));
            said.Add(reading.Current);

            Assert.Equal([SysName.Oid, SysUpTime.Oid], said.Select(sample => sample.Object.Oid));
            Assert.All(said, sample =>
            {
                Assert.IsType<SnmpUnreachableException>(sample.Failure);
                Assert.Equal("down-1", sample.Target);
                Assert.Equal(clock.GetUtcNow(), sample.At);
            });
            Assert.Equal(tick, monitor.Status.Failures);
        }

        Assert.Empty(monitor.Current);                                                                   // Current is what the device said, and it said nothing
    }

    /// <summary>
    /// A scope's snapshot has a set for every target, and the set of one that could not be read says why -- empty, not
    /// a NULL posing as each value it asked for, and not an empty set that reads like a device with nothing to say.
    /// </summary>
    [Fact]
    public async Task A_snapshot_of_a_scope_gives_a_target_that_could_not_be_read_a_set_that_says_why()
    {
        var clock = new FakeTimeProvider();
        await using FathomTargetNode up = Target("up-1", failing: false, clock, 161), down = Target("down-1", failing: true, clock, 162);
        var rack = new FathomScope("rack", [up, down]);

        SnmpVariableSetCollection sets = await rack.GetVariablesAsync([SysName, SysUpTime], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, sets["up-1"].Count);
        Assert.Null(sets["up-1"].Failure);
        Assert.Empty(sets["down-1"]);
        Assert.IsType<SnmpUnreachableException>(sets["down-1"].Failure);
    }

    /// <summary>
    /// A typed read of every target answers by target, and a target that could not be read has no entry, as one without
    /// the object has none -- where its failure's NULL used to be read as the value, and a sysName came back "NULL".
    /// </summary>
    [Fact]
    public async Task A_read_of_every_target_in_a_scope_leaves_out_one_that_could_not_be_read()
    {
        var clock = new FakeTimeProvider();
        await using FathomTargetNode up = Target("up-1", failing: false, clock, 161), down = Target("down-1", failing: true, clock, 162);
        var rack = new FathomScope("rack", [up, down]);

        IReadOnlyDictionary<string, string> names = await rack.GetAsync(SnmpV2Mib.SysName, TestContext.Current.CancellationToken);

        Assert.Equal(["up-1"], names.Keys);
    }

    /// <summary>A fold of one target's answer is request and reply: one that could not be read throws, as a read of the target itself does.</summary>
    [Fact]
    public async Task A_fold_of_one_targets_answer_throws_its_failure_as_a_read_of_the_target_does()
    {
        await using FathomTargetNode down = Target("down-1", failing: true, new FakeTimeProvider(), 162);
        ISnmpQueryable rack = new FathomScope("rack", [down]);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await rack.GetAsync(SnmpV2Mib.SysName.Instance, TestContext.Current.CancellationToken));
    }

    /// <summary>The log sink logs what devices said; a failure is said where it happened (1006 for a tick, 1002 for a read), never as "= NULL".</summary>
    [Fact]
    public async Task A_log_sink_logs_what_devices_said_and_not_what_could_not_be_read()
    {
        var provider = new Microsoft.Extensions.Logging.Testing.FakeLoggerProvider();
        using var loggers = new Microsoft.Extensions.Logging.LoggerFactory([provider]);
        var sink = new FathomLogSink("all", new FathomSinkOptions { Kind = "log" }, loggers);
        SnmpVariableSample[] samples =
        [
            new SnmpVariableSample(SysName, SnmpValue.Integer(7), DateTimeOffset.UnixEpoch) { Target = "core-1" },
            SnmpVariableSample.FromFailure(SysName, new SnmpUnreachableException("silent"), DateTimeOffset.UnixEpoch) with { Target = "core-2" },
        ];

        await sink.RunAsync(samples.ToAsyncEnumerable(), TestContext.Current.CancellationToken);

        Assert.Single(provider.Collector.GetSnapshot(), record => record.Id.Id == 1023);
    }

    /// <summary>A twin serves what its device said: a read that failed leaves the last value standing, never a NULL in its place.</summary>
    [Fact]
    public async Task A_twin_keeps_serving_what_its_device_said_when_a_read_fails()
    {
        var twin = new SnmpTwin(new SnmpTarget { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) });

        await twin.WriteAsync(new SnmpVariableSample(SysName, SnmpValue.Integer(7), DateTimeOffset.UnixEpoch), TestContext.Current.CancellationToken);
        await twin.WriteAsync(SnmpVariableSample.FromFailure(SysName, new SnmpUnreachableException("silent"), DateTimeOffset.UnixEpoch.AddMinutes(1)), TestContext.Current.CancellationToken);

        Assert.Equal(SnmpValue.Integer(7), twin.Values[SysName.Oid]);
    }

    /// <summary>
    /// A text predicate judges a failure by what it can see. One about where a sample came from, or about its failure,
    /// judges it as it judges a value. One that reads the value -- which a failure does not have, and whose NULL would
    /// read as 0 -- is about values, and a failure never matches it.
    /// </summary>
    [Fact]
    public async Task A_text_predicate_judges_a_failure_by_what_it_can_see()
    {
        SnmpVariableSample[] samples =
        [
            new SnmpVariableSample(SysName, SnmpValue.Integer(7), DateTimeOffset.UnixEpoch) { Target = "core-1" },
            SnmpVariableSample.FromFailure(SysName, new SnmpUnreachableException("silent"), DateTimeOffset.UnixEpoch) with { Target = "core-1" },
            SnmpVariableSample.FromFailure(SysName, new SnmpUnreachableException("silent"), DateTimeOffset.UnixEpoch) with { Target = "core-2" },
        ];

        List<SnmpVariableSample> corePlace = await samples.ToAsyncEnumerable().Where("Target == \"core-1\"").ToListAsync(TestContext.Current.CancellationToken);
        List<SnmpVariableSample> small = await samples.ToAsyncEnumerable().Where("Value.ToInt64() < 100").ToListAsync(TestContext.Current.CancellationToken);
        List<SnmpVariableSample> said = await samples.ToAsyncEnumerable().Where("Text != \"x\"").ToListAsync(TestContext.Current.CancellationToken);
        List<SnmpVariableSample> failures = await samples.ToAsyncEnumerable().Where("Failure != null").ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([samples[0], samples[1]], corePlace);
        Assert.Equal([samples[0]], small);                                                               // a failure's NULL is not a small value
        Assert.Equal([samples[0]], said);
        Assert.Equal([samples[1], samples[2]], failures);
        Assert.Equal("1.3.6.1.2.1.1.5.0 failed: silent", samples[1].ToString());
    }
}
