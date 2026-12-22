// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>A channel refused to do what it was asked, because of how it was composed.</summary>
/// <remarks>
/// An <see cref="SnmpException"/> so that a caller filtering on the SDK's family catches it, but a distinct
/// type because it is not the agent's answer and not a transport failure: it is this process's own policy,
/// and retrying will never change it.
/// </remarks>
public sealed class SnmpRefusedException : SnmpException
{
    /// <summary>Create the exception.</summary>
    /// <param name="message">Why it was refused.</param>
    public SnmpRefusedException(string message) : base(message) { }

    /// <summary>Create the exception.</summary>
    public SnmpRefusedException() : base("this channel refused the operation") { }

    /// <summary>Create the exception.</summary>
    /// <param name="message">Why it was refused.</param>
    /// <param name="innerException">The cause.</param>
    public SnmpRefusedException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// <b><c>DelegatingHandler</c>'s shape, for a channel.</b> It holds the inner channel, forwards its target
/// and every verb, so a decorator declares only the behaviour it changes.
/// </summary>
/// <remarks>
/// A base class beside the interface — the way <c>BackgroundService</c> sits beside <c>IHostedService</c> —
/// rather than default interface members, so a decorator can be written in three lines without a reader
/// having to work out which verbs it left alone.
/// </remarks>
public abstract class SnmpChannelDecorator : ISnmpChannel, IFathomCircuit
{
    /// <summary>Wrap <paramref name="inner"/>.</summary>
    /// <param name="inner">The channel beneath this one.</param>
    protected SnmpChannelDecorator(ISnmpChannel inner)
        => Inner = inner ?? throw new ArgumentNullException(nameof(inner));

    /// <summary>The channel beneath this one.</summary>
    protected ISnmpChannel Inner { get; }

    // The same, for the SDK's own walk down a chain: a module client asks which MIB its channel already names with.
    internal ISnmpChannel Beneath => Inner;

    /// <inheritdoc/>
    public virtual SnmpTarget Target => Inner.Target;

    /// <inheritdoc/>
    public virtual FathomCircuit Circuit => (Inner as IFathomCircuit)?.Circuit ?? FathomCircuit.None;

    /// <inheritdoc/>
    public virtual IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => Inner.GetAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public virtual IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
        => Inner.WalkAsync(root, cancellationToken);

    /// <inheritdoc/>
    public virtual IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        => Inner.SetAsync(values, cancellationToken);

    /// <inheritdoc/>
    public virtual IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => Inner.GetNextAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public virtual IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
        IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
        => Inner.GetBulkAsync(objects, nonRepeaters, maxRepetitions, cancellationToken);

    /// <inheritdoc/>
    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return Inner.DisposeAsync();
    }
}

/// <summary>
/// The constraints a channel can be composed with. Each is a decorator over the interface plus one fluent
/// extension — never a pipeline framework and never a new hierarchy, so a new constraint costs a class and
/// a method.
/// </summary>
public static class SnmpChannelDecorators
{
    /// <summary>This channel, with writes refused.</summary>
    /// <remarks>
    /// A SET reaching the wire from a channel someone marked read-only is a change to a production device
    /// nobody authorised, so it is made impossible rather than discouraged.
    /// </remarks>
    /// <param name="channel">The channel to confine.</param>
    public static ISnmpChannel AsReadOnly(this ISnmpChannel channel) => new ReadOnlySnmpChannel(channel);

    /// <summary>This channel, confined to one or more subtrees.</summary>
    /// <remarks>
    /// Anything outside is <b>refused, not filtered</b>. Silently dropping the objects a caller asked for
    /// returns a short answer that is indistinguishable from a device with nothing to say.
    /// </remarks>
    /// <param name="channel">The channel to confine.</param>
    /// <param name="subtrees">Where it may read and write. A MIB name or a dotted OID.</param>
    public static ISnmpChannel WithinSubtree(this ISnmpChannel channel, params SnmpObjectReference[] subtrees)
        => channel.WithinSubtree(null, subtrees);

