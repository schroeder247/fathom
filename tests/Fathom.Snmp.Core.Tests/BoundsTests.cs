// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
        var target = new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Loopback, 161), Retries = 0, InFlight = 2 };
        var exchange = new ResilientSnmpExchange(wire, FathomResilience.For(new Polly.ResiliencePipelineBuilder(), target));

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
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab.WithInFlight(4)
            .Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1").Target("core-2", "10.0.0.2", t => t.WithChannel(c => c.InFlight = 1))));

        SnmpTarget[] targets = [.. FathomConfiguration.Targets(configuration)];

        Assert.Equal(4, targets[0].InFlight);
        Assert.Equal(1, targets[1].InFlight);
    }

    [Fact]
    public async Task The_substrate_is_sized_by_the_configurations_exchange_words()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Exchange:Sockets"] = "3",
            ["Fathom:Exchange:Queue"] = "7",
        }).Build();
        await using ServiceProvider services = new ServiceCollection().AddFathom(configuration.GetSection("Fathom")).BuildServiceProvider();

        var exchange = Assert.IsType<UdpSnmpExchange>(services.GetRequiredService<ISnmpExchange>());

        Assert.Equal(3, exchange.Sockets);
    }

    /// <summary>RFC 3414 has no priv-without-auth level; the refusal names the user and where in the configuration it is.</summary>
    [Fact]
    public void A_user_with_privacy_but_no_authentication_is_refused_where_it_is()
    {
        FathomConfiguration configuration = new FathomConfiguration().AddUser("ops", priv: PrivProtocol.Aes128, privPassword: "priv-pass-2026");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("Fathom:Security:Users:0", refused.Message, StringComparison.Ordinal);
        Assert.Contains("'ops'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Auth is None", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The bounds the schema states hold at start wherever a word is said: an environment's or a scope's Retries and Rate,
    /// a policy's Set, an agent's Concurrency, a profile's channel. Each was taken before and failed, if at all, on the
    /// first device it reached.
    /// </summary>
    [Theory]
    [InlineData("Fathom:Environments:lab:Retries", "17", "Fathom:Environments:lab:Retries must be between 0 and 16")]
    [InlineData("Fathom:Environments:lab:Scopes:dc-a:Rate", "2000000", "Fathom:Environments:lab:Scopes:dc-a:Rate must be at most 1000000")]
    [InlineData("Fathom:Policies:p:Set:Retries", "40", "Fathom:Policies:p:Set:Retries must be between 0 and 16")]
    [InlineData("Fathom:Policies:p:Set:InFlight", "0", "Fathom:Policies:p:Set:InFlight must be at least 1")]
    [InlineData("Fathom:Policies:p:Set:MaxRepetitions", "0", "Fathom:Policies:p:Set:MaxRepetitions must be at least 1")]
    [InlineData("Fathom:Policies:p:Set:Interval", "0", "Fathom:Policies:p:Set:Interval: 00:00:00 is not a cadence")]
    [InlineData("Fathom:Agents:sim:Concurrency", "0", "Fathom:Agents:sim:Concurrency must be between 1 and 4096")]
    [InlineData("Fathom:Channels:uplink:Channel:Port", "70000", "Fathom:Channels:uplink:Channel")]
    public void A_word_outside_its_bounds_is_refused_at_start_where_it_is(string key, string value, string said)
    {
        var keys = new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Address"] = "10.0.0.1",
            ["Fathom:Policies:p:Set:Timeout"] = "2s",
            ["Fathom:Agents:sim:Bind"] = "127.0.0.1:0",
            ["Fathom:Channels:uplink:Address"] = "10.0.0.9",
            [key] = value,
        };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() =>
            FathomConfiguration.Bind(new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(keys).Build().GetSection("Fathom")));

        Assert.Contains(said, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_exchange_or_channel_word_is_refused_where_it_is()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1", t => t.WithChannel(c => c.InFlight = 0))));
        configuration.Exchange = new SnmpExchangeOptions { Sockets = 0 };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("Fathom:Exchange", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Sockets", refused.Message, StringComparison.Ordinal);
        // The real configuration key, and the device named beside it rather than spliced into it: an operator
        // greps their configuration for `…:Targets:0`, which `Targets:0:core-1` is not.
        Assert.Contains("Fathom:Environments:lab:Scopes:dc-a:Targets:0 (core-1):Channel", refused.Message, StringComparison.Ordinal);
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
