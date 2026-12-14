// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Net.NetworkInformation;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>A textual convention's BCL home reads the octets as the RFC lays them out, and goes back onto the wire as
/// those octets.</b> <see cref="SnmpValue.As{T}"/> maps <c>BITS</c> to a <see cref="BitArray"/>, <c>MacAddress</c> to a
/// <see cref="PhysicalAddress"/> and <c>DateAndTime</c> to a <see cref="DateTimeOffset"/>; the bits were numbered from
/// the wrong end of each octet, and <see cref="SnmpValue.From"/> sent all three as the text of their
/// <c>ToString()</c> -- a <see cref="BitArray"/> as the words <c>System.Collections.BitArray</c>.
/// </summary>
public sealed class TextualConventionHomeTests
{
    /// <summary>RFC 3417 §8(3): bit 0 is the high-order bit of the first octet. LLDP's bridge(2) and router(4) are 0x28.</summary>
    [Fact]
    public void Bit_zero_is_the_high_order_bit_of_the_first_octet()
    {
        BitArray bits = SnmpValue.OctetString([0x28, 0x80]).As<BitArray>();

        Assert.Equal(16, bits.Length);
        Assert.Equal([2, 4, 8], Enumerable.Range(0, bits.Length).Where(bit => bits[bit]));
    }

    [Theory]
    [InlineData(SmiType.OctetString)]
    [InlineData(null)]
    public void Bits_go_onto_the_wire_in_the_order_they_are_read(SmiType? syntax)
    {
        var bits = new BitArray(8) { [2] = true, [4] = true };

        SnmpValue value = SnmpValue.From(bits, syntax);

        Assert.Equal([0x28], value.AsBytes().ToArray());
        Assert.Equal(bits, value.As<BitArray>());
    }

    [Fact]
    public void A_mac_address_goes_onto_the_wire_as_its_six_octets()
    {
        PhysicalAddress mac = PhysicalAddress.Parse("00-1A-2B-3C-4D-5E");

        SnmpValue value = SnmpValue.From(mac, SmiType.OctetString);

        Assert.Equal(mac.GetAddressBytes(), value.AsBytes().ToArray());
        Assert.Equal(mac, value.As<PhysicalAddress>());
    }

    [Fact]
    public void A_date_goes_onto_the_wire_as_a_date_and_time()
    {
        var when = new DateTimeOffset(2026, 9, 14, 13, 30, 0, TimeSpan.FromHours(2));

        SnmpValue value = SnmpValue.From(when, SmiType.OctetString);

        Assert.Equal(DateAndTime.Format(when), value.AsBytes().ToArray());
        Assert.Equal(when, value.As<DateTimeOffset>());
    }

    [Flags]
    private enum Capabilities : ulong { None = 0, Other = 1, Repeater = 2, Bridge = 4, WlanAccessPoint = 8, Router = 16, Telephone = 32, DocsisCableDevice = 64, StationOnly = 128 }

    /// <summary>A [Flags] enum is BITS both ways: member <c>1 &lt;&lt; n</c> is bit n, and it goes out as wide as its members.</summary>
    [Fact]
    public void A_flags_enum_is_bits_both_ways()
    {
        Assert.Equal(Capabilities.Bridge | Capabilities.Router, SnmpValue.OctetString([0x28]).As<Capabilities>());
        Assert.Equal([0x28], SnmpValue.From(Capabilities.Bridge | Capabilities.Router, SmiType.OctetString).AsBytes().ToArray());
        Assert.Equal([0x00], SnmpValue.From(Capabilities.None, SmiType.OctetString).AsBytes().ToArray());   // no bit set is still one octet wide
        Assert.Equal(Capabilities.Router, SnmpValue.Integer(16).As<Capabilities>());                        // an INTEGER is still its number
    }
}
