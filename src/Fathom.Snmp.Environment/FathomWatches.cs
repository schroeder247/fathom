// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Subscribing to a poll, at every level.</b> <c>await foreach (var port in site.Watch(IfMib.IfTable))</c> is every device
/// beneath the site, typed by the MIB; the same call on a target is that device, on an environment all of it.
/// </summary>
/// <remarks>
/// <para>
/// The one verb has two forms, by who says how often. In a tree the config composed, its <c>Variables:</c> say what is
/// polled and how often, so a watch names only the object and joins the poll already running; an object nothing polls is an
/// error that names the variable to add. A part used by itself — a channel, a client, a scope composed by hand — has nobody
/// to say it, so the call does: <c>channel.Watch(IfMib.IfTable, TimeSpan.FromSeconds(30))</c>.
/// </para>
/// <para>
/// <b>Watchers share a poll.</b> However many watch one object as often on one source, the device is asked once. The poll
/// starts with the first watcher and ends with the last: the watch is the enumeration, so leaving the loop leaves the poll.
/// </para>
/// <para>
/// A typed watch yields what devices said, so one that fails to answer yields nothing that time. Watched by name, its
/// failure is a sample too (<see cref="SnmpVariableSample.Failure"/>).
/// </para>
/// </remarks>
public static class FathomWatches
{
    /// <summary>Watch one scalar, at every poll the config makes of it: <c>site.Watch(SnmpV2Mib.SysUpTime)</c>.</summary>
    /// <typeparam name="T">The object's type.</typeparam>
    /// <param name="source">What to watch: an environment, a scope, a target or a branch of a configured tree.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">No variable beneath <paramref name="source"/> polls it; the message says which to add. Thrown as the watch starts.</exception>
    public static IAsyncEnumerable<SnmpValueSample<T>> Watch<T>(this ISnmpQueryable source, MibScalar<T> scalar, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return ValuesAsync<T>(source, scalar, null, cancellationToken);
    }

    /// <summary>Watch one cell of a table, at every poll the config makes of it.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="source">What to watch: an environment, a scope, a target or a branch of a configured tree.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">No variable beneath <paramref name="source"/> polls it; the message says which to add. Thrown as the watch starts.</exception>
    public static IAsyncEnumerable<SnmpValueSample<T>> Watch<TRow, T>(this ISnmpQueryable source, MibColumn<TRow, T> column, Oid index, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(column);
        return ValuesAsync<T>(source, new SnmpObjectReference(column.Instance(index).Value), null, cancellationToken);
    }

