// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Instrumentation, applied wherever the operator wants it.</b> Because every tier answers the same two
/// interfaces, there is one logging decorator for the whole SDK and it composes at any depth: wrap the
/// environment to see totals, one scope to watch a rack, one target to chase a fault.
/// </summary>
/// <remarks>
/// This is the concrete payoff of uniform containment. The SDK this replaces had logging threaded through
/// five node types, which is five places to keep consistent and five places for an event id to drift.
/// </remarks>
public static class FathomLogging
{
    /// <summary>Log everything read through this node.</summary>
    /// <param name="inner">The node to wrap.</param>
    /// <param name="logger">Where to write.</param>
    /// <param name="name">What to call it; defaults to the node's own name when it has one.</param>
    public static IFathomNode Logged(this IFathomNode inner, ILogger logger, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new LoggedNode(inner, logger, name ?? Describe(inner));
    }

    /// <summary>This scope, logging every read and observation on it and on every scope and target reached through it.</summary>
    /// <param name="inner">The scope to wrap.</param>
    /// <param name="logger">Where the events go.</param>
    public static IFathomScope Logged(this IFathomScope inner, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new FathomDecoratedScope(inner, node => node.Logged(logger));
    }

    /// <inheritdoc cref="Logged(IFathomScope, ILogger)"/>
    public static IFathomTargetNode Logged(this IFathomTargetNode inner, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new FathomDecoratedTargetNode(inner, node => node.Logged(logger));
    }

    /// <inheritdoc cref="Logged(IFathomScope, ILogger)"/>
    public static ISnmpVariableScope Logged(this ISnmpVariableScope inner, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SnmpDecoratedVariableScope(inner, node => node.Logged(logger));
    }

    /// <inheritdoc cref="Logged(IFathomScope, ILogger)"/>
    public static IFathomEnvironment Logged(this IFathomEnvironment inner, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new FathomDecoratedEnvironment(inner, node => node.Logged(logger));
    }

