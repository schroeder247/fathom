// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Polly;
using Polly.Retry;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Resilience pipelines, by name.</b> What Polly calls a policy is declared once under <c>Resilience</c>, in
/// Polly's own options, and assigned by name at any level of the tree; the nearest level that names any wins, as
/// every reach word does, and the effective settings say which level that was. A strategy a pipeline states takes
/// the place of the reach word of the same kind; one it does not state leaves that word in force.
/// </summary>
public sealed class ResiliencePipelineTests
{
    private static readonly IPEndPoint Device = new(IPAddress.Loopback, 16101);

    private static IConfigurationRoot Json(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();

    /// <summary>An exchange that never answers, and counts the asks.</summary>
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

    /// <summary>A file spells each strategy's keys as Polly's own documentation does; nothing is mapped between.</summary>
    [Fact]
    public async Task A_file_binds_Pollys_own_options()
    {
        await using FathomContext context = FathomContext.From(Json("""
            { "Fathom": {
                "Resilience": { "fragile": {
                    "Retry": { "MaxRetryAttempts": 5, "BackoffType": "Exponential", "Delay": "00:00:00.200" },
                    "Timeout": { "Timeout": "00:00:09" } } },
                "Environments": { "lab": { "Resilience": [ "fragile" ], "Targets": { "core-1": { "Address": "10.0.0.1" } } } } } }
            """));

        FathomResilienceOptions fragile = context.Options.Resilience["FRAGILE"];

        Assert.Equal((5, DelayBackoffType.Exponential, TimeSpan.FromMilliseconds(200)), (fragile.Retry!.MaxRetryAttempts, fragile.Retry.BackoffType, fragile.Retry.Delay));
        Assert.Equal(TimeSpan.FromSeconds(9), fragile.Timeout!.Timeout);
        Assert.Null(fragile.CircuitBreaker);
    }

    /// <summary>The nearest level that names a pipeline wins, and the effective settings say which level it was.</summary>
    [Fact]
    public async Task The_nearest_level_that_names_a_pipeline_wins_and_says_so()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Resilience("steady", r => r.Retry = new() { MaxRetryAttempts = 1 })
            .Resilience("fragile", r => r.Retry = new() { MaxRetryAttempts = 6 })
            .Environment("lab", lab => lab.WithResilience("steady")
                .Target("core-1", "10.0.0.1")
                .Scope("dc-a/rack-4", rack => rack.WithResilience("fragile").Target("edge-1", "10.0.4.1"))));

        Dictionary<string, FathomEffectiveSetting> core = context.GetEffectiveSettings("core-1").ToDictionary(s => s.Setting, StringComparer.Ordinal);
        Dictionary<string, FathomEffectiveSetting> edge = context.GetEffectiveSettings("edge-1").ToDictionary(s => s.Setting, StringComparer.Ordinal);

