// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>A DISPLAY-HINT is the MIB telling you how to read the octets.</b> RFC 2579 §3.1 gives an octet-format
/// as <c>octet-length display-format [display-separator [repeat-terminator]]</c> — the separator belongs to
/// the spec it <i>follows</i>, not the one it precedes. Rendering group <i>i</i> therefore emits the
/// separator declared on spec <i>i−1</i>.
/// <para>
/// Defect id B2 (September 2026 review). 22 shipped objects carry an octet display hint, and
/// <c>DateAndTime</c> — the one every operator sees — is the clearest demonstration.
/// </para>
/// </summary>
public class DisplayHintTests
{
    /// <summary>RFC 2579's own hint for <c>DateAndTime</c>.</summary>
    private const string DateAndTime = "2d-1d-1d,1d:1d:1d.1d,1a1d:1d";

    /// <summary>2026-09-14 13:30:00.0, two hours east of UTC — the eleven-octet form.</summary>
    private static readonly byte[] Stamp =
    [
        0x07, 0xEA,     // year 2026, high byte first
        0x09,           // month
        0x0E,           // day
        0x0D,           // hour
        0x1E,           // minute
        0x00,           // second
        0x00,           // deci-seconds
        (byte)'+',      // direction from UTC
        0x02,           // hours from UTC
        0x00,           // minutes from UTC
    ];

    /// <summary>
    /// <b>B2.</b> Each separator follows its own group. The current loop prepends <c>specs[i].Separator</c>
    /// instead of <c>specs[i-1].Separator</c>, so every separator after the first lands one group early and
    /// the whole stamp shears: the date's second dash is rendered as the comma that should precede the time.
    /// </summary>
    [Fact]
    public void A_date_and_time_renders_with_each_separator_after_its_own_group()
    {
        // `1d` renders one octet as an unpadded decimal -- RFC 2579's own example is `1992-5-26,13:30:15.0,-4:0`,
        // month `5` and not `05` -- so a zero second is `0`. An earlier revision of this line expected `00`,
        // which was a typo in the pin rather than a claim about the format.
        Assert.Equal("2026-9-14,13:30:0.0,+2:0", DisplayHint.FormatOctets(DateAndTime, Stamp));
    }

    /// <summary>
    /// <b>B2.</b> The simplest possible statement of the same rule, with one separator and two groups. If
    /// this is wrong nothing more elaborate can be right.
    /// </summary>
    [Fact]
    public void One_separator_sits_between_the_two_groups_it_joins()
    {
        // "1d-1d": two one-octet decimal groups joined by a dash. The trailing spec declares no separator,
        // so nothing follows the second group.
        Assert.Equal("1-2", DisplayHint.FormatOctets("1d-1d", [0x01, 0x02]));
    }

    /// <summary>
    /// <b>B2.</b> A repeating final spec — the <c>1x:</c> form a MAC address uses — puts its separator
    /// between repetitions and never after the last one.
    /// </summary>
    [Fact]
    public void A_repeating_spec_separates_but_does_not_trail()
    {
        Assert.Equal("AA:BB:CC", DisplayHint.FormatOctets("1x:", [0xAA, 0xBB, 0xCC]));
    }

