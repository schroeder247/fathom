// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Retry;
using Polly.Telemetry;
using Polly.Timeout;

namespace Fathom;

/// <summary>
/// <b>The exchange, made resilient for one target.</b> A decorator over <see cref="ISnmpExchange"/> holding one
/// Polly pipeline — the framework's retry is RFC 3413 §3's retransmit loop (the same bytes, the same request id,
/// re-sent when the target does not answer), the circuit breaker stops asking a device that has stopped
/// answering, and the deadline bounds the whole exchange, retransmits included. It sits beneath the channels and
/// above the sockets, so every kind of conversation — v2c or v3, a read, a walk's page, a set — is one execution,
/// and the words that shape it are the target's.
/// </summary>
/// <remarks>
/// Polly's own faults are translated on the way out: an open circuit and a passed deadline are both "this target
/// is not answering", which is what every caller in this SDK filters on (<see cref="SnmpUnreachableException"/>),
/// each naming the target and saying which it was (<see cref="SnmpUnreachableException.Reason"/>).
/// </remarks>
public sealed class ResilientSnmpExchange(ISnmpExchange inner, ResiliencePipeline pipeline, CircuitBreakerStateProvider? circuit = null) : ISnmpExchange, ISnmpVettedExchange, IFathomCircuit, ISnmpTransport
{
    string? ISnmpTransport.Transport => (inner as ISnmpTransport)?.Transport;

    /// <inheritdoc/>
    public FathomCircuit Circuit => circuit is null ? FathomCircuit.None : circuit.CircuitState switch
    {
        CircuitState.Closed => FathomCircuit.Closed,
        CircuitState.Open => FathomCircuit.Open,
        CircuitState.HalfOpen => FathomCircuit.HalfOpen,
        CircuitState.Isolated => FathomCircuit.Isolated,
        _ => FathomCircuit.None,
    };

    /// <inheritdoc/>
    public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        => ExchangeAsync(request, requestId, target, timeout, vet: null, renew: null, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Every attempt is judged, a retransmit's included: the pipeline wraps the judged exchange, so a datagram
    /// refused in one attempt costs that attempt nothing but the time it took to refuse.
    /// </remarks>
    ValueTask<ReadOnlyMemory<byte>> ISnmpVettedExchange.ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, Func<ReadOnlyMemory<byte>, bool> vet, CancellationToken cancellationToken)
        => ExchangeAsync(request, requestId, target, timeout, vet ?? throw new ArgumentNullException(nameof(vet)), renew: null, cancellationToken);

    // Keep retry, breaker and timeout policy here. The v3 originator alone can stamp and encode
    // a new envelope while retaining the same scoped request (RFC 3412 §6.2).
    internal async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, Func<ReadOnlyMemory<byte>, bool>? vet,
        Func<(ReadOnlyMemory<byte> Request, int Id)>? renew, CancellationToken cancellationToken)
    {
        var attempts = new System.Runtime.CompilerServices.StrongBox<int>();
        try
        {
            return await pipeline.ExecuteAsync(
                static (state, ct) =>
                {
                    var (bytes, id) = state.Attempts.Value++ > 0 && state.Renew is not null
                        ? state.Renew()
                        : (state.Request, state.RequestId);
                    return state.Vet is null
                        ? state.Inner.ExchangeAsync(bytes, id, state.Target, state.Timeout, ct)
                        : state.Inner.ExchangeAsync(bytes, id, state.Target, state.Timeout, state.Vet, ct);
                },
                (Inner: inner, Request: request, RequestId: requestId, Target: target, Timeout: timeout, Vet: vet, Renew: renew, Attempts: attempts),
                cancellationToken).ConfigureAwait(false);
        }
        catch (SnmpUnreachableException silent) when (attempts.Value > 1 && silent.Reason == SnmpUnreachableReason.NoAnswer)
        {
            // The last attempt's own words were "did not answer within 1s", read three seconds after the
            // first ask: true of the attempt and wrong about the wait. Once the retransmits are spent, the
            // failure says the whole of it (L6).
            throw new SnmpUnreachableException(
                SnmpUnreachableReason.NoAnswer,
                target,
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"'{target}' did not answer within {(timeout * attempts.Value).TotalSeconds:0.##}s ({attempts.Value} attempts of {timeout.TotalSeconds:0.##}s)"),
                silent);
        }
        catch (BrokenCircuitException open)
        {
            throw new SnmpUnreachableException(SnmpUnreachableReason.CircuitOpen, target, innerException: open);
        }
        catch (RateLimiterRejectedException refused)
        {
            throw new SnmpOverloadedException($"'{target}' refused the exchange: its limits are full", refused);
        }
        catch (TimeoutRejectedException deadline)
        {
            throw new SnmpUnreachableException(SnmpUnreachableReason.DeadlineExceeded, target, innerException: deadline);
        }
    }

    /// <inheritdoc/>
    public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
        => inner.SendAsync(datagram, target, cancellationToken);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;                            // the exchange is shared; the factory owns it
}

