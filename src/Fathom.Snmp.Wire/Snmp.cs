// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Fathom.Snmp;

/// <summary>The SNMP protocol version carried by a message/channel.</summary>
public enum SnmpVersion : byte
{
    /// <summary>SNMPv1.</summary>
    V1 = 0,
    /// <summary>SNMPv2c.</summary>
    V2c = 1,
    /// <summary>SNMPv3 (USM).</summary>
    V3 = 3,
}

/// <summary>
/// An object identifier — an immutable sequence of arcs. A value type over a shared arc array; cheap
/// to pass, hashable, and lexicographically comparable (the ordering SNMP GETNEXT walks rely on).
/// </summary>
[CollectionBuilder(typeof(Oid), nameof(Create))]
[DebuggerDisplay("{ToString(),nq}")]
[System.Text.Json.Serialization.JsonConverter(typeof(OidJsonConverter))]
[System.ComponentModel.TypeConverter(typeof(OidTypeConverter))]
public readonly struct Oid : IEquatable<Oid>, IComparable<Oid>, IComparisonOperators<Oid, Oid, bool>, IReadOnlyList<uint>, IParsable<Oid>, ISpanParsable<Oid>, ISpanFormattable, IUtf8SpanParsable<Oid>, IUtf8SpanFormattable
{
    private readonly uint[]? _arcs;

    /// <summary>An OID of these arcs. The array is copied: an OID is a key, and a key does not change when its maker reuses a buffer.</summary>
    /// <param name="arcs">The arcs.</param>
    public Oid(uint[] arcs) => _arcs = arcs is null ? null : [.. arcs];

    private Oid(uint[] arcs, bool owned) => _arcs = owned ? arcs : [.. arcs];

    /// <summary>An OID over an array its maker has just made and will not touch again: not copied. The codec's and the parser's door.</summary>
    internal static Oid Wrap(uint[] arcs) => new(arcs, owned: true);

    /// <summary>Build an OID from arcs — enables collection-expression syntax: <c>Oid o = [1, 3, 6, 1];</c></summary>
    public static Oid Create(ReadOnlySpan<uint> arcs) => Wrap(arcs.ToArray());

    /// <summary>The arcs, as a read-only span.</summary>
    public ReadOnlySpan<uint> Arcs => _arcs;

    /// <summary>Number of arcs.</summary>
    public int Length => _arcs?.Length ?? 0;

    /// <summary>Number of arcs (<see cref="IReadOnlyCollection{T}"/>).</summary>
    public int Count => Length;

    /// <summary>The arc at <paramref name="index"/>.</summary>
    public uint this[int index] => (_arcs ?? Array.Empty<uint>())[index];   // a default Oid indexes like an empty one (range throw, never NRE)

    /// <summary>A sub-OID by range, e.g. <c>oid[..2]</c> or <c>oid[prefix.Length..]</c>.</summary>
    public Oid this[Range range] => new((_arcs ?? Array.Empty<uint>())[range]);

    /// <summary>
    /// The bytes this OID occupies once BER-encoded, tag and length included. Arcs are base-128, so a
    /// sub-identifier costs one to five octets by magnitude — which is why anything budgeting a response
    /// must ask rather than assume a fixed cost per arc.
    /// </summary>
    public int EncodedLength => Length < 2 ? 0 : Fathom.Asn.BerLength.Oid(Arcs);

    /// <summary>Enumerate the arcs — a struct enumerator, so <c>foreach (uint arc in oid)</c> never boxes (the ImmutableArray pattern).</summary>
    public ArcEnumerator GetEnumerator() => new(_arcs ?? Array.Empty<uint>());
    IEnumerator<uint> IEnumerable<uint>.GetEnumerator() => ((IEnumerable<uint>)(_arcs ?? Array.Empty<uint>())).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)(_arcs ?? Array.Empty<uint>())).GetEnumerator();

    /// <summary>The allocation-free arc enumerator <c>foreach</c> binds to.</summary>
    [SuppressMessage("Design", "CA1034:Nested types should not be visible",
        Justification = "a struct enumerator nests in the collection it walks and is public only so the pattern-based foreach can bind to it: ImmutableArray<T>.Enumerator, Span<T>.Enumerator")]
    [SuppressMessage("Performance", "CA1815:Override equals and operator equals on value types",
        Justification = "an enumerator is never compared; the BCL's own struct enumerators (List<T>.Enumerator) define no equality either")]
    public struct ArcEnumerator
    {
        private readonly uint[] _arcs;
        private int _index;
        internal ArcEnumerator(uint[] arcs) { _arcs = arcs; _index = -1; }
        /// <summary>The current arc.</summary>
        public readonly uint Current => _arcs[_index];
        /// <summary>Advance to the next arc.</summary>
        public bool MoveNext() => ++_index < _arcs.Length;
    }

    /// <summary>Parse a dotted OID (e.g. <c>1.3.6.1.2.1.1.1.0</c>); throws on malformed input.</summary>
    public static Oid Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);   // null is an argument error, never a format error
        return Parse(text.AsSpan(), null);
    }

    /// <inheritdoc/>
    public static Oid Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);

    /// <inheritdoc/>
    public static Oid Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out Oid oid) ? oid : throw new FormatException($"'{s}' is not a valid OID");

    /// <summary>Try to parse a dotted OID without throwing.</summary>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out Oid result) => TryParse(s.AsSpan(), null, out result);

    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out Oid result) => TryParse(s.AsSpan(), provider, out result);

    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Oid result)
    {
        result = default;
        s = s.Trim().TrimStart('.');
        if (s.IsEmpty) return false;
        int count = 1;
        foreach (char c in s) if (c == '.') count++;
        var arcs = new uint[count];
        int idx = 0, start = 0;
        for (int i = 0; i <= s.Length; i++)
        {
            if (i != s.Length && s[i] != '.') continue;
            ReadOnlySpan<char> part = s[start..i];
            if (part.IsEmpty || !uint.TryParse(part, CultureInfo.InvariantCulture, out arcs[idx++])) return false;
            start = i + 1;
        }
        result = Oid.Wrap(arcs);
        return true;
    }

    /// <summary>A child OID with <paramref name="arc"/> appended.</summary>
    public Oid Append(uint arc)
    {
        var arcs = new uint[Length + 1];
        Arcs.CopyTo(arcs);
        arcs[Length] = arc;
        return Oid.Wrap(arcs);
    }

    /// <summary>
    /// This OID with <paramref name="suffix"/>'s arcs appended — the inverse of <see cref="Suffix"/>, and how
    /// a column OID and an index become the instance that is actually asked for.
    /// </summary>
    /// <param name="suffix">The arcs to append.</param>
    public Oid Concat(Oid suffix)
    {
        if (suffix.Length == 0) return this;
        if (Length == 0) return suffix;

        var arcs = new uint[Length + suffix.Length];
        Arcs.CopyTo(arcs);
        suffix.Arcs.CopyTo(arcs.AsSpan(Length));
        return Oid.Wrap(arcs);
    }

    /// <summary>The arcs after <paramref name="prefix"/> (the instance/index suffix), or empty if not a prefix.</summary>
    public Oid Suffix(Oid prefix)
        => StartsWith(prefix) ? Oid.Wrap(Arcs[prefix.Length..].ToArray()) : default;

    /// <summary>Whether this OID starts with <paramref name="prefix"/> (subtree containment).</summary>
    public bool StartsWith(Oid prefix) => Arcs.StartsWith(prefix.Arcs); // vectorized MemoryExtensions

    /// <inheritdoc/>
    public int CompareTo(Oid other) => Arcs.SequenceCompareTo(other.Arcs); // vectorized; identical semantics for uint arcs

    /// <summary>Lexicographic arc order — the MIB tree order.</summary>
    public static bool operator <(Oid left, Oid right) => left.CompareTo(right) < 0;
    /// <summary>Lexicographic arc order.</summary>
    public static bool operator >(Oid left, Oid right) => left.CompareTo(right) > 0;
    /// <summary>Lexicographic arc order.</summary>
    public static bool operator <=(Oid left, Oid right) => left.CompareTo(right) <= 0;
    /// <summary>Lexicographic arc order.</summary>
    public static bool operator >=(Oid left, Oid right) => left.CompareTo(right) >= 0;

    /// <inheritdoc/>
    public bool Equals(Oid other) => Arcs.SequenceEqual(other.Arcs);

    /// <summary>Value equality over the arcs.</summary>
    public static bool operator ==(Oid left, Oid right) => left.Equals(right);
    /// <summary>Value inequality over the arcs.</summary>
    public static bool operator !=(Oid left, Oid right) => !left.Equals(right);
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Oid o && Equals(o);
    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Arcs)); // one bulk mix, no per-arc loop
        return hc.ToHashCode();
    }
    /// <inheritdoc/>
    public override string ToString() => _arcs is null ? string.Empty : string.Join('.', _arcs);

    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();

    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        // Format arcs directly into the destination — calling ToString() first would defeat ISpanFormattable.
        charsWritten = 0;
        ReadOnlySpan<uint> arcs = Arcs;
        for (int i = 0; i < arcs.Length; i++)
        {
            if (i > 0)
            {
                if (charsWritten >= destination.Length) { charsWritten = 0; return false; }
                destination[charsWritten++] = '.';
            }

            if (!arcs[i].TryFormat(destination[charsWritten..], out int arcChars, default, System.Globalization.CultureInfo.InvariantCulture)) { charsWritten = 0; return false; }
            charsWritten += arcChars;
        }

        return true;
    }
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        // The same walk as the UTF-16 form, into bytes: an OID's text is ASCII digits and dots, so nothing transcodes.
        bytesWritten = 0;
        ReadOnlySpan<uint> arcs = Arcs;
        for (int i = 0; i < arcs.Length; i++)
        {
            if (i > 0)
            {
                if (bytesWritten >= utf8Destination.Length) { bytesWritten = 0; return false; }
                utf8Destination[bytesWritten++] = (byte)'.';
            }

            if (!arcs[i].TryFormat(utf8Destination[bytesWritten..], out int arcBytes, default, System.Globalization.CultureInfo.InvariantCulture)) { bytesWritten = 0; return false; }
            bytesWritten += arcBytes;
        }

        return true;
    }
    /// <inheritdoc/>
    public static Oid Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<Oid>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Oid result) => Utf8Text.TryParse(utf8Text, provider, out result);
}

