// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A rate is a claim about the world, and a wrong one is worse than none.</b> A counter that goes down
/// has two explanations — it wrapped, or the device restarted it — and they differ by four billion. Guessing
/// between them from the value alone produces a number that reads like a measurement and is not one.
/// <para>
/// Tests here name a defect id from the September 2026 review.
/// </para>
/// </summary>
public class CounterRateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly SnmpObjectReference Octets =
        new("ifInOctets.1", Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"));

    private static SnmpVariableSample At(int seconds, SnmpValue value) =>
        new(Octets, value, T0.AddSeconds(seconds)) { Target = "core-1", Scope = "dc-a", Environment = "lab" };

    private static SnmpVariableSample Counter32(int seconds, uint count) => At(seconds, SnmpValue.Counter32(count));

    private static async Task<List<FathomMeasurement>> RatesAsync(params SnmpVariableSample[] samples)
        => await samples.ToAsyncEnumerable().Rates().ToListAsync();

    // ── E1: a decrease is not evidence of a wrap ───────────────────────────────────────────────────

    /// <summary>
    /// <b>E1.</b> A device reboots and its counter restarts at nearly zero. That is a discontinuity: the
    /// bytes moved between the two samples are unknown, and the honest answer is to emit nothing.
    /// <para>
    /// Today the heuristic is <c>count &lt; before &amp;&amp; before &gt; top/2</c>. Three billion is in the upper half
    /// of a Counter32, so a reboot from there is read as a wrap and reported as a rate of roughly 43 million
    /// per second — a number the spike sink will faithfully alarm on.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_counter_reset_yields_no_rate_rather_than_a_fabricated_one()
    {
        List<FathomMeasurement> rates = await RatesAsync(
            Counter32(0, 3_000_000_000),        // upper half of a Counter32
            Counter32(30, 100));                // rebooted

        Assert.Empty(rates);
    }

    /// <summary>
    /// <b>E1, restated — and the previous form of this test was itself wrong.</b> It asserted that
    /// <c>1,000,000,000 → 200,000,000</c> over 30 s yields a rate, while
    /// <c>A_counter_reset_yields_no_rate_rather_than_a_fabricated_one</c> asserts that
    /// <c>3,000,000,000 → 100</c> over 30 s yields none. Both are bare decreases carrying no other
    /// information, so <b>no implementation can satisfy both without guessing</b> — which is exactly the
    /// heuristic E1 exists to remove. The pair encoded the defect's replacement as another defect.
    /// <para>
    /// What is true: a wrap and a reset are indistinguishable on the wire — both are "smaller than last
    /// time". The device is the only thing that knows which happened, and it says so in
    /// <c>ifCounterDiscontinuityTime</c> (RFC 2863 §3.1.5) or <c>sysUpTime</c> (RFC 3418). A rate across a
    /// decrease is therefore recoverable <em>only</em> when an indicator covering the interval reports that no
    /// discontinuity occurred.
    /// </para>
    /// <para>
    /// So this asserts the shape the fix must create — somewhere for the device's answer to arrive — rather
    /// than a behaviour reachable only by guessing. It fails until that plumbing exists, which is correct:
    /// E1's register entry names it as the remaining work.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_wrap_is_recoverable_only_when_the_device_reports_no_discontinuity()
    {
        // Same two readings, twice. The only difference is what the device says about its own counter.
        SnmpVariableSample before = Counter32(0, 1_000_000_000);
        SnmpVariableSample after = Counter32(30, 200_000_000);

        // (a) Nothing reported: a wrap and a reset look identical, so there is no honest answer.
        Assert.Empty(await RatesAsync(before, after));

        // (b) The device reports a discontinuity that predates the interval -- so nothing restarted during
        // it, and the decrease can only be a wrap. True delta = (2^32 - 1e9) + 2e8 = 3,494,967,296 over 30 s.
        FathomMeasurement rate = Assert.Single(await RatesAsync(
            before with { DiscontinuityAt = before.At.AddHours(-1) },
            after with { DiscontinuityAt = before.At.AddHours(-1) }));

        Assert.Equal(3_494_967_296d / 30, rate.Value, precision: 0);

        // (c) And a discontinuity *inside* the interval is the reset case: still nothing.
        Assert.Empty(await RatesAsync(
            before with { DiscontinuityAt = before.At.AddHours(-1) },
            after with { DiscontinuityAt = before.At.AddSeconds(10) }));
    }

    // ── E1, the producer: where a reported discontinuity actually comes from ───────────────────────

    private static SnmpVariableSample Uptime(int seconds, TimeSpan up) =>
        new(new SnmpObjectReference("sysUpTime.0", Oid.Parse("1.3.6.1.2.1.1.3.0")), SnmpValue.TimeTicks((uint)(up.TotalSeconds * 100)), T0.AddSeconds(seconds))
        { Target = "core-1", Scope = "dc-a", Environment = "lab" };

    /// <summary>
    /// <b>E1, the half that was missing.</b> <c>DiscontinuityAt</c> had no producer anywhere in the SDK — its
    /// only writers were these tests — so the branch that reads it was unreachable and every counter decrease
    /// was met with silence forever, including the genuine wraps.
    /// <para>
    /// The producer is the agent's own clock, which the stream already carries: <c>sysUpTime</c> going
    /// <i>down</i> is the agent saying it restarted, and a restart discontinues every counter it serves
    /// (RFC 2578 §7.1.6). No extra read, no new machinery on the poll path — the sample is already there
    /// whenever a watch collects it, which the stock <c>system</c> watch does.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_restart_the_agents_clock_reports_is_the_discontinuity_a_rate_needs()
    {
        // Up two hours, then up four seconds: the agent rebooted between the polls, and the counter with it.
        List<FathomMeasurement> rates = await RatesAsync(
            Uptime(0, TimeSpan.FromHours(2)), Counter32(0, 3_000_000_000),
            Uptime(30, TimeSpan.FromSeconds(4)), Counter32(30, 200_000_000));

        Assert.DoesNotContain(rates, m => m.Object.Name == "ifInOctets.1");     // no rate: the interval is not measurable
    }

    /// <summary>
    /// And the other half of E1, which is what the silence was costing: an agent that did <i>not</i> restart
    /// has a decrease that can only be a wrap, and the wrap is a real rate. A 10 GbE port wraps a Counter32
    /// in about 2.6 seconds, so on a 30-second poll this is the common case, not the exotic one.
    /// </summary>
    [Fact]
    public async Task A_decrease_with_the_clock_still_climbing_is_a_wrap_and_yields_a_rate()
    {
        List<FathomMeasurement> rates = await RatesAsync(
            Uptime(0, TimeSpan.FromHours(2)), Counter32(0, 4_000_000_000),
            Uptime(30, TimeSpan.FromHours(2).Add(TimeSpan.FromSeconds(30))), Counter32(30, 200_000_000));

        // (2^32 - 4e9) + 2e8 = 494,967,296 over 30 s, exact modular arithmetic rather than a guess.
        FathomMeasurement rate = Assert.Single(rates, m => m.Object.Name == "ifInOctets.1");
        Assert.Equal(494_967_296d / 30, rate.Value, precision: 0);
    }

    /// <summary>
    /// The restart is remembered per agent, not globally: one device rebooting must not suppress another
    /// device's rates. The series key already separates counters; the clock has to separate too.
    /// </summary>
    [Fact]
    public async Task One_agents_restart_does_not_silence_another()
    {
        static SnmpVariableSample Other(int seconds, SnmpValue value) =>
            new(Octets, value, T0.AddSeconds(seconds)) { Target = "core-2", Scope = "dc-a", Environment = "lab" };
        static SnmpVariableSample OtherUptime(int seconds, TimeSpan up) =>
            new(new SnmpObjectReference("sysUpTime.0", Oid.Parse("1.3.6.1.2.1.1.3.0")), SnmpValue.TimeTicks((uint)(up.TotalSeconds * 100)), T0.AddSeconds(seconds))
            { Target = "core-2", Scope = "dc-a", Environment = "lab" };

        List<FathomMeasurement> rates = await RatesAsync(
            Uptime(0, TimeSpan.FromHours(2)), Counter32(0, 1_000),
            OtherUptime(0, TimeSpan.FromHours(2)), Other(0, SnmpValue.Counter32(1_000)),
            Uptime(30, TimeSpan.FromSeconds(4)), Counter32(30, 10),                                  // core-1 rebooted
            OtherUptime(30, TimeSpan.FromHours(2).Add(TimeSpan.FromSeconds(30))), Other(30, SnmpValue.Counter32(4_000)));

        FathomMeasurement rate = Assert.Single(rates, m => m.Target == "core-2" && m.Object.Name == "ifInOctets.1");
        Assert.Equal(100d, rate.Value, precision: 0);                                                // core-2 is unaffected
        Assert.DoesNotContain(rates, m => m.Target == "core-1" && m.Object.Name == "ifInOctets.1");
    }

    /// <summary>
    /// <b>E1 — a measurement must be able to say whether its interval is trustworthy.</b> A discontinuity
    /// that goes <i>up</i> is invisible to any decrease-based rule: a device that reboots between polls and
    /// comes back higher than it left yields a fabricated rate with nothing to mark it. RFC 2863's
    /// <c>ifCounterDiscontinuityTime</c> is the wire's own answer and no code path reads it.
    /// <para>
    /// This cannot be asserted behaviourally because <see cref="FathomMeasurement"/> has no member that could
    /// carry the answer — and that absence is the architectural finding, not an excuse to skip the test. A
    /// rate is a claim about an interval, so whether the interval held a discontinuity is part of the
    /// measurement, not something a consumer is left to infer. The fix names the member
    /// <c>Discontinuity</c>; this pins that name so the fix pass has an exact target.
    /// </para>
    /// </summary>
    [Fact]
    public void A_measurement_carries_the_trustworthiness_of_its_interval()
    {
        Assert.Contains(typeof(FathomMeasurement).GetProperties(), p => p.Name == "Discontinuity");
    }

    // ── E2: the baseline is the latest observation ─────────────────────────────────────────────────

    /// <summary>
    /// <b>E2.</b> The rate is emitted only when the sample advances the clock, but the baseline is re-seeded
    /// unconditionally. So a late arrival — a store replay, a second poller, a backward clock step — silently
    /// installs an older reading as the baseline, and the <i>next</i> sample is measured against it.
    /// <para>
    /// Here the truth is ten per second throughout. After the late sample the next rate is computed as
    /// <c>(1010 - 100) / 2</c>, which is 455.
    /// </para>
    /// </summary>
    [Fact]
    public async Task An_out_of_order_sample_does_not_become_the_baseline()
    {
        List<FathomMeasurement> rates = await RatesAsync(
            Counter32(10, 1000),
            Counter32(9, 100),                  // late, and older than the baseline
            Counter32(11, 1010));

        FathomMeasurement rate = Assert.Single(rates);
        Assert.Equal(10d, rate.Value, precision: 3);
    }

    /// <summary>
    /// <b>E2.</b> Two samples sharing an instant cannot yield a rate — there is no interval to divide by.
    /// The guard exists, but nothing rejects an interval so short the quotient is meaningless.
    /// </summary>
    [Fact]
    public async Task Two_samples_a_tick_apart_do_not_yield_an_implausible_rate()
    {
        SnmpVariableSample first = At(0, SnmpValue.Counter32(1000));
        var second = new SnmpVariableSample(Octets, SnmpValue.Counter32(1100), first.At.AddTicks(1))
        { Target = "core-1", Scope = "dc-a", Environment = "lab" };

        List<FathomMeasurement> rates = await new[] { first, second }.ToAsyncEnumerable().Rates().ToListAsync();

        // 100 counts over 100 nanoseconds is a rate of one billion per second. No interface reports that, and
        // an interval that short is a clock artefact, not a measurement: the honest answer is to emit nothing.
        Assert.Empty(rates);
    }

    // ── E3: a window belongs to the series it bounds ───────────────────────────────────────────────

    /// <summary>
    /// <b>E3 — a regression guard, not a defect.</b> An audit reported that the shared high-water mark in
    /// <c>SummariseAsync</c> lets one clock-skewed device blind every other series. It does not: the mark
    /// only ever advances to the end of the <i>earliest</i> open window, because the loop pops a
    /// <see cref="SortedDictionary{TKey, TValue}"/> from the front. A far-future measurement closes the
    /// windows that were genuinely finished and leaves the mark where those ended.
    /// <para>
    /// The claim was plausible enough to be worth pinning, so this stays as the guard that would catch the
    /// day it becomes true. The residual — a late measurement dropped with no counter, and a far-future
    /// window held until the stream ends — is recorded under E3 in the September 2026 review.
    /// </para>
    /// </summary>
    [Fact]
    public async Task One_skewed_clock_does_not_silence_every_other_series()
    {
        var honest = new SnmpObjectReference("ifInOctets.1", Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"));

        FathomMeasurement Measured(string target, DateTimeOffset at, double value) =>
            new(honest, value, "octets", at) { Target = target, Scope = "dc-a", Environment = "lab" };

        FathomMeasurement[] stream =
        [
            Measured("core-1", T0, 1),
            Measured("skewed", T0.AddYears(1), 2),       // a clock a year fast
            Measured("core-1", T0.AddMinutes(1), 3),     // normal, and now older than the high-water mark
            Measured("core-1", T0.AddMinutes(2), 4),
            Measured("core-1", T0.AddMinutes(3), 5),
        ];

        List<FathomSeriesSummary> summaries =
            await stream.ToAsyncEnumerable().Summaries(TimeSpan.FromMinutes(1)).ToListAsync();

        // Four core-1 measurements sit in four distinct one-minute windows; all four are summarised.
        int mine = summaries.Count(s => s.Series.Contains("core-1", StringComparison.Ordinal));
        Assert.Equal(4, mine);
    }
}