/// <summary>
/// <b>The pipeline a target's words describe.</b> Built per channel from the builder the framework registers
/// (telemetry on the host's logging and meter, the host's clock), so a recomposed target — new words — gets
/// a new channel and with it a new pipeline, and nothing has to be told to reload.
/// </summary>
public static class FathomResilience
{
    /// <summary>The pipeline for a target's words, on the framework's builder.</summary>
    /// <param name="builder">The builder, as the host configured it; a bare one when there is no host.</param>
    /// <param name="target">Whose retransmit count shapes it, and whose endpoint the limits are kept for.</param>
    /// <param name="resilience">The target's resilience words: its breaker, deadline, limits and named pipelines.</param>
    /// <param name="logger">Where retransmits are said, under the target's wire category.</param>
    /// <param name="metrics">Where retransmits are counted; nothing when the host has no meter.</param>
    /// <param name="circuit">Where the breaker's state can be read at any time; nothing when nobody will ask.</param>
    /// <param name="limits">The container's limits, shared by every channel to a target; this pipeline's own when <see langword="null"/>.</param>
    /// <param name="named">The resilience pipelines the words name (<see cref="FathomTargetResilience.Pipelines"/>), resolved, outermost first.</param>
    public static ResiliencePipeline For(ResiliencePipelineBuilder builder, SnmpTarget target, FathomTargetResilience? resilience = null, ILogger? logger = null, FathomMetrics? metrics = null, CircuitBreakerStateProvider? circuit = null, FathomRateLimits? limits = null, IReadOnlyList<FathomResilienceOptions>? named = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(target);
        named ??= [];
        foreach (FathomResilienceOptions pipeline in named) Configure(builder, pipeline);
        Configure(builder, target, resilience ?? FathomTargetResilience.None, logger ?? NullLogger.Instance, metrics, circuit, limits, Said.Of(named));
        return builder.Build();
    }

    /// <summary>The name every pipeline Fathom builds carries in Polly's telemetry; its instance is the target's name.</summary>
    public const string PipelineName = "fathom";

