// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
}
