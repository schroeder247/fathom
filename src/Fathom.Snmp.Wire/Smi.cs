// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Numerics;
using System.Globalization;
using System.Net;

namespace Fathom.Snmp;

// The SMI base types (RFC 2578) as first-class, usable C# value types. Each carries the type's semantics
// (a counter's wrap-safe delta, TimeTicks as a duration, IpAddress as an IPAddress) and converts freely to
// its CLR primitive and to/from the wire SnmpValue. These are the ergonomic layer above SnmpValue (which
// remains the tagged wire union); the generated MIB classes use them, so a MIB Counter32 is a C# Counter32.

/// <summary>
/// The SNMPv2-TC DateAndTime textual convention (RFC 2579): an 8- or 11-octet OCTET STRING encoding a
/// wall-clock time (with optional UTC offset). Maps to the BCL <see cref="DateTimeOffset"/>.
/// </summary>
public static class DateAndTime
{
    /// <summary>Decode an 8- or 11-octet DateAndTime into a <see cref="DateTimeOffset"/>.</summary>
    /// <exception cref="FormatException">The octets are not a date: see <see cref="TryParse"/>.</exception>
    public static DateTimeOffset Parse(ReadOnlySpan<byte> bytes)
        => TryParse(bytes, out DateTimeOffset value)
            ? value
            : throw new FormatException($"'{Convert.ToHexString(bytes)}' is not a DateAndTime (RFC 2579): 8 or 11 octets, a year above zero, a month 1-12, a day 1-31, an offset of at most 13:59");

    /// <summary>
    /// Decode an 8- or 11-octet DateAndTime, or say it is not a date. RFC 2579 gives each field its range; a year of
    /// zero is what HOST-RESOURCES-MIB writes for a date that is not known (RFC 2790's
    /// <c>00 00 01 01 00 00 00 00</c>), which no <see cref="DateTimeOffset"/> is. A second of 60 is the leap second
    /// the convention allows and the BCL has no place for: it reads as the second before.
    /// </summary>
    /// <param name="bytes">The OCTET STRING's octets.</param>
    /// <param name="value">The date, when the octets are one.</param>
    public static bool TryParse(ReadOnlySpan<byte> bytes, out DateTimeOffset value)
    {
        value = default;
        if (bytes.Length is not (8 or 11)) return false;
        int year = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes);
        (byte month, byte day, byte hour, byte minute, byte second, byte deci) = (bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7]);
        if (year is 0 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 60 || deci > 9)
            return false;

        TimeSpan offset = TimeSpan.Zero;
        if (bytes.Length == 11)
        {
            if (bytes[8] is not ((byte)'+' or (byte)'-') || bytes[9] > 13 || bytes[10] > 59) return false;
            offset = new TimeSpan(bytes[9], bytes[10], 0);
            if (bytes[8] == (byte)'-') offset = -offset;
        }

        var local = new DateTime(year, month, day, hour, minute, Math.Min(second, (byte)59), deci * 100, DateTimeKind.Unspecified);
        long utc = local.Ticks - offset.Ticks;
        if (utc < DateTime.MinValue.Ticks || utc > DateTime.MaxValue.Ticks) return false;
        value = new DateTimeOffset(local, offset);
        return true;
    }

    /// <summary>Encode a <see cref="DateTimeOffset"/> as the 11-octet DateAndTime form.</summary>
    public static byte[] Format(DateTimeOffset value)
    {
        TimeSpan offset = value.Offset;
        if (Math.Abs(offset.Hours) > 13) throw new ArgumentOutOfRangeException(nameof(value), "DateAndTime offset hours cannot exceed 13");
        return new[]
        {
            (byte)(value.Year >> 8), (byte)(value.Year & 0xFF),
            (byte)value.Month, (byte)value.Day, (byte)value.Hour, (byte)value.Minute, (byte)value.Second,
            (byte)(value.Millisecond / 100),
            (byte)(offset < TimeSpan.Zero ? '-' : '+'),
            (byte)Math.Abs(offset.Hours), (byte)Math.Abs(offset.Minutes),
        };
    }
}

