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
        return channel is MibChannel { Follows: false } already && ReferenceEquals(already.Mib, mib) ? channel : new MibChannel(channel, () => mib) { Follows = false };
    }

    /// <summary>
    /// This channel, deserializing with whatever <paramref name="current"/> answers when it is asked: once per operation,
    /// so a corpus replaced while the channel lives is the one its next read names with.
    /// </summary>
    /// <param name="channel">The channel to wrap.</param>
    /// <param name="current">The MIB as it is now.</param>
    internal static ISnmpChannel Following(this ISnmpChannel channel, Func<SnmpMib> current) => new MibChannel(channel, current) { Follows = true };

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
        return nearest is not null && ReferenceEquals(Folded(nearest, module), nearest)
            ? channel
            : channel.Following(() => Folded(Nearest(channel) ?? SnmpMib.Default, module));
    }

    private static SnmpMib Folded(SnmpMib known, MibModuleReference module)
        => Folds.GetValue(known, static _ => new ConditionalWeakTable<MibModuleReference, SnmpMib>())
            .GetValue(module, compiled => Knows(known, compiled) ? known : known.With(compiled));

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
        IMibNaming naming => naming.NamingMib ?? SnmpMib.Default,
        ISnmpChannel channel => Nearest(channel) ?? SnmpMib.Default,
        _ => SnmpMib.Default,
    };

    /// <summary>
    /// Read what these references mean, by what <paramref name="mib"/> says each is: a scalar's name its one instance
    /// (.0, RFC 2578 §7.1.12), in one GET with every other instance; a column, row, table or a branch with objects
    /// beneath it, walked; an instance -- including one a module names, as DISMAN-EVENT-MIB names sysUpTime.0
    /// sysUpTimeInstance -- or an OID the MIB does not define, exactly as written. The one rule every MIB-aware read
    /// goes through: the naming channel, the tree's naming layer, and a target or branch built over a channel that does
    /// not name. A table, column or group handle says it is walked, whether or not the MIB knows its module.
    /// </summary>
    internal static IAsyncEnumerable<SnmpVariableSample> AskAsync(
        this ISnmpQueryable source, SnmpMib mib, IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken)
        => mib.AskAsync(objects, source.GetAsync, source.WalkAsync, cancellationToken);

    /// <inheritdoc cref="AskAsync(ISnmpQueryable, SnmpMib, IReadOnlyList{SnmpObjectReference}, CancellationToken)"/>
    /// <remarks>The form for a source that is itself what answers the instances -- a twin -- and so cannot ask itself.</remarks>
    internal static IAsyncEnumerable<SnmpVariableSample> AskAsync(
        this SnmpMib mib,
        IReadOnlyList<SnmpObjectReference> objects,
        Func<IReadOnlyList<SnmpObjectReference>, CancellationToken, IAsyncEnumerable<SnmpVariableSample>> get,
        Func<SnmpObjectReference, CancellationToken, IAsyncEnumerable<SnmpVariableSample>> walk,
        CancellationToken cancellationToken)
    {
        List<SnmpObjectReference> instances = new(objects.Count);
        List<SnmpObjectReference>? walked = null;
        foreach (SnmpObjectReference reference in mib.Resolve(objects))
        {
            if (mib.Find(reference.Oid) is not { } named || named.Oid != reference.Oid)
            {
                // Not the MIB's: an instance, unless a handle said it names what is beneath it. A typed read needs no MIB.
                if (reference.IsBranch) (walked ??= []).Add(reference);
                else instances.Add(reference);
            }
            else if (named.Kind is MibNodeKind.Scalar)
                instances.Add(new SnmpObjectReference($"{named.Name}.0", reference.Oid.Append(0)));
            else if (named.Kind is MibNodeKind.Column or MibNodeKind.Row or MibNodeKind.Table
                     || (named.Kind is MibNodeKind.Node or MibNodeKind.ModuleIdentity or MibNodeKind.ObjectIdentity && mib.Under(named.Oid).Skip(1).Any()))
                (walked ??= []).Add(reference);                                            // a plain OID is a branch only with something beneath it
            else
                instances.Add(reference);
        }

        IAsyncEnumerable<SnmpVariableSample> asked = instances.Count == 0 ? AsyncEnumerable.Empty<SnmpVariableSample>() : get(instances, cancellationToken);
        return walked is null ? asked : asked.Concat(walked.ToAsyncEnumerable().SelectMany(root => walk(root, cancellationToken)));
    }

    /// <summary>
    /// This source, reading names as <see cref="AskAsync(ISnmpQueryable, SnmpMib, IReadOnlyList{SnmpObjectReference}, CancellationToken)"/>
    /// does: a channel gains the naming decorator unless one is on it already; any other source -- a stand-in, a
    /// twin's node -- the same rule on its reads, and its samples named and described as a naming channel's are.
    /// </summary>
    internal static ISnmpQueryable Knowing(this ISnmpQueryable source, SnmpMib mib) => source switch
    {
        ISnmpChannel channel => Nearest(channel) is null ? channel.WithMib(mib) : channel,
        Asking already when ReferenceEquals(already.Mib, mib) => source,
        _ => new Asking(source, mib),
    };

    // A breaker beneath is still this source's: the poll over it counts a circuit it can see (beta PERF-002).
    private sealed class Asking(ISnmpQueryable inner, SnmpMib mib) : ISnmpQueryable, IFathomCircuit
    {
        public SnmpMib Mib => mib;

        public FathomCircuit Circuit => (inner as IFathomCircuit)?.Circuit ?? FathomCircuit.None;

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return inner.AskAsync(mib, objects, cancellationToken).Select(sample => sample.Deserialized(mib));
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => inner.WalkAsync(mib.Resolve(root), cancellationToken).Select(sample => sample.Deserialized(mib));
    }

    // The MIB of the nearest naming decorator down a channel's chain.
    private static SnmpMib? Nearest(ISnmpChannel channel)
    {
        for (ISnmpChannel? link = channel; link is not null; link = (link as SnmpChannelDecorator)?.Beneath)
        {
            if (link is MibChannel named) return named.Mib;
            if (link is IMibNaming { NamingMib: { } own }) return own;                       // a channel that follows another, as a keyed one does
        }

        return null;
    }

    /// <summary>The channel beneath the naming alone: the same reads of the same device, whatever they are called. Any other decorator stays, because it changes what is read.</summary>
    internal static ISnmpChannel Unnamed(this ISnmpChannel channel) => channel is MibChannel named ? named.Beneath.Unnamed() : channel;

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

    private sealed class MibChannel(ISnmpChannel inner, Func<SnmpMib> current) : SnmpChannelDecorator(inner)
    {
        public SnmpMib Mib => current();

        // Whether the MIB may be another one next time; a channel given one MIB keeps it.
        public required bool Follows { get; init; }

        // A name means every instance it names (AskAsync); polls ask through here too, so a configured watch of ifTable
        // or sysUpTime means the same as a read of it.
        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            SnmpMib mib = current();
            return Named(mib, Inner.AskAsync(mib, objects, cancellationToken));
        }

        public override IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
        {
            SnmpMib mib = current();
            return Named(mib, Inner.WalkAsync(mib.Resolve(root), cancellationToken));
        }

        // A SET names what it writes as a read does: a scalar's own OID is its one instance, .0, which is what an agent
        // can write. Anything else is written exactly as given -- a column has no meaning without the row it writes.
        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(values);
            SnmpMib mib = current();
            Varbind[] written = [.. values.Select(value => value with { Oid = mib.Instance(new SnmpObjectReference(value.Oid)).Oid })];
            return Named(mib, Inner.SetAsync(written, cancellationToken));
        }

        public override IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            SnmpMib mib = current();
            return Named(mib, Inner.GetNextAsync(mib.Resolve(objects), cancellationToken));
        }

        public override IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
            IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            SnmpMib mib = current();
            return Named(mib, Inner.GetBulkAsync(mib.Resolve(objects), nonRepeaters, maxRepetitions, cancellationToken));
        }

        // Each answer read through the MIB the request was made with: the BCL's Select, the inner read already carrying the caller's token.
        private static IAsyncEnumerable<SnmpVariableSample> Named(SnmpMib mib, IAsyncEnumerable<SnmpVariableSample> samples)
            => samples.Select(sample => sample.Deserialized(mib));
    }
}

/// <summary>
/// <b>A source that names with a MIB of its own</b> — a tier of the tree. What <see cref="MibChannelExtensions.NamesWith"/> asks a
/// source that is not a channel, so a part can learn the MIB without knowing the tree that holds it.
/// </summary>
internal interface IMibNaming
{
    /// <summary>The MIB this source names with; <see langword="null"/> when it names with whatever is beneath it.</summary>
    SnmpMib? NamingMib { get; }
}
