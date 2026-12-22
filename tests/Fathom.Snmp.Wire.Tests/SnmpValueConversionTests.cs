// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>A conversion answers for the value it is asked of</b> (design review API-01). A value that is no number has no
/// number to give, a number that does not fit is not another number, and a value nobody made is not an INTEGER 0:
/// the casts and their <c>To*</c> names throw as <c>JsonElement.GetInt32</c> does, with <c>TryGet*</c> beside them.
/// </summary>
public sealed class SnmpValueConversionTests
{
    public static TheoryData<SnmpValue> NotNumbers => new()
    {
        SnmpValue.OctetString("x"u8.ToArray()),
        SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1")),
        SnmpValue.Null,
        SnmpValue.Exception(SmiType.NoSuchInstance),
        SnmpValue.Exception(SmiType.NoSuchObject),
        SnmpValue.Exception(SmiType.EndOfMibView),
        default(SnmpValue),
    };

    [Theory]
    [MemberData(nameof(NotNumbers))]
    public void A_value_that_is_no_number_converts_to_no_number(SnmpValue value)
    {
        Assert.Throws<InvalidCastException>(() => value.ToInt64());
        Assert.Throws<InvalidCastException>(() => value.ToInt32());
        Assert.Throws<InvalidCastException>(() => value.ToUInt32());
        Assert.Throws<InvalidCastException>(() => value.ToUInt64());
        Assert.Throws<InvalidCastException>(() => value.ToTimeSpan());
        Assert.Throws<InvalidCastException>(() => value.As<long>());
        Assert.False(value.TryGetInt64(out long signed));
        Assert.False(value.TryGetUInt64(out ulong unsigned));
        Assert.Equal(0, signed);
        Assert.Equal(0UL, unsigned);
        Assert.Null(value.Number);
    }

    [Fact]
    public void A_number_that_does_not_fit_overflows_and_is_never_wrapped()
    {
        Assert.Throws<OverflowException>(() => SnmpValue.Gauge32(3_000_000_000).ToInt32());        // was -1 294 967 296
        Assert.Throws<OverflowException>(() => SnmpValue.Counter64(ulong.MaxValue).ToInt64());     // was -1
        Assert.Throws<OverflowException>(() => SnmpValue.Integer(-1).ToUInt32());
        Assert.Throws<OverflowException>(() => SnmpValue.Integer(-1).ToUInt64());
        Assert.Throws<OverflowException>(() => SnmpValue.Counter64(1UL << 40).ToUInt32());
        Assert.False(SnmpValue.Counter64(ulong.MaxValue).TryGetInt64(out _));
        Assert.False(SnmpValue.Integer(-1).TryGetUInt64(out _));
    }

    [Fact]
    public void A_number_that_fits_converts_whatever_its_syntax()
    {
        Assert.Equal(3_000_000_000L, SnmpValue.Gauge32(3_000_000_000).ToInt64());
        Assert.Equal(42, SnmpValue.Counter32(42).ToInt32());
        Assert.Equal(42U, SnmpValue.Integer(42).ToUInt32());
        Assert.Equal(ulong.MaxValue, SnmpValue.Counter64(ulong.MaxValue).ToUInt64());
        Assert.Equal(-7L, (long)SnmpValue.Integer(-7));
        Assert.Equal(TimeSpan.FromSeconds(1), SnmpValue.TimeTicks(100).ToTimeSpan());
        Assert.Equal(TimeSpan.FromSeconds(2), SnmpValue.Integer(200).ToTimeSpan());                // a TimeInterval is an INTEGER of hundredths
        Assert.True(SnmpValue.Counter64(ulong.MaxValue).TryGetUInt64(out ulong whole));
        Assert.Equal(ulong.MaxValue, whole);
        Assert.True(SnmpValue.Integer(-7).TryGetInt64(out long signed));
        Assert.Equal(-7L, signed);
    }

    [Fact]
    public void An_oid_octets_and_an_address_come_only_from_values_that_are_them()
    {
        SnmpValue text = SnmpValue.OctetString("abc"u8.ToArray()), number = SnmpValue.Integer(1), oid = SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1"));

        Assert.Equal(Oid.Parse("1.3.6.1"), oid.ToOid());
        Assert.True(oid.TryGetOid(out Oid got));
        Assert.Equal(Oid.Parse("1.3.6.1"), got);
        Assert.Throws<InvalidCastException>(() => number.ToOid());                                 // was the empty OID
        Assert.Throws<InvalidCastException>(() => text.ToOid());
        Assert.False(number.TryGetOid(out _));

        Assert.Equal("abc"u8.ToArray(), text.ToByteArray());
        Assert.True(text.TryGetBytes(out ReadOnlySpan<byte> bytes));
        Assert.Equal(3, bytes.Length);
        Assert.Throws<InvalidCastException>(() => number.ToByteArray());                           // was empty
        Assert.False(oid.TryGetBytes(out _));

        Assert.Equal(IPAddress.Parse("192.0.2.1"), SnmpValue.IpAddress(IPAddress.Parse("192.0.2.1")).ToIPAddress());
        Assert.Throws<InvalidCastException>(() => text.ToIPAddress());                             // three octets are no address
        Assert.Throws<InvalidCastException>(() => number.ToIPAddress());
        Assert.Null(text.As<IPAddress>());                                                         // the typed read's door still answers null for a name
    }

