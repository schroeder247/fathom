// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Bounds the extensions carry:</b> a target's in-flight word as the framework's concurrency limiter, the
/// substrate sized from the configuration, the engine cache that forgets a target it has not spoken to, and the
/// generated leaf validators saying where a bad word is.
/// </summary>
public sealed class BoundsTests
{
    private sealed class Counting : ISnmpExchange
    {
        private int _inFlight;

        public int Peak;

        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            int now = Interlocked.Increment(ref _inFlight);
            int peak;
            do { peak = Volatile.Read(ref Peak); } while (now > peak && Interlocked.CompareExchange(ref Peak, now, peak) != peak);
            await Task.Delay(20, cancellationToken);
            Interlocked.Decrement(ref _inFlight);
            return new byte[] { 0x30, 0x00 };
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_targets_in_flight_word_bounds_what_is_outstanding_and_queues_the_rest()
    {
        var wire = new Counting();
        var target = new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Loopback, 161), Retries = 0 };
        var exchange = new ResilientSnmpExchange(wire, FathomResilience.For(new Polly.ResiliencePipelineBuilder(), target, new FathomTargetResilience(InFlight: 2)));

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => exchange.ExchangeAsync(new byte[] { 1 }, i, target.ResolvedEndPoint, TimeSpan.FromSeconds(1)).AsTask()));

        // Equal, not InRange(1, 2): a range that admits 1 cannot tell "the target's InFlight was honoured"
        // from "everything was serialised". Hard-coding the limiter's permit count to 1 left the whole Core
        // suite green, so this was the only assertion standing behind the InFlight word and it let that
        // through. Two concurrent exchanges is the word, and it is exactly two.
        Assert.Equal(2, wire.Peak);
    }

    [Fact]
    public void The_in_flight_word_cascades_like_the_others()
    {
        FathomConfig configuration = new FathomConfig().Environment("lab", lab => lab.WithInFlight(4)
            .Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1").Target("core-2", "10.0.0.2", t => t.WithChannel(c => c.InFlight = 1))));

        FathomTargetResilience[] words = [.. FathomConfig.Settled(configuration).Select(settled => settled.Resilience)];

        Assert.Equal(4, words[0].InFlight);
        Assert.Equal(1, words[1].InFlight);
    }

    [Fact]
    public async Task The_substrate_is_sized_by_the_configurations_exchange_words()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Exchange:Sockets"] = "3",
            ["Fathom:Exchange:Queue"] = "7",
        }).Build();
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddFakeLogging())
            .AddFathom(configuration.GetSection("Fathom")).BuildServiceProvider();

        // The set a container hands out follows the config (ExchangeInForceTests), so what it opened is what it says it opened.
        _ = services.GetRequiredService<ISnmpExchange>();

        FakeLogRecord opened = Assert.Single(services.GetFakeLogCollector().GetSnapshot(), record => record.Id.Id == 1059);
        Assert.Contains(opened.StructuredState!, word => word is { Key: "Sockets", Value: "3" });
    }

    /// <summary>RFC 3414 has no priv-without-auth level; the refusal names the user and where in the configuration it is.</summary>
    [Fact]
    public void A_user_with_privacy_but_no_authentication_is_refused_where_it_is()
    {
        FathomConfig configuration = new FathomConfig().AddUser("ops", priv: PrivProtocol.Aes128, privPassword: "priv-pass-2026");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfig.Bind((System.Collections.IDictionary)FathomConfig.ToDictionary(configuration)));

        Assert.Contains("Fathom:Security:Users:0", refused.Message, StringComparison.Ordinal);
        Assert.Contains("'ops'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Auth is None", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_exchange_or_channel_word_is_refused_where_it_is()
    {
        FathomConfig configuration = new FathomConfig()
            .Environment("lab", lab => lab.Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1", t => t.WithChannel(c => c.InFlight = 0))));
        configuration.Exchange = new SnmpExchangeOptions { Sockets = 0 };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfig.Bind((System.Collections.IDictionary)FathomConfig.ToDictionary(configuration)));

        Assert.Contains("Fathom:Exchange", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Sockets", refused.Message, StringComparison.Ordinal);
        // The real configuration key: a target is keyed by its name, so the path an operator greps for names the device.
        Assert.Contains("Fathom:Environments:lab:Scopes:dc-a:Targets:core-1:Channel", refused.Message, StringComparison.Ordinal);
        Assert.Contains("InFlight", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_engine_not_spoken_to_for_the_retention_is_forgotten()
    {
        var clock = new FakeTimeProvider();
        using var engines = new UsmEngineCache(clock, TimeSpan.FromMinutes(30));
        var endpoint = new IPEndPoint(IPAddress.Loopback, 161);
        int probes = 0;
        Task<EngineEntry> Probe()
        {
            probes++;
            return Task.FromResult(new EngineEntry(new byte[] { 0x80, 0x00 }, 1, 1, clock.GetTimestamp(), ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty));
        }

        await engines.GetOrDiscoverAsync(endpoint, null, Probe, CancellationToken.None);
        await engines.GetOrDiscoverAsync(endpoint, null, Probe, CancellationToken.None);
        Assert.Equal(1, probes);                                                           // discovered once
        Assert.Equal(1, engines.Count);

        clock.Advance(TimeSpan.FromMinutes(31));
        await engines.GetOrDiscoverAsync(endpoint, null, Probe, CancellationToken.None);
        Assert.Equal(2, probes);                                                           // forgotten, discovered again
    }
}
