// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Logging is a decorator, and there is exactly one of it.</b> That is the payoff of every tier answering
/// the same interface: instrumentation is written once and applied at whichever depth the operator wants it,
/// rather than threaded through five node types that would then drift apart.
/// </summary>
public class LoggingTests
{
    /// <summary>A logger that keeps what it was told, so the assertions are about content and not plumbing.</summary>
    private sealed class Recorder(LogLevel enabled = LogLevel.Trace) : ILogger
    {
        public List<(LogLevel Level, string Message, Exception? Error)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= enabled;

        public void Log<TState>(
            LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
            => Entries.Add((level, format(state, error), error));

        public string Text => string.Join("\n", Entries.Select(e => e.Message));
    }

    /// <summary>A source that counts how much of it was actually pulled.</summary>
    private sealed class Counting(int available) : ISnmpQueryable
    {
        public int Produced { get; private set; }

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            for (int i = 0; i < available; i++)
            {
                await Task.Yield();
                Produced++;
                yield return new SnmpVariableSample(Oid.Parse($"1.3.6.1.2.1.2.2.1.1.{i}"), SnmpValue.Integer(i), DateTimeOffset.UtcNow);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default) => GetAsync([root], cancellationToken);
    }

    private sealed class Broken : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.From("fine", null), DateTimeOffset.UtcNow);
            throw new SnmpUnreachableException("core-1 stopped answering");
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default) => GetAsync([root], cancellationToken);
    }

    private static async Task<int> DrainAsync(IAsyncEnumerable<SnmpVariableSample> stream)
    {
        int n = 0;
        await foreach (SnmpVariableSample _ in stream) n++;
        return n;
    }

    [Fact]
    public async Task A_read_logs_what_it_asked_and_what_it_got()
    {
        var log = new Recorder();

        int got = await DrainAsync(new Counting(3).Logged(log, "dc-a").GetAsync(["1.3.6.1.2.1.2.2"]));

        Assert.Equal(3, got);
        Assert.Contains("dc-a", log.Text, StringComparison.Ordinal);
        // "3 sample", not "3": the OID 1.3.6.1.2.1.2.2 is in the same log text, so a bare "3" matched
        // whatever the count was. A decorator that always reported zero samples passed this assertion.
        Assert.Contains("3 sample", log.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>The property a logging decorator most easily destroys.</b> Counting what went past means holding the
    /// stream, and the obvious way to hold it is to drain it — which would turn every read in the SDK into a
    /// materialising one, invisibly, from a component nobody thinks of as being on the data path.
    /// </summary>
    [Fact]
    public async Task Logging_does_not_materialise_the_stream()
    {
        var source = new Counting(500);
        var log = new Recorder();

        await foreach (SnmpVariableSample _ in source.Logged(log, "dc-a").GetAsync(["1.3.6.1.2.1.2.2"]))
            break;                                              // one of five hundred

        Assert.Equal(1, source.Produced);
    }

    /// <summary>Stopping early still reports — the count is logged from a finally, not from a clean end.</summary>
    [Fact]
    public async Task An_abandoned_read_still_reports_how_far_it_got()
    {
        var log = new Recorder();

        await foreach (SnmpVariableSample _ in new Counting(500).Logged(log, "dc-a").GetAsync(["1.3.6.1.2.1.2.2"]))
            break;

        Assert.Contains(log.Entries, e => e.Message.Contains("1 sample", StringComparison.Ordinal));
    }

    /// <summary>A failure is news, and it is still the caller's to handle — logged and rethrown, never swallowed.</summary>
    [Fact]
    public async Task A_failure_is_logged_and_still_thrown()
    {
        var log = new Recorder();

        await Assert.ThrowsAsync<SnmpUnreachableException>(
            async () => await DrainAsync(new Broken().Logged(log, "dc-a").GetAsync(["1.3.6.1.2.1.1.1.0"])));

        (LogLevel Level, string Message, Exception? Error) failure =
            Assert.Single(log.Entries, e => e.Error is SnmpUnreachableException);
        Assert.Equal(LogLevel.Warning, failure.Level);
    }

    /// <summary>
    /// <b>A community string cannot reach a log, by construction.</b> Not because the logger filters it —
    /// because <see cref="ProtectedSecret"/> renders as <c>***</c> and the plaintext exists only behind an
    /// explicit Reveal. A redaction rule can be forgotten at one call site; a type cannot.
    /// </summary>
    [Fact]
    public void A_secret_cannot_be_formatted_into_a_log()
    {
        var target = new SnmpTarget
        {
            Name = "core-1",
            EndPoint = new IPEndPoint(IPAddress.Loopback, 161),
            Community = "s3cret-community",
        };
        var log = new Recorder();

        log.LogInformation("polling {Target} as {Community}", target.Name, target.Community);
        log.LogInformation("the whole target: {Target}", target);

        Assert.DoesNotContain("s3cret", log.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("***", log.Text, StringComparison.Ordinal);
    }

    /// <summary>A level nobody listens to costs nothing — the per-sample trace is not even formatted.</summary>
    [Fact]
    public async Task A_disabled_level_is_not_written()
    {
        var log = new Recorder(LogLevel.Warning);

        await DrainAsync(new Counting(5).Logged(log, "dc-a").GetAsync(["1.3.6.1.2.1.2.2"]));

        Assert.Empty(log.Entries);
    }

    /// <summary>
    /// The decorator returns a node, so it composes exactly where it was wrapped. A logged target inside a
    /// scope is still a child of that scope, and the plan still travels through it.
    /// </summary>
    [Fact]
    public async Task A_logged_node_is_still_a_node()
    {
        var log = new Recorder();
        await using IFathomNode target = new FathomContainer(
            "core-1", [new SnmpVariableScope("1.3.6.1.2.1.2.2", new Counting(2))], FathomTier.Target);
        await using IFathomNode scope = new FathomContainer("dc-a", [target.Logged(log)], FathomTier.Scope);

        int got = await DrainAsync(scope.GetAsync(["1.3.6.1.2.1.2.2"]));

        Assert.Equal(2, got);
        Assert.Contains("core-1", log.Text, StringComparison.Ordinal);
    }
}