    /// <summary>This channel, confined to one or more subtrees resolved against a given MIB.</summary>
    /// <param name="channel">The channel to confine.</param>
    /// <param name="mib">How the names resolve; by default the MIB the channel names with.</param>
    /// <param name="subtrees">Where it may read and write.</param>
    public static ISnmpChannel WithinSubtree(
        this ISnmpChannel channel, SnmpMib? mib, params SnmpObjectReference[] subtrees)
    {
        ArgumentNullException.ThrowIfNull(subtrees);
        return channel.Within(new SnmpConfinement(mib ?? channel.NamesWith(), subtrees));
    }

    /// <summary>This channel under a confinement already resolved: the one a node hands the channels beneath it.</summary>
    internal static ISnmpChannel Within(this ISnmpChannel channel, SnmpConfinement confinement) => new ConfinedSnmpChannel(channel, confinement);

    /// <summary>
    /// Refuse what a confinement on this channel would refuse, before a poll of it is started: each tick would be refused, and
    /// a typed watch, which yields only what a device said, would be silent for ever.
    /// </summary>
    /// <param name="channel">The channel about to be polled.</param>
    /// <param name="asked">What it will be asked, resolved.</param>
    /// <exception cref="SnmpRefusedException">A confinement does not cover it.</exception>
    internal static void EnsureCovers(this ISnmpChannel channel, SnmpObjectReference asked)
    {
        for (ISnmpChannel? link = channel; link is not null; link = (link as SnmpChannelDecorator)?.Beneath)
            (link as ConfinedSnmpChannel)?.Checked(asked);
    }

    /// <summary>This module client, with writes refused.</summary>
    /// <typeparam name="TClient">The generated client.</typeparam>
    /// <param name="client">The client to confine.</param>
    public static TClient AsReadOnly<TClient>(this TClient client) where TClient : MibClient, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(client);
        return TClient.Create(client.Channel.AsReadOnly());
    }

    /// <summary>This module client, confined to one or more subtrees.</summary>
    /// <typeparam name="TClient">The generated client.</typeparam>
    /// <param name="client">The client to confine.</param>
    /// <param name="subtrees">Where it may read and write. A MIB name or a dotted OID.</param>
    public static TClient WithinSubtree<TClient>(this TClient client, params SnmpObjectReference[] subtrees) where TClient : MibClient, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(client);
        return TClient.Create(client.Channel.WithinSubtree(subtrees));
    }

    private sealed class ReadOnlySnmpChannel(ISnmpChannel inner) : SnmpChannelDecorator(inner)
    {
        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => throw new SnmpRefusedException($"'{Target.Name}' is a read-only channel; SET is refused");
    }

    private sealed class ConfinedSnmpChannel(
        ISnmpChannel inner, SnmpConfinement confinement)
        : SnmpChannelDecorator(inner)
    {
        public SnmpObjectReference Checked(SnmpObjectReference reference) => confinement.Checked(reference, Target.Name);

        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);

            // Forwarded as RESOLVED, not as written. Having looked a name up to check it, handing the
            // original on would make the channel below re-resolve it -- or, with no MIB of its own, ask for
            // an empty OID.
            IReadOnlyList<SnmpObjectReference> asked = [.. objects.Select(Checked)];
            return base.GetAsync(asked, cancellationToken);
        }

        public override IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
        {
            return base.WalkAsync(Checked(root), cancellationToken);
        }

        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(values);
            foreach (Varbind value in values) Checked(value.Oid);
            return base.SetAsync(values, cancellationToken);
        }

        // A successor read starts where it is asked, so it is asked only inside the confinement.
        public override IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return base.GetNextAsync([.. objects.Select(Checked)], cancellationToken);
        }

        public override IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
            IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return base.GetBulkAsync([.. objects.Select(Checked)], nonRepeaters, maxRepetitions, cancellationToken);
        }
    }
}