/// <summary>The SMI base types a value can carry (RFC 2578 + the SNMPv2 exception markers).</summary>
public enum SmiType : byte
{
    /// <summary>INTEGER (signed).</summary>
    Integer,
    /// <summary>OCTET STRING.</summary>
    OctetString,
    /// <summary>NULL.</summary>
    Null,
    /// <summary>OBJECT IDENTIFIER.</summary>
    ObjectIdentifier,
    /// <summary>IpAddress.</summary>
    IpAddress,
    /// <summary>Counter32.</summary>
    Counter32,
    /// <summary>Gauge32 / Unsigned32.</summary>
    Gauge32,
    /// <summary>TimeTicks.</summary>
    TimeTicks,
    /// <summary>Opaque.</summary>
    Opaque,
    /// <summary>Counter64.</summary>
    Counter64,
    /// <summary>noSuchObject (v2 exception).</summary>
    NoSuchObject,
    /// <summary>noSuchInstance (v2 exception).</summary>
    NoSuchInstance,
    /// <summary>endOfMibView (v2 exception).</summary>
    EndOfMibView,
}

/// <summary>Bridges SMI syntaxes to the CLR type system.</summary>
public static class SmiTypeExtensions
{
    /// <summary>
    /// The canonical CLR type a value of this syntax converts to via <see cref="SnmpValue.As{T}"/> — so a caller
    /// can discover the .NET type an object yields (<c>mib.ClrTypeOf(oid)</c>) before reading it. Null for NULL and
    /// the v2 exception markers, which carry no value.
    /// </summary>
    public static Type? ClrType(this SmiType type) => type switch
    {
        SmiType.Integer => typeof(long),
        SmiType.OctetString => typeof(byte[]),
        SmiType.ObjectIdentifier => typeof(Oid),
        SmiType.IpAddress => typeof(IPAddress),
        SmiType.Counter32 => typeof(uint),
        SmiType.Gauge32 => typeof(uint),
        SmiType.TimeTicks => typeof(TimeSpan),
        SmiType.Opaque => typeof(byte[]),
        SmiType.Counter64 => typeof(ulong),
        _ => null, // Null / noSuchObject / noSuchInstance / endOfMibView
    };
}

