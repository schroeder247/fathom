// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;

namespace Fathom.Snmp;

/// <summary>
/// <b>An INET-ADDRESS-MIB <c>InetAddress</c> (RFC 4001 §3): the octets of an address whose family the row's
/// <c>InetAddressType</c> names</b> — four for IPv4, sixteen for IPv6, eight and twenty for either with a zone
/// index after it, or a DNS name. Equal by its octets, so two rows whose addresses differ only in zone, or a DNS name
/// beside an address, are two rows and two keys.
/// </summary>
/// <remarks>
/// <para>
/// It was an <see cref="IPAddress"/>, which holds four or sixteen octets: a zoned address or a name read as
/// <see langword="null"/>, and every such row of a table keyed on one collapsed onto the same key. The octets are
/// what the agent sent and what the INDEX encodes, so they are what this holds; what they mean is a view:
/// <see cref="Address"/> (the IPv6 zone as its <see cref="IPAddress.ScopeId"/>), <see cref="Zone"/>, and
/// <see cref="Host"/>.
/// </para>
/// <para>
/// Without an explicit discriminator the address type is inferred from the length. A DNS name of exactly
/// 4, 8, 16 or 20 characters reads as an address: the octets alone cannot tell them apart, and the row's
/// <c>InetAddressType</c> column can. Supply it to <see cref="FromSnmpValue(SnmpValue, int)"/> when available.
/// </para>
/// <para>
/// An <see cref="IPAddress"/> converts implicitly, since every IP address is an InetAddress, so a table keyed on one is
/// still indexed with <c>IPAddress.Parse("10.0.0.1")</c>; the other way is explicit, since a name is no IP address.
/// Ordered as the INDEX orders it (RFC 2578 §7.7): by length, then octet by octet.
/// </para>
/// </remarks>
public readonly struct SnmpInetAddress :
    IEquatable<SnmpInetAddress>,
    IComparable<SnmpInetAddress>,
    IComparable,
    IComparisonOperators<SnmpInetAddress, SnmpInetAddress, bool>,
    ISpanFormattable,
    IUtf8SpanFormattable,
    ISpanParsable<SnmpInetAddress>,
    IUtf8SpanParsable<SnmpInetAddress>
{
    /// <summary>The longest an InetAddress is (RFC 4001 §3: <c>SIZE (0..255)</c>).</summary>
    public const int MaxLength = 255;

    private readonly byte[]? _octets;

    /// <summary>The octets as the agent sends them: an address's in network order, a name's in ASCII.</summary>
    /// <param name="octets">At most <see cref="MaxLength"/> octets; none is the <c>unknown(0)</c> type's empty address.</param>
    /// <exception cref="ArgumentException">More than <see cref="MaxLength"/> octets.</exception>
    public SnmpInetAddress(ReadOnlySpan<byte> octets)
    {
        if (octets.Length > MaxLength) throw new ArgumentException($"an InetAddress is at most {MaxLength} octets (RFC 4001 §3); {octets.Length} were given", nameof(octets));
        _octets = octets.ToArray();
    }

    /// <summary>An IP address: <c>ipv4</c> or <c>ipv6</c>, or <c>ipv6z</c> when it has a <see cref="IPAddress.ScopeId"/>.</summary>
    /// <param name="address">The address.</param>
    public SnmpInetAddress(IPAddress address)
        : this(Encode(address ?? throw new ArgumentNullException(nameof(address)),
            address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0 ? checked((uint)address.ScopeId) : null))
    {
    }

    /// <summary>An IP address in a zone: <c>ipv4z</c> or <c>ipv6z</c> (RFC 4001 §3, RFC 4007 §6).</summary>
    /// <param name="address">The address; an IPv6 one's own <see cref="IPAddress.ScopeId"/> is replaced by <paramref name="zone"/>.</param>
    /// <param name="zone">The zone index; 0 is the default zone.</param>
    public SnmpInetAddress(IPAddress address, uint zone) : this(Encode(address ?? throw new ArgumentNullException(nameof(address)), zone))
    {
    }

    /// <summary>The octets as the agent sends them; none for the <c>unknown(0)</c> type.</summary>
    public ReadOnlySpan<byte> Octets => _octets;

    /// <summary>Whether this is the empty address the <c>unknown(0)</c> type carries.</summary>
    public bool IsEmpty => Octets.IsEmpty;

    /// <summary>
    /// The IP address the octets are — an IPv6 zone as its <see cref="IPAddress.ScopeId"/>, an IPv4 one in
    /// <see cref="Zone"/> — or <see langword="null"/> for a name or the empty address.
    /// </summary>
    public IPAddress? Address => _dns ? null : Octets.Length switch
    {
        4 or 8 => new IPAddress(Octets[..4]),
        16 => new IPAddress(Octets),
        20 => new IPAddress(Octets[..16], BinaryPrimitives.ReadUInt32BigEndian(Octets[16..])),
        _ => null,
    };

    /// <summary>The zone index of an <c>ipv4z</c> or <c>ipv6z</c> address; <see langword="null"/> for any other.</summary>
    public uint? Zone => _dns ? null : Octets.Length switch
    {
        8 => BinaryPrimitives.ReadUInt32BigEndian(Octets[4..]),
        20 => BinaryPrimitives.ReadUInt32BigEndian(Octets[16..]),
        _ => null,
    };

    /// <summary>The DNS name (<c>dns(16)</c>), or <see langword="null"/> when the octets are an address or not a name's characters.</summary>
    public string? Host => !_dns && Octets.Length is 0 or 4 or 8 or 16 or 20 || !IsName(Octets) ? null : System.Text.Encoding.ASCII.GetString(Octets);

    private readonly bool _dns;

    private SnmpInetAddress(ReadOnlySpan<byte> octets, bool dns) : this(octets) => _dns = dns;

    /// <summary>Decode an InetAddress together with its sibling InetAddressType value (RFC 4001 §4).</summary>
    /// <param name="value">The address octets.</param>
    /// <param name="addressType">The row's discriminator, including dns(16).</param>
    public static SnmpInetAddress FromSnmpValue(SnmpValue value, int addressType)
    {
        if (value.Type != SmiType.OctetString) throw new InvalidCastException("InetAddress requires OCTET STRING");
        ReadOnlySpan<byte> bytes = value.AsBytes();
        bool valid = addressType switch
        {
            0 => bytes.IsEmpty,
            1 => bytes.Length == 4,
            2 => bytes.Length == 16,
            3 => bytes.Length == 8,
            4 => bytes.Length == 20,
            16 => IsName(bytes),
            _ => false,
        };
        if (!valid) throw new FormatException($"InetAddressType {addressType} does not match the address octets");
        return new SnmpInetAddress(bytes, addressType == 16);
    }

    /// <summary>From an IP address (the named form of the conversion).</summary>
    /// <param name="address">The address.</param>
    public static SnmpInetAddress FromIPAddress(IPAddress address) => new(address);

    /// <summary>To an IP address (the named form of the conversion).</summary>
    /// <exception cref="InvalidCastException">The octets are a name or empty.</exception>
    public IPAddress ToIPAddress() => Address ?? throw new InvalidCastException($"'{this}' is not an IP address: an InetAddress of {Octets.Length} octets is {(Host is null ? "no address" : "a DNS name")}");

    /// <summary>The wire value: an OCTET STRING of the octets (the named form of the conversion).</summary>
    public SnmpValue ToSnmpValue() => SnmpValue.OctetString(Octets.ToArray());

    /// <summary>From the wire value: its octets (the named form of the conversion).</summary>
    /// <param name="value">An OCTET STRING.</param>
    public static SnmpInetAddress FromSnmpValue(SnmpValue value) => new((byte[])value);

    /// <summary>From an IP address: every IP address is an InetAddress.</summary>
    /// <param name="address">The address.</param>
    public static implicit operator SnmpInetAddress(IPAddress address) => new(address);

    /// <summary>To an IP address.</summary>
    /// <param name="address">The InetAddress.</param>
    /// <exception cref="InvalidCastException">It is a name or empty.</exception>
    public static explicit operator IPAddress(SnmpInetAddress address) => address.ToIPAddress();

    /// <summary>To the wire value.</summary>
    /// <param name="address">The InetAddress.</param>
    public static implicit operator SnmpValue(SnmpInetAddress address) => address.ToSnmpValue();

    /// <summary>From the wire value.</summary>
    /// <param name="value">An OCTET STRING.</param>
    public static explicit operator SnmpInetAddress(SnmpValue value) => FromSnmpValue(value);

    /// <inheritdoc/>
    public bool Equals(SnmpInetAddress other) => Octets.SequenceEqual(other.Octets);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is SnmpInetAddress other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Octets);
        return hash.ToHashCode();
    }

    /// <summary>As the INDEX orders it: by length, then octet by octet (RFC 2578 §7.7).</summary>
    /// <param name="other">Another InetAddress.</param>
    public int CompareTo(SnmpInetAddress other)
    {
        int byLength = Octets.Length.CompareTo(other.Octets.Length);
        return byLength != 0 ? byLength : Octets.SequenceCompareTo(other.Octets);
    }

    /// <summary>Compare with a boxed InetAddress, as a non-generic sorter (<c>Sort-Object</c>) does.</summary>
    /// <param name="obj">Another InetAddress, or <see langword="null"/>, which sorts first.</param>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not an InetAddress.</exception>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        SnmpInetAddress other => CompareTo(other),
        _ => throw new ArgumentException("Object must be of type SnmpInetAddress.", nameof(obj)),
    };

    /// <summary>Equality, by octets.</summary>
    public static bool operator ==(SnmpInetAddress left, SnmpInetAddress right) => left.Equals(right);

    /// <summary>Inequality, by octets.</summary>
    public static bool operator !=(SnmpInetAddress left, SnmpInetAddress right) => !left.Equals(right);

    /// <summary>Index order.</summary>
    public static bool operator <(SnmpInetAddress left, SnmpInetAddress right) => left.CompareTo(right) < 0;

    /// <summary>Index order.</summary>
    public static bool operator >(SnmpInetAddress left, SnmpInetAddress right) => left.CompareTo(right) > 0;

    /// <summary>Index order.</summary>
    public static bool operator <=(SnmpInetAddress left, SnmpInetAddress right) => left.CompareTo(right) <= 0;

    /// <summary>Index order.</summary>
    public static bool operator >=(SnmpInetAddress left, SnmpInetAddress right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// As RFC 4001's display hints write each type: <c>10.0.0.1</c>, <c>10.0.0.1%3</c>, an IPv6 address in its
    /// RFC 5952 form (<c>fe80::1</c>, <c>fe80::1%4</c>), the name; octets that are neither as <c>1x:</c> hex; the
    /// empty address as nothing.
    /// </summary>
    public override string ToString()
    {
        Span<char> text = stackalloc char[(MaxLength * 3) + 1];
        return TryFormat(text, out int written, default, CultureInfo.InvariantCulture) ? new string(text[..written]) : Convert.ToHexString(Octets);
    }

    /// <inheritdoc/>
    /// <remarks>An address has one rendering, so the format is accepted and ignored, as <see cref="IPAddress"/> does.</remarks>
    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();

    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        ReadOnlySpan<byte> octets = Octets;
        charsWritten = 0;
        switch (_dns ? -1 : octets.Length)
        {
            case 0:
                return true;
            case 4 or 16 or 20:
                return Address!.TryFormat(destination, out charsWritten);
            case 8:
                // IPv4 has no ScopeId, so the zone is written after it: InetAddressIPv4z's hint, 1d.1d.1d.1d%4d.
                if (!new IPAddress(octets[..4]).TryFormat(destination, out int address)
                    || !destination[address..].TryWrite(CultureInfo.InvariantCulture, $"%{BinaryPrimitives.ReadUInt32BigEndian(octets[4..])}", out int zone))
                    return false;
                charsWritten = address + zone;
                return true;
            default:
                if (IsName(octets))
                {
                    if (destination.Length < octets.Length) return false;
                    for (int i = 0; i < octets.Length; i++) destination[i] = (char)octets[i];
                    charsWritten = octets.Length;
                    return true;
                }

                // Neither an address nor a name: the octets, as RFC 2579's 1x: hint writes them.
                if (destination.Length < (octets.Length * 3) - 1) return false;
                for (int i = 0; i < octets.Length; i++)
                {
                    if (i > 0) destination[charsWritten++] = ':';
                    octets[i].TryFormat(destination[charsWritten..], out int pair, "x2", CultureInfo.InvariantCulture);
                    charsWritten += pair;
                }

                return true;
        }
    }

    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => Utf8Text.TryFormat(this, utf8Destination, out bytesWritten, format, provider);

    /// <summary>
    /// An address or a name: <c>10.0.0.1</c>, <c>10.0.0.1%3</c>, <c>fe80::1</c>, <c>fe80::1%4</c>, <c>router.example.net</c>;
    /// empty text is the empty address.
    /// </summary>
    /// <param name="s">The text.</param>
    /// <exception cref="FormatException">It is neither an address nor a name.</exception>
    public static SnmpInetAddress Parse(string s) => Parse(s.AsSpan(), null);

    /// <inheritdoc/>
    public static SnmpInetAddress Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);

    /// <inheritdoc/>
    public static SnmpInetAddress Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TryParse(s, provider, out SnmpInetAddress value) ? value : throw new FormatException($"'{s}' is neither an IP address nor a DNS name");

    /// <inheritdoc/>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider, out SnmpInetAddress result)
        => TryParse(s.AsSpan(), provider, out result);

    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out SnmpInetAddress result)
    {
        result = default;
        if (s.IsEmpty) return true;
        // An IPv4 address with a zone, which IPAddress does not read; IPv6's %zone it does, as the ScopeId.
        int percent = s.LastIndexOf('%');
        if (percent > 0
            && IpAddress.TryParse(s[..percent], provider, out IpAddress zoned)
            && uint.TryParse(s[(percent + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out uint zone))
        {
            result = new SnmpInetAddress(zoned.ToIPAddress(), zone);
            return true;
        }

        if (IPAddress.TryParse(s, out IPAddress? address))
        {
            // inet_aton's shorthand (10.0.0 for 10.0.0.0) is a mistyped address, and no host name either.
            if (address.AddressFamily == AddressFamily.InterNetwork && !IpAddress.TryParse(s, provider, out _)) return false;
            result = new SnmpInetAddress(address);
            return true;
        }

        if (s.Length > MaxLength || s.ContainsAnyExcept(NameCharacters)) return false;
        Span<byte> octets = stackalloc byte[s.Length];
        for (int i = 0; i < s.Length; i++) octets[i] = (byte)s[i];
        result = new SnmpInetAddress(octets, dns: true);
        return true;
    }

    /// <inheritdoc/>
    public static SnmpInetAddress Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Utf8Text.Parse<SnmpInetAddress>(utf8Text, provider);

    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out SnmpInetAddress result) => Utf8Text.TryParse(utf8Text, provider, out result);

    // A host name's characters (RFC 1123 §2.1; RFC 4001's DNS names are ASCII, an internationalised one in its IDNA
    // form), with the underscore real zones carry.
    private static readonly System.Buffers.SearchValues<char> NameCharacters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._");

    private static readonly System.Buffers.SearchValues<byte> NameOctets =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._"u8);

    private static bool IsName(ReadOnlySpan<byte> octets) => !octets.IsEmpty && !octets.ContainsAnyExcept(NameOctets);

    private static byte[] Encode(IPAddress address, uint? zone)
    {
        byte[] bytes = address.GetAddressBytes();
        if (zone is not { } index) return bytes;
        byte[] zoned = new byte[bytes.Length + 4];
        bytes.CopyTo(zoned, 0);
        BinaryPrimitives.WriteUInt32BigEndian(zoned.AsSpan(bytes.Length), index);
        return zoned;
    }
}
