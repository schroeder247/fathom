// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>The SMI type system, enforced rather than described.</b> RFC 2578 §7.1 closes the set of syntaxes an
/// object may have; <see cref="ISmiValue{TSelf}"/> makes each one a C# type that states which syntax it is,
/// so a read can refuse a value of another instead of reinterpreting the payload.
/// </summary>
/// <remarks>
/// These exist because two holes in the same file produced values that looked real and were not:
/// <c>As&lt;Counter32&gt;()</c> on an OCTET STRING answered <c>Counter32(0)</c>, and <see cref="SnmpValue.From"/>
/// sent an <see cref="IPAddress"/> as the ASCII text of its dotted form under the OCTET STRING tag. Neither
/// is detectable downstream, which is what makes them worse than a throw.
/// </remarks>
public sealed class SmiValueTests
{
    /// <summary>
    /// <b>UTF-8 is the same text, not a second dialect.</b> Each value formats into UTF-8 exactly what it formats into
    /// UTF-16, refuses a destination one byte short, and its UTF-8 parser accepts and refuses the same text as its
    /// UTF-16 one -- including invalid UTF-8, which is a failed parse and never a replacement character.
    /// </summary>
    [Fact]
    public void Every_value_writes_and_reads_utf8_as_it_does_utf16()
    {
        SpeaksBoth(new Integer32(-42), ["-42", "7", "x", "", " 5", "2147483648"]);
        SpeaksBoth(new Unsigned32(42), ["42", "-1", "4294967295", "4294967296"]);
        SpeaksBoth(new Gauge32(1_000_000), ["1000000", "1e6", "+3"]);
        SpeaksBoth(new Counter32(3_000_000_000), ["3000000000", "0x10"]);
        SpeaksBoth(new Counter64(ulong.MaxValue), ["18446744073709551615", "18446744073709551616"]);
        SpeaksBoth(new TimeTicks(123_456), ["123456", "00:20:34.56", "1.02:03:04", "-00:00:01", "noon"]);
        SpeaksBoth(IpAddress.Parse("192.0.2.1", CultureInfo.InvariantCulture), ["192.0.2.1", "::1", "300.1.1.1", "10.0.0"]);
        SpeaksBoth(Oid.Parse("1.3.6.1.2.1.1.5.0", CultureInfo.InvariantCulture), ["1.3.6.1", "1..3", ".1.3", "", "1.3.x"]);
        Varbind varbind = new(Oid.Parse("1.3.6.1.2.1.1.5.0", CultureInfo.InvariantCulture), SnmpValue.OctetString("héllo"u8.ToArray()));
        SpeaksBoth(varbind, [varbind.ToString(), "1.3.6.1.2.1.1.3.0 = Timeticks: (5) 0:00:00.05", "= INTEGER: 1"]);
        SpeaksBoth(new Oid<Counter32>(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1", CultureInfo.InvariantCulture)), ["1.3.6.1.2.1.2.2.1.10.1", "a.b"]);

        Assert.False(Oid.TryParse([0xFF, (byte)'1'], CultureInfo.InvariantCulture, out _));
        Assert.Throws<FormatException>(() => Oid.Parse([0xC3], CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// <b>An address is the four octets written, or it is refused.</b> <see cref="IPAddress"/> also reads inet_aton's
    /// shorthand and octal, so a mistyped address was a different one, and a SET wrote it.
    /// </summary>
    [Theory]
    [InlineData("10.0.0")]
    [InlineData("1.2.3")]
    [InlineData("10")]
    [InlineData("010.0.0.1")]
    [InlineData("0x0a.0.0.1")]
    public void A_shorthand_address_is_refused_by_every_parser(string mistyped)
    {
        Assert.Equal(10, IPAddress.Parse("010.0.0.12").GetAddressBytes()[0] + 2);            // what the BCL makes of a leading zero: 8
        Assert.False(IpAddress.TryParse(mistyped, CultureInfo.InvariantCulture, out _));
        Assert.Throws<FormatException>(() => SnmpValue.From(mistyped, SmiType.IpAddress));
        Assert.False(Varbind.TryParse($"1.3.6.1.2.1.4.20.1.1.1 = IpAddress: {mistyped}", CultureInfo.InvariantCulture, out _));
        Assert.False(SnmpInetAddress.TryParse(mistyped, CultureInfo.InvariantCulture, out SnmpInetAddress parsed) && parsed.Address is not null);
    }

    /// <summary><see cref="SnmpValue"/> formats only; its octets render as text with non-ASCII characters intact.</summary>
    [Fact]
    public void An_snmp_value_writes_utf8_as_it_does_utf16()
    {
        foreach (SnmpValue value in new[] { SnmpValue.OctetString("héllo"u8.ToArray()), SnmpValue.Integer(-7), SnmpValue.Counter64(5), SnmpValue.Null })
            WritesBoth(value);
    }

    private static void SpeaksBoth<T>(T value, string[] texts)
        where T : ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<T>, IUtf8SpanParsable<T>
    {
        WritesBoth(value);
        foreach (string text in texts)
        {
            bool utf16 = T.TryParse(text, CultureInfo.InvariantCulture, out T? fromChars);
            bool utf8 = T.TryParse(Encoding.UTF8.GetBytes(text), CultureInfo.InvariantCulture, out T? fromBytes);
            Assert.True(utf16 == utf8, $"{typeof(T).Name} '{text}': UTF-16 parse {utf16}, UTF-8 parse {utf8}");
            if (utf16) Assert.Equal(fromChars, fromBytes);
        }
    }

    private static void WritesBoth<T>(T value) where T : ISpanFormattable, IUtf8SpanFormattable
    {
        string utf16 = value.ToString(null, CultureInfo.InvariantCulture);
        Span<byte> utf8 = stackalloc byte[512];
        Assert.True(value.TryFormat(utf8, out int written, default, CultureInfo.InvariantCulture), $"{typeof(T).Name} {utf16} did not format into 512 bytes");
        Assert.Equal(utf16, Encoding.UTF8.GetString(utf8[..written]));
        if (written == 0) return;
        Assert.False(value.TryFormat(utf8[..(written - 1)], out int partial, default, CultureInfo.InvariantCulture), $"{typeof(T).Name} {utf16} claimed to fit one byte short");
        Assert.Equal(0, partial);
    }

    /// <summary>
    /// A boxed SMI value sorts by its number, as a BCL number does: a non-generic sorter (PowerShell's
    /// <c>Sort-Object</c>) asks <see cref="IComparable"/>, and without it falls back to text — "500" before "70".
    /// </summary>
    [Fact]
    public void A_boxed_smi_value_sorts_by_its_number()
    {
        var boxed = new System.Collections.ArrayList { new Counter32(500), new Counter32(70), new Counter32(9) };

        boxed.Sort();

        Assert.Equal([new Counter32(9), new Counter32(70), new Counter32(500)], boxed.Cast<Counter32>());
        Assert.Equal(1, ((IComparable)new TimeTicks(1)).CompareTo(null));
        Assert.Throws<ArgumentException>(() => ((IComparable)new Gauge32(1)).CompareTo(new Counter32(1)));
    }

    /// <summary>A value of each syntax, for the walks below.</summary>
    private static SnmpValue Sample(SmiType syntax) => syntax switch
    {
        SmiType.Integer => SnmpValue.Integer(-5),
        SmiType.OctetString => SnmpValue.OctetString("hi"u8.ToArray()),
        SmiType.Null => SnmpValue.Null,
        SmiType.ObjectIdentifier => SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1")),
        SmiType.IpAddress => SnmpValue.IpAddress(IPAddress.Parse("10.0.0.1")),
        SmiType.Counter32 => SnmpValue.Counter32(7),
        SmiType.Gauge32 => SnmpValue.Gauge32(8),
        SmiType.TimeTicks => SnmpValue.TimeTicks(9),
        SmiType.Opaque => SnmpValue.Opaque([1, 2]),
        SmiType.Counter64 => SnmpValue.Counter64(10),
        _ => SnmpValue.Exception(syntax),
    };

    // ── every syntax is accounted for ──────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Every member of <see cref="SmiType"/> has an arm in <see cref="SnmpValue.From"/>, and none of them
    /// guesses.</b> A C# enum cannot be made exhaustive by the compiler — it is open, every byte is a legal
    /// value — so this walk is the enforcement: a syntax added without being taught how to reach the wire
    /// fails here rather than silently going out as text, which is what the old catch-all arm did.
    /// </summary>
    [Fact]
    public void Every_smi_syntax_has_a_way_onto_the_wire()
    {
        foreach (SmiType syntax in Enum.GetValues<SmiType>())
            Assert.Equal(syntax, SnmpValue.From(Written(syntax), syntax).Type);

        // What a writing face actually hands over for each syntax — a SET projection, a PowerShell -Value,
        // an agent being seeded. The markers carry no content, so anything offered for them is discarded.
        static object? Written(SmiType syntax) => syntax switch
        {
            SmiType.Integer => -5L,
            SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks => 7u,
            SmiType.Counter64 => 10ul,
            SmiType.ObjectIdentifier => Oid.Parse("1.3.6.1"),
            SmiType.IpAddress => IPAddress.Parse("10.0.0.1"),
            SmiType.OctetString or SmiType.Opaque => new byte[] { 1, 2 },
            _ => null,
        };
    }

    /// <summary>An <see cref="SmiType"/> that is not a member is refused, not guessed at.</summary>
    [Fact]
    public void A_syntax_the_rfcs_do_not_define_is_refused()
        => Assert.Throws<ArgumentOutOfRangeException>(() => SnmpValue.From(1, (SmiType)200));

    /// <summary>
    /// The defect that made this necessary: an address went out as the eight ASCII bytes of its dotted text
    /// under the OCTET STRING tag, which no peer can read as an address.
    /// </summary>
    [Fact]
    public void An_ip_address_goes_on_the_wire_as_an_address()
    {
        SnmpValue encoded = SnmpValue.From(IPAddress.Parse("10.0.0.1"), SmiType.IpAddress);

        Assert.Equal(SmiType.IpAddress, encoded.Type);
        Assert.Equal(IPAddress.Parse("10.0.0.1"), encoded.As<IPAddress>());
    }

    // ── a value is only read as what it is ─────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The hole this closes.</b> Practitioners rank "agents that return values different from what the
    /// MIB says" as the most common SNMP defect, so a value arriving with the wrong tag is the ordinary
    /// case. Reinterpreting it produced a plausible number; refusing it is the only honest answer.
    /// </summary>
    [Fact]
    public void A_value_is_refused_as_a_type_of_another_syntax()
    {
        SnmpValue text = SnmpValue.OctetString("not a counter"u8.ToArray());

        InvalidCastException refused = Assert.Throws<InvalidCastException>(() => text.Read<Counter32>());
        Assert.Contains("Counter32", refused.Message, StringComparison.Ordinal);

        // and through the door the SDK's own callers use
        Assert.Throws<InvalidCastException>(() => text.As<Counter32>());
    }

    /// <summary>A value is read as the type it is, which is the other half of the same rule.</summary>
    [Fact]
    public void A_value_is_read_as_the_type_it_is()
    {
        Assert.Equal(new Counter32(7), SnmpValue.Counter32(7).Read<Counter32>());
        Assert.Equal(new Gauge32(8), SnmpValue.Gauge32(8).Read<Gauge32>());
        Assert.Equal(new IpAddress(IPAddress.Parse("10.0.0.1")), SnmpValue.IpAddress(IPAddress.Parse("10.0.0.1")).Read<IpAddress>());
    }

    /// <summary>
    /// RFC 2578 §7.1.7 gives Unsigned32 and Gauge32 the same APPLICATION 2 tag, so no receiver can tell them
    /// apart and both must read the same wire value. A type system that claimed otherwise would be lying.
    /// </summary>
    [Fact]
    public void Unsigned32_and_gauge32_are_the_same_thing_on_the_wire()
    {
        SnmpValue value = SnmpValue.Gauge32(8);

        Assert.Equal(SmiType.Gauge32, Unsigned32.Syntax);
        Assert.Equal(SmiType.Gauge32, Gauge32.Syntax);
        Assert.Equal(8u, value.Read<Unsigned32>().Value);
    }

    /// <summary>
    /// A binder answering for a whole row cannot fail the row because one column came back mistagged, so the
    /// same check is available without a throw.
    /// </summary>
    [Fact]
    public void A_caller_that_must_survive_a_bad_tag_can_ask_rather_than_catch()
    {
        Assert.False(SnmpValue.OctetString("nope"u8.ToArray()).TryRead(out Counter32 wrong));
        Assert.Equal(default, wrong);

        Assert.True(SnmpValue.Counter32(7).TryRead(out Counter32 right));
        Assert.Equal(new Counter32(7), right);
    }

    /// <summary>
    /// The guard is only on the types that name a <i>syntax</i>. Asking for a <i>representation</i> — the
    /// text of an integer, a TimeTicks as a duration — is a conversion the caller genuinely asked for, and
    /// still works.
    /// </summary>
    [Fact]
    public void Asking_for_a_representation_rather_than_a_syntax_still_converts()
    {
        Assert.Equal("-5", SnmpValue.Integer(-5).As<string>());
        Assert.Equal(TimeSpan.FromSeconds(1), SnmpValue.TimeTicks(100).As<TimeSpan>());
        Assert.Equal(7L, SnmpValue.Counter32(7).As<long>());
    }

    // ── a value keeps to the range its syntax has ──────────────────────────────────────────────────

    /// <summary>
    /// RFC 2578 §7.1.8: TimeTicks is the time between two epochs <b>modulo 2^32</b>, in hundredths of a second
    /// — a clock that wraps after 497 days, as every agent's sysUpTime does. Pinned at its ceiling instead, an
    /// uptime past that read as 497 days for ever.
    /// </summary>
    [Fact]
    public void A_duration_past_497_days_wraps_as_time_ticks_do()
    {
        TimeSpan uptime = TimeSpan.FromDays(498);                                   // 4,302,720,000 hundredths
        const uint Wrapped = unchecked((uint)4_302_720_000);

        Assert.Equal(7_752_704u, Wrapped);
        Assert.Equal(new TimeTicks(Wrapped), TimeTicks.FromTimeSpan(uptime));
        Assert.Equal(SnmpValue.TimeTicks(Wrapped), SnmpValue.From(uptime, SmiType.TimeTicks));
    }

    /// <summary>And a duration inside the range is the count it always was, to the hundredth.</summary>
    [Fact]
    public void A_duration_inside_the_range_is_its_hundredths()
    {
        Assert.Equal(new TimeTicks(123_456), TimeTicks.FromTimeSpan(TimeSpan.FromMilliseconds(1_234_560)));
        Assert.Equal(new TimeTicks(uint.MaxValue), TimeTicks.FromTimeSpan(TimeSpan.FromMilliseconds(uint.MaxValue * 10L)));
        Assert.Equal(new TimeTicks(0), TimeTicks.FromTimeSpan(TimeSpan.FromMilliseconds(uint.MaxValue * 10L + 10)));
    }

    /// <summary>
    /// A number offered for an INTEGER is held to Integer32 (RFC 2578 §7.1.1) where it is coerced, as one
    /// offered for a Counter32 is held to 32 bits: the one coercion every writing face shares refuses both the
    /// same way.
    /// </summary>
    [Fact]
    public void A_number_outside_Integer32_is_refused_for_an_integer_as_one_outside_32_bits_is_for_a_counter()
    {
        Assert.Throws<OverflowException>(() => SnmpValue.From(5_000_000_000L, SmiType.Counter32));
        Assert.Throws<OverflowException>(() => SnmpValue.From(5_000_000_000L, SmiType.Integer));
        Assert.Throws<OverflowException>(() => SnmpValue.From("-2147483649", SmiType.Integer));

        Assert.Equal(SnmpValue.Integer(int.MinValue), SnmpValue.From("-2147483648", SmiType.Integer));
    }

    // ── the interface holds for every implementer ──────────────────────────────────────────────────

    /// <summary>
    /// Each SMI type states the syntax it is, and a value of that syntax round-trips through it. Written
    /// once, generically, because that is what the interface is for — the constraint is the test.
    /// </summary>
    [Fact]
    public void Every_smi_type_states_its_syntax_and_round_trips()
    {
        Check<Integer32>();
        Check<Unsigned32>();
        Check<Gauge32>();
        Check<Counter32>();
        Check<Counter64>();
        Check<TimeTicks>();
        Check<IpAddress>();

        static void Check<T>() where T : ISmiValue<T>
        {
            Assert.True(Enum.IsDefined(T.Syntax), $"{typeof(T).Name}.Syntax must be a real SmiType");

            SnmpValue wire = Sample(T.Syntax);
            T read = T.FromSnmpValue(wire);

            Assert.Equal(T.Syntax, read.ToSnmpValue().Type);
            Assert.Equal(read, wire.Read<T>());
        }
    }

    /// <summary>
    /// TimeTicks are hundredths of a second (RFC 2578 §7.1.8), and show at that resolution: <c>00:05:11.03</c>, as
    /// net-snmp shows it, not <see cref="TimeSpan"/>'s <c>00:05:11.0300000</c>. Every path to the text agrees, and
    /// the text parses back.
    /// </summary>
    [Theory]
    [InlineData(31_103u, "00:05:11.03")]
    [InlineData(0u, "00:00:00.00")]
    [InlineData(30_847_607u, "3.13:41:16.07")]
    public void TimeTicks_show_the_hundredths_they_carry(uint ticks, string shown)
    {
        Assert.Equal(shown, new TimeTicks(ticks).ToString());
        Assert.Equal(shown, $"{new TimeTicks(ticks)}");
        Assert.Equal(shown, SnmpValue.TimeTicks(ticks).ToString());
        Assert.Equal(new TimeTicks(ticks), TimeTicks.Parse(shown));
    }

    /// <summary>
    /// A counter is read as a difference (RFC 2578 §7.1.6), and the difference is wrap-safe: <c>now - before</c>
    /// across a wrap is the increase, even under <c>checked</c>. Through the implicit conversion to an integer it
    /// was a plain subtraction, which throws there.
    /// </summary>
    [Fact]
    public void A_counter_minus_an_earlier_one_is_the_increase_across_a_wrap()
    {
        Assert.Equal(15u, checked(new Counter32(5) - new Counter32(uint.MaxValue - 9)));
        Assert.Equal(15ul, checked(new Counter64(4) - new Counter64(ulong.MaxValue - 10)));
    }

    /// <summary>An address written without a port is the SNMP port, not port 0, where a datagram goes nowhere.</summary>
    [Fact]
    public void A_target_with_no_port_is_the_snmp_port()
    {
        Assert.Equal(161, ((IPEndPoint)new SnmpTarget { EndPoint = IPEndPoint.Parse("10.0.0.5") }.EndPoint).Port);
        Assert.Equal(161, ((System.Net.DnsEndPoint)new SnmpTarget { EndPoint = new System.Net.DnsEndPoint("core-1", 0) }.EndPoint).Port);
        Assert.Equal(1161, ((IPEndPoint)new SnmpTarget { EndPoint = IPEndPoint.Parse("10.0.0.5:1161") }.EndPoint).Port);
    }
    /// <summary>
    /// Text is an OCTET STRING of its UTF-8 octets (RFC 3411 §5's SnmpAdminString; a DisplayString when it is ASCII), so
    /// a caller says <c>OctetString("core-1")</c> rather than the encoding at every call.
    /// </summary>
    [Fact]
    public void Text_is_an_octet_string_of_its_utf8_octets()
    {
        Assert.Equal(SnmpValue.OctetString("core-1"u8.ToArray()), SnmpValue.OctetString("core-1"));
        Assert.Equal(Encoding.UTF8.GetBytes("Zürich edge"), SnmpValue.OctetString("Zürich edge").AsBytes().ToArray());
        Assert.Equal("Zürich edge", SnmpValue.OctetString("Zürich edge").ToString());
        Assert.Throws<ArgumentNullException>(() => SnmpValue.OctetString((string)null!));
    }

    /// <summary>
    /// <b>A number is compared as the number it is</b>, whatever its SMI type, and exactly -- a Counter64 past long's
    /// range included; a value that is no number holds no comparison and equals no number, rather than throwing.
    /// </summary>
    [Fact]
    public void A_numeric_value_compares_with_a_number_and_one_that_is_not_holds_no_comparison()
    {
        Assert.True(SnmpValue.Integer(95) > 90);
        Assert.True(SnmpValue.Gauge32(90) >= 90 && SnmpValue.Gauge32(90) == 90);
        Assert.True(SnmpValue.Counter32(5) < 7.5);
        Assert.True(SnmpValue.Counter64(ulong.MaxValue) > long.MaxValue);
        Assert.True(SnmpValue.Integer(-1) < 0);

        SnmpValue text = SnmpValue.OctetString("90"u8.ToArray());
        Assert.False(text > 1 || text < 1 || text == 90);
        Assert.True(text != 90);
        Assert.Null(text.Number);
        Assert.Null(text.CompareTo(1));
    }
}
