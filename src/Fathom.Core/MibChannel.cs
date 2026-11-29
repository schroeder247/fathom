// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The MIB at the channel: deserialization happens once, on reception.</b> Asked in names, the channel
/// resolves them; answering, it names every object and attaches its definition, so a sample leaves the
/// channel as the record everything above works with — the way a JSON body leaves a deserializer as the
/// type, never as text a caller parses again.
/// </summary>
public static class MibChannelExtensions
{
    /// <summary>This channel, deserializing with <paramref name="mib"/>: names accepted, names and definitions attached.</summary>
    /// <param name="channel">The channel to wrap.</param>
    /// <param name="mib">The MIB it deserializes with.</param>
    public static ISnmpChannel WithMib(this ISnmpChannel channel, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(mib);
        return channel is MibChannel already && ReferenceEquals(already.Mib, mib) ? channel : new MibChannel(channel, mib);
    }

    /// <summary>
    /// <b>This channel, naming with <paramref name="module"/> too</b> — what a module client does with the channel it is
    /// given. The MIB is the nearest one the channel's decorators already name with (the standard corpus when there is
    /// none), with the module folded in, so every name the channel had is kept. A channel whose MIB already knows the
    /// module — one a container minted after <c>AddSnmpClient</c> taught its MIB — is returned as it is.
    /// </summary>
    /// <remarks>
    /// Folded once per MIB and module (<see cref="ConditionalWeakTable{TKey, TValue}"/>, so a corpus that is replaced is
    /// not kept alive by having been asked): a client is minted per call, as a channel is, and must not fold a corpus
    /// each time.
    /// </remarks>
    /// <param name="channel">The channel the client was given.</param>
    /// <param name="module">The client's module.</param>
    internal static ISnmpChannel Knowing(this ISnmpChannel channel, MibModuleReference module)
    {
        SnmpMib? nearest = Nearest(channel);
        SnmpMib known = nearest ?? SnmpMib.Default;
        SnmpMib folded = Folds.GetValue(known, static _ => new ConditionalWeakTable<MibModuleReference, SnmpMib>())
            .GetValue(module, compiled => Knows(known, compiled) ? known : known.With(compiled));
        return nearest is not null && ReferenceEquals(folded, nearest) ? channel : channel.WithMib(folded);
    }

    private static readonly ConditionalWeakTable<SnmpMib, ConditionalWeakTable<MibModuleReference, SnmpMib>> Folds = new();

    /// <summary>
    /// <b>The MIB <paramref name="source"/> names with</b> — what an untyped read that takes a name resolves it against
    /// when the caller passes none: a tier's own MIB, or the nearest one a channel's decorators name with (a module
    /// client's includes its module); the standard corpus when it has none. If every caller had to pass the MIB the
    /// source already has, the source should know it.
    /// </summary>
    /// <param name="source">What the read runs on.</param>
    internal static SnmpMib NamesWith(this ISnmpQueryable source) => source switch
    {
        ISnmpEnvironment environment => environment.Mib,
        SnmpContainer container => container.NamingMib ?? SnmpMib.Default,
        ISnmpChannel channel => Nearest(channel) ?? SnmpMib.Default,
        _ => SnmpMib.Default,
    };

    // The MIB of the nearest naming decorator down a channel's chain.
    private static SnmpMib? Nearest(ISnmpChannel channel)
    {
        for (ISnmpChannel? link = channel; link is not null; link = (link as SnmpChannelDecorator)?.Beneath)
            if (link is MibChannel named) return named.Mib;
        return null;
    }

    // Every node the module registers is already the node this MIB has at that OID, under that name.
    private static bool Knows(SnmpMib mib, MibModuleReference module)
        => module.All(node => mib.Find(node.Oid) is { } found && found.Oid == node.Oid && found.Name == node.Name);

    /// <summary>One sample, deserialized: named and defined by the MIB, whatever the channel beneath knew.</summary>
    /// <param name="sample">The sample as the channel produced it.</param>
    /// <param name="mib">The MIB.</param>
    public static SnmpVariableSample Deserialized(this SnmpVariableSample sample, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(mib);
        Oid oid = sample.Object.Oid;
        MibNode? definition = Defining(mib, oid);
        return definition is null && sample.Object.IsResolved && sample.Definition is null && sample.Object.Name == oid.ToString()
            ? sample
            : sample with { Object = new SnmpObjectReference(mib.Describe(oid), oid), Definition = definition };
    }

    /// <summary>
    /// The object type <paramref name="oid"/> is an instance of. Usually the nearest node; but a module may
    /// register an <i>instance</i> by name — DISMAN-EVENT-MIB's <c>sysUpTimeInstance</c> is <c>sysUpTime.0</c>,
    /// a bare OBJECT IDENTIFIER with no syntax — and the definition of the value is still the object type above
    /// it (<c>sysUpTime</c>, TimeTicks). The name stays the MIB's own; only the definition climbs.
    /// </summary>
    private static MibNode? Defining(SnmpMib mib, Oid oid)
    {
        MibNode? nearest = mib.Find(oid);
        for (MibNode? node = nearest; node is not null; node = node.Oid.Length > 1 ? mib.Find(node.Oid[..^1]) : null)
            if (node.IsObjectType) return node.Kind is MibNodeKind.Scalar or MibNodeKind.Column ? node : nearest;
        return nearest;
    }

    private sealed class MibChannel(ISnmpChannel inner, SnmpMib mib) : SnmpChannelDecorator(inner)
    {
        public SnmpMib Mib => mib;

        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return NamedAsync(Inner.GetAsync(mib.Resolve(objects), cancellationToken), cancellationToken);
        }

        public override IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
            => NamedAsync(Inner.WalkAsync(mib.Resolve(root), cancellationToken), cancellationToken);

        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => NamedAsync(Inner.SetAsync(values, cancellationToken), cancellationToken);

        public override IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return NamedAsync(Inner.GetNextAsync(mib.Resolve(objects), cancellationToken), cancellationToken);
        }

        public override IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
            IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return NamedAsync(Inner.GetBulkAsync(mib.Resolve(objects), nonRepeaters, maxRepetitions, cancellationToken), cancellationToken);
        }

        private async IAsyncEnumerable<SnmpVariableSample> NamedAsync(
            IAsyncEnumerable<SnmpVariableSample> samples, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
                yield return sample.Deserialized(mib);
        }
    }
}
