// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Resilience at the exchange.</b> The framework's retry is RFC 3413 §3's retransmit — the same bytes,
/// the same request id, again — the circuit breaker leaves a device alone once it has stopped answering, and
/// the deadline bounds a whole exchange. All three are the target's words, and all three surface to a caller
/// as the one thing every caller filters on: the target is not answering.
/// </summary>
public sealed class ResilienceTests
{
    private static readonly IPEndPoint Device = new(IPAddress.Loopback, 16100);

    /// <summary>An exchange that does not answer a set number of times, and remembers every attempt.</summary>
    private sealed class Silent(int failures) : ISnmpExchange
    {
        private int _remaining = failures;

        public List<(int RequestId, byte[] Bytes)> Attempts { get; } = [];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Attempts.Add((requestId, request.ToArray()));
            return Interlocked.Decrement(ref _remaining) >= 0
                ? throw new SnmpUnreachableException($"'{target}' did not answer")
                : ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 0x30, 0x00 });
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static (SnmpTarget Target, FathomTargetResilience Words) Target(int retries = 2, FathomBreaker? breaker = null, TimeSpan? deadline = null)
        => (new() { Name = "core-1", EndPoint = Device, Retries = retries }, new(breaker, deadline));

    private static ResilientSnmpExchange Resilient(ISnmpExchange inner, (SnmpTarget Target, FathomTargetResilience Words) target, FakeTimeProvider? clock = null)
    {
        var circuit = target.Words.Breaker is null ? null : new Polly.CircuitBreaker.CircuitBreakerStateProvider();
        return new(inner, FathomResilience.For(new Polly.ResiliencePipelineBuilder { TimeProvider = clock ?? TimeProvider.System }, target.Target, target.Words, circuit: circuit), circuit);
    }

    [Fact]
    public async Task A_target_that_does_not_answer_is_asked_again_with_the_same_bytes_and_request_id()
    {
        var wire = new Silent(failures: 2);
        ResilientSnmpExchange exchange = Resilient(wire, Target(retries: 2));

        ReadOnlyMemory<byte> reply = await exchange.ExchangeAsync(new byte[] { 1, 2, 3 }, 42, Device, TimeSpan.FromSeconds(1));

        Assert.Equal(3, wire.Attempts.Count);                                              // the ask and two retransmits
        Assert.All(wire.Attempts, attempt => Assert.Equal(42, attempt.RequestId));
        Assert.All(wire.Attempts, attempt => Assert.Equal([1, 2, 3], attempt.Bytes));
        Assert.Equal(2, reply.Length);
    }

    [Fact]
    public async Task Retransmits_are_the_targets_word_and_then_the_target_is_unreachable()
    {
        var wire = new Silent(failures: 10);
        ResilientSnmpExchange exchange = Resilient(wire, Target(retries: 1));

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 7, Device, TimeSpan.FromSeconds(1)));

        Assert.Equal(2, wire.Attempts.Count);                                              // one ask, one retransmit, no more
    }

    /// <summary>
    /// <b>L6.</b> "did not answer within 1s" arrived after three seconds: the message was the last attempt's.
    /// Once the target's retransmits are spent, the failure says the whole wait and how many asks it was.
    /// </summary>
    [Fact]
    public async Task An_unanswered_exchange_says_the_whole_wait_and_the_attempts()
    {
        ResilientSnmpExchange exchange = Resilient(new Silent(failures: 10), Target(retries: 2));

        SnmpUnreachableException failed = await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 7, Device, TimeSpan.FromSeconds(1)));

        Assert.Equal($"'{Device}' did not answer within 3s (3 attempts of 1s)", failed.Message);
    }

    /// <summary>
    /// Whichever way a target is unreachable — silence past the retransmits, an open circuit, a passed deadline
    /// — the failure names the target and says which, so a caller branches on a value rather than on nulls.
    /// </summary>
    [Fact]
    public async Task Spent_retransmits_name_the_target_and_say_no_answer()
    {
        ResilientSnmpExchange exchange = Resilient(new Silent(failures: 10), Target(retries: 2));

        SnmpUnreachableException failed = await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 7, Device, TimeSpan.FromSeconds(1)));

        Assert.Equal(Device, failed.EndPoint);
        Assert.Equal(SnmpUnreachableReason.NoAnswer, failed.Reason);
    }

    /// <summary>
    /// A send the host refuses is retransmitted and, once the retransmits are spent, still says what it was:
    /// the last attempt's own failure, never rewritten as a silence that did not happen.
    /// </summary>
    [Fact]
    public async Task A_send_the_host_refuses_is_retransmitted_like_silence_and_keeps_its_reason()
    {
        var wire = new Unroutable();
        ResilientSnmpExchange exchange = Resilient(wire, Target(retries: 2));

        SnmpUnreachableException failed = await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 7, Device, TimeSpan.FromSeconds(1)));

        Assert.Equal(3, wire.Attempts);
        Assert.Equal(SnmpUnreachableReason.SendFailed, failed.Reason);
        Assert.Equal(Device, failed.EndPoint);
    }

    /// <summary>An exchange whose host has no route to anything: every send is refused before it leaves.</summary>
    private sealed class Unroutable : ISnmpExchange
    {
        public int Attempts { get; private set; }

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Attempts++;
            throw new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, target, innerException: new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.NetworkUnreachable));
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Once enough of a window's exchanges fail, the device is left alone: refused at once, without a datagram, until the break passes.</summary>
    [Fact]
    public async Task A_device_that_stopped_answering_is_left_alone_until_the_break_passes()
    {
        var clock = new FakeTimeProvider();
        var wire = new Silent(failures: 4);
        var breaker = new FathomBreaker(FailureRatio: 0.5, MinimumThroughput: 2, SamplingDuration: TimeSpan.FromSeconds(30), BreakDuration: TimeSpan.FromSeconds(10));
        ResilientSnmpExchange exchange = Resilient(wire, Target(retries: 0, breaker: breaker), clock);
        Assert.Equal(FathomCircuit.Closed, exchange.Circuit);                                // readable before anything happened

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 1, Device, TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 2, Device, TimeSpan.FromSeconds(1)));
        Assert.Equal(2, wire.Attempts.Count);

        // The circuit is open: refused without asking, and the refusal names the endpoint.
        Assert.Equal(FathomCircuit.Open, exchange.Circuit);                                  // and the state says why
        SnmpUnreachableException refused = await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 3, Device, TimeSpan.FromSeconds(1)));
        Assert.Equal(Device, refused.EndPoint);
        Assert.Equal(SnmpUnreachableReason.CircuitOpen, refused.Reason);
        Assert.Equal(2, wire.Attempts.Count);                                              // no datagram left

        // After the break, one probe goes through -- and the device answers now.
        clock.Advance(TimeSpan.FromSeconds(11));
        wire.Attempts.Clear();
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, 4, Device, TimeSpan.FromSeconds(1)));   // the probe: still silent (3rd failure)
        Assert.Single(wire.Attempts);
    }

    /// <summary>
    /// <b>1311, 1312, 1313.</b> The breaker's turns are said under Fathom's ids, naming the target (beta PERF-004): open at
    /// Warning with the break, half-open and closed at Information.
    /// </summary>
    [Fact]
    public async Task The_breakers_turns_are_said_naming_the_target()
    {
        var clock = new FakeTimeProvider();
        var provider = new Microsoft.Extensions.Logging.Testing.FakeLoggerProvider();
        using var loggers = new Microsoft.Extensions.Logging.LoggerFactory([provider]);
        var wire = new Silent(failures: 2);
        var breaker = new FathomBreaker(FailureRatio: 0.5, MinimumThroughput: 2, SamplingDuration: TimeSpan.FromSeconds(30), BreakDuration: TimeSpan.FromSeconds(10));
        (SnmpTarget target, FathomTargetResilience words) = Target(retries: 0, breaker: breaker);
        var circuit = new Polly.CircuitBreaker.CircuitBreakerStateProvider();
        var exchange = new ResilientSnmpExchange(wire, FathomResilience.For(
            new Polly.ResiliencePipelineBuilder { TimeProvider = clock }, target, words, loggers.CreateLogger("Fathom.Wire"), circuit: circuit), circuit);

        for (int id = 1; id <= 2; id++)
            await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await exchange.ExchangeAsync(new byte[] { 1 }, id, Device, TimeSpan.FromSeconds(1)));
        clock.Advance(TimeSpan.FromSeconds(11));
        _ = await exchange.ExchangeAsync(new byte[] { 1 }, 3, Device, TimeSpan.FromSeconds(1));   // the probe answers

        var said = provider.Collector.GetSnapshot();
        Microsoft.Extensions.Logging.Testing.FakeLogRecord opened = Assert.Single(said, r => r.Id.Id == 1311);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, opened.Level);
        Assert.Contains("'core-1'", opened.Message, StringComparison.Ordinal);
        Assert.Single(said, r => r.Id.Id == 1312);
        Assert.Single(said, r => r.Id.Id == 1313 && r.Level == Microsoft.Extensions.Logging.LogLevel.Information);
    }

    /// <summary>
    /// Polly's telemetry for a Fathom pipeline names the target and is Debug (beta DEV-005, PERF-003): a host composed with
    /// <c>AddSnmp</c> writes no Polly line at Information or above for an exchange, answered or retransmitted.
    /// </summary>
    [Fact]
    public async Task Pollys_lines_for_a_fathom_pipeline_name_the_target_and_are_debug()
    {
        var provider = new Microsoft.Extensions.Logging.Testing.FakeLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        services.AddSnmp(_ => { });
        await using ServiceProvider built = services.BuildServiceProvider();
        Polly.ResiliencePipelineBuilder builder = built.GetRequiredService<Polly.ResiliencePipelineBuilder>();
        (SnmpTarget target, FathomTargetResilience words) = Target(retries: 1);
        var exchange = new ResilientSnmpExchange(new Silent(failures: 1), FathomResilience.For(FathomResilience.Named(builder, target), target, words));

        _ = await exchange.ExchangeAsync(new byte[] { 1 }, 1, Device, TimeSpan.FromSeconds(1));    // one retransmit, then answered

        Microsoft.Extensions.Logging.Testing.FakeLogRecord[] polly = [.. provider.Collector.GetSnapshot().Where(r => r.Category?.StartsWith("Polly", StringComparison.Ordinal) == true)];
        Assert.NotEmpty(polly);
        Assert.All(polly, record => Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Debug, record.Level));
        Assert.All(polly, record => Assert.Contains("fathom/core-1", record.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_deadline_bounds_the_whole_exchange_retransmits_included()
    {
        var clock = new FakeTimeProvider();
        var wire = new Slow(clock);
        ResilientSnmpExchange exchange = Resilient(wire, Target(retries: 5, deadline: TimeSpan.FromSeconds(2)), clock);

        Task<ReadOnlyMemory<byte>> asking = exchange.ExchangeAsync(new byte[] { 1 }, 9, Device, TimeSpan.FromSeconds(1)).AsTask();
        clock.Advance(TimeSpan.FromSeconds(3));

        SnmpUnreachableException failed = await Assert.ThrowsAsync<SnmpUnreachableException>(() => asking);
        Assert.Contains("deadline", failed.Message, StringComparison.Ordinal);
        Assert.Equal(Device, failed.EndPoint);
        Assert.Equal(SnmpUnreachableReason.DeadlineExceeded, failed.Reason);
    }

    /// <summary>An exchange that never answers and never times out on its own: only a deadline ends it.</summary>
    private sealed class Slow(FakeTimeProvider clock) : ISnmpExchange
    {
        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            await Task.Delay(TimeSpan.FromHours(1), clock, cancellationToken);
            return ReadOnlyMemory<byte>.Empty;
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>The words cascade: an environment's Retries and Breaker reach a target that says nothing of its own; a target's own word wins.</summary>
    [Fact]
    public void The_wire_words_cascade_from_the_environment_to_the_target()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab.WithRetries(4).WithDeadline(TimeSpan.FromSeconds(9)).WithBreaker(b => b.FailureRatio = 0.25)
            .Scope("dc-a", scope => scope.WithRetries(1)
                .Target("core-1", "10.0.0.1")
                .Target("core-2", "10.0.0.2", t => t.WithChannel(c => c.Retries = 0))));

        (SnmpTarget Target, FathomTargetResilience Resilience)[] targets = [.. FathomConfiguration.Settled(configuration)];

        Assert.Equal(1, targets[0].Target.Retries);                                        // the scope's word, nearer than the environment's
        Assert.Equal(0, targets[1].Target.Retries);                                        // its own
        Assert.All(targets, target => Assert.Equal(TimeSpan.FromSeconds(9), target.Resilience.Deadline));
        Assert.All(targets, target => Assert.Equal(0.25, target.Resilience.Breaker!.FailureRatio));
    }

    [Fact]
    public void A_breakers_words_are_checked_like_any_others()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab.WithBreaker(b => b.FailureRatio = 1.5).WithTimeout(TimeSpan.FromSeconds(5)).WithDeadline(TimeSpan.FromSeconds(1)));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("FailureRatio", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Deadline", refused.Message, StringComparison.Ordinal);
    }
}