    [Fact]
    public void A_value_nobody_made_is_no_value()
    {
        SnmpValue nothing = default;

        Assert.Equal(SmiType.Null, nothing.Type);
        Assert.Equal(SnmpValue.Null, nothing);
        Assert.NotEqual(SnmpValue.Integer(0), nothing);
        Assert.Equal(SmiType.Null, default(Varbind).Value.Type);
        Assert.Equal(SmiType.Integer, SnmpValue.Integer(0).Type);
        Assert.Equal(SnmpValue.Integer(5), SnmpValue.FromParts(SmiType.Integer, 5, null));
    }

    /// <summary>The unchecked views stay, for code that has already looked at the type: they are the fields as they are.</summary>
    [Fact]
    public void The_unchecked_views_read_the_fields_as_they_are()
    {
        Assert.Equal(0L, SnmpValue.OctetString("x"u8.ToArray()).AsInt64());
        Assert.Equal(ulong.MaxValue, SnmpValue.Counter64(ulong.MaxValue).AsUInt64());
        Assert.True(SnmpValue.Integer(1).AsBytes().IsEmpty);
        Assert.Equal(default, SnmpValue.Integer(1).AsOid());
    }
}

/// <summary>
/// <b>A value does not change after it is made</b> (design review API-03): the public doors copy the array they are
/// given and hand out copies, so a caller reusing a buffer cannot change an OID that is already a dictionary's key.
/// </summary>
public sealed class ValueImmutabilityTests
{
    [Fact]
    public void An_oid_keeps_its_arcs_when_its_maker_reuses_the_array()
    {
        uint[] arcs = [1, 3, 6, 1, 2, 1, 2, 2, 1, 10, 1];
        var first = new Oid(arcs);
        var index = new Dictionary<Oid, string> { [first] = "ifInOctets.1" };

        arcs[^1]++;                                                                                // the natural way to build the next instance

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), first);
        Assert.Equal("ifInOctets.1", index[Oid.Parse("1.3.6.1.2.1.2.2.1.10.1")]);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.10.2"), new Oid(arcs));
    }

    [Fact]
    public void A_value_keeps_its_octets_when_its_maker_or_its_reader_writes_to_an_array()
    {
        byte[] made = "abc"u8.ToArray();
        SnmpValue text = SnmpValue.OctetString(made), opaque = SnmpValue.Opaque(made), address = SnmpValue.IpAddress([192, 0, 2, 1]);
        made[0] = (byte)'z';

        (_, byte[]? read) = text;
        read![1] = (byte)'z';
        byte[] parts = [1, 2, 3];
        SnmpValue rebuilt = SnmpValue.FromParts(SmiType.OctetString, 0, parts);
        parts[0] = 9;

        Assert.Equal("abc"u8.ToArray(), text.ToByteArray());
        Assert.Equal("abc"u8.ToArray(), opaque.ToByteArray());
        Assert.Equal([192, 0, 2, 1], address.ToByteArray());
        Assert.Equal([1, 2, 3], rebuilt.ToByteArray());
        Assert.Throws<ArgumentNullException>(() => SnmpValue.OctetString((byte[])null!));
    }
}

/// <summary>A Counter64 compares exactly with the unsigned number it is (design review BCL-10): not through a double, which cannot tell 2^63 from its neighbours.</summary>
public sealed class SnmpValueUnsignedComparisonTests
{
    [Fact]
    public void A_counter64_compares_exactly_with_an_unsigned_number()
    {
        SnmpValue big = SnmpValue.Counter64((1UL << 63) + 1);
        uint read = 3_000_000_000;

        Assert.True(big > (1UL << 63));
        Assert.True(big == (1UL << 63) + 1);
        Assert.False(big == (1UL << 63));
        Assert.True(big > 9.2233720368547758E+18);                                                 // 2^63 as a double: one below, exactly
        Assert.True(SnmpValue.Gauge32(read) == read);
        Assert.True(SnmpValue.Gauge32(read) >= read);
        Assert.False(SnmpValue.Integer(-1) > 0UL);
        Assert.False(SnmpValue.OctetString("x") == 0UL);
        Assert.True(SnmpValue.OctetString("x") != 0U);
        Assert.True(SnmpValue.Integer(3) < 3.5);
    }
}
