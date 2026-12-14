// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A cross-cutting behaviour on a channel is a decorator over the interface, exposed as a fluent
/// extension.</b> Not a pipeline framework, not a new hierarchy — a new constraint is a new decorator plus
/// one extension method.
/// </summary>
public class ChannelDecoratorTests
{
    private sealed class Wire : ISnmpChannel
    {
        public List<Oid> Read { get; } = [];
        public List<Oid> Written { get; } = [];

        public SnmpTarget Target { get; } = new()
        {
            Name = "core-1",
            EndPoint = SnmpAddress.Parse("10.0.0.1"),
        };

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (SnmpObjectReference o in objects)
            {
                Read.Add(o.Oid);
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From("v", null), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);

        public IAsyncEnumerable<SnmpVariableSample> GetNextAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken ct = default)
            => GetAsync(objects, ct);

        public IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken ct = default)
            => GetAsync(objects, ct);

        public async IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (Varbind v in values)
            {
                Written.Add(v.Oid);
                await Task.Yield();
                yield return new SnmpVariableSample(v.Oid, SnmpValue.From(v.Value, null), DateTimeOffset.UnixEpoch);
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> s)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample x in s) got.Add(x);
        return got;
    }

    // ── read-only ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_read_only_channel_still_reads()
    {
        var wire = new Wire();

        Assert.Single(await DrainAsync(wire.AsReadOnly().GetAsync(["1.3.6.1.2.1.1.5.0"])));
    }

    /// <summary>
    /// The point of it. A SET that reaches the wire from a channel someone marked read-only is a change to a
    /// production device nobody authorised, so it must be impossible rather than discouraged.
    /// </summary>
    [Fact]
    public async Task A_read_only_channel_refuses_to_write_and_nothing_reaches_the_wire()
    {
        var wire = new Wire();

        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await DrainAsync(
            wire.AsReadOnly().SetAsync([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("x"u8.ToArray()))])));

        Assert.Empty(wire.Written);
    }

    [Fact]
    public void A_decorated_channel_still_carries_its_target()
        => Assert.Equal("core-1", new Wire().AsReadOnly().Target.Name);

    // ── subtree confinement ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_confined_channel_reads_inside_its_subtree()
    {
        var wire = new Wire();

        await DrainAsync(wire.WithinSubtree("system").GetAsync(["sysName.0"]));

        Assert.Equal([Oid.Parse("1.3.6.1.2.1.1.5.0")], wire.Read);
    }

    /// <summary>
    /// Outside the subtree is refused, not filtered. Silently dropping the objects a caller asked for
    /// returns a short answer that looks like a device with nothing to say.
    /// </summary>
    [Fact]
    public async Task A_confined_channel_refuses_a_read_outside_its_subtree()
    {
        var wire = new Wire();

        SnmpRefusedException failed = await Assert.ThrowsAsync<SnmpRefusedException>(async () =>
            await DrainAsync(wire.WithinSubtree("system").GetAsync(["sysName.0", "ifInOctets.1"])));

        Assert.Contains("ifInOctets.1", failed.Message, StringComparison.Ordinal);
        Assert.Empty(wire.Read);
    }

    [Fact]
    public async Task A_confined_channel_refuses_a_write_outside_its_subtree()
    {
        var wire = new Wire();

        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await DrainAsync(
            wire.WithinSubtree("system").SetAsync(
                [new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(1))])));

        Assert.Empty(wire.Written);
    }

    [Fact]
    public async Task A_confined_channel_refuses_a_walk_that_leaves_its_subtree()
    {
        var wire = new Wire();

        await Assert.ThrowsAsync<SnmpRefusedException>(async () =>
            await DrainAsync(wire.WithinSubtree("system").WalkAsync("ifTable")));
    }

    /// <summary>A walk of a branch inside the confinement is fine, and so is the confinement's own root.</summary>
    [Fact]
    public async Task A_confined_channel_allows_its_own_root_and_anything_under_it()
    {
        var wire = new Wire();

        await DrainAsync(wire.WithinSubtree("1.3.6.1.2.1").WalkAsync("system"));

        Assert.Equal([Oid.Parse("1.3.6.1.2.1.1")], wire.Read);
    }

    // ── composition ────────────────────────────────────────────────────────────────────────────────

    /// <summary>Decorators compose, and a new constraint is a new decorator plus one extension method.</summary>
    [Fact]
    public async Task Decorators_compose()
    {
        var wire = new Wire();

        ISnmpChannel confined = wire.WithinSubtree("system").AsReadOnly();

        Assert.Single(await DrainAsync(confined.GetAsync(["sysName.0"])));
        await Assert.ThrowsAsync<SnmpRefusedException>(async () =>
            await DrainAsync(confined.GetAsync(["ifInOctets.1"])));
        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await DrainAsync(
            confined.SetAsync([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("x"u8.ToArray()))])));
    }

    // ── named registration ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Several of everything in one container, the <c>IHttpClientFactory</c> shape: a verb writes state
    /// keyed by a name, and a factory reads it back.
    /// </summary>
    [Fact]
    public async Task A_named_channel_profile_is_minted_by_the_factory()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(snmp => snmp.Channel("edge", channel =>
            {
                channel.Address = "10.9.0.1";
                channel.Community = "read-only-community";
            }))
            .BuildValidated();

        await using (services)
        {
            await using ISnmpChannel channel = services.GetRequiredService<ISnmpChannelFactory>().Create("edge");

            Assert.Equal("edge", channel.Target.Name);
            Assert.Equal("10.9.0.1", channel.Target.ResolvedEndPoint.Address.ToString());
        }
    }

    /// <summary>A profile the file declares is the same profile a verb declares — one graph.</summary>
    [Fact]
    public async Task A_channel_profile_can_come_from_the_file()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
            [
                new("Fathom:Channels:edge:Address", "10.9.0.1"),
                new("Fathom:Channels:edge:Community", "public"),
            ]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            await using ISnmpChannel channel = services.GetRequiredService<ISnmpChannelFactory>().Create("edge");

            Assert.Equal("10.9.0.1", channel.Target.ResolvedEndPoint.Address.ToString());
        }
    }

    [Fact]
    public async Task An_unknown_profile_name_says_which_names_exist()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(snmp => snmp.Channel("edge", channel => channel.Address = "10.9.0.1"))
            .BuildValidated();

        await using (services)
        {
            var factory = services.GetRequiredService<ISnmpChannelFactory>();

            InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() => factory.Create("core"));

            Assert.Contains("core", failed.Message, StringComparison.Ordinal);
            Assert.Contains("edge", failed.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A decorator registered for the environment wraps every channel the factory mints — the
    /// <c>ConfigureHttpClientDefaults</c> shape, applied first-registered-outermost.
    /// </summary>
    [Fact]
    public async Task An_environment_decorator_wraps_every_channel_the_factory_mints()
    {
        ServiceProvider services = new ServiceCollection()
            .AddSnmpChannelDecorator(channel => channel.AsReadOnly())
            .AddFathom(snmp => snmp.Channel("edge", channel => channel.Address = "10.9.0.1"))
            .BuildValidated();

        await using (services)
        {
            await using ISnmpChannel channel = services.GetRequiredService<ISnmpChannelFactory>().Create("edge");

            await Assert.ThrowsAsync<SnmpRefusedException>(async () => await DrainAsync(
                channel.SetAsync([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("x"u8.ToArray()))])));
        }
    }
}
