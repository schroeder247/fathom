// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
    /// <param name="mib">How the names resolve; the standard corpus by default.</param>
    /// <param name="subtrees">Where it may read and write.</param>
    public static ISnmpChannel WithinSubtree(
        this ISnmpChannel channel, SnmpMib? mib, params SnmpObjectReference[] subtrees)
    {
        ArgumentNullException.ThrowIfNull(subtrees);
        mib ??= SnmpMib.Default;
        return new ConfinedSnmpChannel(channel, [.. subtrees.Select(mib.Resolve)], mib);
    }

    private sealed class ReadOnlySnmpChannel(ISnmpChannel inner) : SnmpChannelDecorator(inner)
    {
        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => throw new SnmpRefusedException($"'{Target.Name}' is a read-only channel; SET is refused");
    }

    private sealed class ConfinedSnmpChannel(
        ISnmpChannel inner, IReadOnlyList<SnmpObjectReference> within, SnmpMib mib)
        : SnmpChannelDecorator(inner)
    {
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

        /// <summary>
        /// Arc-wise, like every other containment question in the SDK — a string prefix would let
        /// <c>1.3.6.1.2.1.11</c> pass a confinement to <c>1.3.6.1.2.1.1</c>, which is the whole snmp branch
        /// escaping a confinement to the system group.
        /// </summary>
        private SnmpObjectReference Checked(SnmpObjectReference reference)
        {
            // Resolved before comparing. A bare string reaches here through the implicit conversion, which
            // has no MIB, so "sysName.0" arrives with no OID at all -- and an unresolved reference compares
            // by NAME, which no branch would ever match. The confinement would then refuse everything a
            // caller wrote in names while allowing everything they wrote in digits.
            SnmpObjectReference asked = mib.Resolve(reference);

            if (within.Any(branch => branch.Covers(asked))) return asked;

            throw new SnmpRefusedException(
                $"'{Target.Name}' is confined to {string.Join(", ", within.Select(b => b.Name))}; "
                + $"'{asked.Name}' is outside it");
        }
    }
}