    /// <summary>Watch one cell of a table, its row named by its typed key, at every poll the config makes of it.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="source">What to watch: an environment, a scope, a target or a branch of a configured tree.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">No variable beneath <paramref name="source"/> polls it; the message says which to add. Thrown as the watch starts.</exception>
    public static IAsyncEnumerable<SnmpValueSample<T>> Watch<TRow, T>(this ISnmpQueryable source, MibColumn<TRow, T> column, MibRowKey<TRow> key, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => source.Watch(column, key.Index, cancellationToken);

    /// <summary>Watch a table, at every poll the config makes of it: each poll's rows, bound to <typeparamref name="TRow"/>. A row is yielded when its walk has passed it — at the next poll for a live stream.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="source">What to watch: an environment, a scope, a target or a branch of a configured tree.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">No variable beneath <paramref name="source"/> polls it; the message says which to add. Thrown as the watch starts.</exception>
    public static IAsyncEnumerable<SnmpRowSample<TRow>> Watch<TRow>(this ISnmpQueryable source, MibTable<TRow> table, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(table);
        return SamplesAsync(source, table, null, cancellationToken).RowsAsync(table, cancellationToken);
    }

    /// <summary>Watch any object by name or OID, at every poll the config makes of it: the samples as they are read, a device that failed to answer included.</summary>
    /// <param name="source">What to watch: an environment, a scope, a target or a branch of a configured tree.</param>
    /// <param name="object">The object: a scalar, a cell, a column, a table or a branch.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">No variable beneath <paramref name="source"/> polls it; the message says which to add. Thrown as the watch starts.</exception>
    public static IAsyncEnumerable<SnmpVariableSample> Watch(this ISnmpQueryable source, SnmpObjectReference @object, CancellationToken cancellationToken = default)
        => SamplesAsync(source, @object, null, cancellationToken);

    /// <summary>Watch one scalar, read every so often: <c>channel.Watch(SnmpV2Mib.SysUpTime, TimeSpan.FromSeconds(10))</c>.</summary>
    /// <typeparam name="T">The object's type.</typeparam>
    /// <param name="source">What to watch: a channel, a module client, or a part of a tree composed by hand.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="every">How often to read it.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">The config composed <paramref name="source"/>, so its variables say what is polled.</exception>
    public static IAsyncEnumerable<SnmpValueSample<T>> Watch<T>(this ISnmpQueryable source, MibScalar<T> scalar, TimeSpan every, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return ValuesAsync<T>(source, scalar, every, cancellationToken);
    }

    /// <summary>Watch one cell of a table, read every so often.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="source">What to watch: a channel, a module client, or a part of a tree composed by hand.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="every">How often to read it.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">The config composed <paramref name="source"/>, so its variables say what is polled.</exception>
    public static IAsyncEnumerable<SnmpValueSample<T>> Watch<TRow, T>(this ISnmpQueryable source, MibColumn<TRow, T> column, Oid index, TimeSpan every, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(column);
        return ValuesAsync<T>(source, new SnmpObjectReference(column.Instance(index).Value), every, cancellationToken);
    }

    /// <summary>Watch one cell of a table, its row named by its typed key, read every so often.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="source">What to watch: a channel, a module client, or a part of a tree composed by hand.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="every">How often to read it.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">The config composed <paramref name="source"/>, so its variables say what is polled.</exception>
    public static IAsyncEnumerable<SnmpValueSample<T>> Watch<TRow, T>(this ISnmpQueryable source, MibColumn<TRow, T> column, MibRowKey<TRow> key, TimeSpan every, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => source.Watch(column, key.Index, every, cancellationToken);

    /// <summary>Watch a table, read every so often: each poll's rows, bound to <typeparamref name="TRow"/>. A row is yielded when its walk has passed it — at the next poll for a live stream.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="source">What to watch: a channel, a module client, or a part of a tree composed by hand.</param>
    /// <param name="table">The table.</param>
    /// <param name="every">How often to read it.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">The config composed <paramref name="source"/>, so its variables say what is polled.</exception>
    public static IAsyncEnumerable<SnmpRowSample<TRow>> Watch<TRow>(this ISnmpQueryable source, MibTable<TRow> table, TimeSpan every, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(table);
        return SamplesAsync(source, table, every, cancellationToken).RowsAsync(table, cancellationToken);
    }

    /// <summary>Watch any object by name or OID, read every so often: the samples as they are read, a device that failed to answer included.</summary>
    /// <param name="source">What to watch: a channel, a module client, or a part of a tree composed by hand.</param>
    /// <param name="object">The object: a scalar, a cell, a column, a table or a branch.</param>
    /// <param name="every">How often to read it.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">The config composed <paramref name="source"/>, so its variables say what is polled.</exception>
    public static IAsyncEnumerable<SnmpVariableSample> Watch(this ISnmpQueryable source, SnmpObjectReference @object, TimeSpan every, CancellationToken cancellationToken = default)
        => SamplesAsync(source, @object, every, cancellationToken);

    /// <summary>Watch several objects as one poll, read every so often: the objects of a tick travel together, in as few messages as hold them.</summary>
    /// <param name="source">What to watch: a channel, a module client, or a part of a tree composed by hand.</param>
    /// <param name="objects">The objects: scalars, cells, columns, tables or branches.</param>
    /// <param name="every">How often to read them.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">The config composed <paramref name="source"/>, so its variables say what is polled.</exception>
    public static IAsyncEnumerable<SnmpVariableSample> Watch(this ISnmpQueryable source, IReadOnlyList<SnmpObjectReference> objects, TimeSpan every, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentOutOfRangeException.ThrowIfZero(objects.Count, nameof(objects));
        return TogetherAsync(source, objects, every, cancellationToken);
    }

    private static async IAsyncEnumerable<SnmpVariableSample> TogetherAsync(
        ISnmpQueryable source, IReadOnlyList<SnmpObjectReference> objects, TimeSpan every, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        SnmpMib mib = source.NamesWith();
        FathomMonitor monitor = Polled(source, [.. objects.Select(mib.Resolve)], every);
        await using (((IAsyncDisposable)monitor).ConfigureAwait(false))
        {
            await foreach (SnmpVariableSample sample in monitor.WithCancellation(cancellationToken).ConfigureAwait(false)) yield return sample;
        }
    }

    /// <summary>Watch everything the config polls here and beneath.</summary>
    /// <param name="source">What to watch: an environment, a scope, a target or a branch of a configured tree.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <exception cref="InvalidOperationException">No variable beneath <paramref name="source"/> polls it; the message says which to add. Thrown as the watch starts.</exception>
    public static IAsyncEnumerable<SnmpVariableSample> Watch(this ISnmpQueryable source, CancellationToken cancellationToken = default)
        => SamplesAsync(source, null, null, cancellationToken);

    private static async IAsyncEnumerable<SnmpValueSample<T>> ValuesAsync<T>(
        ISnmpQueryable source, SnmpObjectReference instance, TimeSpan? every, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (SnmpVariableSample sample in SamplesAsync(source, instance, every, cancellationToken).ConfigureAwait(false))
            if (sample is { Failure: null, Value.IsException: false } && sample.Object.Oid.Equals(instance.Oid))
                yield return new SnmpValueSample<T>(sample.Value.As<T>(), sample.At) { Environment = sample.Environment, Scope = sample.Scope, Target = sample.Target };
    }

    // The enumeration owns the monitor it starts: when the consumer stops (break, cancellation, the end), the monitor is
    // disposed, and its polls stop unless someone else watches them.
    private static async IAsyncEnumerable<SnmpVariableSample> SamplesAsync(
        ISnmpQueryable source, SnmpObjectReference? named, TimeSpan? every, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        SnmpObjectReference? asked = named is { } name ? source.NamesWith().Resolve(name) : default(SnmpObjectReference?);     // a bare null would convert through string
        FathomMonitor monitor = every is { } interval && asked is { } polled ? Polled(source, [polled], interval) : Declared(source, asked);
        await using (((IAsyncDisposable)monitor).ConfigureAwait(false))      // the monitor is a stream too, so name the half
        {
            if (every is null && monitor.Leaves == 0) throw NothingPolls(source, asked);
            await foreach (SnmpVariableSample sample in monitor.WithCancellation(cancellationToken).ConfigureAwait(false))
                if (asked is not { } one || one.Covers(sample.Object) || (sample.Failure is not null && sample.Object.Covers(one)))
                    yield return sample;
        }
    }

    private static FathomMonitor Declared(ISnmpQueryable source, SnmpObjectReference? asked)
        => source is IFathomPollable tree ? tree.Watch(asked is { } one ? FathomPollPlan.DeclaredOf(one) : FathomPollPlan.Declared) : FathomMonitor.Empty;

    private static FathomMonitor Polled(ISnmpQueryable source, IReadOnlyList<SnmpObjectReference> objects, TimeSpan every)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(every, TimeSpan.Zero);
        SnmpObjectReference asked = objects[0];                                         // what a refusal names
        var plan = new FathomPollPlan(objects, every) { IntervalFixed = true };       // the call's own word, over the tree's
        switch (source)
        {
            case IFathomNode node when Configured(node):
                throw new InvalidOperationException(
                    $"the config composed '{Name(source)}', so its variables say what is polled and how often. Watch({asked.Name}) with no interval joins that poll"
                    + $"{(Leaves(node, asked) ? "" : $"; nothing polls it yet, so add `Variables: [ {{ Objects: [{asked.Name}], Interval: {every} }} ]`")}. A channel to the device can be watched as often as you like.");
            case IFathomPollable tree:
                return tree.Watch(plan);
            default:
                // One channel is one device, and its poll is kept by the channel: a second watch of it, through the channel or a
                // client made over it, is the same poll.
                ISnmpQueryable wire = source is MibClient client ? client.Channel : source;
                foreach (SnmpObjectReference one in objects) (wire as ISnmpChannel)?.EnsureCovers(one);
                FathomMonitor monitor = FathomPoll.Start(plan, wire.Knowing(source.NamesWith()), TimeProvider.System, node: Name(source), of: wire is ISnmpChannel named ? named.Unnamed() : wire, mib: source.NamesWith());
                return wire is ISnmpChannel channel ? monitor.StampedBy(channel.Target) : monitor;
        }
    }

    // Composed from a config, or a view of nodes that were. Asked of the tree, not of the section: AddFathom(f => ...) says
    // the same graph in code, and its nodes have no section (beta DEV-006).
    private static bool Configured(IFathomNode node) => node switch
    {
        FathomContainer { IsComposed: true } => true,
        FathomDecoratedTargetNode decorated => Configured(decorated.Undecorated),
        SnmpVariableScope { Owner: { } owner } => Configured(owner),
        _ => node.Configuration.GetChildren().Any() || (node is IFathomScope scope and not IFathomTargetNode && scope.Any(Configured)),
    };

    private static bool Leaves(IFathomNode node, SnmpObjectReference asked)
        => node is IFathomScope scope && scope.Targets.Any(target => target.Pulls.Any(pull => FathomPollPlan.DeclaredOf(asked).Asks(pull.Objects)));

    private static InvalidOperationException NothingPolls(ISnmpQueryable source, SnmpObjectReference? asked)
    {
        string what = asked?.Name ?? "anything";
        string variable = asked?.Name ?? "sysUpTime";
        return new InvalidOperationException(source is IFathomNode node && Configured(node)
            ? $"nothing polls {what} at '{Name(source)}' or beneath it, so there is no poll to watch. Add `Variables: [ {{ Objects: [{variable}] }} ]` to it, or to a level above it"
            : $"'{Name(source)}' was not composed from a config, so nothing says how often to read {what}: say it in the call, Watch({variable}, TimeSpan.FromSeconds(30))");
    }

    private static string Name(ISnmpQueryable source) => source switch
    {
        IFathomScope scope => scope.Name,
        ISnmpVariableScope branch => branch.Branch.Name,
        ISnmpChannel channel => channel.Target.Name,
        MibClient client => client.Channel.Target.Name,
        _ => source.GetType().Name,
    };
}