    /// <summary>
    /// <paramref name="builder"/>, named for <paramref name="target"/>: Polly's telemetry then says
    /// <c>fathom/core-1/retransmit</c> where it said <c>(null)/(null)/retransmit</c> (beta DEV-005).
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="target">Whose pipeline it builds.</param>
    public static ResiliencePipelineBuilder Named(ResiliencePipelineBuilder builder, SnmpTarget target)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(target);
        builder.Name = PipelineName;
        builder.InstanceName = target.Name;
        return builder;
    }

    /// <summary>
    /// How loud Polly's telemetry is about a Fathom pipeline (<c>TelemetryOptions.SeverityProvider</c>): every attempt and
    /// every pipeline run, a retry and the breaker's turns are Debug, since Fathom says each failure under its own event
    /// ids, naming the target (1006, 1002, 1311-1313). Another pipeline in the host keeps Polly's own severities.
    /// </summary>
    /// <param name="arguments">The event, and the pipeline it came from.</param>
    public static ResilienceEventSeverity Severity(SeverityProviderArguments arguments)
        => arguments.Source.PipelineName == PipelineName && arguments.Event.EventName is
            "ExecutionAttempt" or "PipelineExecuting" or "PipelineExecuted" or "OnRetry" or "OnCircuitOpened" or "OnCircuitClosed" or "OnCircuitHalfOpened"
            ? ResilienceEventSeverity.Debug
            : arguments.Event.Severity;

    /// <summary>Whether a target's retransmits, or its resilience words, ask for anything the bare exchange does not do.</summary>
    /// <param name="target">The target.</param>
    /// <param name="resilience">Its resilience words.</param>
    public static bool Wanted(SnmpTarget target, FathomTargetResilience? resilience = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Retries > 0 || resilience is { IsEmpty: false };
    }

    /// <summary>
    /// The pipelines a target names, looked up in the configuration's <c>Resilience</c> section; a name it does not
    /// declare is refused, which the configuration's validator already did at start for a name in a file.
    /// </summary>
    /// <param name="target">Whose pipelines.</param>
    /// <param name="resilience">The target's resilience words, which name them.</param>
    /// <param name="declared">The configuration's <c>Resilience</c> section.</param>
    public static IReadOnlyList<FathomResilienceOptions> Named(SnmpTarget target, FathomTargetResilience? resilience, IDictionary<string, FathomResilienceOptions> declared)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(declared);
        return [.. (resilience?.Pipelines ?? []).Select(name => declared.TryGetValue(name, out FathomResilienceOptions? pipeline)
            ? pipeline
            : throw new InvalidOperationException($"target '{target.Name}' names resilience '{name}', which the config does not declare"))];
    }

    /// <summary>
    /// Whether a strategy of each kind was stated by a named pipeline: such a strategy takes the place of the target's
    /// word of the same kind, so an exchange is never retried by both.
    /// </summary>
    private readonly record struct Said(bool Timeout, bool Limits, bool Breaker, bool Retry)
    {
        public static Said Of(IReadOnlyList<FathomResilienceOptions> named) => new(
            named.Any(static p => p.Timeout is not null), named.Any(static p => p.RateLimiter is not null),
            named.Any(static p => p.CircuitBreaker is not null), named.Any(static p => p.Retry is not null));
    }

    // One named pipeline, in the order every pipeline is: the timeout bounds everything beneath it, then the limiter,
    // the breaker and the retry, then what only code can say. Polly's options go to Polly's builder as they were bound.
    private static void Configure(ResiliencePipelineBuilder builder, FathomResilienceOptions pipeline)
    {
        if (pipeline.Timeout is { } timeout) builder.AddTimeout(timeout);
        if (pipeline.RateLimiter is { } limiter) builder.AddRateLimiter(limiter);
        if (pipeline.CircuitBreaker is { } breaker) builder.AddCircuitBreaker(breaker);
        if (pipeline.Retry is { } retry) builder.AddRetry(retry);
        pipeline.Strategies?.Invoke(builder);
    }

    // Outermost first: the deadline bounds everything beneath it; the breaker decides whether to ask at all;
    // the retry re-sends. A retransmit that the breaker then refuses is the breaker's decision, not a retry's.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "a pipeline's own limits live as long as the pipeline, which the channel holds")]
    private static void Configure(ResiliencePipelineBuilder builder, SnmpTarget target, FathomTargetResilience words, ILogger logger, FathomMetrics? metrics, CircuitBreakerStateProvider? circuit, FathomRateLimits? limits, Said named)
    {
        if (words.Deadline is { } deadline && !named.Timeout)
            builder.AddTimeout(new TimeoutStrategyOptions { Timeout = deadline, Name = "deadline" });

        // Inside the deadline, so a wait for a turn counts against it: an agent that chokes on parallel PDUs
        // is given them one (or a few) at a time, one that chokes on a burst is asked so many a second, the
        // rest queued oldest first, never refused -- and the permits are the target's, shared by every channel.
        if ((words.InFlight is not null || words.Rate is not null) && !named.Limits)
        {
            FathomRateLimits shared = limits ?? new FathomRateLimits();
            builder.AddRateLimiter(new RateLimiterStrategyOptions
            {
                Name = "limits",
                RateLimiter = arguments => shared.AcquireAsync(target, words, arguments.Context.CancellationToken),
            });
        }

        if (words.Breaker is { } breaker && !named.Breaker)
        {
            builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                Name = "breaker",
                StateProvider = circuit,
                ShouldHandle = new PredicateBuilder().Handle<SnmpUnreachableException>(),
                FailureRatio = breaker.FailureRatio,
                MinimumThroughput = breaker.MinimumThroughput,
                SamplingDuration = breaker.SamplingDuration,
                BreakDuration = breaker.BreakDuration,
                // Said under Fathom's own ids, naming the target: Polly's own lines say neither (beta PERF-004).
                OnOpened = arguments =>
                {
                    ExchangeLog.CircuitOpened(logger, target.Name, arguments.BreakDuration.TotalSeconds);
                    return default;
                },
                OnHalfOpened = _ =>
                {
                    ExchangeLog.CircuitHalfOpened(logger, target.Name);
                    return default;
                },
                OnClosed = _ =>
                {
                    ExchangeLog.CircuitClosed(logger, target.Name);
                    return default;
                },
            });
        }

        if (target.Retries > 0 && !named.Retry)
        {
            builder.AddRetry(new RetryStrategyOptions
            {
                Name = "retransmit",
                ShouldHandle = new PredicateBuilder().Handle<SnmpUnreachableException>(),
                MaxRetryAttempts = target.Retries,
                Delay = TimeSpan.Zero,                                                   // RFC 3413 §3: again, at once, the same bytes
                BackoffType = DelayBackoffType.Constant,
                OnRetry = arguments =>
                {
                    ExchangeLog.Retransmitting(logger, target.ResolvedEndPoint, arguments.AttemptNumber + 1, target.Retries);
                    // The callback runs where the operation is waiting, so the event lands on its span.
                    SnmpClientTelemetry.Retransmitted(metrics, target, arguments.AttemptNumber + 1);
                    return default;
                },
            });
        }
    }
}

/// <summary>
/// <b>The breaker's state on a wire</b>, as a layer above reads it: closed and asking, open and leaving the
/// device alone, half-open and probing, isolated by hand, or none because the target has no breaker word.
/// </summary>
public enum FathomCircuit
{
    /// <summary>No breaker on this wire.</summary>
    None,

    /// <summary>Asking the device as usual.</summary>
    Closed,

    /// <summary>The device stopped answering and is left alone until the break passes.</summary>
    Open,

    /// <summary>The break passed; one probe is allowed through.</summary>
    HalfOpen,

    /// <summary>Held open by hand.</summary>
    Isolated,
}

/// <summary>
/// What carries a breaker's state upward: the resilient exchange has it, a channel forwards its exchange's,
/// a decorator forwards its inner's, and a target node answers for its channel. A capability, not a member
/// of <see cref="ISnmpChannel"/>, so a channel without a breaker owes nothing.
/// </summary>
public interface IFathomCircuit
{
    /// <summary>The breaker's state right now.</summary>
    FathomCircuit Circuit { get; }
}