/// <summary>
/// A typed SMI value. A readonly struct discriminated by <see cref="Type"/>: numeric payloads live in
/// a <see cref="long"/> field, reference payloads (octet bytes, OID) in an object reference — so the
/// common numeric/exception values are allocation-free.
/// </summary>
[DebuggerDisplay("{Type}: {ToString(),nq}")]
[System.Text.Json.Serialization.JsonConverter(typeof(SnmpValueJsonConverter))]
public readonly struct SnmpValue : IEquatable<SnmpValue>, IFormattable, ISpanFormattable, IUtf8SpanFormattable,
    IComparisonOperators<SnmpValue, int, bool>, IComparisonOperators<SnmpValue, long, bool>, IComparisonOperators<SnmpValue, double, bool>,
    IComparisonOperators<SnmpValue, uint, bool>, IComparisonOperators<SnmpValue, ulong, bool>
{
    private readonly long _num;
    private readonly object? _ref;   // byte[] for OctetString/Opaque/IpAddress; uint[] for OID

    /// <summary>
    /// Semantic (wire-value) equality: same SMI type and same payload — numeric values by number, byte-backed
    /// values by content, OIDs by arcs. This is the one definition of "did the value change" the whole SDK uses
    /// (watch change detection, result diffing, dataflow distinct-until-changed).
    /// </summary>
    public bool Equals(SnmpValue other)
    {
        if (Type != other.Type) return false;
        return Type switch
        {
            SmiType.Integer => AsInt64() == other.AsInt64(),
            SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks or SmiType.Counter64 => AsUInt64() == other.AsUInt64(),
            SmiType.OctetString or SmiType.Opaque or SmiType.IpAddress => AsBytes().SequenceEqual(other.AsBytes()),
            SmiType.ObjectIdentifier => AsOid().Equals(other.AsOid()),
            _ => true,
        };
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is SnmpValue other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Type);
        switch (Type)
        {
            case SmiType.Integer: hash.Add(AsInt64()); break;
            case SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks or SmiType.Counter64: hash.Add(AsUInt64()); break;
            case SmiType.OctetString or SmiType.Opaque or SmiType.IpAddress: hash.AddBytes(AsBytes()); break;
            case SmiType.ObjectIdentifier: hash.Add(AsOid()); break;
        }

        return hash.ToHashCode();
    }

    /// <summary>Semantic equality (see <see cref="Equals(SnmpValue)"/>).</summary>
    public static bool operator ==(SnmpValue left, SnmpValue right) => left.Equals(right);

    /// <summary>Semantic inequality.</summary>
    public static bool operator !=(SnmpValue left, SnmpValue right) => !left.Equals(right);

    // ── a number is compared as the number it is ─────────────────────────────────────────────────────
    // A rule says Value > 90, not Value.ToInt64() > 90: an INTEGER, a counter, a gauge and TimeTicks are numbers, and
    // compare with a number as one -- exactly, a Counter64 past long's range included. A value that is no number (a
    // string, an OID, an exception) holds no comparison and equals no number, as a missing tag reads as no match: a
    // predicate over a fleet never throws on the device whose object is not a number.

    /// <summary>The number this value is, exactly, or <see langword="null"/> when its syntax is not a number.</summary>
    /// <remarks>A <see cref="decimal"/>, which holds every counter exactly, and which a serializer that writes an object's properties, as PowerShell's ConvertTo-Json does, knows for a number.</remarks>
    public decimal? Number => Whole is { } whole ? (decimal)whole : null;

    private Int128? Whole => Type switch
    {
        SmiType.Integer => AsInt64(),
        SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks or SmiType.Counter64 => AsUInt64(),
        _ => null,
    };

    private int? Order(long other) => Whole is { } number ? number.CompareTo((Int128)other) : null;

    private int? Order(ulong other) => Whole is { } number ? number.CompareTo((Int128)other) : null;

    // Exactly when the double is a whole number (a Counter64 past 2^53 is not rounded to its neighbour), else as doubles.
    private int? Order(double other) => Whole is not { } number || double.IsNaN(other) ? null
        : double.IsInteger(other) && Math.Abs(other) < 1e38 ? number.CompareTo((Int128)other)
        : ((double)number).CompareTo(other);

    // int as well as long: an expression tree binds an operator by its exact operand types, and a text predicate's
    // literal (Value > 90) is an int -- so without these a rule written as text would not find the long ones.

    /// <summary>Whether a numeric value is the number; a value that is no number is none.</summary>
    public static bool operator ==(SnmpValue left, int right) => left.Order(right) == 0;
    /// <summary>Whether the value is not that number (also when it is no number).</summary>
    public static bool operator !=(SnmpValue left, int right) => left.Order(right) != 0;
    /// <summary>Whether a numeric value is less than the number.</summary>
    public static bool operator <(SnmpValue left, int right) => left.Order(right) < 0;
    /// <summary>Whether a numeric value is greater than the number.</summary>
    public static bool operator >(SnmpValue left, int right) => left.Order(right) > 0;
    /// <summary>Whether a numeric value is at most the number.</summary>
    public static bool operator <=(SnmpValue left, int right) => left.Order(right) <= 0;
    /// <summary>Whether a numeric value is at least the number.</summary>
    public static bool operator >=(SnmpValue left, int right) => left.Order(right) >= 0;

    /// <summary>Whether a numeric value is the number; a value that is no number is none.</summary>
    public static bool operator ==(SnmpValue left, long right) => left.Order(right) == 0;
    /// <summary>Whether the value is not that number (also when it is no number).</summary>
    public static bool operator !=(SnmpValue left, long right) => left.Order(right) != 0;
    /// <summary>Whether a numeric value is less than the number.</summary>
    public static bool operator <(SnmpValue left, long right) => left.Order(right) < 0;
    /// <summary>Whether a numeric value is greater than the number.</summary>
    public static bool operator >(SnmpValue left, long right) => left.Order(right) > 0;
    /// <summary>Whether a numeric value is at most the number.</summary>
    public static bool operator <=(SnmpValue left, long right) => left.Order(right) <= 0;
    /// <summary>Whether a numeric value is at least the number.</summary>
    public static bool operator >=(SnmpValue left, long right) => left.Order(right) >= 0;

    /// <summary>Whether a numeric value is the number; a value that is no number is none.</summary>
    public static bool operator ==(SnmpValue left, double right) => left.Order(right) == 0;
    /// <summary>Whether the value is not that number (also when it is no number).</summary>
    public static bool operator !=(SnmpValue left, double right) => left.Order(right) != 0;
    /// <summary>Whether a numeric value is less than the number.</summary>
    public static bool operator <(SnmpValue left, double right) => left.Order(right) < 0;
    /// <summary>Whether a numeric value is greater than the number.</summary>
    public static bool operator >(SnmpValue left, double right) => left.Order(right) > 0;
    /// <summary>Whether a numeric value is at most the number.</summary>
    public static bool operator <=(SnmpValue left, double right) => left.Order(right) <= 0;
    /// <summary>Whether a numeric value is at least the number.</summary>
    public static bool operator >=(SnmpValue left, double right) => left.Order(right) >= 0;

    // uint: a Gauge32 or Counter32 compared with the number it was read into. Both unsigned widths are stated, since a uint converts as well to long as to ulong and would otherwise be ambiguous.

    /// <summary>Whether a numeric value is the number; a value that is no number is none.</summary>
    public static bool operator ==(SnmpValue left, uint right) => left.Order((ulong)right) == 0;
    /// <summary>Whether the value is not that number (also when it is no number).</summary>
    public static bool operator !=(SnmpValue left, uint right) => left.Order((ulong)right) != 0;
    /// <summary>Whether a numeric value is below the number.</summary>
    public static bool operator <(SnmpValue left, uint right) => left.Order((ulong)right) < 0;
    /// <summary>Whether a numeric value is above the number.</summary>
    public static bool operator >(SnmpValue left, uint right) => left.Order((ulong)right) > 0;
    /// <summary>Whether a numeric value is at most the number.</summary>
    public static bool operator <=(SnmpValue left, uint right) => left.Order((ulong)right) <= 0;
    /// <summary>Whether a numeric value is at least the number.</summary>
    public static bool operator >=(SnmpValue left, uint right) => left.Order((ulong)right) >= 0;

    // ulong: a Counter64 compared exactly, past long's range and past a double's precision. Both unsigned widths are stated, since a uint converts as well to long as to ulong and would otherwise be ambiguous.

    /// <summary>Whether a numeric value is the number; a value that is no number is none.</summary>
    public static bool operator ==(SnmpValue left, ulong right) => left.Order((ulong)right) == 0;
    /// <summary>Whether the value is not that number (also when it is no number).</summary>
    public static bool operator !=(SnmpValue left, ulong right) => left.Order((ulong)right) != 0;
    /// <summary>Whether a numeric value is below the number.</summary>
    public static bool operator <(SnmpValue left, ulong right) => left.Order((ulong)right) < 0;
    /// <summary>Whether a numeric value is above the number.</summary>
    public static bool operator >(SnmpValue left, ulong right) => left.Order((ulong)right) > 0;
    /// <summary>Whether a numeric value is at most the number.</summary>
    public static bool operator <=(SnmpValue left, ulong right) => left.Order((ulong)right) <= 0;
    /// <summary>Whether a numeric value is at least the number.</summary>
    public static bool operator >=(SnmpValue left, ulong right) => left.Order((ulong)right) >= 0;

    /// <summary>How a numeric value orders against a number: negative, zero or positive; <see langword="null"/> when it is no number.</summary>
    /// <param name="other">The number.</param>
    public int? CompareTo(long other) => Order(other);

    /// <summary>How a numeric value orders against a number: negative, zero or positive; <see langword="null"/> when it is no number.</summary>
    /// <param name="other">The number.</param>
    public int? CompareTo(int other) => Order(other);

    /// <summary>How a numeric value orders against a number: negative, zero or positive; <see langword="null"/> when it is no number.</summary>
    /// <param name="other">The number.</param>
    public int? CompareTo(double other) => Order(other);

    private SnmpValue(SmiType type, long num, object? @ref)
    {
        _kind = (byte)(type + 1);
        _num = num;
        _ref = @ref;
    }

    // The type, kept one above its number, so that the all-zero value says "no type" and not the enum's first member.
    private readonly byte _kind;

    /// <summary>
    /// The SMI type of this value. <see langword="default"/> is <see cref="SmiType.Null"/>: a value nobody made is
    /// no value, not an INTEGER 0 that reads like a real answer (design review API-01).
    /// </summary>
    public SmiType Type => _kind == 0 ? SmiType.Null : (SmiType)(_kind - 1);

    /// <summary>
    /// This value's two parts — the number and the bytes — for a store that must round-trip it exactly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Persistence needs the value <b>as it is</b>, not as some rendering of it: a Counter32 written as text
    /// and read back as a string is no longer a counter, and a Gauge32 stored as an Int64 loses the type
    /// that says how to graph it. Keeping the tag and the payload separate is what makes a stored reading
    /// come back as what it was.
    /// </para>
    /// <para>
    /// Deliberately not a serialization format. It is the shape a relational column pair takes, and it is
    /// why the durable tier can index on the OID and the instant rather than scanning a blob.
    /// </para>
    /// </remarks>
    /// <param name="number">A numeric value's number; zero for the others.</param>
    /// <param name="payload">A string, opaque, address or OID value's bytes; <see langword="null"/> otherwise.</param>
    public void Deconstruct(out long number, out byte[]? payload)
    {
        number = _num;
        payload = _ref switch
        {
            byte[] bytes => [.. bytes],
            uint[] arcs => System.Runtime.InteropServices.MemoryMarshal.AsBytes(arcs.AsSpan()).ToArray(),
            _ => null,
        };
    }

    /// <summary>Rebuild a value from its type and parts — the inverse of <see cref="Deconstruct"/>.</summary>
    /// <param name="type">The SMI type it was.</param>
    /// <param name="number">The number it carried.</param>
    /// <param name="payload">The bytes it carried.</param>
    public static SnmpValue FromParts(SmiType type, long number, byte[]? payload) => type switch
    {
        SmiType.ObjectIdentifier when payload is not null
            => new SnmpValue(type, 0, System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(payload).ToArray()),
        _ => new SnmpValue(type, number, payload is null ? null : (byte[])[.. payload]),
    };

    /// <summary>A signed INTEGER.</summary>
    public static SnmpValue Integer(long value) => new(SmiType.Integer, value, null);
    /// <summary>A NULL.</summary>
    public static SnmpValue Null { get; } = new(SmiType.Null, 0, null);
    /// <summary>An OCTET STRING. The bytes are copied.</summary>
    public static SnmpValue OctetString(byte[] bytes) => new(SmiType.OctetString, 0, Copy(bytes));
    /// <summary>
    /// An OCTET STRING holding <paramref name="text"/>'s UTF-8 octets: an <c>SnmpAdminString</c> as RFC 3411 §5 defines it,
    /// and a <c>DisplayString</c> (RFC 2579) when the text is ASCII — what <c>sysName</c>, <c>sysDescr</c> and
    /// <c>ifDescr</c> hold, without spelling the encoding at every call.
    /// </summary>
    /// <param name="text">The text.</param>
    public static SnmpValue OctetString(string text)
        => new(SmiType.OctetString, 0, System.Text.Encoding.UTF8.GetBytes(text ?? throw new ArgumentNullException(nameof(text))));
    /// <summary>An Opaque. The bytes are copied.</summary>
    public static SnmpValue Opaque(byte[] bytes) => new(SmiType.Opaque, 0, Copy(bytes));
    /// <summary>An IpAddress (4 bytes). The bytes are copied.</summary>
    public static SnmpValue IpAddress(byte[] four) => new(SmiType.IpAddress, 0, Copy(four));

    // A value is immutable, so it does not share the array it was made from (design review API-03).
    private static byte[] Copy(byte[] bytes) => [.. bytes ?? throw new ArgumentNullException(nameof(bytes))];

    /// <summary>A value over octets its maker has just made and will not touch again: not copied. The decoder's door.</summary>
    internal static SnmpValue Owned(SmiType type, byte[] octets) => new(type, 0, octets);

    /// <summary>
    /// An IpAddress from an <see cref="IPAddress"/>, refusing anything SMI cannot carry.
    /// <para>
    /// RFC 2578 fixes IpAddress at four octets, and there is no IPv6 SMI type — an IPv6 address belongs in
    /// an <c>InetAddress</c> OCTET STRING, not here. The <c>byte[]</c> overload takes the octets as given, so
    /// a value of another length can still be built in code (it renders as hex) — which is how an agent is
    /// shown the malformed one RFC 3416 §4.2.5 has it refuse. A peer cannot produce one: the decoder refuses
    /// an IpAddress that is not four octets (RFC 2578 §7.1.5), as it refuses every value outside its syntax's
    /// bounds. This overload is the AUTHORING path, where the caller has the address type in hand and a
    /// mistake would put a malformed value on the wire under Fathom's name.
    /// </para>
    /// </summary>
    /// <param name="address">The address; must be IPv4.</param>
    public static SnmpValue IpAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException($"SMI IpAddress is four octets (RFC 2578); '{address}' is {address.AddressFamily}", nameof(address));
        return IpAddress(address.GetAddressBytes());
    }
    /// <summary>An OBJECT IDENTIFIER value.</summary>
    public static SnmpValue ObjectIdentifier(Oid oid) => new(SmiType.ObjectIdentifier, 0, oid.Arcs.ToArray());
    /// <summary>A Counter32.</summary>
    public static SnmpValue Counter32(uint value) => new(SmiType.Counter32, value, null);
    /// <summary>A Gauge32 / Unsigned32.</summary>
    public static SnmpValue Gauge32(uint value) => new(SmiType.Gauge32, value, null);
    /// <summary>A TimeTicks.</summary>
    public static SnmpValue TimeTicks(uint value) => new(SmiType.TimeTicks, value, null);
    /// <summary>A Counter64.</summary>
    public static SnmpValue Counter64(ulong value) => new(SmiType.Counter64, unchecked((long)value), null);
    /// <summary>A v2 exception value (noSuchObject / noSuchInstance / endOfMibView).</summary>
    public static SnmpValue Exception(SmiType exceptionType) => new(exceptionType, 0, null);

    /// <summary>
    /// The bytes this value occupies once BER-encoded, tag and length included — the same arithmetic the
    /// codec performs, asked without encoding. An agent deciding whether a response fits the requester's
    /// budget must know this exactly: a guess that runs low emits the oversized message that <c>tooBig</c>
    /// exists to prevent.
    /// </summary>
    public int EncodedLength => Fathom.Asn.BerLength.Tlv(Type switch
    {
        SmiType.Integer => Fathom.Asn.BerLength.SignedIntegerContent(AsInt64()),
        SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks or SmiType.Counter64
            => Fathom.Asn.BerLength.UnsignedIntegerContent(AsUInt64()),
        SmiType.OctetString or SmiType.Opaque or SmiType.IpAddress => AsBytes().Length,
        SmiType.ObjectIdentifier => Fathom.Asn.BerLength.OidContent(AsOid().Arcs),
        _ => 0,   // NULL and the v2 exception values carry no content
    });

    /// <summary>
    /// The number field as it is, whatever the type: the unchecked view, for code that has already looked at
    /// <see cref="Type"/>. Zero for a value that is no number. Prefer <see cref="ToInt64"/> or <see cref="TryGetInt64"/>, which check.
    /// </summary>
    public long AsInt64() => _num;
    /// <summary>The number field as unsigned, whatever the type: unchecked, as <see cref="AsInt64"/>. Prefer <see cref="ToUInt64"/> or <see cref="TryGetUInt64"/>.</summary>
    public ulong AsUInt64() => unchecked((ulong)_num);
    /// <summary>The raw bytes (OctetString/Opaque/IpAddress) as a view; empty for any other type.</summary>
    public ReadOnlySpan<byte> AsBytes() => _ref as byte[];
    /// <summary>The OID, or the empty OID for a value that is not one: unchecked. Prefer <see cref="ToOid"/> or <see cref="TryGetOid"/>.</summary>
    public Oid AsOid() => _ref is uint[] arcs ? Oid.Wrap(arcs) : default;

    /// <summary>The value as a signed 64-bit integer, when it is a number that fits one.</summary>
    /// <param name="value">The number, or zero.</param>
    /// <returns><see langword="false"/> for a value that is no number (a string, an OID, NULL, an exception) or a Counter64 past <see cref="long.MaxValue"/>.</returns>
    public bool TryGetInt64(out long value)
    {
        if (Whole is { } number && number <= long.MaxValue)
        {
            value = (long)number;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>The value as an unsigned 64-bit integer, when it is a number that is not negative.</summary>
    /// <param name="value">The number, or zero.</param>
    /// <returns><see langword="false"/> for a value that is no number, or a negative INTEGER.</returns>
    public bool TryGetUInt64(out ulong value)
    {
        if (Whole is { } number && number >= 0)
        {
            value = (ulong)number;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>The value as an OID, when it is an OBJECT IDENTIFIER.</summary>
    /// <param name="value">The OID, or the empty one.</param>
    public bool TryGetOid(out Oid value)
    {
        value = AsOid();
        return Type is SmiType.ObjectIdentifier;
    }

    /// <summary>The value's octets, when it carries octets (OCTET STRING, Opaque, IpAddress).</summary>
    /// <param name="value">The octets as a view, or empty.</param>
    public bool TryGetBytes(out ReadOnlySpan<byte> value)
    {
        value = AsBytes();
        return Type is SmiType.OctetString or SmiType.Opaque or SmiType.IpAddress;
    }

    // The checked conversions' one refusal and one range check: a value that is no number has no number to give,
    // and a number that does not fit is not silently another number.
    private Int128 Numeric(Type target) => Whole ?? throw CannotConvert(target);

    private static T Fit<T>(Int128 number) where T : System.Numerics.INumber<T> => T.CreateChecked(number);

    /// <summary>Whether this is one of the SNMPv2 exception markers.</summary>
    public bool IsException => Type is SmiType.NoSuchObject or SmiType.NoSuchInstance or SmiType.EndOfMibView;

    /// <summary>A natural rendering of the value: numbers plainly, printable octets as text (else hex),
    /// TimeTicks as a duration, IpAddress dotted, OID dotted, exceptions by name.</summary>
    public override string ToString() => Type switch
    {
        SmiType.Integer => AsInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
        SmiType.Counter32 or SmiType.Gauge32 or SmiType.Counter64 => AsUInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
        SmiType.TimeTicks => new TimeTicks((uint)AsUInt64()).ToString(),
        SmiType.OctetString or SmiType.Opaque => RenderOctets(AsBytes()),
        SmiType.IpAddress => AsBytes().Length == 4 ? new IPAddress(AsBytes().ToArray()).ToString() : Convert.ToHexString(AsBytes()),
        SmiType.ObjectIdentifier => AsOid().ToString(),
        SmiType.Null => string.Empty,
        _ => char.ToLowerInvariant(Type.ToString()[0]) + Type.ToString()[1..], // noSuchObject, endOfMibView, …
    };

    /// <summary>
    /// Render the value per a MIB DISPLAY-HINT (RFC 2579), falling back to <see cref="ToString()"/>.
    /// </summary>
    /// <remarks>
    /// <b>The hint IS the format string.</b> RFC 2579 gives every object a DISPLAY-HINT saying how its value
    /// should read — <c>1x:</c> for a MAC address, <c>d-2</c> for hundredths — and .NET already has a
    /// mechanism for "render this value that way": the format specifier. So this is
    /// <see cref="IFormattable"/>'s implementation rather than a method beside it, and
    /// <c>$"{value:1x:}"</c>, <c>string.Format</c>, <c>CompositeFormat</c> and
    /// <see cref="ISpanFormattable"/> all render a value the way its MIB says. A hint-shaped string that
    /// worked as a method and was silently dropped by interpolation was a trap worth closing.
    /// <para>
    /// <c>G</c> (and <c>g</c>) is .NET's general format, which every <see cref="IFormattable"/> accepts and which
    /// a shell or a composite format passes freely; it means the natural rendering. A hint that names no RFC 2579
    /// display format is no hint either, so the value renders as one that declared none — never as raw octets.
    /// </para>
    /// </remarks>
    /// <param name="displayHint">The DISPLAY-HINT, or <see langword="null"/> for the plain rendering.</param>
    public string ToString(string? displayHint) => Type switch
    {
        _ when displayHint is null or "" or "G" or "g" => ToString(),
        SmiType.Integer => DisplayHint.FormatInteger(displayHint, AsInt64()),
        // A convention over an unsigned type takes an integer hint too (a temperature in hundredths as Gauge32 `d-2`),
        // as net-snmp applies it; every 32-bit value fits a long.
        SmiType.Gauge32 or SmiType.Counter32 when DisplayHint.IsIntegerHint(displayHint) => DisplayHint.FormatInteger(displayHint, AsInt64()),
        SmiType.OctetString or SmiType.Opaque when DisplayHint.IsOctetHint(displayHint) => DisplayHint.FormatOctets(displayHint, AsBytes()),
        _ => ToString(),
    };

    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => ToString(format);

    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        string rendered = ToString(format.IsEmpty ? null : new string(format));
        if (rendered.TryCopyTo(destination))
        {
            charsWritten = rendered.Length;
            return true;
        }

        charsWritten = 0;
        return false;
    }
    /// <inheritdoc/>
    /// <remarks>The rendering is the one string <see cref="TryFormat(Span{char}, out int, ReadOnlySpan{char}, IFormatProvider?)"/> copies, encoded once.</remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => System.Text.Encoding.UTF8.TryGetBytes(ToString(format.IsEmpty ? null : new string(format)), utf8Destination, out bytesWritten);

    // An OCTET STRING is bytes, and the useful rendering depends on whether they are text. The test used to
    // be "any byte above 0x7E means binary", which makes every non-English device name a hex blob: a
    // Japanese sysDescr printed as 0xE5A4A7... — correct, and useless in a report.
    //
    // Valid UTF-8 is the better signal, because that is what RFC 3411's SnmpAdminString says these objects
    // carry and what devices send. Genuinely binary octets — a MAC address, a raw blob — are almost never
    // valid UTF-8, and a control character says "not text" whatever the encoding, so both still render hex.
    // Utf8.IsValid is the strict decoder's own test, asked without an exception; SearchValues is the scan, vectorised,
    // built from char.IsControl itself so the set is exactly the one the per-character loop it replaced asked about.
    private static string RenderOctets(ReadOnlySpan<byte> bytes)
    {
        if (!System.Text.Unicode.Utf8.IsValid(bytes)) return "0x" + Convert.ToHexString(bytes);   // not UTF-8 → not text
        string text = SnmpText.AdminString.GetString(bytes);
        return text.AsSpan().ContainsAny(NotText) ? "0x" + Convert.ToHexString(bytes) : text;
    }

    private static readonly System.Buffers.SearchValues<char> NotText = System.Buffers.SearchValues.Create(
        [.. Enumerable.Range(0, 0xA0).Select(code => (char)code).Where(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r'))]);

    // ---- casting IN (target → CLR): SnmpValue knows its type, so these reinterpret its payload ----

    /// <summary>
    /// Encode a CLR value (or its text) as the <see cref="SnmpValue"/> its MIB syntax calls for — the inverse
    /// of <see cref="As{T}"/>, and the ONE coercion every writing face shares (typed SET projections, the
    /// PowerShell value/binding parameters, agent seeding). Unknown or absent syntax encodes as an OCTET
    /// STRING of the value's text. An OBJECT IDENTIFIER accepts an <see cref="Oid"/> or its dotted text.
    /// </summary>
    /// <param name="value">The CLR value or its invariant text.</param>
    /// <param name="syntax">The declared SMI syntax, when known.</param>
    public static SnmpValue From(object? value, SmiType? syntax)
    {
        System.Globalization.CultureInfo ic = System.Globalization.CultureInfo.InvariantCulture;

        // Every named SmiType has its own arm, and the last arm THROWS rather than guessing. What was here
        // before was `_ => OctetString(the value's text)`, so every syntax the switch had not been taught
        // fell out as text: an IPAddress went on the wire as the eight ASCII bytes "10.0.0.1" under tag 0x04
        // instead of four octets under tag 0x40, and no peer could read it.
        //
        // A C# enum cannot be made exhaustive at compile time -- it is open by definition, every byte is a
        // legal SmiType, so a catch-all is unavoidable and CS8524 says so. The enforcement available is
        // therefore: no arm may guess, and `Every_smi_syntax_has_a_way_onto_the_wire` walks
        // Enum.GetValues<SmiType>() so a member added without an arm fails a test rather than shipping.
        return syntax switch
        {
            // Integer32 (RFC 2578 §7.1.1): held to its range here, as the 32-bit unsigned syntaxes below are.
            SmiType.Integer when value is bool truth => Integer(truth ? 1 : 2),
            SmiType.Integer => Integer(System.Convert.ToInt32(value, ic)),
            SmiType.Counter32 => Counter32(System.Convert.ToUInt32(value, ic)),
            SmiType.Gauge32 => Gauge32(System.Convert.ToUInt32(value, ic)),
            SmiType.TimeTicks => TimeTicks(value is TimeSpan ts ? Fathom.Snmp.TimeTicks.FromTimeSpan(ts).Ticks : System.Convert.ToUInt32(value, ic)),
            SmiType.Counter64 => Counter64(System.Convert.ToUInt64(value, ic)),
            SmiType.ObjectIdentifier => ObjectIdentifier(value is Oid oid ? oid : Oid.Parse(value?.ToString() ?? string.Empty)),
            SmiType.IpAddress => IpAddress(value switch
            {
                System.Net.IPAddress address => address,
                Fathom.Snmp.IpAddress packed => packed.ToIPAddress(),
                byte[] four when four.Length == 4 => new System.Net.IPAddress(four),
                // Stated rather than defaulted: RFC 2578 §7.1.5 gives IpAddress no empty form, so "nothing"
                // is not an address and silently sending 0.0.0.0 would be a fabricated reading.
                null => throw new ArgumentNullException(nameof(value), "an IpAddress has no empty form (RFC 2578 §7.1.5)"),
                _ => Fathom.Snmp.IpAddress.Parse(value.ToString() ?? string.Empty, ic).ToIPAddress(),
            }),
            SmiType.Opaque => Opaque(value is byte[] raw ? raw : Convert.FromHexString(Hexadecimal(value))),
            SmiType.OctetString => Octets(value),
            // NULL and the three v2 response exceptions are markers, not values: they carry no content, so
            // whatever the caller offered is discarded rather than encoded (RFC 3416 §4.2.1).
            SmiType.Null => Null,
            SmiType.NoSuchObject => Exception(SmiType.NoSuchObject),
            SmiType.NoSuchInstance => Exception(SmiType.NoSuchInstance),
            SmiType.EndOfMibView => Exception(SmiType.EndOfMibView),
            // An object whose syntax the MIB does not give -- an unresolved textual convention, a name the
            // corpus never learned -- is text, which is what it was before any of this was typed.
            null => Octets(value),
            _ => throw new ArgumentOutOfRangeException(
                nameof(syntax), syntax, "not a member of SmiType; there is no encoding for a syntax the RFCs do not define"),
        };

        // A textual convention's BCL home goes back as the octets As<T> read it from, never as its ToString().
        static SnmpValue Octets(object? given) => OctetString(given switch
        {
            byte[] bytes => bytes,
            BitArray bits => Bits(bits),
            PhysicalAddress mac => mac.GetAddressBytes(),
            DateTimeOffset date => DateAndTime.Format(date),
            Enum flags when flags.GetType().IsDefined(typeof(FlagsAttribute), inherit: false) => Bits(flags),
            _ => SnmpText.Value.GetBytes(given?.ToString() ?? string.Empty),
        });

        static string Hexadecimal(object? value)
        {
            string text = value?.ToString() ?? string.Empty;
            return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        }
    }

    // BITS, both ways (RFC 3417 §8(3)): bit n is bit (7 - n % 8) of octet n / 8, and a final octet's unused bits are zero.
    private static BitArray Bits(ReadOnlySpan<byte> octets)
    {
        var bits = new BitArray(octets.Length * 8);
        for (int bit = 0; bit < bits.Length; bit++) bits[bit] = (octets[bit >> 3] & (0x80 >> (bit & 7))) != 0;
        return bits;
    }

    /// <summary>
    /// An enum, read by the wire's type: an enumerated INTEGER is its number, and a BITS value (an OCTET STRING) is
    /// the <see cref="FlagsAttribute">[Flags]</see> enum whose member <c>1 &lt;&lt; n</c> is bit n -- what the MIB
    /// generator emits for a BITS object, so <c>caps.HasFlag(Router)</c> reads LLDP's router(4).
    /// </summary>
    /// <param name="type">The enum type.</param>
    /// <exception cref="InvalidCastException">The value is neither a number, nor octets for a <see cref="FlagsAttribute">[Flags]</see> enum.</exception>
    internal object AsEnum(Type type)
    {
        if (Type != SmiType.OctetString) return Enum.ToObject(type, (long)this);
        // Octets are BITS and nothing else: "up" where the MIB says INTEGER is no member, and packing its letters invents one.
        if (!type.IsDefined(typeof(FlagsAttribute), inherit: false)) throw CannotConvert(type);
        ReadOnlySpan<byte> octets = AsBytes();
        ulong set = 0;
        if (octets.Length > 8 && octets[8..].ContainsAnyExcept((byte)0)) throw CannotConvert(type);
        for (int bit = 0; bit < Math.Min(octets.Length, 8) * 8; bit++)
            if ((octets[bit >> 3] & (0x80 >> (bit & 7))) != 0) set |= 1UL << bit;
        return Enum.ToObject(type, set);
    }

    // A [Flags] enum as BITS: as many octets as the enum's own members need (RFC 3417 §8(3) sizes a value by the
    // definition's named bits), so a value with no bit set is still the object's width, not empty.
    private static byte[] Bits(Enum flags)
    {
        // Reinterpret signed flags at their declared width, without sign-extending to 64 bits.
        static ulong Mask(object value) => Convert.GetTypeCode(value) switch
        {
            TypeCode.SByte => unchecked((byte)Convert.ToSByte(value, CultureInfo.InvariantCulture)),
            TypeCode.Int16 => unchecked((ushort)Convert.ToInt16(value, CultureInfo.InvariantCulture)),
            TypeCode.Int32 => unchecked((uint)Convert.ToInt32(value, CultureInfo.InvariantCulture)),
            TypeCode.Int64 => unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture)),
            _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
        };
        ulong set = Mask(flags), named = set;
        foreach (object member in Enum.GetValuesAsUnderlyingType(flags.GetType())) named |= Mask(member);
        int width = 64 - BitOperations.LeadingZeroCount(named);
        byte[] octets = new byte[Math.Max(1, (width + 7) / 8)];
        for (int bit = 0; bit < width; bit++) if ((set & (1UL << bit)) != 0) octets[bit >> 3] |= (byte)(0x80 >> (bit & 7));
        return octets;
    }

    private static byte[] Bits(BitArray bits)
    {
        byte[] octets = new byte[(bits.Length + 7) / 8];
        for (int bit = 0; bit < bits.Length; bit++) if (bits[bit]) octets[bit >> 3] |= (byte)(0x80 >> (bit & 7));
        return octets;
    }

    /// <summary>
    /// Convert to a CLR/SMI/BCL type — the conversion map, and the one a caller reaches for. Handles the
    /// primitives, the SMI structs (Counter32…), the textual conventions' BCL homes (bool, PhysicalAddress,
    /// DateTimeOffset, BitArray, TimeSpan, IPAddress, Oid) and enumerated INTEGERs.
    /// <para>
    /// Each conversion is stated once, by the explicit operator that already owns it; this is the dispatch
    /// over them, not a second copy. And the dispatch is free: <c>T</c> is a compile-time constant, so the
    /// runtime specialises this method per type — the comparisons fold to nothing, the untaken branches are
    /// deleted, and the box/unbox pair disappears with them. Written the obvious way round, as
    /// <c>(T)ConvertTo(typeof(T))</c>, the same call allocated 24 bytes and ran roughly four times slower,
    /// on the path every polled value takes. That is the difference between passing a type and passing a
    /// <see cref="Type"/>.
    /// </para>
    /// </summary>
    /// <summary>
    /// <b>Read this value as the SMI type it claims to be</b> — the checked door, and the one to prefer.
    /// A value whose syntax is not <typeparamref name="T"/>'s is refused rather than reinterpreted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the difference between an answer and a guess. <see cref="As{T}"/> reinterprets the payload
    /// without consulting the tag, so a device that answers an OCTET STRING where its MIB declares a
    /// Counter32 yields <c>Counter32(0)</c> — a plausible number, indistinguishable from a real reading, and
    /// wrong. Practitioners rank "agents that return values different from what the MIB says" as the single
    /// most common SNMP defect, so this is the ordinary case, not the exotic one.
    /// </para>
    /// <para>
    /// It costs nothing. <c>T.Syntax</c> is a static-abstract property on a value type, which the JIT
    /// resolves per instantiation and folds to a constant: <c>Read&lt;Counter32&gt;()</c> compiles to a
    /// comparison against a literal.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The SMI type to read this value as.</typeparam>
    /// <exception cref="InvalidCastException">This value's syntax is not <typeparamref name="T"/>'s.</exception>
    public T Read<T>() where T : ISmiValue<T>
        => Type == T.Syntax
            ? T.FromSnmpValue(this)
            : throw new InvalidCastException(
                $"a {Type} cannot be read as {typeof(T).Name}, which is {T.Syntax}. The agent answered a syntax "
                + "its MIB does not declare for this object; reinterpreting the payload would report a value "
                + "that looks real and is not");

    /// <summary>
    /// The same read, for callers that must survive a non-conformant device — a table binder answering for a
    /// whole row cannot fail the row because one column came back with the wrong tag.
    /// </summary>
    /// <typeparam name="T">The SMI type to read this value as.</typeparam>
    /// <param name="value">The value read, or <see langword="default"/> when the syntax does not match.</param>
    /// <returns>Whether this value's syntax is <typeparamref name="T"/>'s.</returns>
    public bool TryRead<T>(out T value) where T : ISmiValue<T>
    {
        bool matches = Type == T.Syntax;
        value = matches ? T.FromSnmpValue(this) : default!;
        return matches;
    }

    /// <typeparam name="T">The CLR type to read this value as.</typeparam>
    /// <exception cref="InvalidCastException">No conversion to <typeparamref name="T"/> is defined.</exception>
    public T As<T>()
    {
        if (typeof(T) == typeof(string)) return (T)(object)(string)this;
        if (typeof(T) == typeof(long)) return (T)(object)(long)this;
        if (typeof(T) == typeof(int)) return (T)(object)(int)this;
        if (typeof(T) == typeof(uint)) return (T)(object)(uint)this;
        if (typeof(T) == typeof(ulong)) return (T)(object)(ulong)this;
        if (typeof(T) == typeof(byte[])) return (T)(object)(byte[])this;
        if (typeof(T) == typeof(Oid)) return (T)(object)(Oid)this;
        if (typeof(T) == typeof(TimeSpan)) return (T)(object)(TimeSpan)this;
        // An IpAddress is four octets; an InetAddress (INET-ADDRESS-MIB) is the octets of whatever its type says, so
        // four or sixteen are an address and anything else (a DNS name, say) is no IPAddress at all: null.
        if (typeof(T) == typeof(IPAddress)) return AsBytes().Length is 4 or 16 ? (T)(object)(IPAddress)this : default!;
        // ... and SnmpInetAddress is all of them: the octets, whatever their type, with the address, zone or name as views.
        if (typeof(T) == typeof(SnmpInetAddress)) return (T)(object)SnmpInetAddress.FromSnmpValue(this);
        // textual conventions mapped to their natural BCL types (RFC 2579 + friends)
        if (typeof(T) == typeof(bool)) return (T)(object)(Type == SmiType.Integer ? AsInt64() switch { 1 => true, 2 => false, _ => throw CannotConvert(typeof(bool)) } : throw CannotConvert(typeof(bool)));
        if (typeof(T) == typeof(PhysicalAddress)) return (T)(object)new PhysicalAddress((byte[])this);
        if (typeof(T) == typeof(DateTimeOffset)) return (T)(object)DateAndTime.Parse(AsBytes());
        // BITS (RFC 3417 §8(3)): bit 0 is the high-order bit of the first octet, where BitArray(byte[]) starts at the low.
        if (typeof(T) == typeof(BitArray)) return (T)(object)Bits((byte[])this);
        // The first-class SMI types (RFC 2578) go through Read<T>, which CHECKS the tag. For these, T names
        // a syntax, so asking for one the value is not is a category error and reinterpreting the payload
        // would invent a reading -- As<Counter32>() on an OCTET STRING used to answer Counter32(0). The BCL
        // targets above stay unchecked on purpose: there T names a REPRESENTATION, and rendering an INTEGER
        // as a string or a TimeTicks as a TimeSpan is a conversion the caller genuinely asked for.
        if (typeof(T) == typeof(Integer32)) return (T)(object)Read<Integer32>();
        if (typeof(T) == typeof(Unsigned32)) return (T)(object)Read<Unsigned32>();
        if (typeof(T) == typeof(Gauge32)) return (T)(object)Read<Gauge32>();
        if (typeof(T) == typeof(Counter32)) return (T)(object)Read<Counter32>();
        if (typeof(T) == typeof(Counter64)) return (T)(object)Read<Counter64>();
        if (typeof(T) == typeof(TimeTicks)) return (T)(object)Read<TimeTicks>();
        if (typeof(T) == typeof(IpAddress)) return (T)(object)Read<IpAddress>();
        // Last, because Type.IsEnum is a real call the JIT cannot fold away: every branch above returns
        // before paying for it, and an enumerated INTEGER boxes through Enum.ToObject regardless.
        if (typeof(T).IsEnum) return (T)AsEnum(typeof(T));
        throw CannotConvert(typeof(T));
    }

    /// <summary>The one refusal both doors give, so they cannot phrase it differently.</summary>
    private InvalidCastException CannotConvert(Type target) => new($"cannot convert SNMP {Type} to {target}");

    /// <summary>
    /// Convert to a CLR type named at runtime — the same map as <see cref="As{T}"/>, reached by
    /// <see cref="Type"/> for the typed-class binder, which discovers its targets reflectively and so has no
    /// type parameter to pass. The generic form is the statement of the map; this binds to it once per
    /// target type and caches the binding, so the reflection is paid at first use and never again.
    /// </summary>
    /// <param name="target">The CLR type to read this value as.</param>
    /// <exception cref="InvalidCastException">No conversion to <paramref name="target"/> is defined.</exception>
    // The reflective door of the two, and the only one that is: As<T>() is a compile-time chain the JIT folds
    // away. This one binds BoxedAs<T> over a Type known at run time, which a trimmer cannot see and Native AOT
    // cannot pre-compile — the System.Text.Json split, where the generated path is safe and the reflective
    // overloads carry these attributes. Nothing in the SDK's own hot path reaches it: it exists for the
    // attribute-mapped binder, which is itself annotated.
    [RequiresUnreferencedCode("Binds a conversion for a Type known only at run time; a trimmer cannot see it. Use SnmpValue.As<T>() with a statically known T, or the source-generated binding path (IMibBound<TSelf>).")]
    [RequiresDynamicCode("Binds a generic method over a Type known only at run time, which Native AOT cannot compile ahead of time. Use SnmpValue.As<T>() with a statically known T, or the source-generated binding path (IMibBound<TSelf>).")]
    public object ConvertTo(Type target)
    {
        ArgumentNullException.ThrowIfNull(target);
        // A type parameter can only ever be a closed, concrete type; a Type need not be. Refuse the ones
        // As<T> could not have been written with here, or MakeGenericMethod refuses them in its own
        // vocabulary and this door stops answering like the generic one it is derived from.
        if (target.ContainsGenericParameters || target.IsByRef || target.IsPointer || target == typeof(void))
            throw CannotConvert(target);
        return Boxed.GetOrAdd(target, static t => AsMethod
            .MakeGenericMethod(t)
            .CreateDelegate<Func<SnmpValue, object>>())(this);
    }

    private static readonly ConcurrentDictionary<Type, Func<SnmpValue, object>> Boxed = new();

    private static readonly MethodInfo AsMethod =
        typeof(SnmpValue).GetMethod(nameof(BoxedAs), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>The boxing shim <see cref="ConvertTo"/> binds to — <c>As&lt;T&gt;</c> in delegate shape.</summary>
    private static object BoxedAs<T>(SnmpValue value) => value.As<T>()!;

    // The numeric casts check (design review API-01): a value that is no number is an InvalidCastException, and a
    // number that does not fit the target is an OverflowException -- never 0, and never a wrapped number.

    /// <summary>Cast a number to a signed 64-bit integer.</summary>
    /// <exception cref="InvalidCastException">The value is no number.</exception>
    /// <exception cref="OverflowException">A Counter64 past <see cref="long.MaxValue"/>.</exception>
    public static explicit operator long(SnmpValue v) => Fit<long>(v.Numeric(typeof(long)));
    /// <summary>Cast a number to a 32-bit signed integer.</summary>
    /// <exception cref="InvalidCastException">The value is no number.</exception>
    /// <exception cref="OverflowException">The number does not fit.</exception>
    public static explicit operator int(SnmpValue v) => Fit<int>(v.Numeric(typeof(int)));
    /// <summary>Cast a number to a 32-bit unsigned integer.</summary>
    /// <exception cref="InvalidCastException">The value is no number.</exception>
    /// <exception cref="OverflowException">The number is negative or does not fit.</exception>
    public static explicit operator uint(SnmpValue v) => Fit<uint>(v.Numeric(typeof(uint)));
    /// <summary>Cast a number to a 64-bit unsigned integer.</summary>
    /// <exception cref="InvalidCastException">The value is no number.</exception>
    /// <exception cref="OverflowException">The number is negative.</exception>
    public static explicit operator ulong(SnmpValue v) => Fit<ulong>(v.Numeric(typeof(ulong)));
    /// <summary>Cast an OCTET STRING to text.</summary>
    /// <remarks>
    /// The value AS TEXT, which is <see cref="ToString()"/> — not the payload bytes decoded as a string.
    /// Decoding the payload gave the empty string for every syntax that is not an OCTET STRING, so
    /// <c>As&lt;string&gt;()</c> on an INTEGER answered <c>""</c>: a reading indistinguishable from a device
    /// that returned nothing. Rendering is what a caller asking for a string means, and it is the one place
    /// the RFC 2579 DISPLAY-HINT is applied.
    /// </remarks>
    public static explicit operator string(SnmpValue v) => v.ToString();
    /// <summary>Cast a value that carries octets (OCTET STRING, Opaque, IpAddress) to a copy of them.</summary>
    /// <exception cref="InvalidCastException">The value carries no octets.</exception>
    public static explicit operator byte[](SnmpValue v) => v.TryGetBytes(out ReadOnlySpan<byte> bytes) ? bytes.ToArray() : throw v.CannotConvert(typeof(byte[]));
    /// <summary>Cast an OBJECT IDENTIFIER value to an <see cref="Oid"/>.</summary>
    /// <exception cref="InvalidCastException">The value is not an OBJECT IDENTIFIER.</exception>
    public static explicit operator Oid(SnmpValue v) => v.TryGetOid(out Oid oid) ? oid : throw v.CannotConvert(typeof(Oid));
    /// <summary>Cast a count of hundredths of a second (TimeTicks, or the INTEGER of a TimeInterval) to a duration.</summary>
    /// <exception cref="InvalidCastException">The value is no number.</exception>
    public static explicit operator TimeSpan(SnmpValue v) => TimeSpan.FromMilliseconds((double)v.Numeric(typeof(TimeSpan)) * 10);
    /// <summary>Cast an address of four or sixteen octets to an <see cref="IPAddress"/>.</summary>
    /// <exception cref="InvalidCastException">The value is not four or sixteen octets.</exception>
    public static explicit operator IPAddress(SnmpValue v)
        => v.TryGetBytes(out ReadOnlySpan<byte> bytes) && bytes.Length is 4 or 16 ? new IPAddress(bytes) : throw v.CannotConvert(typeof(IPAddress));

    // CA2225 named alternates for the explicit casts above — the FDG names (ToInt32/ToByteArray/…), each a
    // one-line forward to the operator that owns the conversion, so a language without user-defined
    // operators (and a reader scanning IntelliSense) has the same surface. The As* family stays the
    // sanctioned Fathom idiom (CONVENTIONS §6); these are its BCL-named counterparts, not a second vocabulary.
    /// <summary>An INTEGER as a signed 64-bit integer (the named form of <c>(long)</c>).</summary>
    public long ToInt64() => (long)this;
    /// <summary>An INTEGER as a 32-bit signed integer (the named form of <c>(int)</c>).</summary>
    public int ToInt32() => (int)this;
    /// <summary>A Counter32/Gauge32/TimeTicks as a 32-bit unsigned integer (the named form of <c>(uint)</c>).</summary>
    public uint ToUInt32() => (uint)this;
    /// <summary>A Counter64 (or any unsigned) as a 64-bit unsigned integer (the named form of <c>(ulong)</c>).</summary>
    public ulong ToUInt64() => (ulong)this;
    /// <summary>A copy of the raw bytes (the named form of <c>(byte[])</c>).</summary>
    public byte[] ToByteArray() => (byte[])this;
    /// <summary>An OBJECT IDENTIFIER value as an <see cref="Oid"/> (the named form of <c>(Oid)</c>).</summary>
    public Oid ToOid() => (Oid)this;
    /// <summary>A TimeTicks as a duration (the named form of <c>(TimeSpan)</c>).</summary>
    public TimeSpan ToTimeSpan() => (TimeSpan)this;
    /// <summary>An IpAddress as an <see cref="IPAddress"/> (the named form of <c>(IPAddress)</c>).</summary>
    public IPAddress ToIPAddress() => (IPAddress)this;

    // Casting OUT (CLR → target) is deliberately NOT done with implicit operators here: a CLR uint could be
    // Counter32/Gauge32/TimeTicks (only the OID's MIB syntax disambiguates), and an implicit string operator
    // makes `cond ? value : null` ambiguous. So OUT is MIB-directed (SetAsync) or via the SMI structs
    // (which have their own implicit-to-SnmpValue, with no such ambiguity) and the explicit factories.
}

/// <summary>A variable binding — an OID paired with its value.</summary>
/// <remarks>
/// Equal by both, and not ordered: a pair has no order of its own, and an order by OID alone called two bindings of
/// one OID with different values neither less nor greater while <see cref="Equals(Varbind)"/> called them different,
/// so a <see cref="SortedSet{T}"/> kept one of them. MIB tree order is the OID's: <c>varbinds.OrderBy(v =&gt; v.Oid)</c>.
/// </remarks>
/// <param name="Oid">The bound object identifier.</param>
/// <param name="Value">The bound value.</param>
[DebuggerDisplay("{ToString(),nq}")]
public readonly record struct Varbind(Oid Oid, SnmpValue Value)
    : ISpanFormattable, IParsable<Varbind>, ISpanParsable<Varbind>, IUtf8SpanFormattable, IUtf8SpanParsable<Varbind>
{

    /// <summary>
    /// The bytes this varbind occupies on the wire — its BER SEQUENCE, tag and length included. This is what
    /// a response budget actually spends, so an agent honouring <c>maxMsgSize</c> sums this rather than
    /// approximating it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int EncodedLength => Fathom.Asn.BerLength.Tlv(Oid.EncodedLength + Value.EncodedLength);

    /// <summary>The canonical, round-trippable text form: <c>&lt;oid&gt; = &lt;Type&gt;: &lt;value&gt;</c>.</summary>
    public override string ToString() => $"{Oid} = {Encode(Value)}";

    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();

    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        // Compose the pieces into the destination (ToString is built the other way around in the BCL, via
        // TryFormat — never TryFormat via ToString); only the value falls back to its string form.
        //
        // The tail MUST come from the same Encode() that ToString uses. Building it from Value.Type instead
        // spelled the SMI type as its enum name ("Integer: 42") where the canonical form is the wire name
        // ("INTEGER: 42") — so the allocation-free path printed a different string than ToString, and the
        // result did not round-trip through Parse despite this type documenting that it does. One canonical
        // form means one place that decides it.
        charsWritten = 0;
        if (!Oid.TryFormat(destination, out int oidChars, format, provider)) return false;
        string tail = $" = {Encode(Value)}";
        if (oidChars + tail.Length > destination.Length) return false;
        tail.AsSpan().CopyTo(destination[oidChars..]);
        charsWritten = oidChars + tail.Length;
        return true;
    }
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Utf8Text.TryFormat(this, utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static Varbind Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<Varbind>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Varbind result) => Utf8Text.TryParse(utf8Text, provider, out result);

    /// <summary>Parse the <c>&lt;oid&gt; = &lt;Type&gt;: &lt;value&gt;</c> form back into a <see cref="Varbind"/>.</summary>
    public static Varbind Parse(string s, IFormatProvider? provider = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Parse(s.AsSpan(), provider);
    }

    /// <inheritdoc/>
    public static Varbind Parse(ReadOnlySpan<char> s, IFormatProvider? provider = null)
        => TryParse(s, provider, out Varbind v) ? v : throw new FormatException($"not a variable: '{s}'");

    /// <inheritdoc/>
    public static bool TryParse(string? s, IFormatProvider? provider, out Varbind result)
        => TryParse(s.AsSpan(), provider, out result);

    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Varbind result)
    {
        result = default;
        int eq = s.IndexOf('=');
        if (eq < 0) return false;
        if (!Oid.TryParse(s[..eq].Trim(), provider, out Oid oid)) return false;

        ReadOnlySpan<char> rhs = s[(eq + 1)..].Trim();
        int colon = rhs.IndexOf(':');
        if (colon < 0) return false;
        string token = rhs[..colon].Trim().ToString();
        string payload = rhs[(colon + 1)..].Trim().ToString();
        if (!TryDecode(token, payload, out SnmpValue value)) return false;

        result = new Varbind(oid, value);
        return true;
    }

    internal static string Encode(SnmpValue v) => v.Type switch
    {
        SmiType.Integer => $"INTEGER: {v.AsInt64()}",
        SmiType.Counter32 => $"Counter32: {v.AsUInt64()}",
        SmiType.Gauge32 => $"Gauge32: {v.AsUInt64()}",
        SmiType.Counter64 => $"Counter64: {v.AsUInt64()}",
        SmiType.TimeTicks => $"TimeTicks: {v.AsUInt64()}",
        SmiType.IpAddress => $"IpAddress: {v}",                  // dotted, or its octets when it is not four: text never throws
        SmiType.ObjectIdentifier => $"OID: {v.AsOid()}",
        SmiType.OctetString => $"OctetString: 0x{Convert.ToHexString(v.AsBytes())}",
        SmiType.Opaque => $"Opaque: 0x{Convert.ToHexString(v.AsBytes())}",
        SmiType.Null => "Null:",
        SmiType.NoSuchObject => "noSuchObject:",
        SmiType.NoSuchInstance => "noSuchInstance:",
        SmiType.EndOfMibView => "endOfMibView:",
        _ => $"{v.Type}:",
    };

    internal static bool TryDecode(string token, string payload, out SnmpValue value)
    {
        value = SnmpValue.Null;
        try
        {
            switch (token)
            {
                case "INTEGER": value = SnmpValue.Integer(long.Parse(payload, CultureInfo.InvariantCulture)); return true;
                case "Counter32": value = SnmpValue.Counter32(uint.Parse(payload, CultureInfo.InvariantCulture)); return true;
                case "Gauge32": value = SnmpValue.Gauge32(uint.Parse(payload, CultureInfo.InvariantCulture)); return true;
                case "Counter64": value = SnmpValue.Counter64(ulong.Parse(payload, CultureInfo.InvariantCulture)); return true;
                case "TimeTicks": value = SnmpValue.TimeTicks(uint.Parse(payload, CultureInfo.InvariantCulture)); return true;
                case "IpAddress":
                    // A Try* method reports false rather than throwing, so the IPv4 rule is checked here
                    // instead of letting the validating factory raise — "IpAddress: ::1" used to parse
                    // happily into a sixteen-octet IpAddress that no agent could read.
                    if (!IpAddress.TryParse(payload, CultureInfo.InvariantCulture, out IpAddress ip)) return false;
                    value = SnmpValue.IpAddress(ip.ToIPAddress());
                    return true;
                case "OID": value = SnmpValue.ObjectIdentifier(Oid.Parse(payload)); return true;
                case "OctetString": value = SnmpValue.OctetString(Convert.FromHexString(Strip0x(payload))); return true;
                case "Opaque": value = SnmpValue.Opaque(Convert.FromHexString(Strip0x(payload))); return true;
                case "Null": value = SnmpValue.Null; return true;
                case "noSuchObject": value = SnmpValue.Exception(SmiType.NoSuchObject); return true;
                case "noSuchInstance": value = SnmpValue.Exception(SmiType.NoSuchInstance); return true;
                case "endOfMibView": value = SnmpValue.Exception(SmiType.EndOfMibView); return true;
                default: return false;
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return false;
        }
    }

    private static string Strip0x(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s;
}

/// <summary>
/// A typed OID — an object identifier that carries the CLR type its value reads as. A read becomes typed
/// at the source: <c>await channel.GetAsync(ifInOctets)</c> returns a <see cref="uint"/>. The generated
/// MIB classes can expose these as constants, so the type flows from the MIB definition to the call site.
/// <para>
/// The type parameter is free: <c>Oid&lt;T&gt;</c> implements everything <see cref="Oid"/> implements and
/// forwards to it, so a typed OID keys a dictionary, sorts in MIB-tree order and formats into a span
/// exactly like an untyped one. A wrapper that dropped those would be a downgrade wearing a type
/// parameter — and would do it silently, because a struct with no <see cref="IEquatable{T}"/> still
/// compiles, still compares equal by reflection, and only fails once someone hashes it.
/// </para>
/// </summary>
/// <typeparam name="T">The CLR type the value converts to (via <see cref="SnmpValue.As{T}"/>).</typeparam>
[DebuggerDisplay("{ToString(),nq}")]
public readonly struct Oid<T> :
    IEquatable<Oid<T>>, IComparable<Oid<T>>, IComparisonOperators<Oid<T>, Oid<T>, bool>, IReadOnlyList<uint>,
    IParsable<Oid<T>>, ISpanParsable<Oid<T>>, ISpanFormattable, IUtf8SpanParsable<Oid<T>>, IUtf8SpanFormattable
{
    /// <summary>Wrap an OID with its read type.</summary>
    public Oid(Oid value) => Value = value;

    /// <summary>The underlying OID.</summary>
    public Oid Value { get; }

    /// <summary>The arcs, as a read-only span.</summary>
    public ReadOnlySpan<uint> Arcs => Value.Arcs;

    /// <summary>Number of arcs.</summary>
    public int Length => Value.Length;

    /// <summary>Number of arcs (<see cref="IReadOnlyCollection{T}"/>).</summary>
    public int Count => Value.Count;

    /// <summary>The arc at <paramref name="index"/>.</summary>
    public uint this[int index] => Value[index];

    /// <inheritdoc/>
    public Oid.ArcEnumerator GetEnumerator() => Value.GetEnumerator();
    IEnumerator<uint> IEnumerable<uint>.GetEnumerator() => ((IEnumerable<uint>)Value).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)Value).GetEnumerator();

    /// <summary>A typed OID from dotted text.</summary>
    public static Oid<T> Parse(string dotted) => new(Fathom.Snmp.Oid.Parse(dotted));

    /// <inheritdoc/>
    public static Oid<T> Parse(string s, IFormatProvider? provider) => new(Fathom.Snmp.Oid.Parse(s, provider));

    /// <inheritdoc/>
    public static Oid<T> Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => new(Fathom.Snmp.Oid.Parse(s, provider));

    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out Oid<T> result)
        => TryParse(s.AsSpan(), provider, out result);

    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Oid<T> result)
    {
        bool ok = Fathom.Snmp.Oid.TryParse(s, provider, out Oid oid);
        result = new Oid<T>(oid);
        return ok;
    }

    /// <summary>The instance OID formed by appending index arcs (a scalar's <c>.0</c> or a table cell).</summary>
    public Oid<T> Instance(params ReadOnlySpan<uint> index)
    {
        Oid oid = [.. Value.Arcs, .. index];   // one allocation via the CollectionBuilder (vs O(n²) repeated Append)
        return new(oid);
    }

    /// <summary>A typed OID decays to its untyped OID.</summary>
    public static implicit operator Oid(Oid<T> typed) => typed.Value;
    /// <summary>The untyped OID (the CA2225 named form of the implicit conversion; the same value as <see cref="Value"/>).</summary>
    public Oid ToOid() => Value;

    /// <summary>Its encoded length in BER, so a request can be sized before it is written.</summary>
    public int EncodedLength => Value.EncodedLength;

    /// <summary>A typed OID from arcs.</summary>
    /// <param name="arcs">The arcs.</param>
    public static Oid<T> Create(ReadOnlySpan<uint> arcs) => new(Fathom.Snmp.Oid.Create(arcs));

    /// <summary>This OID with one more arc — still typed, because appending an arc names an instance of the same object.</summary>
    /// <param name="arc">The arc to append.</param>
    public Oid<T> Append(uint arc) => new(Value.Append(arc));

    /// <summary>This OID followed by another.</summary>
    /// <param name="suffix">The arcs to append.</param>
    public Oid<T> Concat(Oid suffix) => new(Value.Concat(suffix));

    /// <summary>
    /// What follows <paramref name="prefix"/> — untyped, because the remainder is an index, not a value of
    /// this object.
    /// </summary>
    /// <param name="prefix">The prefix to remove.</param>
    public Oid Suffix(Oid prefix) => Value.Suffix(prefix);

    /// <summary>Whether this OID begins with <paramref name="prefix"/>.</summary>
    /// <param name="prefix">The prefix to test.</param>
    public bool StartsWith(Oid prefix) => Value.StartsWith(prefix);

    /// <summary>Try to parse a typed OID from dotted text.</summary>
    /// <param name="s">The text.</param>
    /// <param name="result">The parsed OID.</param>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out Oid<T> result)
        => TryParse(s.AsSpan(), null, out result);

    /// <summary>
    /// <b>The instance of a scalar</b> — this object's OID with the <c>.0</c> that names its single
    /// instance (RFC 2578 §7.1.12: a scalar object has exactly one, and RFC 3416 §4.2.1 requires a GET to
    /// name an instance rather than the object).
    /// </summary>
    /// <remarks>
    /// This is the compile-time answer to the most common mistake in SNMP: <c>snmpget sysDescr</c> is
    /// answered <c>noSuchInstance</c> because the object is not the instance, and every SDK that hands back
    /// a bare object OID makes its callers remember the difference. Here the MIB already knows the object is
    /// a scalar, so the generated constant offers <see cref="Instance()"/> and the zero is never typed by a
    /// person.
    /// </remarks>
    public Oid<T> Instance() => Append(0);

    /// <summary>The instance of a column whose row is indexed by a single integer — <c>ifInOctets.3</c>.</summary>
    /// <param name="index">The row's index.</param>
    public Oid<T> Instance(uint index) => Append(index);

    /// <summary>The instance of a column whose row has a compound index (RFC 2578 §7.7).</summary>
    /// <param name="index">The index arcs, in the order the row's INDEX clause names them.</param>
    public Oid<T> Instance(Oid index) => Concat(index);

    /// <inheritdoc/>
    public int CompareTo(Oid<T> other) => Value.CompareTo(other.Value);

    /// <summary>Lexicographic arc order — the MIB tree order.</summary>
    public static bool operator <(Oid<T> left, Oid<T> right) => left.Value < right.Value;
    /// <summary>Lexicographic arc order.</summary>
    public static bool operator >(Oid<T> left, Oid<T> right) => left.Value > right.Value;
    /// <summary>Lexicographic arc order.</summary>
    public static bool operator <=(Oid<T> left, Oid<T> right) => left.Value <= right.Value;
    /// <summary>Lexicographic arc order.</summary>
    public static bool operator >=(Oid<T> left, Oid<T> right) => left.Value >= right.Value;

    /// <inheritdoc/>
    public bool Equals(Oid<T> other) => Value.Equals(other.Value);

    /// <summary>Value equality over the arcs.</summary>
    public static bool operator ==(Oid<T> left, Oid<T> right) => left.Equals(right);
    /// <summary>Value inequality over the arcs.</summary>
    public static bool operator !=(Oid<T> left, Oid<T> right) => !left.Equals(right);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Oid<T> other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Value.GetHashCode();

    /// <inheritdoc/>
    public override string ToString() => Value.ToString();

    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);

    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Value.TryFormat(destination, out charsWritten, format, provider);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static Oid<T> Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => new(Fathom.Snmp.Oid.Parse(utf8Text, provider));
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Oid<T> result)
    {
        bool ok = Fathom.Snmp.Oid.TryParse(utf8Text, provider, out Oid value);
        result = ok ? new(value) : default;
        return ok;
    }
}
