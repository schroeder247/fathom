// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The process's SNMP engine.</b> One owner of what is expensive (the sockets, the engine identity, the v3 engine
/// cache, each target's pipeline) and cheap channels over it: the <c>SocketsHttpHandler</c>-under-<c>HttpClient</c> shape.
/// </summary>
public sealed class SnmpEngineTests
{
    private static readonly IPEndPoint Device = new(IPAddress.Loopback, 16101);
    private static readonly SnmpObjectReference[] SysUpTime = [new("sysUpTime.0", Oid.Parse("1.3.6.1.2.1.1.3.0"))];
    private static readonly FathomBreaker Breaker = new(FailureRatio: 0.5, MinimumThroughput: 2, SamplingDuration: TimeSpan.FromSeconds(30), BreakDuration: TimeSpan.FromSeconds(10));

    // Never answers, and counts what it was asked.
    private sealed class Silent : ISnmpExchange
    {
        public int Attempts;

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Attempts);
            throw new SnmpUnreachableException($"'{target}' did not answer");
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static SnmpTarget Target(int retries = 0) => new() { Name = "core-1", EndPoint = Device, Retries = retries };

    private static readonly FathomTargetResilience Breaking = new(Breaker);

    private static async Task FailAsync(ISnmpChannel channel)
        => await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetAsync(SysUpTime).ToListAsync());

    [Fact]
    public async Task Every_channel_to_a_target_shares_its_breaker()
    {
        var wire = new Silent();
        await using var engine = new SnmpEngine(wire, time: new FakeTimeProvider());

        await using ISnmpChannel first = engine.CreateChannel(Target(), Breaking);
        await FailAsync(first);
        await FailAsync(first);
        Assert.Equal(FathomCircuit.Open, Circuit(first));

        // A channel minted afterwards -- another caller, or the target recomposed on a reload -- reads the same breaker,
        // so it leaves the silent device alone instead of starting the count again.
        await using ISnmpChannel second = engine.CreateChannel(Target(), Breaking);
        Assert.Equal(FathomCircuit.Open, Circuit(second));
        SnmpUnreachableException refused = await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await second.GetAsync(SysUpTime).ToListAsync());
        Assert.Equal(SnmpUnreachableReason.CircuitOpen, refused.Reason);
        Assert.Equal(2, wire.Attempts);
    }

    [Fact]
    public async Task A_target_keeps_its_pipeline_until_its_resilience_words_change()
    {
        await using var engine = new SnmpEngine(new Silent(), time: new FakeTimeProvider());
        SnmpTarget target = Target();
        await using ISnmpChannel opened = engine.CreateChannel(target, Breaking);
        await FailAsync(opened);
        await FailAsync(opened);

        // Learning about the device -- its identity, a tag -- is not new words: the same breaker, still open.
        SnmpTarget identified = target with
        {
            Tags = target.Tags.Add("site", "hq"),
            Identity = new SnmpDeviceIdentity(Oid.Parse("1.3.6.1.4.1.99999.1"), "router", null, 99999, null, [], []),
        };
        Assert.Equal(FathomCircuit.Open, Circuit(engine.CreateChannel(identified, Breaking)));

        // New words, or another target, are another pipeline, built from them.
        Assert.Equal(FathomCircuit.Closed, Circuit(engine.CreateChannel(target with { Retries = 1 }, Breaking)));
        Assert.Equal(FathomCircuit.Closed, Circuit(engine.CreateChannel(target, Breaking with { Deadline = TimeSpan.FromSeconds(9) })));
        Assert.Equal(FathomCircuit.Closed, Circuit(engine.CreateChannel(target with { Name = "core-2" }, Breaking)));
        Assert.Equal(FathomCircuit.None, Circuit(engine.CreateChannel(Target())));          // no words, no pipeline
    }

    [Theory]
    [InlineData(250)]
    [InlineData(4000)]
    public async Task Changing_a_devices_words_costs_the_same_however_many_devices_there_are(int devices)
    {
        await using var engine = new SnmpEngine(new Silent(), time: new FakeTimeProvider());
        SnmpTarget[] targets = [.. Enumerable.Range(0, devices).Select(i => Target() with { Name = $"t{i}" })];
        foreach (SnmpTarget target in targets) engine.CreateChannel(target, Breaking);

        // A reload that reshapes every device does this for each: it used to look through every device's pipeline for the
        // one to let go, some 50 bytes each, so the reload cost the square of the devices. Counted in bytes on this thread
        // and not in time, so a busy machine says the same.
        long before = GC.GetAllocatedBytesForCurrentThread();
        foreach (SnmpTarget target in targets) engine.CreateChannel(target with { Retries = 1 }, Breaking);
        long each = (GC.GetAllocatedBytesForCurrentThread() - before) / devices;

        Assert.InRange(each, 1, 32 * 1024);
    }

    private static FathomCircuit Circuit(ISnmpChannel channel) => ((IFathomCircuit)channel).Circuit;

    [Fact]
    public async Task The_dispatcher_picks_the_channel_by_version()
    {
        await using var engine = new SnmpEngine(new Silent());

        Assert.IsType<SnmpChannel>(engine.CreateChannel(Target() with { Version = SnmpVersion.V1 }));
        Assert.IsType<SnmpChannel>(engine.CreateChannel(Target() with { Version = SnmpVersion.V2c }));
        Assert.IsType<V3SnmpChannel>(engine.CreateChannel(Target() with { Version = SnmpVersion.V3, User = new UsmUser { UserName = "ops" } }));
    }

    [Fact]
    public async Task An_engine_has_one_identity_minted_once_or_the_one_it_was_given()
    {
        await using var minted = new SnmpEngine(new Silent());
        Assert.Same(minted.Identity, minted.Identity);

        SnmpEngineIdentity durable = SnmpEngineIdentity.Create(99999);
        await using var given = new SnmpEngine(new Silent(), identity: durable);
        Assert.Same(durable, given.Identity);
    }

    [Fact]
    public async Task The_container_has_one_engine_over_its_one_exchange_and_cache()
    {
        SnmpEngineIdentity durable = SnmpEngineIdentity.Create(99999);
        await using ServiceProvider provider = new ServiceCollection().AddSingleton(durable).AddFathom().BuildServiceProvider();

        SnmpEngine engine = provider.GetRequiredService<SnmpEngine>();
        Assert.Same(provider.GetRequiredService<ISnmpExchange>(), engine.Exchange);
        Assert.Same(provider.GetRequiredService<UsmEngineCache>(), engine.Peers);
        Assert.Same(durable, engine.Identity);
    }
}