/// <summary>
/// <b>An SMI type, as a C# type.</b> RFC 2578 §7.1 closes the set of syntaxes an object may have and gives
/// each one a tag; this SDK gives each one a <see langword="struct"/>. The interface is what lets the two
/// halves meet: a type states which syntax it <i>is</i>, so a read can refuse a value of another.
/// </summary>
/// <remarks>
/// <para>
/// Written because the alternative was a silent wrong answer. <see cref="SnmpValue.As{T}"/> is a chain of
/// <c>typeof</c> tests that reinterprets the payload without ever consulting the tag, so
/// <c>As&lt;Counter32&gt;()</c> on an OCTET STRING returned <c>Counter32(0)</c> and
/// <c>As&lt;string&gt;()</c> on an INTEGER returned <c>""</c> — the caller cannot tell either from a real
/// reading. <see cref="SnmpValue.Read{T}"/> is the same call with the syntax checked, and the check is a
/// static-abstract property read, which the JIT folds to a constant per instantiation.
/// </para>
/// <para>
/// <b>Unsigned32 and Gauge32 both answer <see cref="SmiType.Gauge32"/>, and that is correct</b>, not a
/// collision: RFC 2578 §7.1.7 gives them the same APPLICATION 2 tag, so they are the same thing on the wire
/// and no receiver can tell them apart. A type system that claimed otherwise would be lying about SNMP.
/// </para>
/// <para>
/// The member list is deliberately small and should be settled before 1.0 — adding a member to a shipped
/// interface breaks every implementer outside this assembly. It carries the BCL's text interfaces in both
/// encodings, <see cref="IUtf8SpanFormattable"/> and <see cref="IUtf8SpanParsable{TSelf}"/> beside their UTF-16
/// pair, as the BCL's own numbers do: JSON, HTTP and the exporters write UTF-8, and a value that formats there
/// directly never makes a string first. The UTF-8 parse is the UTF-16 parser behind a transcode, so the two
/// accept the same text (<c>Utf8Text</c>).
/// </para>
/// </remarks>
/// <typeparam name="TSelf">The implementing type itself, in the BCL's self-constrained form.</typeparam>
public interface ISmiValue<TSelf> :
    IEquatable<TSelf>,
    IComparable,
    IComparable<TSelf>,
    IComparisonOperators<TSelf, TSelf, bool>,
    ISpanParsable<TSelf>,
    ISpanFormattable,
    IUtf8SpanParsable<TSelf>,
    IUtf8SpanFormattable
    where TSelf : ISmiValue<TSelf>
{
    /// <summary>The SMI syntax this type is (RFC 2578 §7.1) — the tag a wire value must carry to be one.</summary>
    static abstract SmiType Syntax { get; }

    /// <summary>Reinterpret a wire value of this syntax as this type.</summary>
    /// <param name="value">A value whose <see cref="SnmpValue.Type"/> is <see cref="Syntax"/>.</param>
    static abstract TSelf FromSnmpValue(SnmpValue value);

    /// <summary>This value as it goes on the wire.</summary>
    SnmpValue ToSnmpValue();
}

/// <summary>SMI Integer32 (RFC 2578): a signed 32-bit integer.</summary>
public readonly record struct Integer32(int Value) : ISmiValue<Integer32>, IComparable<Integer32>, ISpanFormattable, IParsable<Integer32>, ISpanParsable<Integer32>, IComparisonOperators<Integer32, Integer32, bool>
{

    /// <summary>To int.</summary>
    public static implicit operator int(Integer32 v) => v.Value;
    /// <summary>From int.</summary>
    public static implicit operator Integer32(int v) => new(v);
    /// <summary>To the wire value.</summary>
    public static implicit operator SnmpValue(Integer32 v) => SnmpValue.Integer(v.Value);
    /// <summary>From the wire value.</summary>
    public static explicit operator Integer32(SnmpValue v) => new((int)v.AsInt64());

    // CA2225 named alternates: every conversion operator has a method a language without operators can call.
    /// <summary>The value as an <see cref="int"/> (the named form of the conversion).</summary>
    public int ToInt32() => Value;
    /// <summary>Wrap an <see cref="int"/> (the named form of the conversion).</summary>
    public static Integer32 FromInt32(int value) => new(value);
    /// <summary>The wire value (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => this;
    /// <summary>Read from the wire value (the named form of the conversion).</summary>
    public static Integer32 FromSnmpValue(SnmpValue value) => (Integer32)value;

    /// <inheritdoc/>
    public static SmiType Syntax => SmiType.Integer;

    /// <inheritdoc/>
    public int CompareTo(Integer32 other) => Value.CompareTo(other.Value);
    /// <summary>Compare with a boxed Integer32, as the BCL's numbers do — what a non-generic sorter (PowerShell's <c>Sort-Object</c>, <c>ArrayList.Sort</c>) calls.</summary>
    /// <param name="obj">Another Integer32, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a Integer32.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        Integer32 other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type Integer32.", nameof(obj)),
    };
    /// <summary>Ordering.</summary>
    public static bool operator <(Integer32 a, Integer32 b) => a.Value < b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >(Integer32 a, Integer32 b) => a.Value > b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator <=(Integer32 a, Integer32 b) => a.Value <= b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >=(Integer32 a, Integer32 b) => a.Value >= b.Value;
    // IParsable/ISpanParsable, forwarded to the primitive this type wraps — the same shape Oid and IpAddress
    // already have, so a config binder, a CLI argument and a generic `T.Parse` constraint work uniformly.
    /// <summary>Parse a signed 32-bit integer.</summary>
    /// <param name="s">The text to parse.</param>
    public static Integer32 Parse(string s) => Parse(s.AsSpan(), null);
    /// <inheritdoc/>
    public static Integer32 Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
    /// <inheritdoc/>
    public static Integer32 Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out Integer32 value) ? value : throw new FormatException($"'{s}' is not a valid Integer32");
    /// <summary>Try to parse a signed 32-bit integer without throwing.</summary>
    /// <param name="s">The text to parse.</param>
    /// <param name="result">The parsed value, or <see langword="default"/>.</param>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out Integer32 result) => TryParse(s.AsSpan(), null, out result);
    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out Integer32 result) => TryParse(s.AsSpan(), provider, out result);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Integer32 result)
    {
        bool ok = int.TryParse(s, System.Globalization.NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out int value);
        result = ok ? new(value) : default;
        return ok;
    }

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static Integer32 Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<Integer32>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Integer32 result) => Utf8Text.TryParse(utf8Text, provider, out result);
}