        Assert.Equal(("steady", "environment lab"), (core["Resilience"].Value, core["Resilience"].Origin));
        Assert.Equal(("fragile", "scope lab/dc-a/rack-4"), (edge["Resilience"].Value, edge["Resilience"].Origin));
    }

    /// <summary>A policy's <c>Set</c> can name a pipeline too, and is named as the origin.</summary>
    [Fact]
    public async Task A_policy_can_assign_a_pipeline()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Resilience("fragile", r => r.Retry = new() { MaxRetryAttempts = 6 })
            .Environment("lab", lab => lab.Assign("edges").Target("core-1", "10.0.0.1", row => row.WithTags("role=edge")))
            .Policy("edges", p => p.Where("Tag(\"role\") == \"edge\"").Modify(set => set.WithResilience("fragile"))));

        FathomEffectiveSetting resilience = context.GetEffectiveSettings("core-1").Single(s => s.Setting == "Resilience");

        Assert.Equal(("fragile", "policy edges"), (resilience.Value, resilience.Origin));
    }

    /// <summary>A pipeline's retry takes the place of the <c>Retries</c> word: the device is asked as often as it says.</summary>
    [Fact]
    public async Task A_named_retry_takes_the_place_of_the_retries_word()
    {
        var wire = new Silent();
        SnmpTarget target = new() { Name = "core-1", EndPoint = Device, Retries = 4 };
        FathomResilienceOptions once = new() { Retry = new RetryStrategyOptions { MaxRetryAttempts = 1, Delay = TimeSpan.Zero } };
        ResiliencePipeline pipeline = FathomResilience.For(new ResiliencePipelineBuilder(), target, new FathomTargetResilience { Pipelines = ["once"] }, named: [once]);
        ResilientSnmpExchange exchange = new(wire, pipeline, null);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 7, Device, TimeSpan.FromSeconds(1)));

        Assert.Equal(2, wire.Attempts);                                                    // the ask and the pipeline's one retry, not four
    }

    /// <summary>What only code can say goes on Polly's own builder; called twice, both are applied.</summary>
    [Fact]
    public async Task Strategies_in_code_are_applied_on_Pollys_builder()
    {
        var wire = new Silent();
        FathomResilienceOptions twice = new FathomResilienceOptions()
            .Strategies(b => b.AddRetry(new() { MaxRetryAttempts = 1, Delay = TimeSpan.Zero }))
            .Strategies(b => b.AddRetry(new() { MaxRetryAttempts = 1, Delay = TimeSpan.Zero }));
        SnmpTarget target = new() { Name = "core-1", EndPoint = Device, Retries = 0 };
        ResilientSnmpExchange exchange = new(wire, FathomResilience.For(new ResiliencePipelineBuilder(), target, new FathomTargetResilience { Pipelines = ["twice"] }, named: [twice]), null);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 7, Device, TimeSpan.FromSeconds(1)));

        Assert.Equal(4, wire.Attempts);                                                    // two retries of one, nested
    }

    /// <summary>Strategies in code cannot cross a dictionary, so a context read from one refuses them by name.</summary>
    [Fact]
    public void Strategies_in_code_are_refused_by_a_context_read_as_a_configuration()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(new FathomConfiguration()
            .Resilience("hedged", r => r.Strategies(b => b.AddRetry(new())))));

        Assert.StartsWith("Fathom:Resilience:hedged:", refused.Message, StringComparison.Ordinal);
        Assert.Contains("AddFathom", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A name nobody declared is refused where it is written, naming the ones that are.</summary>
    [Fact]
    public void An_undeclared_pipeline_is_refused_where_it_is_named()
    {
        Exception refused = Assert.ThrowsAny<Exception>(() => FathomContext.From(new FathomConfiguration()
            .Resilience("steady", r => r.Retry = new())
            .Environment("lab", lab => lab.Scope("dc-a", dc => dc.WithResilience("fragile")))));

        Assert.Contains("'fragile'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Scopes:dc-a", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A pipeline that states nothing is refused: naming it would change nothing.</summary>
    [Fact]
    public void An_empty_pipeline_is_refused()
    {
        Exception refused = Assert.ThrowsAny<Exception>(() => FathomContext.From(Json("""{ "Fathom": { "Resilience": { "nothing": { "Retry": null } } } }""")));

        Assert.Contains("Fathom:Resilience:nothing", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Polly's own validation speaks for its options, at the key that broke it.</summary>
    [Fact]
    public void Pollys_validation_is_reported_at_the_key()
    {
        Exception refused = Assert.ThrowsAny<Exception>(() => FathomContext.From(new FathomConfiguration()
            .Resilience("bad", r => r.Retry = new() { MaxRetryAttempts = -1 })));

        Assert.Contains("Fathom:Resilience:bad:Retry", refused.Message, StringComparison.Ordinal);
        Assert.Contains("MaxRetryAttempts", refused.Message, StringComparison.Ordinal);
    }
}