    /// <summary>
    /// <b>L1.</b> <c>G</c> is .NET's general format, not an RFC 2579 hint: <c>$"{value:G}"</c> and
    /// <c>ToString("G")</c> render a value the natural way, so octets that are not text still read as hex and
    /// never as raw control characters.
    /// </summary>
    [Theory]
    [InlineData("G")]
    [InlineData("g")]
    public void The_general_format_renders_octets_naturally(string format)
    {
        SnmpValue binary = SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x03]);

        Assert.Equal("0x001A2B03", binary.ToString(format, null));
        Assert.Equal("0x001A2B03", string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:" + format + "}", binary));
    }

    /// <summary><b>L1.</b> A hint naming no RFC 2579 display format is no hint: the value renders as one that declared none.</summary>
    [Fact]
    public void A_hint_with_no_display_format_renders_as_no_hint()
    {
        SnmpValue binary = SnmpValue.OctetString([0x00, 0x01]);

        Assert.Equal("0x0001", binary.ToString("1q"));
    }

    /// <summary>
    /// <b>Text an operator writes, in the form the screen showed it, is the value it shows.</b> A write of a MAC as
    /// <c>00:1A:2B:3C:4D:5E</c> sent seventeen ASCII octets, a date as <c>2026-9-14,13:30:0.0,+2:0</c> its characters:
    /// the octet DISPLAY-HINT was applied on the way out and never on the way back (RFC 2579 §3.1).
    /// </summary>
    [Theory]
    [InlineData("1x:", "001A2B3C4D5E")]
    [InlineData("1d.1d.1d.1d", "0A000001")]
    [InlineData("2x:2x:2x:2x:2x:2x:2x:2x", "FE800000000000000000000000000001")]
    [InlineData("2d-1d-1d,1d:1d:1d.1d,1a1d:1d", "07EA090E0D1E00002B0200")]
    [InlineData("255a", "636F72652D31")]
    [InlineData("1d-1d", "0102")]
    [InlineData("1dT1d", "0102")]
    [InlineData("2t1d", "C3A90A")]
    [InlineData("*1d./1d", "030102030A")]
    [InlineData("*1d./", "020102")]
    [InlineData("9d", "FFFFFFFFFFFFFFFFFF")]
    [InlineData("9o", "FFFFFFFFFFFFFFFFFF")]
    public void An_octet_hint_reads_back_what_it_renders(string hint, string octets)
    {
        byte[] value = Convert.FromHexString(octets);

        string shown = DisplayHint.FormatOctets(hint, value);

        Assert.Equal(value, DisplayHint.ParseOctets(hint, shown));
    }

    /// <summary>What a hint renders is what it reads, whatever case a hexadecimal group was typed in and however short.</summary>
    [Fact]
    public void A_mac_is_read_in_either_case_and_with_short_groups()
    {
        Assert.Equal(Convert.FromHexString("001A2B3C4D5E"), DisplayHint.ParseOctets("1x:", "00:1a:2b:3c:4d:5e"));
        Assert.Equal(Convert.FromHexString("001A2B030405"), DisplayHint.ParseOctets("1x:", "0:1a:2b:3:4:5"));
    }

    /// <summary>Text that is not in the hint's form is refused naming the hint, never sent as its characters.</summary>
    [Theory]
    [InlineData("1x:", "00:1a:zz")]
    [InlineData("1d.1d.1d.1d", "10.0.0.256")]
    [InlineData("1x:", "00-1a-2b")]
    public void Text_not_in_the_hints_form_is_refused(string hint, string text)
    {
        FormatException refused = Assert.Throws<FormatException>(() => DisplayHint.ParseOctets(hint, text));

        Assert.Contains(hint, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// RFC 2579 §3.1's '*': the value's next octet is how many times the spec repeats, its groups separated by the
    /// separator and the terminator after the last. It was read past, and the count octet rendered as data.
    /// </summary>
    [Fact]
    public void A_star_spec_takes_its_repeat_count_from_the_value()
        => Assert.Equal("1.2.3/10", DisplayHint.FormatOctets("*1d./1d", [3, 1, 2, 3, 10]));

    /// <summary>A negative INTEGER under a hex, octal or binary hint is its sign and magnitude, not 64-bit two's complement.</summary>
    [Theory]
    [InlineData("x", -1L, "-1")]
    [InlineData("x", -255L, "-FF")]
    [InlineData("o", -8L, "-10")]
    [InlineData("b", -2L, "-10")]
    [InlineData("x", long.MinValue, "-8000000000000000")]
    public void A_negative_integer_shows_its_sign(string hint, long value, string shown)
        => Assert.Equal(shown, DisplayHint.FormatInteger(hint, value));

    /// <summary>A convention over an unsigned type takes its integer hint, as net-snmp applies it (a Gauge32 in hundredths).</summary>
    [Fact]
    public void An_unsigned_value_takes_an_integer_hint()
        => Assert.Equal("21.50", SnmpValue.Gauge32(2150).ToString("d-2"));

    [Fact]
    public void Repeat_terminators_only_separate_groups_and_zero_width_hints_terminate()
    {
        Assert.Equal("1.2", DisplayHint.FormatOctets("*1d./", [2, 1, 2]));
        Assert.Equal("1T2", DisplayHint.FormatOctets("1dT1d", [1, 2]));
        Assert.Equal("4722366482869645213695", DisplayHint.FormatOctets("9d", Convert.FromHexString("FFFFFFFFFFFFFFFFFF")));
        Assert.Equal("A", DisplayHint.FormatOctets("1a0a", "AB"u8));
    }
}