/// <summary>SMI Unsigned32 (RFC 2578): a non-negative 32-bit integer.</summary>
public readonly record struct Unsigned32(uint Value) : ISmiValue<Unsigned32>, IComparable<Unsigned32>, ISpanFormattable, IParsable<Unsigned32>, ISpanParsable<Unsigned32>, IComparisonOperators<Unsigned32, Unsigned32, bool>
{

    /// <summary>To uint.</summary>
    public static implicit operator uint(Unsigned32 v) => v.Value;
    /// <summary>From uint.</summary>
    public static implicit operator Unsigned32(uint v) => new(v);
    /// <summary>To the wire value (shares the Gauge32 tag).</summary>
    public static implicit operator SnmpValue(Unsigned32 v) => SnmpValue.Gauge32(v.Value);
    /// <summary>From the wire value.</summary>
    public static explicit operator Unsigned32(SnmpValue v) => new((uint)v.AsUInt64());

    // CA2225 named alternates: every conversion operator has a method a language without operators can call.
    /// <summary>The value as a <see cref="uint"/> (the named form of the conversion).</summary>
    public uint ToUInt32() => Value;
    /// <summary>Wrap a <see cref="uint"/> (the named form of the conversion).</summary>
    public static Unsigned32 FromUInt32(uint value) => new(value);
    /// <summary>The wire value (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => this;
    /// <summary>Read from the wire value (the named form of the conversion).</summary>
    public static Unsigned32 FromSnmpValue(SnmpValue value) => (Unsigned32)value;

    /// <inheritdoc/>
    public static SmiType Syntax => SmiType.Gauge32;

    /// <inheritdoc/>
    public int CompareTo(Unsigned32 other) => Value.CompareTo(other.Value);
    /// <summary>Compare with a boxed Unsigned32, as the BCL's numbers do — what a non-generic sorter (PowerShell's <c>Sort-Object</c>, <c>ArrayList.Sort</c>) calls.</summary>
    /// <param name="obj">Another Unsigned32, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a Unsigned32.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        Unsigned32 other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type Unsigned32.", nameof(obj)),
    };
    /// <summary>Ordering.</summary>
    public static bool operator <(Unsigned32 a, Unsigned32 b) => a.Value < b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >(Unsigned32 a, Unsigned32 b) => a.Value > b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator <=(Unsigned32 a, Unsigned32 b) => a.Value <= b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >=(Unsigned32 a, Unsigned32 b) => a.Value >= b.Value;
    // IParsable/ISpanParsable, forwarded to the primitive this type wraps — the same shape Oid and IpAddress
    // already have, so a config binder, a CLI argument and a generic `T.Parse` constraint work uniformly.
    /// <summary>Parse a non-negative 32-bit integer.</summary>
    /// <param name="s">The text to parse.</param>
    public static Unsigned32 Parse(string s) => Parse(s.AsSpan(), null);
    /// <inheritdoc/>
    public static Unsigned32 Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
    /// <inheritdoc/>
    public static Unsigned32 Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out Unsigned32 value) ? value : throw new FormatException($"'{s}' is not a valid Unsigned32");
    /// <summary>Try to parse a non-negative 32-bit integer without throwing.</summary>
    /// <param name="s">The text to parse.</param>
    /// <param name="result">The parsed value, or <see langword="default"/>.</param>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out Unsigned32 result) => TryParse(s.AsSpan(), null, out result);
    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out Unsigned32 result) => TryParse(s.AsSpan(), provider, out result);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Unsigned32 result)
    {
        bool ok = uint.TryParse(s, System.Globalization.NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out uint value);
        result = ok ? new(value) : default;
        return ok;
    }

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static Unsigned32 Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<Unsigned32>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Unsigned32 result) => Utf8Text.TryParse(utf8Text, provider, out result);
}

