// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A target node owns the channel it is handed.</b> Its branches share that channel and none of them may close
/// it, so the node does, once, when it is disposed. A tree the configuration composed is the root's: the root
/// closes a node's channel when reconciliation drops the node and when the root itself goes, and a caller holding a
/// node the tree handed out (a container scope that resolved it by name, say) cannot close a wire the tree still
/// polls over.
/// </summary>
/// <remarks>
/// The documentation pass found the first half missing: <c>new FathomTargetNode(target, channel)</c> said the node
/// owned the channel, and disposing the node left it open, because the branches rightly leave it alone and the node
/// had no disposal of its own. A composed tree had the same hole twice over, with the tree's logging wrapped around
/// each channel and forwarding nothing.
/// </remarks>
public sealed class TargetNodeTests
{
    /// <summary>A channel that counts its disposals, and answers anything.</summary>
    private sealed class Counted(string name = "wire") : ISnmpQueryable, IAsyncDisposable
    {
        private int _disposals;

        public int Disposals => Volatile.Read(ref _disposals);

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From($"v:{name}", null), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposals);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A decorator on every channel a container mints, counting its disposals.</summary>
    private sealed class CountedDecorator(ISnmpChannel inner) : SnmpChannelDecorator(inner)
    {
        private int _disposals;

        public int Disposals => Volatile.Read(ref _disposals);

        public override ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposals);
            return base.DisposeAsync();
        }
    }

    private static SnmpTarget Target(string name) => new() { Name = name, EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) };

    private static IConfigurationRoot Section(Dictionary<string, object?> configuration)
        => new ConfigurationBuilder().Add(new FathomConfigurationSource(configuration)).Build();

    private static Dictionary<string, object?> Lab(params string[] targets) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Environments"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["lab"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Targets"] = new List<object?>(targets.Select((name, i) => (object?)new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Name"] = name,
                    ["Address"] = $"10.0.0.{i + 1}",
                })),
            },
        },
    };

    private static List<object?> Targets(Dictionary<string, object?> configuration)
        => (List<object?>)((Dictionary<string, object?>)((Dictionary<string, object?>)configuration["Environments"]!)["lab"]!)["Targets"]!;

    // ── built by hand ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Disposing_a_hand_built_target_node_disposes_its_channel()
    {
        var channel = new Counted();
        var node = new FathomTargetNode(Target("core-1"), channel);

        await node.DisposeAsync();

        Assert.Equal(1, channel.Disposals);
    }

    /// <summary>The branches share the channel, so a node with several still closes it once.</summary>
    [Fact]
    public async Task A_node_with_several_branches_disposes_their_shared_channel_once()
    {
        var channel = new Counted();
        var node = new FathomTargetNode(Target("core-1"), channel,
            [new SnmpVariableScope("1.3.6.1.2.1.1", channel), new SnmpVariableScope("1.3.6.1.2.1.2", channel)]);

        await node.DisposeAsync();

        Assert.Equal(1, channel.Disposals);
    }

    /// <summary>
    /// Disposal is idempotent (the <see cref="IAsyncDisposable"/> contract): a container that holds the root under
    /// several faces disposes it once per face.
    /// </summary>
    [Fact]
    public async Task Disposing_a_target_node_twice_disposes_its_channel_once()
    {
        var channel = new Counted();
        var node = new FathomTargetNode(Target("core-1"), channel);

        await node.DisposeAsync();
        await node.DisposeAsync();

        Assert.Equal(1, channel.Disposals);
    }

    /// <summary>A view owns nothing, and a target narrowed to itself is still a view.</summary>
    [Fact]
    public async Task A_view_of_a_target_node_leaves_its_channel_open()
    {
        var channel = new Counted();
        await using var node = new FathomTargetNode(Target("core-1"), channel);

        IFathomScope view = node.Where(_ => true);
        await view.DisposeAsync();

        Assert.Equal(0, channel.Disposals);
        Assert.Same(node, Assert.Single(view));
        Assert.Single(await node.GetAsync(["1.3.6.1.2.1.1.5.0"]).ToListAsync());
    }

    // ── composed by the tree ──────────────────────────────────────────────────────────────────────────

    /// <summary>Every channel the root's composition minted is closed with the root, under the tree's own logging.</summary>
    [Fact]
    public async Task Disposing_a_composed_root_disposes_every_channel_it_minted()
    {
        List<Counted> minted = [];
        FathomEnvironments root = FathomConfiguration.Build(
            Section(Lab("core-1", "core-2")),
            channels: target => { var channel = new Counted(target.Name); lock (minted) minted.Add(channel); return channel; },
            loggers: NullLoggerFactory.Instance);

        await root.DisposeAsync();

        Assert.Equal(2, minted.Count);
        Assert.All(minted, channel => Assert.Equal(1, channel.Disposals));
    }

    /// <summary>A node the tree handed out is the tree's: disposing it leaves the wire open for the polls still on it.</summary>
    [Fact]
    public async Task Disposing_a_node_the_root_handed_out_leaves_its_channel_to_the_root()
    {
        var channel = new Counted();
        FathomEnvironments root = FathomConfiguration.Build(Section(Lab("core-1")), channels: _ => channel);

        await root.Targets["core-1"].DisposeAsync();
        Assert.Equal(0, channel.Disposals);

        await root.DisposeAsync();
        Assert.Equal(1, channel.Disposals);
    }

    /// <summary>A target the configuration drops takes its channel with it; one it keeps keeps its own.</summary>
    [Fact]
    public async Task A_target_reconciliation_drops_has_its_channel_disposed_and_a_kept_one_does_not()
    {
        Dictionary<string, object?> configuration = Lab("core-1", "core-2");
        IConfigurationRoot section = Section(configuration);
        Dictionary<string, Counted> minted = new(StringComparer.Ordinal);
        await using FathomEnvironments root = FathomConfiguration.Build(section, channels: target =>
        {
            var channel = new Counted(target.Name);
            lock (minted) minted.Add(target.Name, channel);
            return channel;
        });

        Targets(configuration).RemoveAt(1);
        section.Reload();

        Assert.False(root.TryGet("core-2", out _));
        Assert.Equal(1, minted["core-2"].Disposals);
        Assert.Equal(0, minted["core-1"].Disposals);
    }

    /// <summary>
    /// <b>A tree built by the container.</b> A node resolved by name is the tree's node, so a container scope that
    /// resolved it, and disposes what it resolved when the scope ends, must not close the channel under it; the
    /// container's own disposal of the tree does, once.
    /// </summary>
    [Fact]
    public async Task A_container_scope_that_resolved_a_node_by_name_leaves_its_channel_to_the_tree()
    {
        List<CountedDecorator> minted = [];
        ServiceProvider provider = new ServiceCollection()
            .AddFathom(snmp => snmp.Environment("lab", lab => lab.Target("core-1", "127.0.0.1:161")))
            .AddSnmpChannelDecorator(channel => { var counted = new CountedDecorator(channel); lock (minted) minted.Add(counted); return counted; })
            .BuildServiceProvider();

        await using (AsyncServiceScope scope = provider.CreateAsyncScope())
            Assert.Equal("core-1", scope.ServiceProvider.GetRequiredKeyedService<IFathomTargetNode>("core-1").Target.Name);
        CountedDecorator channel = Assert.Single(minted);
        Assert.Equal(0, channel.Disposals);

        await provider.DisposeAsync();
        Assert.Equal(1, channel.Disposals);
    }
}
