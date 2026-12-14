// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Polly;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Retry;
using Polly.Timeout;

namespace Fathom;

/// <summary>
/// <b>A resilience pipeline, by name: what Polly means by a policy.</b> Declared once under <c>Resilience</c> and in
/// force wherever it is assigned (<c>Resilience: [fragile]</c> on an environment, a scope, a target or a policy's
/// <c>Set</c>), the nearest level that names any winning, as every reach word does. Every exchange with a target
/// it is in force at is made through it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Polly's own options, not a copy of them.</b> Each strategy is the options type Polly binds from configuration,
/// so a file spells its keys exactly as Polly's documentation does (<c>Retry: { MaxRetryAttempts: 3, BackoffType:
/// Exponential }</c>) and nothing is mapped in between. What only code can say (a <c>ShouldHandle</c> predicate, an
/// <c>OnRetry</c> callback, a hedging strategy) is said through <see cref="FathomConfigurationExtensions.Strategies(FathomResilienceOptions, Action{ResiliencePipelineBuilder})"/>,
/// on Polly's own builder.
/// </para>
/// <para>
/// A strategy stated here takes the place of the reach word of the same kind: <see cref="Retry"/> of <c>Retries</c>,
/// <see cref="Timeout"/> of <c>Deadline</c>, <see cref="CircuitBreaker"/> of <c>Breaker</c>, <see cref="RateLimiter"/>
/// of <c>InFlight</c> and <c>Rate</c>. A word this pipeline says nothing about still shapes the exchange as before.
/// The pipelines wrap the exchange in the order they are named, the first outermost; within one, the timeout bounds
/// everything beneath it, then the limiter, the breaker and the retry, then the code's strategies.
/// </para>
/// </remarks>
[OptionsSection("resilience", FathomOptionsCardinality.Named, Order = 35)]
public sealed class FathomResilienceOptions : IFathomNamedOptions
{
    /// <summary>Re-send when the device does not answer: Polly's retry, in its own words.</summary>
    public RetryStrategyOptions? Retry { get; set; }

    /// <summary>The most a whole exchange may take, retries included: Polly's timeout.</summary>
    public TimeoutStrategyOptions? Timeout { get; set; }

    /// <summary>Stop asking a device that has stopped answering, for a while: Polly's circuit breaker.</summary>
    public CircuitBreakerStrategyOptions? CircuitBreaker { get; set; }

    /// <summary>How many exchanges may be outstanding at once, the rest queued: Polly's rate limiter.</summary>
    public RateLimiterStrategyOptions? RateLimiter { get; set; }

    // What only code can say, on Polly's own builder: the counterpart of a file's keys, applied after them.
    internal Action<ResiliencePipelineBuilder>? Strategies { get; set; }

    /// <summary>Whether this pipeline states anything at all.</summary>
    internal bool Empty => Retry is null && Timeout is null && CircuitBreaker is null && RateLimiter is null && Strategies is null;
}