/// <summary>SMI Gauge32 (RFC 2578): a non-negative value that may rise or fall and latches at its maximum.</summary>
public readonly record struct Gauge32(uint Value) : ISmiValue<Gauge32>, IComparable<Gauge32>, ISpanFormattable, IParsable<Gauge32>, ISpanParsable<Gauge32>, IComparisonOperators<Gauge32, Gauge32, bool>
{

    /// <summary>To uint.</summary>
    public static implicit operator uint(Gauge32 v) => v.Value;
    /// <summary>From uint.</summary>
    public static implicit operator Gauge32(uint v) => new(v);
    /// <summary>To the wire value.</summary>
    public static implicit operator SnmpValue(Gauge32 v) => SnmpValue.Gauge32(v.Value);
    /// <summary>From the wire value.</summary>
    public static explicit operator Gauge32(SnmpValue v) => new((uint)v.AsUInt64());

    // CA2225 named alternates: every conversion operator has a method a language without operators can call.
    /// <summary>The value as a <see cref="uint"/> (the named form of the conversion).</summary>
    public uint ToUInt32() => Value;
    /// <summary>Wrap a <see cref="uint"/> (the named form of the conversion).</summary>
    public static Gauge32 FromUInt32(uint value) => new(value);
    /// <summary>The wire value (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => this;
    /// <summary>Read from the wire value (the named form of the conversion).</summary>
    public static Gauge32 FromSnmpValue(SnmpValue value) => (Gauge32)value;

    /// <inheritdoc/>
    public static SmiType Syntax => SmiType.Gauge32;

    /// <inheritdoc/>
    public int CompareTo(Gauge32 other) => Value.CompareTo(other.Value);
    /// <summary>Compare with a boxed Gauge32, as the BCL's numbers do — what a non-generic sorter (PowerShell's <c>Sort-Object</c>, <c>ArrayList.Sort</c>) calls.</summary>
    /// <param name="obj">Another Gauge32, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a Gauge32.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        Gauge32 other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type Gauge32.", nameof(obj)),
    };
    /// <summary>Ordering.</summary>
    public static bool operator <(Gauge32 a, Gauge32 b) => a.Value < b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >(Gauge32 a, Gauge32 b) => a.Value > b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator <=(Gauge32 a, Gauge32 b) => a.Value <= b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >=(Gauge32 a, Gauge32 b) => a.Value >= b.Value;
    // IParsable/ISpanParsable, forwarded to the primitive this type wraps — the same shape Oid and IpAddress
    // already have, so a config binder, a CLI argument and a generic `T.Parse` constraint work uniformly.
    /// <summary>Parse a non-negative 32-bit gauge.</summary>
    /// <param name="s">The text to parse.</param>
    public static Gauge32 Parse(string s) => Parse(s.AsSpan(), null);
    /// <inheritdoc/>
    public static Gauge32 Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
    /// <inheritdoc/>
    public static Gauge32 Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out Gauge32 value) ? value : throw new FormatException($"'{s}' is not a valid Gauge32");
    /// <summary>Try to parse a non-negative 32-bit gauge without throwing.</summary>
    /// <param name="s">The text to parse.</param>
    /// <param name="result">The parsed value, or <see langword="default"/>.</param>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out Gauge32 result) => TryParse(s.AsSpan(), null, out result);
    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out Gauge32 result) => TryParse(s.AsSpan(), provider, out result);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Gauge32 result)
    {
        bool ok = uint.TryParse(s, System.Globalization.NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out uint value);
        result = ok ? new(value) : default;
        return ok;
    }

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static Gauge32 Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<Gauge32>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Gauge32 result) => Utf8Text.TryParse(utf8Text, provider, out result);
}

