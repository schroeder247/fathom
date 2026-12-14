// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The context is the access point; an environment is an address space.</b> Many environments under one
/// context — a customer, a VRF, a site behind its own management network — each its own tree, each reaching
/// its devices its own way, all readable as one scope at the root.
/// </summary>
public sealed class EnvironmentsTests
{
    private static ISnmpListener Serve(string name) => SnmpVariableSet.From(
        [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(name)))],
        SnmpMib.Default).Serve();

    /// <summary>The root is a scope over every environment; each is a scope of its own, by name.</summary>
    [Fact]
    public async Task The_root_holds_every_environment_and_each_by_name()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("acme", acme => acme.Scope("hq", hq => hq.Target("core-1", "10.40.1.1")))
            .Environment("globex", globex => globex.Target("rtr-1", "10.50.1.1")));

        Assert.Equal(["acme", "globex"], context.Environments.Scopes.OfType<FathomEnvironment>().Select(e => e.Name));
        Assert.Equal(["acme", "globex"], context.Environments.Scopes.Select(s => s.Name));   // an environment is a scope
        Assert.Equal(2, context.Environments.Count);
        Assert.Equal("core-1", Assert.Single(context.Environments["acme"].Targets).Name);
        Assert.Equal("rtr-1", Assert.Single(context.Environments["globex"].Targets).Name);
        KeyNotFoundException missing = Assert.Throws<KeyNotFoundException>(() => context.Environments["initech"]);
        Assert.Contains("acme, globex", missing.Message, StringComparison.Ordinal);
        Assert.Same(context.Environments["acme"], context.Services.GetRequiredKeyedService<IFathomEnvironment>("acme"));
    }

    /// <summary>A read at the root reaches every address space, and every sample says which one it came from.</summary>
    [Fact]
    public async Task A_read_at_the_root_reaches_every_environment_and_stamps_each()
    {
        await using ISnmpListener one = Serve("acme-core");
        await using ISnmpListener two = Serve("globex-rtr");
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("acme", acme => acme.Scope("hq", hq => hq.Target("core-1", one.EndPoint.ToString())))
            .Environment("globex", globex => globex.Target("rtr-1", two.EndPoint.ToString())));

        var read = new Dictionary<string, (string Environment, string? Scope, string Value)>(StringComparer.Ordinal);
        await foreach (SnmpVariableSample sample in context.Environments.GetAsync(["sysName.0"]))
            read[sample.Target!] = (sample.Environment!, sample.Scope, sample.Value.As<string>());

        Assert.Equal(("acme", "hq", "acme-core"), read["core-1"]);
        Assert.Equal(("globex", null, "globex-rtr"), read["rtr-1"]);
    }

    /// <summary>
    /// <b>An environment may own its sockets.</b> <c>Exchange: { Bind: … }</c> binds them to the address that
    /// reaches its address space — the door two overlapping customer networks are told apart by. The read
    /// still goes through, on the environment's own socket set rather than the context's.
    /// </summary>
    [Fact]
    public async Task An_environment_with_its_own_exchange_reads_through_its_own_sockets()
    {
        await using ISnmpListener device = Serve("via-own-door");
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("own", own => own
                .WithExchange(x => { x.Bind = IPAddress.Loopback.ToString(); x.Sockets = 1; })
                .Target("d", device.EndPoint.ToString())));

        SnmpVariableSample sample = await context.Environments.GetAsync(["sysName.0"]).SingleAsync();
        Assert.Equal("via-own-door", sample.Value.As<string>());
    }

    /// <summary>
    /// <b>An environment's own sockets close with the container.</b> The channel factory mints them the first time
    /// a channel names the environment, so the factory owns them, and the container closes them when it disposes
    /// the factory. A channel the caller still holds over them then refuses, as one over the shared substrate
    /// does. The shared substrate here refuses everything, so the first read can only have gone through the
    /// environment's own sockets.
    /// </summary>
    [Fact]
    public async Task An_environments_own_sockets_close_with_the_container()
    {
        await using ISnmpListener device = Serve("via-own-door");
        ServiceProvider provider = Contained(new Handed(), device.EndPoint);
        await using ISnmpChannel channel = provider.GetRequiredService<ISnmpChannelFactory>().Create(Reached(device.EndPoint), "own.d");
        Assert.Equal("via-own-door", (await channel.ReadAsync(["sysName.0"]))["sysName.0"].As<string>());

        await provider.DisposeAsync();

        ObjectDisposedException refused = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await channel.ReadAsync(["sysName.0"]));
        Assert.Equal(typeof(UdpSnmpExchange).FullName, refused.ObjectName);
    }

    /// <summary>
    /// <b>The factory closes what it minted, and nothing it was handed.</b> The shared substrate belongs to whoever
    /// registered it. Here that is the caller, so neither the container nor the factory may close it, even though
    /// channels were minted over it and over the environment's own sockets beside it.
    /// </summary>
    [Fact]
    public async Task The_channel_factory_leaves_the_shared_substrate_to_whoever_registered_it()
    {
        await using ISnmpListener device = Serve("via-own-door");
        var shared = new Handed();
        ServiceProvider provider = Contained(shared, device.EndPoint);
        ISnmpChannelFactory channels = provider.GetRequiredService<ISnmpChannelFactory>();
        await using (channels.Create(Reached(device.EndPoint))) { }
        await using (channels.Create(Reached(device.EndPoint), "own.d")) { }

        await provider.DisposeAsync();

        Assert.False(shared.Disposed);
    }

    // One environment with sockets of its own, beside a shared substrate the test hands the container.
    private static ServiceProvider Contained(ISnmpExchange shared, IPEndPoint device) => new ServiceCollection()
        .AddSingleton(shared)
        .AddFathom(snmp => snmp.Environment("own", own => own
            .WithExchange(x => { x.Bind = IPAddress.Loopback.ToString(); x.Sockets = 1; })
            .Target("d", device.ToString())))
        .BuildServiceProvider();

    private static SnmpTarget Reached(IPEndPoint device) => new() { Name = "d", EndPoint = device, Timeout = TimeSpan.FromSeconds(2), Retries = 0 };

    /// <summary>A shared substrate the container did not make, which answers nothing and records whether anyone closed it.</summary>
    private sealed class Handed : ISnmpExchange
    {
        public bool Disposed { get; private set; }

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
            => throw new SnmpUnreachableException($"'{target}' is not reached over the shared substrate");

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A bind that is not an address is a configuration fault, named where it is.</summary>
    [Fact]
    public void A_bind_that_is_not_an_address_is_refused_where_it_is()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("own", own => own.WithExchange(x => x.Bind = "not-an-address"));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(configuration));

        Assert.Contains("Fathom:Environments:own:Exchange:Bind", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The reach words cascade within an environment and never across one: the environment is where they start.</summary>
    [Fact]
    public void Reach_cascades_within_an_environment_and_not_across()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme.WithCommunity("acme-ro").WithTimeout(TimeSpan.FromSeconds(9))
                .Scope("hq", hq => hq.Target("core-1", "10.40.1.1"))
                .Scope("lab", lab => lab.WithCommunity("lab-ro").Target("sw-1", "10.40.9.1")))
            .Environment("globex", globex => globex.Target("rtr-1", "10.50.1.1"));

        SnmpTarget[] targets = [.. FathomConfiguration.Targets(configuration)];
        Assert.Equal("acme-ro", targets.Single(t => t.Name == "core-1").Community.Reveal());
        Assert.Equal("lab-ro", targets.Single(t => t.Name == "sw-1").Community.Reveal());                 // nearer wins
        Assert.Equal(TimeSpan.FromSeconds(9), targets.Single(t => t.Name == "sw-1").Timeout);            // unsaid, inherited
        Assert.Equal("public", targets.Single(t => t.Name == "rtr-1").Community.Reveal());               // another address space
        Assert.Equal(TimeSpan.FromSeconds(5), targets.Single(t => t.Name == "rtr-1").Timeout);
    }

    /// <summary>
    /// A target row says the wire words as every level above it does (M6): <c>Timeout</c> and <c>Retries</c> on
    /// the row are its own, nearest wins, exactly as on a scope or an environment.
    /// </summary>
    [Fact]
    public void A_targets_own_Timeout_and_Retries_are_its_words()
    {
        var configuration = new System.Collections.Hashtable
        {
            ["Environments"] = new System.Collections.Hashtable
            {
                ["acme"] = new System.Collections.Hashtable
                {
                    ["Timeout"] = "00:00:09",
                    ["Targets"] = new object[]
                    {
                        new System.Collections.Hashtable { ["Name"] = "core-1", ["Address"] = "10.40.1.1", ["Timeout"] = "00:00:03", ["Retries"] = 4 },
                        new System.Collections.Hashtable { ["Name"] = "sw-1", ["Address"] = "10.40.1.2" },
                    },
                },
            },
        };

        SnmpTarget[] targets = [.. FathomConfiguration.Targets(FathomConfiguration.Bind(configuration))];

        Assert.Equal(TimeSpan.FromSeconds(3), targets.Single(t => t.Name == "core-1").Timeout);          // the row's own
        Assert.Equal(4, targets.Single(t => t.Name == "core-1").Retries);
        Assert.Equal(TimeSpan.FromSeconds(9), targets.Single(t => t.Name == "sw-1").Timeout);            // unsaid, inherited
        Assert.Equal(2, targets.Single(t => t.Name == "sw-1").Retries);
    }

    /// <summary>The fluent form writes the same key: a target is wire words like every level.</summary>
    [Fact]
    public void A_target_takes_the_wire_verbs_every_level_takes()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme.Target("core-1", "10.40.1.1", row => row.WithTimeout(TimeSpan.FromSeconds(3)).WithRetries(0)));

        SnmpTarget target = FathomConfiguration.Targets(configuration).Single();

        Assert.Equal(TimeSpan.FromSeconds(3), target.Timeout);
        Assert.Equal(0, target.Retries);
    }

    /// <summary>One word said twice at one target -- on the row and in its <c>Channel</c> -- is refused, naming both places.</summary>
    [Fact]
    public void A_wire_word_said_on_the_row_and_in_its_Channel_is_refused()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme.Target("core-1", "10.40.1.1", row => row
                .WithTimeout(TimeSpan.FromSeconds(3))
                .WithChannel(channel => channel.Timeout = TimeSpan.FromSeconds(1))));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("Fathom:Environments:acme:Targets:0 (core-1):Timeout", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Channel:Timeout", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The row's wire words keep the ranges the channel's carry.</summary>
    [Fact]
    public void A_targets_Retries_out_of_range_is_refused_where_it_is_said()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme.Target("core-1", "10.40.1.1", row => row.WithRetries(99)));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("Fathom:Environments:acme:Targets:0 (core-1)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Retries", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The environment keys, as the configuration writes them: <c>Fathom:Environments:{name}:…</c>.</summary>
    [Fact]
    public async Task An_environment_added_to_a_running_configuration_composes_beside_the_others()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("acme", acme => acme.Target("core-1", "10.40.1.1")));
        Assert.Single(context.Environments.Scopes.OfType<FathomEnvironment>());

        context.Set("Environments:globex", new Dictionary<string, object?>
        {
            ["Targets"] = new[] { new Dictionary<string, object?> { ["Name"] = "rtr-1", ["Address"] = "10.50.1.1" } },
        });

        Assert.Equal(["acme", "globex"], context.Environments.Scopes.OfType<FathomEnvironment>().Select(e => e.Name));
        Assert.Equal("rtr-1", context.Environments["globex"].Targets["rtr-1"].Target.Name);
    }
}
