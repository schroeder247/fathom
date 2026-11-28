// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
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
}