/// <summary>SMI Counter32 (RFC 2578): a non-negative integer that only increases and wraps at 2^32.</summary>
public readonly record struct Counter32(uint Value) : ISmiValue<Counter32>, IComparable<Counter32>, ISpanFormattable, IParsable<Counter32>, ISpanParsable<Counter32>, IComparisonOperators<Counter32, Counter32, bool>, ISubtractionOperators<Counter32, Counter32, uint>
{

    /// <summary>
    /// The increase since a previous sample. Unsigned subtraction wraps, so this is correct across a
    /// single 2^32 wrap of the counter (the whole point of a monotonic counter).
    /// </summary>
    public uint DeltaFrom(Counter32 previous) => unchecked(Value - previous.Value);

    /// <summary>
    /// The increase from <paramref name="previous"/> to <paramref name="current"/>, wrap-safe: <c>now - before</c>, the
    /// way a counter is read (RFC 2578 §7.1.6 gives a counter meaning only as a difference). Without this, the
    /// implicit conversion to <see cref="uint"/> made <c>now - before</c> a plain subtraction, which in a checked
    /// context throws on the wrap a counter is defined to make.
    /// </summary>
    public static uint operator -(Counter32 current, Counter32 previous) => current.DeltaFrom(previous);

    /// <summary>The same difference under <c>checked</c>: a wrap is a counter's nature, not an overflow.</summary>
    public static uint operator checked -(Counter32 current, Counter32 previous) => current.DeltaFrom(previous);

    /// <summary>The named form of <c>-</c> (CA2225).</summary>
    public static uint Subtract(Counter32 current, Counter32 previous) => current.DeltaFrom(previous);

    /// <summary>To uint.</summary>
    public static implicit operator uint(Counter32 v) => v.Value;
    /// <summary>From uint.</summary>
    public static implicit operator Counter32(uint v) => new(v);
    /// <summary>To the wire value.</summary>
    public static implicit operator SnmpValue(Counter32 v) => SnmpValue.Counter32(v.Value);
    /// <summary>From the wire value.</summary>
    public static explicit operator Counter32(SnmpValue v) => new((uint)v.AsUInt64());

    // CA2225 named alternates: every conversion operator has a method a language without operators can call.
    /// <summary>The value as a <see cref="uint"/> (the named form of the conversion).</summary>
    public uint ToUInt32() => Value;
    /// <summary>Wrap a <see cref="uint"/> (the named form of the conversion).</summary>
    public static Counter32 FromUInt32(uint value) => new(value);
    /// <summary>The wire value (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => this;
    /// <summary>Read from the wire value (the named form of the conversion).</summary>
    public static Counter32 FromSnmpValue(SnmpValue value) => (Counter32)value;

    /// <inheritdoc/>
    public static SmiType Syntax => SmiType.Counter32;

    /// <inheritdoc/>
    public int CompareTo(Counter32 other) => Value.CompareTo(other.Value);
    /// <summary>Compare with a boxed Counter32, as the BCL's numbers do — what a non-generic sorter (PowerShell's <c>Sort-Object</c>, <c>ArrayList.Sort</c>) calls.</summary>
    /// <param name="obj">Another Counter32, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a Counter32.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        Counter32 other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type Counter32.", nameof(obj)),
    };
    /// <summary>Ordering.</summary>
    public static bool operator <(Counter32 a, Counter32 b) => a.Value < b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >(Counter32 a, Counter32 b) => a.Value > b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator <=(Counter32 a, Counter32 b) => a.Value <= b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >=(Counter32 a, Counter32 b) => a.Value >= b.Value;
    // IParsable/ISpanParsable, forwarded to the primitive this type wraps — the same shape Oid and IpAddress
    // already have, so a config binder, a CLI argument and a generic `T.Parse` constraint work uniformly.
    /// <summary>Parse a 32-bit counter.</summary>
    /// <param name="s">The text to parse.</param>
    public static Counter32 Parse(string s) => Parse(s.AsSpan(), null);
    /// <inheritdoc/>
    public static Counter32 Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
    /// <inheritdoc/>
    public static Counter32 Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out Counter32 value) ? value : throw new FormatException($"'{s}' is not a valid Counter32");
    /// <summary>Try to parse a 32-bit counter without throwing.</summary>
    /// <param name="s">The text to parse.</param>
    /// <param name="result">The parsed value, or <see langword="default"/>.</param>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out Counter32 result) => TryParse(s.AsSpan(), null, out result);
    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out Counter32 result) => TryParse(s.AsSpan(), provider, out result);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Counter32 result)
    {
        bool ok = uint.TryParse(s, System.Globalization.NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out uint value);
        result = ok ? new(value) : default;
        return ok;
    }

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static Counter32 Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<Counter32>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Counter32 result) => Utf8Text.TryParse(utf8Text, provider, out result);
}

