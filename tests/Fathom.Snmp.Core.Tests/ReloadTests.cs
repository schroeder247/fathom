// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The tree follows its configuration.</b> The configuration is a dictionary held by its own provider; the test
/// edits the dictionary and calls the framework's own <c>Reload()</c> — the path a saved file takes — and
/// the tree composes itself again, keeping what did not change. A reader enumerating the monitor the
/// environment handed out is never restarted: it sees the new cadence, the new target's samples, and no
/// more of the removed one's, on the channel it already holds.
/// </summary>
public sealed class ReloadTests
{
    private sealed class Wire : ISnmpQueryable
    {
        public int Reads;

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref Reads);
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.Integer(1), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }

    private static KeyValuePair<string, object?> Target(string name, string address)
        => new(name, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Address"] = address });

    private static Dictionary<string, object?> Configuration(params KeyValuePair<string, object?>[] targets) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Environments"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["lab"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Interval"] = "00:00:10",
                ["Scopes"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["dc-a"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Targets"] = new Dictionary<string, object?>(targets, StringComparer.OrdinalIgnoreCase) },
                },
            },
        },
    };

    private static Dictionary<string, object?> Lab_(Dictionary<string, object?> configuration)
        => (Dictionary<string, object?>)((Dictionary<string, object?>)configuration["Environments"]!)["lab"]!;

    private static Dictionary<string, object?> Targets(Dictionary<string, object?> configuration)
        => (Dictionary<string, object?>)((Dictionary<string, object?>)((Dictionary<string, object?>)Lab_(configuration)["Scopes"]!)["dc-a"]!)["Targets"]!;

    private sealed class Lab : IAsyncDisposable
    {
        public readonly FakeTimeProvider Clock = new();
        public readonly ConcurrentDictionary<string, Wire> Wires = new(StringComparer.Ordinal);
        public readonly Dictionary<string, object?> Configuration;
        public readonly IConfigurationRoot Root;
        public readonly FathomEnvironments Environment;
        public readonly FathomMonitor Monitor;
        public readonly List<SnmpVariableSample> Samples = [];
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _reading;

        /// <summary>
        /// The lab with its reader attached: a reader sees what arrives after it attaches, and the reader
        /// attaches from its own task, so a test that reconciles and advances the clock before that would
        /// hand the new target's only tick to nobody. Seen once in a full-solution run on a cold pool.
        /// </summary>
        public static async Task<Lab> StartAsync(Dictionary<string, object?> configuration)
        {
            var lab = new Lab(configuration);
            Assert.True(await Until(() => lab.Monitor.Readers >= 1), "the lab's reader should attach before the test begins");
            return lab;
        }

        private Lab(Dictionary<string, object?> configuration)
        {
            Configuration = configuration;
            Root = new ConfigurationBuilder().Add(new FathomConfigurationSource(configuration)).Build();
            Environment = FathomConfiguration.Build(Root, channels: target => Wires.GetOrAdd(target.Name, _ => new Wire()), clock: Clock);
            Monitor = Environment.Observe(new FathomPollPlan(["sysUpTime.0"], TimeSpan.FromMinutes(1)));
            _reading = Task.Run(async () =>
            {
                await foreach (SnmpVariableSample sample in Monitor.WithCancellation(_stop.Token))
                    lock (Samples) Samples.Add(sample);
            });
        }

        public bool Reading => !_reading.IsCompleted;

        public int Reads(string target) => Wires.TryGetValue(target, out Wire? wire) ? wire.Reads : 0;

        public bool Saw(string target)
        {
            lock (Samples) return Samples.Any(sample => sample.Target == target);
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try { await _reading; } catch (OperationCanceledException) { /* stopped */ }
            await Monitor.DisposeAsync();
            await Environment.DisposeAsync();
            _stop.Dispose();
        }
    }

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    [Fact]
    public async Task A_cadence_written_into_the_configuration_re_paces_the_running_poll()
    {
        await using Lab lab = await Lab.StartAsync(Configuration(Target("core-1", "10.0.0.1")));
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => lab.Reads("core-1") == 1), "the configuration's ten-second interval should tick once");

        Lab_(lab.Configuration)["Interval"] = "00:00:05";
        lab.Root.Reload();

        Assert.Equal(TimeSpan.FromSeconds(5), lab.Environment["lab"].PollOverrides?.Interval);
        lab.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await Until(() => lab.Reads("core-1") == 2), "the re-paced poll should tick five seconds after the change");
        lab.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await Until(() => lab.Reads("core-1") == 3), "and keep the new cadence");
        Assert.True(lab.Reading, "the reader was never restarted");
    }

    [Fact]
    public async Task A_target_added_to_the_configuration_polls_into_the_running_stream()
    {
        await using Lab lab = await Lab.StartAsync(Configuration(Target("core-1", "10.0.0.1")));
        IFathomTargetNode before = lab.Environment.Targets["core-1"];

        Targets(lab.Configuration).Add("core-2", Target("core-2", "10.0.0.2").Value);
        lab.Root.Reload();

        Assert.Equal(["core-1", "core-2"], lab.Environment.Targets.Select(target => target.Name));
        Assert.Same(before, lab.Environment.Targets["core-1"]);                                   // unchanged, so the same node, its poll untouched
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(
            await Until(() => lab.Reads("core-2") >= 1 && lab.Saw("core-2")),
            $"the new target's samples arrive on the reader already attached (reads={lab.Reads("core-2")} saw={lab.Saw("core-2")} samples={lab.Samples.Count} readers={lab.Monitor.Readers} status={lab.Monitor.Status})");
        Assert.Equal("dc-a", lab.Samples.First(sample => sample.Target == "core-2").Scope);   // stamped by the levels above, like any other
        Assert.True(lab.Reading);
    }

    [Fact]
    public async Task A_target_removed_from_the_configuration_stops_and_the_rest_keep_their_poll()
    {
        await using Lab lab = await Lab.StartAsync(Configuration(Target("core-1", "10.0.0.1"), Target("core-2", "10.0.0.2")));
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => lab.Reads("core-1") == 1 && lab.Reads("core-2") == 1));

        Targets(lab.Configuration).Remove("core-2");
        lab.Root.Reload();

        Assert.False(lab.Environment.TryGet("core-2", out _));
        int stopped = lab.Reads("core-2");
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => lab.Reads("core-1") == 2), "the target that stayed keeps polling");
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => lab.Reads("core-1") == 3));
        Assert.Equal(stopped, lab.Reads("core-2"));                                        // and the removed one never reads again
        Assert.True(lab.Reading);
    }

    [Fact]
    public async Task A_change_to_one_target_leaves_the_others_as_they_were()
    {
        await using Lab lab = await Lab.StartAsync(Configuration(Target("core-1", "10.0.0.1"), Target("core-2", "10.0.0.2")));
        IFathomTargetNode untouched = lab.Environment.Targets["core-1"];
        IFathomTargetNode changed = lab.Environment.Targets["core-2"];

        ((Dictionary<string, object?>)Targets(lab.Configuration)["core-2"]!)["Community"] = "private";
        lab.Root.Reload();

        Assert.Same(untouched, lab.Environment.Targets["core-1"]);
        Assert.NotSame(changed, lab.Environment.Targets["core-2"]);
        Assert.Equal("private", lab.Environment.Targets["core-2"].Target.Community.Reveal());
    }

    // ── the second axis, and the union, under reload ───────────────────────────────────────────────

    private static Dictionary<string, object?> Policies(Dictionary<string, object?> configuration)
        => (Dictionary<string, object?>)(configuration.TryGetValue("Policies", out object? existing) ? existing! : configuration["Policies"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase));

    // A policy is in force where it is assigned: these are assigned at lab, where everything they select sits.
    private static void Assign(Dictionary<string, object?> configuration, string policy) => Lab_(configuration)["Policies"] = new List<object?> { policy };

    private static Dictionary<string, object?> Policy(string namePrefix, string community) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["When"] = $"Name.StartsWith(\"{namePrefix}\")",
        ["Set"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Community"] = community },
    };

    /// <summary>A policy written into a running configuration shapes every target it selects, wherever they sit, and the polls carry on.</summary>
    [Fact]
    public async Task A_policy_added_to_a_running_configuration_shapes_the_targets_it_selects()
    {
        await using Lab lab = await Lab.StartAsync(Configuration(Target("core-1", "10.0.0.1"), Target("edge-1", "10.1.0.9")));
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => lab.Reads("core-1") == 1));
        Assert.Equal("public", lab.Environment.Targets["core-1"].Target.Community.Reveal());

        Policies(lab.Configuration)["core"] = Policy("core-", "s3cret");
        Assign(lab.Configuration, "core");
        lab.Root.Reload();

        Assert.Equal("s3cret", lab.Environment.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal("public", lab.Environment.Targets["edge-1"].Target.Community.Reveal());        // not selected, not touched
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => lab.Reads("core-1") >= 2), "the reshaped target keeps polling under the reader already attached");
        Assert.True(lab.Reading);
    }

    /// <summary>Changing what a policy states reshapes the targets it selects; removing it puts them back.</summary>
    [Fact]
    public async Task A_policy_changed_and_then_removed_reshapes_and_restores()
    {
        Dictionary<string, object?> configuration = Configuration(Target("core-1", "10.0.0.1"));
        Policies(configuration)["core"] = Policy("core-", "first");
        Assign(configuration, "core");
        await using Lab lab = await Lab.StartAsync(configuration);
        Assert.Equal("first", lab.Environment.Targets["core-1"].Target.Community.Reveal());

        ((Dictionary<string, object?>)((Dictionary<string, object?>)Policies(lab.Configuration)["core"]!)["Set"]!)["Community"] = "second";
        lab.Root.Reload();
        Assert.Equal("second", lab.Environment.Targets["core-1"].Target.Community.Reveal());

        Policies(lab.Configuration).Clear();
        Lab_(lab.Configuration).Remove("Policies");
        lab.Root.Reload();
        Assert.Equal("public", lab.Environment.Targets["core-1"].Target.Community.Reveal());        // the configuration's own word again
        Assert.True(lab.Reading);
    }

    /// <summary>
    /// What a changed policy costs: a policy speaks about every target, so the composition cannot know which
    /// targets a change affects without shaping them all, and every node is composed afresh. Pinned because
    /// it is the price of the second axis and an operator polling thousands of devices should see it stated.
    /// </summary>
    [Fact]
    public async Task A_changed_policy_composes_every_target_afresh()
    {
        Dictionary<string, object?> configuration = Configuration(Target("core-1", "10.0.0.1"), Target("edge-1", "10.1.0.9"));
        Policies(configuration)["core"] = Policy("core-", "first");
        Assign(configuration, "core");
        await using Lab lab = await Lab.StartAsync(configuration);
        IFathomTargetNode selected = lab.Environment.Targets["core-1"];
        IFathomTargetNode unselected = lab.Environment.Targets["edge-1"];

        ((Dictionary<string, object?>)((Dictionary<string, object?>)Policies(lab.Configuration)["core"]!)["Set"]!)["Community"] = "second";
        lab.Root.Reload();

        Assert.NotSame(selected, lab.Environment.Targets["core-1"]);                                // shaped differently, so a different node
        Assert.NotSame(unselected, lab.Environment.Targets["edge-1"]);                              // and this one too, though nothing about it changed
    }

    /// <summary>A branch named at a level reaches a running target, added to the ones it already watches.</summary>
    [Fact]
    public async Task A_branch_added_to_the_configuration_reaches_a_running_target()
    {
        Dictionary<string, object?> configuration = Configuration(Target("core-1", "10.0.0.1"));
        Lab_(configuration)["Variables"] = new List<object?> { new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Objects"] = new object[] { "system" } } };
        await using Lab lab = await Lab.StartAsync(configuration);
        Assert.Equal(["1.3.6.1.2.1.1"], lab.Environment.Targets["core-1"].Variables.Select(branch => branch.Branch.Oid.ToString()));

        ((List<object?>)Lab_(lab.Configuration)["Variables"]!).Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Objects"] = new object[] { "ifTable" } });
        lab.Root.Reload();

        Assert.Equal(
            ["1.3.6.1.2.1.1", "1.3.6.1.2.1.2.2"],
            lab.Environment.Targets["core-1"].Variables.Select(branch => branch.Branch.Oid.ToString()));
        lab.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => lab.Reads("core-1") >= 1), "the target keeps polling with the branch added");
        Assert.True(lab.Reading);
    }

    /// <summary>The same through the context: a write is a reload, and the tree the context holds follows.</summary>
    [Fact]
    public async Task A_write_to_the_context_reaches_its_tree()
    {
        await using FathomContext context = FathomContext.From(Configuration(Target("core-1", "10.0.0.1")));
        Assert.Single(context.Environments.Targets);

        context.Set("Environments:lab:Scopes:dc-a:Targets:core-2", Target("core-2", "10.0.0.2").Value);

        Assert.Equal(["core-1", "core-2"], context.Environments.Targets.Select(target => target.Name));
        Assert.Equal("10.0.0.2", context.Environments.Targets["core-2"].Target.ResolvedEndPoint.Address.ToString());
    }
}