    /// <summary>Log everything read through this source.</summary>
    /// <remarks>
    /// What this returns is <see cref="IAsyncDisposable"/> and disposes <paramref name="inner"/> with itself, as a
    /// <see cref="SnmpChannelDecorator"/> disposes the channel it wraps, so a node handed the logged source still
    /// closes the channel beneath it.
    /// </remarks>
    /// <param name="inner">The source to wrap.</param>
    /// <param name="logger">Where to write.</param>
    /// <param name="name">What to call it in the log.</param>
    public static ISnmpQueryable Logged(this ISnmpQueryable inner, ILogger logger, string name)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new LoggedQueryable(inner, logger, name);
    }

    private static string Describe(IFathomNode node) => node switch
    {
        IFathomScope scope => scope.Name,
        FathomContainer container => container.Name,
        SnmpVariableScope scope => scope.Branch.Name,
        _ => node.GetType().Name,
    };

    /// <summary>
    /// The shared body: count what goes past, report at the end, and report a failure as it happens.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It must not drain the stream.</b> Counting means holding the enumerator, and the obvious way to
    /// hold it is to collect it — which would turn every read in the SDK into a materialising one,
    /// invisibly, from a component nobody thinks of as being on the data path. So the samples are pulled one
    /// at a time and passed straight on.
    /// </para>
    /// <para>
    /// The manual enumerator is not a stylistic choice: C# forbids <c>yield return</c> inside a
    /// <c>try</c> that has a <c>catch</c>, and both a failure mid-stream and a total on the way out have to
    /// be observed. The <c>finally</c> is what makes an abandoned read still report how far it got.
    /// </para>
    /// </remarks>
    internal static async IAsyncEnumerable<SnmpVariableSample> ObservedAsync(
        IAsyncEnumerable<SnmpVariableSample> stream,
        ILogger logger,
        string node,
        string verb,
        string what,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken,
        FathomFailureStreak? streak = null)
    {
        FathomLog.ReadStarting(logger, node, verb, what);

        long start = TimeProvider.System.GetTimestamp();
        long samples = 0;
        IAsyncEnumerator<SnmpVariableSample> enumerator = stream.GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                try
                {
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        if (streak?.Answered() is > 0 and long failed) FathomLog.ReadRecovered(logger, node, verb, what, failed);
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    FathomLog.ReadCancelled(logger, node, verb, samples);
                    throw;
                }
                catch (Exception error)
                {
                    if (streak is null || streak.Failed() is var failures && failures == 1) FathomLog.ReadFailed(logger, error, node, verb, what, samples);
                    else FathomLog.ReadFailedAgain(logger, node, verb, what, failures, error.Message);
                    throw;
                }

                samples++;
                SnmpVariableSample sample = enumerator.Current;
                FathomLog.Sample(logger, node, sample.Object.Name, sample.Value);
                yield return sample;
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
            if (logger.IsEnabled(LogLevel.Debug))
            {
                double elapsedMilliseconds = TimeProvider.System.GetElapsedTime(start).TotalMilliseconds;
                FathomLog.ReadCompleted(logger, node, verb, samples, elapsedMilliseconds);
            }
        }
    }

    private sealed class LoggedQueryable(ISnmpQueryable inner, ILogger logger, string name) : ISnmpQueryable, ISnmpWritable, IFathomCircuit, IAsyncDisposable
    {
        private readonly FathomFailureStreak _streak = new();

        public FathomCircuit Circuit => (inner as IFathomCircuit)?.Circuit ?? FathomCircuit.None;

        // Disposed with what it decorates, as a channel decorator is: whoever owns the logged source owns both. A
        // target node holds its channel through this when the tree logs, and closes the channel by closing this.
        public ValueTask DisposeAsync()
        {
            if (inner is IAsyncDisposable asynchronous) return asynchronous.DisposeAsync();
            (inner as IDisposable)?.Dispose();
            return ValueTask.CompletedTask;
        }

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return ObservedAsync(inner.GetAsync(objects, cancellationToken), logger, name, "get",
                objects.Count == 1 ? objects[0].Name : $"{objects.Count} objects", cancellationToken, _streak);
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
            => ObservedAsync(inner.WalkAsync(root, cancellationToken), logger, name, "walk", root.Name, cancellationToken, _streak);

        public IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(values);
            return ObservedAsync(SnmpWrites.Through(inner as ISnmpWritable, null, name, values, cancellationToken), logger, name, "set",
                values.Count == 1 ? values[0].Oid.ToString() : $"{values.Count} objects", cancellationToken, _streak);
        }
    }

    /// <summary>
    /// A node wrapped for logging is still a node — same children, same overrides — so it drops in exactly
    /// where it was and the plan travelling down does not notice it.
    /// </summary>
    private sealed class LoggedNode(IFathomNode inner, ILogger logger, string name) : IFathomNode
    {
        private readonly LoggedQueryable _queries = new(inner, logger, name);

        public IReadOnlyList<IFathomNode> Children => inner.Children;

        public FathomPollOverrides? PollOverrides => inner.PollOverrides;

        /// <inheritdoc/>
        public Microsoft.Extensions.Configuration.IConfiguration Configuration => inner.Configuration;

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => _queries.GetAsync(objects, cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
            => _queries.WalkAsync(root, cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => _queries.SetAsync(values, cancellationToken);

        public FathomMonitor Observe(FathomPollPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            FathomLog.Observing(logger, name, plan.Objects.Count, plan.Interval.TotalSeconds, plan.Offset.TotalSeconds);

            // The monitor's stream is the merge of what is beneath; logging it means logging that merge, which
            // is the same decorator again — the polling path gets instrumented without a second mechanism.
            FathomMonitor monitor = inner.Observe(plan);
            return FathomMonitor.Over(
                ObservedAsync(monitor, logger, name, "poll", $"{plan.Objects.Count} objects", CancellationToken.None),
                monitor,
                () => monitor.Current);
        }

        public ValueTask DisposeAsync() => _queries.DisposeAsync();                       // which disposes the node it logs
    }
}