/// <summary>SMI Counter64 (RFC 2578): a non-negative integer that only increases and wraps at 2^64.</summary>
public readonly record struct Counter64(ulong Value) : ISmiValue<Counter64>, IComparable<Counter64>, ISpanFormattable, IParsable<Counter64>, ISpanParsable<Counter64>, IComparisonOperators<Counter64, Counter64, bool>, ISubtractionOperators<Counter64, Counter64, ulong>
{

    /// <summary>The increase since a previous sample (wrap-safe across a single 2^64 wrap).</summary>
    public ulong DeltaFrom(Counter64 previous) => unchecked(Value - previous.Value);

    /// <summary>The increase from <paramref name="previous"/> to <paramref name="current"/>, wrap-safe (see <see cref="Counter32"/>'s).</summary>
    public static ulong operator -(Counter64 current, Counter64 previous) => current.DeltaFrom(previous);

    /// <summary>The same difference under <c>checked</c>: a wrap is a counter's nature, not an overflow.</summary>
    public static ulong operator checked -(Counter64 current, Counter64 previous) => current.DeltaFrom(previous);

    /// <summary>The named form of <c>-</c> (CA2225).</summary>
    public static ulong Subtract(Counter64 current, Counter64 previous) => current.DeltaFrom(previous);

    /// <summary>To ulong.</summary>
    public static implicit operator ulong(Counter64 v) => v.Value;
    /// <summary>From ulong.</summary>
    public static implicit operator Counter64(ulong v) => new(v);
    /// <summary>To the wire value.</summary>
    public static implicit operator SnmpValue(Counter64 v) => SnmpValue.Counter64(v.Value);
    /// <summary>From the wire value.</summary>
    public static explicit operator Counter64(SnmpValue v) => new(v.AsUInt64());

    // CA2225 named alternates: every conversion operator has a method a language without operators can call.
    /// <summary>The value as a <see cref="ulong"/> (the named form of the conversion).</summary>
    public ulong ToUInt64() => Value;
    /// <summary>Wrap a <see cref="ulong"/> (the named form of the conversion).</summary>
    public static Counter64 FromUInt64(ulong value) => new(value);
    /// <summary>The wire value (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => this;
    /// <summary>Read from the wire value (the named form of the conversion).</summary>
    public static Counter64 FromSnmpValue(SnmpValue value) => (Counter64)value;

    /// <inheritdoc/>
    public static SmiType Syntax => SmiType.Counter64;

    /// <inheritdoc/>
    public int CompareTo(Counter64 other) => Value.CompareTo(other.Value);
    /// <summary>Compare with a boxed Counter64, as the BCL's numbers do — what a non-generic sorter (PowerShell's <c>Sort-Object</c>, <c>ArrayList.Sort</c>) calls.</summary>
    /// <param name="obj">Another Counter64, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a Counter64.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        Counter64 other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type Counter64.", nameof(obj)),
    };
    /// <summary>Ordering.</summary>
    public static bool operator <(Counter64 a, Counter64 b) => a.Value < b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >(Counter64 a, Counter64 b) => a.Value > b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator <=(Counter64 a, Counter64 b) => a.Value <= b.Value;
    /// <summary>Ordering.</summary>
    public static bool operator >=(Counter64 a, Counter64 b) => a.Value >= b.Value;
    // IParsable/ISpanParsable, forwarded to the primitive this type wraps — the same shape Oid and IpAddress
    // already have, so a config binder, a CLI argument and a generic `T.Parse` constraint work uniformly.
    /// <summary>Parse a 64-bit counter.</summary>
    /// <param name="s">The text to parse.</param>
    public static Counter64 Parse(string s) => Parse(s.AsSpan(), null);
    /// <inheritdoc/>
    public static Counter64 Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
    /// <inheritdoc/>
    public static Counter64 Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out Counter64 value) ? value : throw new FormatException($"'{s}' is not a valid Counter64");
    /// <summary>Try to parse a 64-bit counter without throwing.</summary>
    /// <param name="s">The text to parse.</param>
    /// <param name="result">The parsed value, or <see langword="default"/>.</param>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out Counter64 result) => TryParse(s.AsSpan(), null, out result);
    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out Counter64 result) => TryParse(s.AsSpan(), provider, out result);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Counter64 result)
    {
        bool ok = ulong.TryParse(s, System.Globalization.NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out ulong value);
        result = ok ? new(value) : default;
        return ok;
    }

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static Counter64 Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<Counter64>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Counter64 result) => Utf8Text.TryParse(utf8Text, provider, out result);
}

