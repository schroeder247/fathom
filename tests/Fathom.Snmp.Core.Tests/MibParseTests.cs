// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What the MIB shows an operator, it takes back.</b> <see cref="SnmpMib.Parse"/> is documented as the inverse of
/// <see cref="SnmpMib.Format(SnmpValue, MibNode?)"/>, and for an OCTET STRING with a DISPLAY-HINT it was not: writing a
/// MAC address the way the screen showed it, from the command line or <c>Set-SnmpValue</c>, sent seventeen ASCII octets.
/// </summary>
public sealed class MibParseTests
{
    [Theory]
    [InlineData("ifPhysAddress", "001A2B3C4D5E")]
    [InlineData("hrSystemDate", "07EA090E0D1E00002B0200")]
    [InlineData("sysContact", "6E6F63406578616D706C652E6E6574")]
    public void An_object_takes_back_the_text_it_is_shown_as(string name, string octets)
    {
        SnmpMib mib = SnmpMib.Default;
        MibNode definition = mib.Find(name)!;
        SnmpValue value = SnmpValue.OctetString(Convert.FromHexString(octets));

        SnmpValue parsed = mib.Parse(mib.Format(value, definition), definition);

        Assert.Equal(Convert.FromHexString(octets), parsed.AsBytes().ToArray());
    }

    [Fact]
    public void Text_not_in_the_objects_form_is_refused_rather_than_sent_as_its_characters()
        => Assert.Throws<FormatException>(() => SnmpMib.Default.Parse("not-a-mac", SnmpMib.Default.Find("ifPhysAddress")));

    /// <summary>
    /// A BITS object (RFC 2578 §7.1.4) shows the bits it has set by name, and takes them back by name or number, in
    /// any order: LLDP's bridge(2) and router(4) are the octet 0x28 (RFC 3417 §8(3)).
    /// </summary>
    [Theory]
    [InlineData("bridge, router")]
    [InlineData("router bridge")]
    [InlineData("2,4")]
    public void A_bits_object_reads_and_takes_its_bits_by_name(string written)
    {
        SnmpMib mib = SnmpMib.Default;
        MibNode capabilities = mib.Find("lldpRemSysCapSupported")!;

        Assert.Equal("bridge, router", mib.Format(SnmpValue.OctetString([0x28]), capabilities));
        Assert.Equal([0x28], mib.Parse(written, capabilities).AsBytes().ToArray());
        Assert.Empty(mib.Format(SnmpValue.OctetString([0x00]), capabilities));
    }

    [Fact]
    public void A_bit_the_object_does_not_name_is_refused_naming_the_ones_it_does()
    {
        FormatException refused = Assert.Throws<FormatException>(() => SnmpMib.Default.Parse("bridge, flying", SnmpMib.Default.Find("lldpRemSysCapSupported")));

        Assert.Contains("flying", refused.Message, StringComparison.Ordinal);
        Assert.Contains("router(4)", refused.Message, StringComparison.Ordinal);
    }
}
