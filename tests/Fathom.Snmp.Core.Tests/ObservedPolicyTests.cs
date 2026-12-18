// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A policy that reacts to what a device reports.</b> <c>When</c> says which devices it may react at;
/// <c>Observed</c> says which samples put it in force. From the sample that matches until a later sample of
/// the same object does not — and <c>Holds</c> has passed — the effect is the device's: its cadence, its
/// watches, its denial, its audit. The plane applies it sample by sample; the tree routes again; the readers
/// already attached see the device at its new pace, or not at all.
/// </summary>
public sealed class ObservedPolicyTests
{
    // What each device says its port 1 is doing right now; the test moves it.
    private sealed class Wire(SnmpTarget target, ConcurrentDictionary<string, long> status) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            foreach (SnmpObjectReference o in objects)
                yield return new SnmpVariableSample(o, SnmpValue.Integer(status.GetValueOrDefault(target.Name, 1)), DateTimeOffset.UnixEpoch) { Target = target.Name };
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    private static IConfigurationSection Section(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("Fathom");

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    private const string Down = "Object.Name == \\\"ifOperStatus.1\\\" && Value.ToInt64() == 2";

    // The policy is assigned to lab, where everything it may react at sits: a policy is in force only where it is assigned.
    private static string Lab(string policy) => $$"""
    { "Fathom": {
        "Policies": { {{policy}} },
        "Environments": { "lab": {
            "Policies": [ "{{System.Text.RegularExpressions.Regex.Match(policy, "\"([^\"]+)\"").Groups[1].Value}}" ],
            "Variables": [ { "Objects": [ "ifOperStatus.1" ], "Interval": "00:00:10" } ],
            "Scopes": { "dc-a": {
            "Targets": [ { "Name": "core-1", "Address": "10.0.0.1" }, { "Name": "core-2", "Address": "10.0.0.2" } ] } } } } } }
    """;

    private sealed class Rig : IAsyncDisposable
    {
        public FakeTimeProvider Clock { get; } = new();
        public ConcurrentDictionary<string, long> Status { get; } = new(StringComparer.Ordinal);
        public FakeLogCollector Log { get; }
        public FathomEnvironments Root { get; }
        public FathomDataPlane Plane { get; }
        public List<SnmpVariableSample> Seen { get; } = [];
        private readonly IDisposable _enforcing;
        private readonly Task _reading;

        public Rig(string policy)
        {
            var provider = new FakeLoggerProvider();
            Log = provider.Collector;
            var loggers = new LoggerFactory([provider]);
            IConfigurationSection section = Section(Lab(policy));
            Root = FathomConfiguration.Build(section, channels: t => new Wire(t, Status), clock: Clock, loggers: loggers);
            Plane = new FathomDataPlane(Root.Observe(FathomPollPlan.Declared));
            Plane.Subscribe(FathomEnvironmentComposition.Watches(FathomConfiguration.Bind(section)));
            _enforcing = Plane.Enforce(Root, Clock, loggers.CreateLogger("Fathom.Policies"));
            _reading = Task.Run(async () => { await foreach (SnmpVariableSample sample in Plane) lock (Seen) Seen.Add(sample); });
        }

        public FathomTargetNode Node(string name)
        {
            Assert.True(Root["lab"].Scopes.Single().TryGet(name, out IFathomTargetNode? node));
            return (FathomTargetNode)node!;
        }

        public int Count(string target) { lock (Seen) return Seen.Count(s => s.Target == target); }

        /// <summary>
        /// The count of <paramref name="target"/>'s samples once none is still arriving: a read issued at the old cadence
        /// just before a re-pace lands after it, and a baseline taken before it lands counts it as a tick of the new one.
        /// The fake clock does not move here, so nothing new is asked; this waits out only what is already in flight.
        /// </summary>
        public async Task<int> Settled(string target)
        {
            int before = Count(target);
            for (int quiet = 0; quiet < 3; before = Count(target))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50));
                quiet = Count(target) == before ? quiet + 1 : 0;
            }
            return before;
        }

        /// <summary>One tick of the watch's own cadence, with the plane and its tap given time to see the samples.</summary>
        /// <summary>
        /// Wait until <paramref name="node"/> polls at <paramref name="seconds"/>: a policy that re-paces a device arms
        /// a new timer, and a fake clock moved before that timer exists moves past it without a tick.
        /// </summary>
        public async Task Repaced(string node, int seconds)
            => Assert.True(await Until(() => Log.GetSnapshot().Any(r => r.Id.Id == 1007 && r.Message.StartsWith($"{node}: polling", StringComparison.Ordinal) && r.Message.Contains($"every {seconds}s", StringComparison.Ordinal))),
                $"{node} should poll every {seconds}s; " + Describe());

        public async Task Tick(TimeSpan by, Func<bool> then)
        {
            Clock.Advance(by);
            Assert.True(await Until(then), "the tick should have been seen; " + Describe());
        }

        /// <summary>
        /// Tick <paramref name="node"/>'s cadence until it is sampled past <paramref name="beyond"/>, at most three times. A
        /// device re-routed by a policy gets a new poll, and the plane's readers attach to it just after its timer is
        /// armed: a fake clock moved into that gap fires a tick that no reader sees (a reader sees what arrives after it
        /// attaches). Real time never lands there, since the first tick is a whole interval away; the next tick is seen.
        /// </summary>
        public async Task Polled(string node, TimeSpan cadence, int beyond)
        {
            for (int tick = 0; tick < 3; tick++)
            {
                Clock.Advance(cadence);
                if (await Eventually.TrueAsync(() => Count(node) > beyond, TimeSpan.FromSeconds(2))) return;
            }

            Assert.Fail($"{node} should have been sampled past {beyond}; " + Describe());
        }

        /// <summary>What the rig looks like, for a failure that only shows under a full run.</summary>
        public string Describe()
        {
            string counts = string.Join(", ", new[] { "core-1", "core-2" }.Select(t => $"{t}={Count(t)}"));
            string nodes = string.Join(", ", new[] { "core-1", "core-2" }.Select(t => $"{t}: denied={Node(t).Denied} active=[{string.Join(',', Node(t).Active)}]"));
            string log = string.Join(" | ", Log.GetSnapshot().TakeLast(12).Select(r => $"{r.Id.Id} {r.Message}"));
            return $"now={Clock.GetUtcNow():HH:mm:ss} counts: {counts}; leaves={Plane.Leaves} readers={Plane.Readers}; {nodes}; log: {log}";
        }

        public async ValueTask DisposeAsync()
        {
            _enforcing.Dispose();
            await Plane.DisposeAsync();
            await Root.DisposeAsync();
            await _reading.ConfigureAwait(false);
        }
    }

    // ── it takes effect where it was seen ─────────────────────────────────────────────────────────

    /// <summary>
    /// A port going down on one device re-paces that device and no other: the watch's ten seconds become the
    /// policy's one second at the device that reported it, while its neighbour keeps the watch's word.
    /// </summary>
    [Fact]
    public async Task A_matching_sample_puts_the_policy_in_force_at_that_device_only()
    {
        await using var rig = new Rig($$"""
            "hot": { "Observed": "{{Down}}", "Effect": "Modify", "Set": { "Interval": "00:00:01" } }
            """);
        Assert.True(await Until(() => rig.Plane.Readers == 2), "the reader and the tap should attach");
        Assert.Single(rig.Node("core-1").Armed);
        Assert.Null(rig.Node("core-1").Enforced);

        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Count("core-1") == 1 && rig.Count("core-2") == 1);   // both quiet, both at 10s
        rig.Status["core-1"] = 2;
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Log.GetSnapshot().Any(r => r.Id.Id == 1017));           // the port goes down

        Assert.Equal(["hot"], rig.Node("core-1").Active);
        Assert.Equal(TimeSpan.FromSeconds(1), rig.Node("core-1").Enforced?.Interval);
        Assert.Empty(rig.Node("core-2").Active);
        FakeLogRecord activated = Assert.Single(rig.Log.GetSnapshot(), r => r.Id.Id == 1017);
        Assert.Contains(activated.StructuredState!, pair => pair.Key == "Policy" && pair.Value == "hot");
        Assert.Contains(activated.StructuredState!, pair => pair.Key == "Target" && pair.Value == "core-1");

        await rig.Repaced("core-1", 1);
        int before = rig.Count("core-1");
        await rig.Polled("core-1", TimeSpan.FromSeconds(1), before);                      // core-1 now ticks every second ...
        await rig.Tick(TimeSpan.FromSeconds(1), () => rig.Count("core-1") > before + 1);
        Assert.Equal(2, rig.Count("core-2"));                                             // ... and core-2 still every ten
    }

    /// <summary>
    /// <b>Hysteresis.</b> The port coming back does not release the policy at once: it holds for as long as
    /// <c>Holds</c> says after the last sample that matched, so a port flapping across the line does not re-pace
    /// the device on every tick. Released, the device returns to the watch's cadence and says so.
    /// </summary>
    [Fact]
    public async Task A_non_matching_sample_of_the_same_object_releases_it_once_the_hold_has_passed()
    {
        await using var rig = new Rig($$"""
            "hot": { "Observed": "{{Down}}", "Holds": "00:00:03", "Effect": "Modify", "Set": { "Interval": "00:00:01" } }
            """);
        Assert.True(await Until(() => rig.Plane.Readers == 2), "the reader and the tap should attach");
        rig.Status["core-1"] = 2;
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Node("core-1").Active.Contains("hot"));
        await rig.Repaced("core-1", 1);

        rig.Status["core-1"] = 1;                                                         // the port is back ...
        int seen = rig.Count("core-1");
        await rig.Tick(TimeSpan.FromSeconds(1), () => rig.Count("core-1") > seen);        // ... one second later: within the hold
        Assert.Equal(["hot"], rig.Node("core-1").Active);
        seen = rig.Count("core-1");
        await rig.Tick(TimeSpan.FromSeconds(1), () => rig.Count("core-1") > seen);        // two seconds: still held
        Assert.Equal(["hot"], rig.Node("core-1").Active);
        await rig.Tick(TimeSpan.FromSeconds(1), () => rig.Log.GetSnapshot().Any(r => r.Id.Id == 1018));   // three: the hold has passed

        Assert.Empty(rig.Node("core-1").Active);
        Assert.Null(rig.Node("core-1").Enforced);
        // Released, the poll is re-armed at the watch's ten seconds -- said once it is (1007), and only then is the
        // one-second cadence gone: a baseline read before it raced a last one-second tick under a loaded run.
        await rig.Repaced("core-1", 10);
        seen = await rig.Settled("core-1");                                                // a last one-second read may still land
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.Equal(seen, rig.Count("core-1"));                                          // five seconds: no one-second tick
        await rig.Tick(TimeSpan.FromSeconds(6), () => rig.Count("core-1") > seen);        // eleven: the watch's ten seconds
    }

    /// <summary>
    /// An observed denial takes the device off every route while it holds — a box that is drowning is not
    /// polled — and, since nothing polled can lift it, its hold does.
    /// </summary>
    [Fact]
    public async Task A_denial_takes_the_device_off_the_routes_and_its_hold_lifts_it()
    {
        await using var rig = new Rig($$"""
            "drowning": { "Observed": "{{Down}}", "Holds": "00:00:30", "Effect": "Deny" }
            """);
        Assert.True(await Until(() => rig.Plane.Readers == 2), "the reader and the tap should attach");
        rig.Status["core-1"] = 2;
        // The denial re-routes as soon as the tap sees the matching sample, so the reader's own copy of it may be dropped
        // with the device's attachment: whether the reader saw it is a race, and not what this asserts.
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Node("core-1").Denied);
        Assert.True(await Until(() => rig.Plane.Leaves == 1), "the denied device should be off the route");   // the re-route has settled

        int seen = await rig.Settled("core-1");                                           // the matching sample, if the reader gets it, has landed
        int others = rig.Count("core-2");
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Count("core-2") > others);     // its neighbour is still polled ...
        Assert.Equal(seen, rig.Count("core-1"));                                          // ... and it is not

        rig.Status["core-1"] = 1;
        rig.Clock.Advance(TimeSpan.FromSeconds(10));                                      // t = 30s
        Assert.Equal(seen, rig.Count("core-1"));
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Log.GetSnapshot().Any(r => r.Id.Id == 1019));   // t = 40s, thirty seconds after the match: lifted
        Assert.False(rig.Node("core-1").Denied);
        await rig.Polled("core-1", TimeSpan.FromSeconds(10), seen);                         // polled again
    }

    /// <summary>
    /// A denial matched again while it holds is still lifted: the hold moves to the later match, and the
    /// timer waits out the rest rather than giving up.
    /// </summary>
    [Fact]
    public async Task A_denial_matched_again_lifts_after_the_later_match()
    {
        await using var rig = new Rig($$"""
            "drowning": { "Observed": "{{Down}}", "Holds": "00:00:30", "Effect": "Deny" }
            """);
        Assert.True(await Until(() => rig.Plane.Readers == 2), "the reader and the tap should attach");
        rig.Status["core-1"] = 2;
        rig.Status["core-2"] = 2;                                                         // two devices match in one tick: a second sample of the same object reaches the tap after the first re-route
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Node("core-1").Denied && rig.Node("core-2").Denied);
        Assert.True(await Until(() => rig.Plane.Leaves == 0), "both denied devices should be off the route");

        rig.Status["core-1"] = 1;
        rig.Status["core-2"] = 1;
        for (int i = 0; i < 4; i++) { rig.Clock.Advance(TimeSpan.FromSeconds(10)); await Task.Delay(30); }   // t = 50s: thirty seconds after both matches
        Assert.True(await Until(() => !rig.Node("core-1").Denied && !rig.Node("core-2").Denied), "both denials should have lifted; " + rig.Describe());
    }

    /// <summary>An observed audit says the match once, when it takes effect, and changes nothing about the polls.</summary>
    [Fact]
    public async Task An_audit_says_the_match_once_and_leaves_the_polls_alone()
    {
        await using var rig = new Rig($$"""
            "noted": { "Observed": "{{Down}}", "Effect": "Audit", "Log": { "Message": "port 1 is down", "Level": "Warning" } }
            """);
        Assert.True(await Until(() => rig.Plane.Readers == 2), "the reader and the tap should attach");
        rig.Status["core-1"] = 2;
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Log.GetSnapshot().Any(r => r.Id.Id == 1015));
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Count("core-1") == 2);

        FakeLogRecord noted = Assert.Single(rig.Log.GetSnapshot(), r => r.Id.Id == 1015);
        Assert.Equal(LogLevel.Warning, noted.Level);
        Assert.Contains("port 1 is down", noted.Message, StringComparison.Ordinal);
        Assert.Null(rig.Node("core-1").Enforced);
        Assert.False(rig.Node("core-1").Denied);
    }

    /// <summary>A policy's <c>When</c> still says which devices it may react at: the same sample from a device it does not select is nothing.</summary>
    [Fact]
    public async Task The_static_condition_says_where_it_may_react()
    {
        await using var rig = new Rig($$"""
            "hot": { "When": "Name == \"core-2\"", "Observed": "{{Down}}", "Effect": "Modify", "Set": { "Interval": "00:00:01" } }
            """);
        Assert.True(await Until(() => rig.Plane.Readers == 2), "the reader and the tap should attach");
        Assert.Empty(rig.Node("core-1").Armed);
        Assert.Single(rig.Node("core-2").Armed);

        rig.Status["core-1"] = 2;
        await rig.Tick(TimeSpan.FromSeconds(10), () => rig.Count("core-1") == 1);
        await Task.Delay(50);
        Assert.Empty(rig.Node("core-1").Active);
        Assert.Null(rig.Node("core-1").Enforced);
    }

    // ── what an observed policy may say ───────────────────────────────────────────────────────────

    /// <summary>
    /// A credential or a wire word is the channel's, settled when the device was composed; an observed policy
    /// stating one would be a promise the plane cannot keep, and is refused where it is written.
    /// </summary>
    [Fact]
    public void A_reach_word_in_an_observed_policy_is_refused()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Policy("hot", p => p.Observing("Value.ToInt64() == 2").Modify(s => s.Community = "other"));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Targets(configuration).ToList());
        Assert.Contains("Fathom:Policies:hot", refused.Message, StringComparison.Ordinal);
        Assert.Contains("cadence only", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A denial no poll can lift must say how long it holds.</summary>
    [Fact]
    public void An_observed_denial_without_a_hold_is_refused()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Policy("drowning", p => p.Observing("Value.ToInt64() == 2").Deny());

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Targets(configuration).ToList());
        Assert.Contains("Fathom:Policies:drowning:Holds", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Text that is not a predicate over a sample is refused with its path, like a watch's rule.</summary>
    [Fact]
    public void Text_that_is_not_a_predicate_over_a_sample_is_refused()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Policy("hot", p => p.Observing("Nonsense.Word > 2").Modify(s => s.Interval = TimeSpan.FromSeconds(1)));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Targets(configuration).ToList());
        Assert.Contains("Fathom:Policies:hot:Observed", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The fluent verbs write the configuration's keys, and a lambda is refused where a configuration is read.</summary>
    [Fact]
    public void The_verbs_write_the_keys_a_configuration_reads()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Policy("hot", p => p.Observing("Value.ToInt64() == 2").WithHolds(TimeSpan.FromMinutes(1)).Modify(s => s.Interval = TimeSpan.FromSeconds(1)));

        Assert.Equal("Value.ToInt64() == 2", configuration.Policies["hot"].Observed);
        Assert.Equal(TimeSpan.FromMinutes(1), configuration.Policies["hot"].Holds);
        Assert.Equal("00:01:00", System.Text.Json.Nodes.JsonNode.Parse(FathomConfiguration.ToJson(configuration))!["Policies"]!["hot"]!["Holds"]!.GetValue<string>());

        FathomConfiguration coded = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Policy("hot", p => p.Observing(s => s.Value.As<int>() == 2).Modify(s => s.Interval = TimeSpan.FromSeconds(1)));
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(coded));
        Assert.Contains("Fathom:Policies:hot:Observed", refused.Message, StringComparison.Ordinal);
    }
}