/// <summary>SMI TimeTicks (RFC 2578): time in hundredths of a second — usable as a <see cref="TimeSpan"/>.</summary>
public readonly record struct TimeTicks(uint Ticks) : ISmiValue<TimeTicks>, IComparable<TimeTicks>, ISpanFormattable, IParsable<TimeTicks>, ISpanParsable<TimeTicks>, IComparisonOperators<TimeTicks, TimeTicks, bool>
{
    /// <summary>As a duration.</summary>
    public TimeSpan ToTimeSpan() => TimeSpan.FromMilliseconds(Ticks * 10L);
    /// <summary>From a duration, modulo 2^32 hundredths of a second.</summary>
    /// <remarks>
    /// RFC 2578 §7.1.8 defines the type as the time between two epochs <b>modulo 2^32</b>: a clock that wraps
    /// after 497 days, as sysUpTime does on every agent that has been up that long. The count is taken in whole
    /// hundredths from the duration's own ticks and wrapped, never pinned at the ceiling.
    /// </remarks>
    public static TimeTicks FromTimeSpan(TimeSpan span) => new(unchecked((uint)(span.Ticks / TicksPerHundredth)));

    private const long TicksPerHundredth = TimeSpan.TicksPerMillisecond * 10;

    /// <summary>To a duration.</summary>
    public static implicit operator TimeSpan(TimeTicks v) => v.ToTimeSpan();
    /// <summary>From a raw tick count.</summary>
    public static implicit operator TimeTicks(uint ticks) => new(ticks);
    /// <summary>To the wire value.</summary>
    public static implicit operator SnmpValue(TimeTicks v) => SnmpValue.TimeTicks(v.Ticks);
    /// <summary>From the wire value.</summary>
    public static explicit operator TimeTicks(SnmpValue v) => new((uint)v.AsUInt64());

    // CA2225 named alternates: every conversion operator has a method a language without operators can call.
    /// <summary>Wrap a raw hundredths-of-a-second count (the named form of the conversion).</summary>
    public static TimeTicks FromUInt32(uint ticks) => new(ticks);
    /// <summary>The wire value (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => this;
    /// <summary>Read from the wire value (the named form of the conversion).</summary>
    public static TimeTicks FromSnmpValue(SnmpValue value) => (TimeTicks)value;

    /// <inheritdoc/>
    public static SmiType Syntax => SmiType.TimeTicks;

    /// <inheritdoc/>
    public int CompareTo(TimeTicks other) => Ticks.CompareTo(other.Ticks);
    /// <summary>Compare with a boxed TimeTicks, as the BCL's numbers do — what a non-generic sorter (PowerShell's <c>Sort-Object</c>, <c>ArrayList.Sort</c>) calls.</summary>
    /// <param name="obj">Another TimeTicks, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a TimeTicks.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        TimeTicks other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type TimeTicks.", nameof(obj)),
    };
    /// <summary>Ordering.</summary>
    public static bool operator <(TimeTicks a, TimeTicks b) => a.Ticks < b.Ticks;
    /// <summary>Ordering.</summary>
    public static bool operator >(TimeTicks a, TimeTicks b) => a.Ticks > b.Ticks;
    /// <summary>Ordering.</summary>
    public static bool operator <=(TimeTicks a, TimeTicks b) => a.Ticks <= b.Ticks;
    /// <summary>Ordering.</summary>
    public static bool operator >=(TimeTicks a, TimeTicks b) => a.Ticks >= b.Ticks;
    // IParsable/ISpanParsable. TimeTicks is the one of the six that does not simply wrap its primitive's
    // text: ToString() renders the DURATION (hundredths of a second are unreadable), so parsing accepts
    // BOTH — a raw tick count, which is what the wire and a MIB carry, and the TimeSpan form, so
    // TimeTicks.Parse(t.ToString()) round-trips. A bare integer is always ticks, never seconds.
    /// <summary>Parse a raw tick count (hundredths of a second) or a <see cref="TimeSpan"/> form.</summary>
    /// <param name="s">The text to parse.</param>
    public static TimeTicks Parse(string s) => Parse(s.AsSpan(), null);
    /// <inheritdoc/>
    public static TimeTicks Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
    /// <inheritdoc/>
    public static TimeTicks Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out TimeTicks value) ? value : throw new FormatException($"'{s}' is not a valid TimeTicks");
    /// <summary>Try to parse a raw tick count or a <see cref="TimeSpan"/> form without throwing.</summary>
    /// <param name="s">The text to parse.</param>
    /// <param name="result">The parsed value, or <see langword="default"/>.</param>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out TimeTicks result) => TryParse(s.AsSpan(), null, out result);
    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out TimeTicks result) => TryParse(s.AsSpan(), provider, out result);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out TimeTicks result)
    {
        provider ??= CultureInfo.InvariantCulture;
        if (uint.TryParse(s, System.Globalization.NumberStyles.Integer, provider, out uint ticks)) { result = new TimeTicks(ticks); return true; }
        if (TimeSpan.TryParse(s, provider, out TimeSpan span) && span >= TimeSpan.Zero && span.TotalMilliseconds / 10 <= uint.MaxValue)
        {
            result = FromTimeSpan(span);
            return true;
        }
        result = default;
        return false;
    }

    /// <summary>
    /// The duration at the resolution TimeTicks has: hundredths of a second (<c>00:05:11.03</c>, a day and more as
    /// <c>3.04:05:06.07</c>), never <see cref="TimeSpan"/>'s seven decimals of digits the agent never sent.
    /// <see cref="Parse(string)"/> and <see cref="TimeSpan.Parse(string)"/> both read it back.
    /// </summary>
    public override string ToString() => ToTimeSpan().ToString(Hundredths, CultureInfo.InvariantCulture);
    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider)
        => string.IsNullOrEmpty(format) ? ToString() : ToTimeSpan().ToString(format, formatProvider);

    // The default format, which interpolation reaches through TryFormat with an empty format as ToString() does.
    private string Hundredths => Ticks >= 24 * 60 * 60 * 100 ? @"d\.hh\:mm\:ss\.ff" : @"hh\:mm\:ss\.ff";
    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => format.IsEmpty
            ? ToTimeSpan().TryFormat(destination, out charsWritten, Hundredths, CultureInfo.InvariantCulture)
            : ToTimeSpan().TryFormat(destination, out charsWritten, format, provider);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => format.IsEmpty
            ? ToTimeSpan().TryFormat(utf8Destination, out bytesWritten, Hundredths, CultureInfo.InvariantCulture)
            : ToTimeSpan().TryFormat(utf8Destination, out bytesWritten, format, provider);
    /// <inheritdoc/>
    public static TimeTicks Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<TimeTicks>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out TimeTicks result) => Utf8Text.TryParse(utf8Text, provider, out result);
}

