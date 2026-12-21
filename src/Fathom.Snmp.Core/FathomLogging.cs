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
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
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
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false)) break;
                }
                catch (OperationCanceledException)
                {
                    FathomLog.ReadCancelled(logger, node, verb, samples);
                    throw;
                }
                catch (Exception error)
                {
                    FathomLog.ReadFailed(logger, error, node, verb, what, samples);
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

    private sealed class LoggedQueryable(ISnmpQueryable inner, ILogger logger, string name) : ISnmpQueryable, IFathomCircuit, IAsyncDisposable
    {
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
                objects.Count == 1 ? objects[0].Name : $"{objects.Count} objects", cancellationToken);
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
            => ObservedAsync(inner.WalkAsync(root, cancellationToken), logger, name, "walk", root.Name, cancellationToken);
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

/// <summary>
/// The messages, source-generated. <see cref="LoggerMessageAttribute"/> emits a strongly typed, allocation-free
/// write per event — no boxing of the arguments, no format string parsed at runtime, and an
/// <c>IsEnabled</c> check ahead of any of it, so a disabled level costs a branch.
/// </summary>
internal static partial class FathomLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Debug, Message = "{Node}: {Verb} {What}")]
    public static partial void ReadStarting(ILogger logger, string node, string verb, string what);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Debug, Message = "{Node}: {Verb} yielded {Samples} sample(s) in {Elapsed:0.#}ms")]
    public static partial void ReadCompleted(ILogger logger, string node, string verb, long samples, double elapsed);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning, Message = "{Node}: {Verb} {What} failed after {Samples} sample(s)")]
    public static partial void ReadFailed(ILogger logger, Exception error, string node, string verb, string what, long samples);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Debug, Message = "{Node}: {Verb} cancelled after {Samples} sample(s)")]
    public static partial void ReadCancelled(ILogger logger, string node, string verb, long samples);

    /// <summary>Per sample, and therefore Trace: the level you turn on to chase one value, never in production.</summary>
    [LoggerMessage(EventId = 1004, Level = LogLevel.Trace, Message = "{Node}: {ObjectName} = {Value}")]
    public static partial void Sample(ILogger logger, string node, string objectName, SnmpValue value);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Information, Message = "{Node}: observing {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s")]
    public static partial void Observing(ILogger logger, string node, int objects, double interval, double offset);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "{Node}: tick {Tick} failed; the cadence continues and the objects are asked again next tick")]
    public static partial void PollFailed(ILogger logger, Exception error, string node, long tick);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Information, Message = "{Node}: polling {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s")]
    public static partial void Polling(ILogger logger, string node, int objects, double interval, double offset);

    [LoggerMessage(EventId = 1037, Level = LogLevel.Information, Message = "{Node}: not polling {Objects}: the device's capabilities statement says it does not implement them")]
    public static partial void NotImplemented(ILogger logger, string node, string objects);

    [LoggerMessage(EventId = 1038, Level = LogLevel.Warning, Message = "{Definition}")]
    public static partial void Unused(ILogger logger, string definition);

    [LoggerMessage(EventId = 1039, Level = LogLevel.Warning, Message = "{Declaration}")]
    public static partial void Doubled(ILogger logger, string declaration);

    [LoggerMessage(EventId = 1008, Level = LogLevel.Information, Message = "{Node}: the configuration changed; {Targets} target(s), polls: {Added} started, {Removed} stopped, {Kept} kept")]
    public static partial void Reconciled(ILogger logger, string node, int targets, int added, int removed, int kept);

    [LoggerMessage(EventId = 1009, Level = LogLevel.Error, Message = "{Node}: the configuration changed but the tree could not follow it; the tree is as it was")]
    public static partial void ReconcileFailed(ILogger logger, string node, Exception failure);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Information, Message = "'{Service}' resolved to {Endpoints} endpoint(s)")]
    public static partial void Discovered(ILogger logger, string service, int endpoints);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Warning, Message = "'{Service}' could not be resolved; its last known endpoints stand")]
    public static partial void DiscoveryFailed(ILogger logger, Exception failure, string service);

    [LoggerMessage(EventId = 1013, Level = LogLevel.Information, Message = "the MIB corpus was imported again (generation {Generation}): {Nodes} node(s); the tree composes over the new names")]
    public static partial void CorpusReloaded(ILogger logger, int generation, int nodes);

    [LoggerMessage(EventId = 1014, Level = LogLevel.Error, Message = "the MIB corpus changed but could not be imported again; the corpus is as it was")]
    public static partial void CorpusReloadFailed(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 1015, Message = "policy '{Policy}' matched {Target}: {Message}")]
    public static partial void PolicyMatched(ILogger logger, LogLevel level, string policy, string target, string message);

    [LoggerMessage(EventId = 1016, Level = LogLevel.Information, Message = "policy '{Policy}' denies {Target}; it is not composed")]
    public static partial void PolicyDenied(ILogger logger, string policy, string target);

    [LoggerMessage(EventId = 1017, Level = LogLevel.Information, Message = "policy '{Policy}' is in force at {Target}: {ObjectName} = {Value}")]
    public static partial void PolicyActivated(ILogger logger, string policy, string target, string objectName, SnmpValue value);

    [LoggerMessage(EventId = 1018, Level = LogLevel.Information, Message = "policy '{Policy}' is released at {Target}: {ObjectName} = {Value}")]
    public static partial void PolicyReleased(ILogger logger, string policy, string target, string objectName, SnmpValue value);

    [LoggerMessage(EventId = 1019, Level = LogLevel.Information, Message = "policy '{Policy}' is released at {Target}: its hold of {Holds} has passed")]
    public static partial void PolicyExpired(ILogger logger, string policy, string target, TimeSpan holds);

    /// <remarks>
    /// <paramref name="details"/> carries the target itself as log tags, and it is the one place the
    /// <c>[Secret]</c> classification becomes load-bearing for logging: <c>SnmpTarget.Community</c> and the
    /// USM passphrases are marked, so a host that calls <c>EnableRedaction()</c> has the registered
    /// <c>ErasingRedactor</c> erase them before the record reaches a sink. Without some method handing the
    /// pipeline something classified, the redactor <c>AddFathom</c> registers could never fire (G16).
    /// <para>
    /// <c>AddFathom</c> does not call <c>EnableRedaction()</c>: a library reconfiguring its host's logging
    /// pipeline would change the host's own records too. The SDK supplies the classification; the host
    /// decides whether to redact. Where Fathom <i>is</i> the host -- a <see cref="FathomContext"/>, which is
    /// what the PowerShell module and the CLI run on -- it enables redaction, so the shell's streams and the
    /// CLI's stderr only ever see the erased value.
    /// </para>
    /// </remarks>
    [LoggerMessage(EventId = 1020, Level = LogLevel.Information, Message = "{Target} is {Model}{Vendor} and implements {Modules}")]
    public static partial void Identified(ILogger logger, string target, string model, string vendor, string modules, [LogProperties] SnmpTarget details);

    [LoggerMessage(EventId = 1021, Level = LogLevel.Warning, Message = "{Target} could not be identified; it is composed as declared")]
    public static partial void IdentifyFailed(ILogger logger, Exception exception, string target);

    [LoggerMessage(EventId = 1022, Level = LogLevel.Information, Message = "{Service} reaches {Count} neighbour(s) of {Seed}: {Addresses}")]
    public static partial void Explored(ILogger logger, string service, int count, string seed, string addresses);

    [LoggerMessage(EventId = 1023, Message = "{Environment}/{Scope}/{Target}: {ObjectName} = {Value} at {At}")]
    public static partial void Sample(ILogger logger, LogLevel level, string? environment, string? scope, string? target, string objectName, SnmpValue value, DateTimeOffset at);

    [LoggerMessage(EventId = 1024, Level = LogLevel.Error, Message = "sink '{Sink}' ({Kind}) stopped on a failure; the plane continues without it")]
    public static partial void SinkFailed(ILogger logger, Exception exception, string sink, string kind);

    [LoggerMessage(EventId = 1025, Level = LogLevel.Information, Message = "sink '{Sink}' ({Kind}) is fed{Where}")]
    public static partial void SinkStarted(ILogger logger, string sink, string kind, string where);

    [LoggerMessage(EventId = 1026, Level = LogLevel.Error, Message = "the changed configuration's sinks were refused; the sinks fed before stay as they were")]
    public static partial void SinksRefused(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1027, Level = LogLevel.Warning, Message = "the followed configuration's change was not taken; the last good configuration stays live: {Reason}")]
    public static partial void ConfigurationChangeRefused(ILogger logger, string reason);

    [LoggerMessage(EventId = 1028, Level = LogLevel.Information, Message = "the followed configuration validates again; its change is taken")]
    public static partial void ConfigurationChangeTaken(ILogger logger);

    [LoggerMessage(EventId = 1029, Level = LogLevel.Warning, Message = "'{Service}' names no target in {Environment}, so it explores nothing; the environment holds {Targets}")]
    public static partial void SeedUnknown(ILogger logger, string service, string environment, string targets);

    [LoggerMessage(EventId = 1030, Level = LogLevel.Warning, Message = "rule '{Message}' could not be judged against {Target} {ObjectName}; the other rules continue, and this one is still asked of every sample, its later failures unsaid")]
    public static partial void RuleFailed(ILogger logger, Exception exception, string message, string? target, string objectName);

    [LoggerMessage(EventId = 1031, Level = LogLevel.Error, Message = "the plane's {Reader} stopped on a failure; the plane and its other readers continue")]
    public static partial void ReaderFailed(ILogger logger, Exception exception, string reader);

    [LoggerMessage(EventId = 1036, Level = LogLevel.Error, Message = "an identify pass failed; the devices are as the last pass left them, and the next pass runs on the cadence")]
    public static partial void IdentifyPassFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1035, Level = LogLevel.Error, Message = "a policy's hold on {Target} ended but the tree could not be routed again; its polls stay as they were until the next change")]
    public static partial void HoldLiftFailed(ILogger logger, Exception exception, string target);

    [LoggerMessage(EventId = 1032, Level = LogLevel.Warning, Message = "a reader of the plane fell behind: its buffer of {Buffer} sample(s) is full, so its oldest samples give way to the newest; the polls do not wait")]
    public static partial void ReaderFellBehind(ILogger logger, int buffer);

    [LoggerMessage(EventId = 1033, Level = LogLevel.Information, Message = "a reader of the plane caught up, having dropped {Dropped} sample(s) while it was behind")]
    public static partial void ReaderCaughtUp(ILogger logger, long dropped);

    [LoggerMessage(EventId = 1034, Level = LogLevel.Information, Message = "{Service} leaves {Count} neighbour(s) in none of its Networks: {Addresses}")]
    public static partial void NeighborsOutside(ILogger logger, string service, int count, string addresses);

    [LoggerMessage(EventId = 1010, Message = "{Message}: {Environment}/{Scope}/{Target} {ObjectName} = {Value} at {At:O}")]
    public static partial void Rule(ILogger logger, LogLevel level, string message, string? environment, string? scope, string? target, string objectName, SnmpValue value, DateTimeOffset at);
}
