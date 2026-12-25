// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>How an object is named.</b> A MIB name on the way in, an OID on the wire — and the same value either
/// way, so nothing downstream has to know which one the caller wrote.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="Oid"/> is the truth and the name is a label. That ordering is what keeps the hot path free
/// of strings: a sample decoded from a reply carries the OID it already has, and only renders a name if
/// somebody asks for one. Building this the other way round — name as truth, parsed on use — costs an
/// allocation and a parse per varbind per poll, which at a thousand objects a minute is measurable garbage
/// for a string nobody reads.
/// </para>
/// <para>
/// A textual name stays unresolved until a MIB resolves it, and an unresolved reference never pretends
/// otherwise: <see cref="Covers"/> falls back to comparing names, so a tree built without a MIB behaves
/// predictably rather than silently matching nothing.
/// </para>
/// </remarks>
public readonly record struct SnmpObjectReference
{
    private readonly string? _name;

    /// <summary>A reference to nothing.</summary>
    public SnmpObjectReference() { }

    /// <summary>A reference by name, or by dotted OID.</summary>
    /// <param name="name">A MIB name (<c>sysDescr</c>) or a dotted OID (<c>1.3.6.1.2.1.1.1.0</c>).</param>
    public SnmpObjectReference(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        _name = name;
        Oid = Snmp.Oid.TryParse(name, null, out Snmp.Oid parsed) ? parsed : default;
    }

    /// <summary>A reference by OID. Its name renders on demand and costs nothing until it is asked for.</summary>
    /// <param name="oid">The object identifier.</param>
    public SnmpObjectReference(Snmp.Oid oid) => Oid = oid;

    /// <summary>A reference a MIB has resolved: the name the caller wrote, and the OID it means.</summary>
    /// <param name="name">The MIB name.</param>
    /// <param name="oid">What it resolved to.</param>
    public SnmpObjectReference(string name, Snmp.Oid oid)
    {
        ArgumentNullException.ThrowIfNull(name);
        _name = name;
        Oid = oid;
    }

    /// <summary>What it resolved to, or <see langword="default"/> while it is still just a name.</summary>
    public Snmp.Oid Oid { get; }

    /// <summary>Whether this reference knows its OID, and can therefore be compared as a position in the tree.</summary>
    public bool IsResolved => Oid.Length > 0;

    /// <summary>Whether a handle said it names everything beneath its OID: a table, a column, a group. Not part of equality: it is the same object.</summary>
    internal bool IsBranch { get; init; }

    /// <summary>The name as written, or the dotted OID when it was never named.</summary>
    public string Name => _name ?? Oid.ToString();

    /// <summary>
    /// Whether <paramref name="other"/> names this object or something beneath it.
    /// </summary>
    /// <remarks>
    /// <b>Coverage is measured in arcs, never characters.</b> A string prefix test says
    /// <c>1.3.6.1.2.1.1</c> covers <c>1.3.6.1.2.1.11</c> — because "11" starts with "1" — and the system
    /// branch would then silently swallow the interfaces branch, polling it on the wrong cadence and filing
    /// its samples under the wrong policy, with nothing above reporting an error.
    /// </remarks>
    /// <param name="other">The candidate.</param>
    public bool Covers(SnmpObjectReference other) =>
        IsResolved && other.IsResolved
            ? other.Oid.StartsWith(Oid)
            : string.Equals(Name, other.Name, StringComparison.Ordinal);

    /// <summary>
    /// This reference resolved through <paramref name="resolver"/>, or unchanged if it already knows its OID.
    /// </summary>
    /// <remarks>
    /// A function rather than a MIB, because the caller that holds a reference is not always the one that
    /// holds the corpus — an access-control view is written long before it is served, and it resolves against
    /// whichever MIB the agent it guards was composed with.
    /// </remarks>
    /// <param name="resolver">How a name becomes a position.</param>
    public SnmpObjectReference Resolve(Func<string, Oid> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return IsResolved ? this : new SnmpObjectReference(Name, resolver(Name));
    }

    /// <summary>Equality is by OID once resolved, so the same object written two ways is one object.</summary>
    /// <param name="other">The other reference.</param>
    public bool Equals(SnmpObjectReference other) =>
        IsResolved || other.IsResolved
            ? Oid.Equals(other.Oid)
            : string.Equals(Name, other.Name, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        IsResolved ? Oid.GetHashCode() : StringComparer.Ordinal.GetHashCode(Name);

    /// <inheritdoc/>
    public override string ToString() => Name;

    /// <summary>A name or dotted OID reads as a reference, so call sites stay literal.</summary>
    /// <param name="name">The MIB name or dotted OID.</param>
    public static implicit operator SnmpObjectReference(string name) => new(name);

    /// <summary>The named alternate of the <see cref="string"/> conversion.</summary>
    /// <param name="name">The MIB name or dotted OID.</param>
    public static SnmpObjectReference FromString(string name) => new(name);

    /// <summary>An OID is already a reference — the conversion the decode path takes, allocating nothing.</summary>
    /// <param name="oid">The object identifier.</param>
    public static implicit operator SnmpObjectReference(Snmp.Oid oid) => new(oid);

    /// <summary>The named alternate of the <see cref="Snmp.Oid"/> conversion.</summary>
    /// <param name="oid">The object identifier.</param>
    public static SnmpObjectReference FromOid(Snmp.Oid oid) => new(oid);

    /// <summary>The OID this reference resolved to.</summary>
    /// <remarks>
    /// A method and no longer an implicit conversion: a reference that is still only a name has no OID, and
    /// the conversion answered an empty one silently — a lossy implicit, which CONVENTIONS §0a-bis rules out.
    /// It also made a call that takes either an OID or a reference ambiguous. <see cref="Oid"/> stays the
    /// property for code that checks <see cref="IsResolved"/> itself.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The reference is a name nothing has resolved yet.</exception>
    public Snmp.Oid ToOid() => IsResolved
        ? Oid
        : throw new InvalidOperationException($"'{Name}' has not been resolved to an OID; resolve it against a MIB first (mib.Resolve)");
}

/// <summary>
/// <b>What travels up the tree.</b> One reading of one object from one target, stamped with where it came
/// from as it passes each node — because a merged stream that cannot say which switch reported 85% is not
/// an answer.
/// </summary>
/// <remarks>
/// The deserialized record, made once at the channel: the codec turns the datagram into a varbind, and the
/// channel's MIB names the object and attaches its definition — syntax, display hint, units — so nothing above
/// the channel sees bytes, bare positions or a second lookup. <see cref="Value"/> keeps its SMI tag and
/// converts with <see cref="SnmpValue.As{T}"/>; <see cref="ToString()"/> renders through the definition — an
/// enumeration's label, the display hint — by the rule <see cref="SnmpMib.Format(SnmpValue, MibNode?)"/> states.
/// </remarks>
/// <param name="Object">What was read — named when the channel had a MIB, a position otherwise.</param>
/// <param name="Value">What it said, with its SMI type.</param>
/// <param name="At">When, by the clock of the node that polled.</param>
public sealed record SnmpVariableSample(SnmpObjectReference Object, SnmpValue Value, DateTimeOffset At) : IFormattable
{
    /// <summary>The MIB's definition of the object, when the channel had one: syntax, display hint, units, description.</summary>
    public MibNode? Definition { get; init; }

    /// <summary>The target that produced it, stamped by the target node.</summary>
    public string? Target { get; init; }

    /// <summary>
    /// The very target that answered, as the node that asked it holds it. <see cref="Target"/> is what that target is
    /// called, and a name may be two devices' (one in each environment, one in each scope); this is only ever one's, so
    /// it is what an answer is given back to its device by. Internal: it is an identity, not something the device said.
    /// </summary>
    internal Snmp.SnmpTarget? AnsweredBy { get; init; }

    /// <summary>
    /// <b>The tags of the target that produced it</b>, stamped with <see cref="Target"/> — so a watch selects by them
    /// (<c>Tag("role") == "core"</c>) as a policy selects targets. Empty until a target node stamps the sample.
    /// </summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = System.Collections.Immutable.ImmutableDictionary<string, string>.Empty;

    /// <summary>The value of one of the target's tags, or <see langword="null"/> — as <see cref="Snmp.SnmpTarget.Tag"/> reads it.</summary>
    /// <param name="key">The tag's name.</param>
    public string? Tag(string key) => Tags.TryGetValue(key ?? throw new ArgumentNullException(nameof(key)), out string? value) ? value : null;

    /// <summary>
    /// <b>What another column of the same row said in the same poll</b>, as <see cref="Text"/> renders it: beside an
    /// <c>ifOperStatus</c>, <c>Column("ifAdminStatus")</c> is <c>down</c> for a port somebody shut and <c>Column("ifName")</c>
    /// is the port's name. <see langword="null"/> when the variable that polled this sample does not poll that column too, when the
    /// row has none, and for a sample that did not come from a poll (a one-time read, a store's history).
    /// </summary>
    /// <param name="name">The column's name in its MIB: <c>ifAdminStatus</c>. A table that extends another by the same index is the same row, as <c>ifXTable</c> does <c>ifTable</c>.</param>
    public string? Column(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Definition is { Kind: MibNodeKind.Column } definition && Poll?.Find(name, Object.Oid.Suffix(definition.Oid)) is { } beside && beside.TryGetValue(out _) ? beside.Text : null;
    }

    /// <summary>What the poll that read this one read with it; for <see cref="Column"/>.</summary>
    internal SnmpPollRows? Poll { get; init; }

    /// <summary>
    /// The scope it belongs to, as its path from the environment down: <c>hq/rack-1</c> for a target in <c>rack-1</c>
    /// inside <c>hq</c>, as the configuration names it. Each scope node puts its name in front on the way past, so
    /// <c>hq/rack-1</c> and <c>nyc/rack-1</c> stay apart; <see cref="InScope"/> asks for a scope and everything under it.
    /// </summary>
    public string? Scope { get; init; }

    /// <summary>
    /// Whether it came from the scope at <paramref name="path"/> or any scope beneath it: <c>InScope("hq")</c> holds for
    /// <c>hq</c> and <c>hq/rack-1</c>, never for <c>hq-2</c>. A site-wide watch written this way keeps matching as racks
    /// are added under the site.
    /// </summary>
    /// <param name="path">A scope's path, <c>hq</c> or <c>hq/rack-1</c>.</param>
    public bool InScope(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        path = path.TrimEnd('/');
        return Scope is { } scope && scope.StartsWith(path, StringComparison.Ordinal)
            && (scope.Length == path.Length || scope[path.Length] == '/');
    }

    /// <summary>The environment it belongs to, stamped by the root — so several environments merged still say which.</summary>
    public string? Environment { get; init; }

    /// <summary>
    /// <b>Why this object could not be read</b>, when it could not: the failure of the read or the poll tick that asked
    /// for it — a timeout, an open breaker, a refusal — with <see cref="Value"/> <see cref="SnmpValue.Null"/>, as a
    /// request's varbind is. <see langword="null"/> for a value.
    /// </summary>
    /// <remarks>
    /// A failure is an answer, in the same stream as the values (PHILOSOPHY-APPLIED §7.3): a read across targets says
    /// which target could not be read, once for each object it asked, and goes on with the rest — a faulted source
    /// ends that source only — and a poll tick that fails says so where it used to say nothing, so a reader can tell a
    /// device that failed from one that was silent. A read of one target is request and reply, and throws instead.
    /// Named apart from SNMP's own exceptions (RFC 3416: <c>noSuchObject</c>, <c>noSuchInstance</c>,
    /// <c>endOfMibView</c>), which are values the agent sent and which <see cref="SnmpValue.IsException"/> names.
    /// </remarks>
    public Exception? Failure { get; init; }

    /// <summary>Whether this sample is a failure and not a value: <see cref="Failure"/> says why, and <see cref="Value"/> is only the NULL a request's varbind carries.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(Failure))]
    public bool IsFailure => Failure is not null;

    /// <summary>
    /// Whether the device itself did not answer: no reply within the timeout and retries, its breaker open, or no way to send
    /// to it (<see cref="Snmp.SnmpUnreachableException"/>). <see langword="false"/> for a value, and for a failure the device
    /// answered with. What a rule about a dead device asks: <c>When: IsUnreachable</c>.
    /// </summary>
    public bool IsUnreachable => Failure is Snmp.SnmpUnreachableException;

    /// <summary>
    /// For a counter that is polled, how fast it has gone up since the poll before, in its own units a second: octets for
    /// <c>ifHCInOctets</c>, so bits are <c>Rate * 8</c>. <see langword="null"/> for the first reading, for one that went down
    /// without the device saying why, for anything that is not a counter, and for a one-time read.
    /// </summary>
    public double? Rate { get; init; }

    /// <summary>
    /// The value, when the device answered with one: <see langword="false"/> for a failure (<see cref="Failure"/>) and for
    /// one of SNMP's own exceptions (<c>noSuchObject</c>, <c>noSuchInstance</c>, <c>endOfMibView</c>), neither of which
    /// is a value to compute with. The one question a reader of a stream across devices asks of each sample.
    /// </summary>
    /// <param name="value">The value the device sent.</param>
    public bool TryGetValue(out SnmpValue value)
    {
        value = Value;
        return Failure is null && !Value.IsException;
    }

    /// <summary>The answer for an object that could not be read: its <see cref="Failure"/>, at <paramref name="at"/>.</summary>
    /// <param name="object">The object that was asked for.</param>
    /// <param name="failure">Why it could not be read.</param>
    /// <param name="at">When the failure was seen, by the clock of the node that asked.</param>
    public static SnmpVariableSample FromFailure(SnmpObjectReference @object, Exception failure, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new SnmpVariableSample(@object, SnmpValue.Null, at) { Failure = failure };
    }

    /// <summary>
    /// <b>When the device last said this counter restarted</b> — <c>ifCounterDiscontinuityTime</c>
    /// (RFC 2863 §3.1.5) or, for objects that carry no such indicator, the agent's <c>sysUpTime</c> epoch.
    /// <see langword="null"/> when nothing reported one.
    /// </summary>
    /// <remarks>
    /// A counter difference is meaningful only across an interval with no discontinuity (RFC 2578 §7.1.6),
    /// and a wrap and a reset are indistinguishable on the wire — both are "smaller than last time". The
    /// device is the only thing that knows which happened, so this is where its answer arrives. Without it a
    /// decrease can only be met with silence, which is what <c>FathomAnalysis</c> does (E1): the
    /// heuristic it replaced reported 43 M/s for a rebooted interface.
    /// </remarks>
    public DateTimeOffset? DiscontinuityAt { get; init; }

    /// <summary>
    /// This sample as seen from <paramref name="node"/> — the stamp a container adds on the way past. Each
    /// level fills only its own field, so provenance accumulates without anyone keeping a table of it.
    /// </summary>
    /// <param name="node">The name of the node yielding it.</param>
    /// <param name="tier">Which field that node fills.</param>
    public SnmpVariableSample StampedBy(string node, FathomTier tier) => tier switch
    {
        FathomTier.Target => this with { Target = Target ?? node },
        // A scope puts itself in front of the path beneath it: the innermost stamps first, so hq then rack-1 is hq/rack-1.
        FathomTier.Scope => this with { Scope = Scope is null ? node : $"{node}/{Scope}" },
        FathomTier.Environment => this with { Environment = Environment ?? node },
        _ => this,
    };

    /// <summary>
    /// This sample as its target node stamps it: the target's name and its tags. A channel names its target as it reads,
    /// but only the node holds the target as the tree settled it, so the node stamps the tags of a sample its own
    /// channel named; one another target named is left as it came.
    /// </summary>
    /// <param name="target">The target that produced it.</param>
    public SnmpVariableSample StampedBy(Snmp.SnmpTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        // Where the target sits is the tree's to say, from here up: a scope or an environment the sample came in with -- a
        // recording replayed through a twin -- is not kept, or the path the scopes above build would begin twice.
        return Target is null || string.Equals(Target, target.Name, StringComparison.Ordinal)
            ? this with { Target = target.Name, Tags = target.Tags, Scope = null, Environment = null, AnsweredBy = target }
            : this with { AnsweredBy = target };
    }

    /// <summary>
    /// <b>The value as it reads</b> — an enumeration by its label, an OCTET STRING by its DISPLAY-HINT — by the
    /// rule <see cref="SnmpMib.Format(SnmpValue, MibNode?)"/> states, from this sample's own definition.
    /// </summary>
    /// <remarks>
    /// A property, not only <see cref="ToString()"/>, because a serializer reads properties: System.Text.Json and
    /// PowerShell's <c>ConvertTo-Json</c> both walk the public members, and <see cref="Value"/> — a typed SMI value
    /// whose payload is not a property — carried only its <see cref="SnmpValue.Type"/> through them, so a
    /// serialised sample had lost what the device said (L2). <see cref="Value"/> stays the typed value; this is
    /// the same value as text, beside it. An OID value reads dotted here; a MIB names it
    /// (<see cref="SnmpMib.Format(SnmpVariableSample)"/>).
    /// </remarks>
    public string Text => SnmpMib.Empty.Format(Value, Definition);

    /// <summary>The object and its value, rendered the way its MIB says — or, for a failure, why it could not be read.</summary>
    public override string ToString() => Failure is { } failure ? $"{Object.Name} failed: {failure.Message}" : $"{Object.Name} = {Text}";

    /// <summary>
    /// The same, with a DISPLAY-HINT of the caller's choosing: <c>$"{sample:1x:}"</c> renders the value as a
    /// MAC address whatever the MIB said. Given none, the object's own hint stands, which is why a sample
    /// prints legibly with no ceremony at all.
    /// </summary>
    /// <param name="format">A DISPLAY-HINT (RFC 2579), or <see langword="null"/> or <c>G</c> (.NET's general format) for the object's own.</param>
    /// <param name="formatProvider">Unused: a hint is not culture-dependent.</param>
    public string ToString(string? format, IFormatProvider? formatProvider)
        => format is null or "" or "G" or "g" ? ToString() : $"{Object.Name} = {Value.ToString(format)}";
}

/// <summary>Which field of a sample a node fills as it passes it up.</summary>
public enum FathomTier
{
    /// <summary>A node that adds no provenance — an environment, or a variable branch.</summary>
    None,

    /// <summary>The root; it stamps <see cref="SnmpVariableSample.Environment"/>.</summary>
    Environment,


    /// <summary>A scope: fills <see cref="SnmpVariableSample.Scope"/>.</summary>
    Scope,

    /// <summary>A target: fills <see cref="SnmpVariableSample.Target"/>.</summary>
    Target,
}