/// <summary>SMI IpAddress (RFC 2578): a 4-octet IPv4 address — usable as an <see cref="System.Net.IPAddress"/>.</summary>
public readonly record struct IpAddress : ISmiValue<IpAddress>, IComparable<IpAddress>, IParsable<IpAddress>, ISpanParsable<IpAddress>, IComparisonOperators<IpAddress, IpAddress, bool>
{
    private readonly uint _packed; // network byte order

    /// <summary>From 4 bytes (network order).</summary>
    public IpAddress(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 4) throw new ArgumentException("IpAddress requires exactly 4 bytes", nameof(bytes));
        _packed = BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    /// <summary>From an <see cref="System.Net.IPAddress"/> (IPv4).</summary>
    public IpAddress(IPAddress address) : this((address ?? throw new ArgumentNullException(nameof(address))).GetAddressBytes()) { }

    /// <summary>The 4 address bytes (network order).</summary>
    public byte[] GetAddressBytes()
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, _packed);
        return bytes;
    }

    /// <summary>As an <see cref="System.Net.IPAddress"/>.</summary>
    public IPAddress ToIPAddress() => new(GetAddressBytes());

    /// <summary>To an <see cref="System.Net.IPAddress"/>.</summary>
    public static implicit operator IPAddress(IpAddress v) => v.ToIPAddress();
    /// <summary>From an <see cref="System.Net.IPAddress"/>.</summary>
    public static implicit operator IpAddress(IPAddress v) => new(v);
    /// <summary>To the wire value.</summary>
    public static implicit operator SnmpValue(IpAddress v) => SnmpValue.IpAddress(v.GetAddressBytes());
    /// <summary>From the wire value.</summary>
    public static explicit operator IpAddress(SnmpValue v) => new(v.AsBytes());

    // CA2225 named alternates: every conversion operator has a method a language without operators can call.
    /// <summary>Wrap an <see cref="System.Net.IPAddress"/> (the named form of the conversion).</summary>
    public static IpAddress FromIPAddress(IPAddress address) => new(address);
    /// <summary>The wire value (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => this;
    /// <summary>Read from the wire value (the named form of the conversion).</summary>
    public static IpAddress FromSnmpValue(SnmpValue value) => (IpAddress)value;

    /// <inheritdoc/>
    public static SmiType Syntax => SmiType.IpAddress;

    /// <inheritdoc/>
    public override string ToString() => ToIPAddress().ToString();

    /// <inheritdoc/>
    /// <remarks>
    /// A dotted quad has no alternative renderings, so the format is accepted and ignored rather than
    /// refused — the same contract <see cref="System.Net.IPAddress"/> itself keeps.
    /// </remarks>
    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();

    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => ToIPAddress().TryFormat(destination, out charsWritten);
    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => ToIPAddress().TryFormat(utf8Destination, out bytesWritten);
    /// <inheritdoc/>
    public static IpAddress Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<IpAddress>(utf8Text, provider);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out IpAddress result) => Utf8Text.TryParse(utf8Text, provider, out result);

    /// <summary>Numeric (network-order) comparison — sorts addresses the way subnets read.</summary>
    public int CompareTo(IpAddress other) => _packed.CompareTo(other._packed);
    /// <summary>Compare with a boxed IpAddress, as the BCL's numbers do — what a non-generic sorter (PowerShell's <c>Sort-Object</c>, <c>ArrayList.Sort</c>) calls.</summary>
    /// <param name="obj">Another IpAddress, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a IpAddress.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        IpAddress other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type IpAddress.", nameof(obj)),
    };
    /// <summary>Ordering.</summary>
    public static bool operator <(IpAddress a, IpAddress b) => a._packed < b._packed;
    /// <summary>Ordering.</summary>
    public static bool operator >(IpAddress a, IpAddress b) => a._packed > b._packed;
    /// <summary>Ordering.</summary>
    public static bool operator <=(IpAddress a, IpAddress b) => a._packed <= b._packed;
    /// <summary>Ordering.</summary>
    public static bool operator >=(IpAddress a, IpAddress b) => a._packed >= b._packed;

    /// <summary>Parse dotted-quad text (e.g. <c>10.0.0.5</c>): four decimal octets, never the shorthand <see cref="IPAddress.Parse(string)"/> also reads.</summary>
    public static IpAddress Parse(string s) => Parse(s.AsSpan(), null);
    /// <inheritdoc/>
    public static IpAddress Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
    /// <inheritdoc/>
    public static IpAddress Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out IpAddress value) ? value : throw new FormatException($"'{s}' is not an IPv4 address: four decimal octets, as 10.0.0.5");
    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out IpAddress result) => TryParse(s.AsSpan(), provider, out result);
    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out IpAddress result)
    {
        result = default;
        // Four decimal octets, and only as they are written back: IPAddress also reads inet_aton's shorthand, where
        // 10.0.0 is 10.0.0.0, 1.2.3 is 1.2.0.3 and 010.0.0.1 is octal, so a mistyped address became a different one.
        Span<char> written = stackalloc char[15];
        if (!IPAddress.TryParse(s, out IPAddress? parsed) || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || !parsed.TryFormat(written, out int length) || !s.SequenceEqual(written[..length])) return false;
        result = new IpAddress(parsed);
        return true;
    }
}
