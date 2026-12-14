// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A read whose type the build already settled.</b> RFC 2578 fixes an object's syntax in its module, so
/// nothing about it has to be discovered at run time: an <see cref="Oid{T}"/> carries the type, the compiler
/// checks the assignment, and there is no cast and no name lookup at the call site.
/// </summary>
/// <remarks>
/// The strictness is inherited rather than restated here — <c>As&lt;T&gt;</c> routes the SMI types through
/// the checked read — so these pin the two facts that belong to this layer: the type flows from the OID to
/// the caller, and an agent's "there is nothing here" is never handed back as a value.
/// </remarks>
public sealed class TypedReadTests
{
    /// <summary>An agent in a delegate: it answers each asked object with whatever the test says.</summary>
    private sealed class Answering(Func<Oid, SnmpValue> answer) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (SnmpObjectReference asked in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(asked.Oid, answer(asked.Oid), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => GetAsync([root], cancellationToken);
    }

    private static readonly Oid<Counter32> IfInOctets = Oid<Counter32>.Parse("1.3.6.1.2.1.2.2.1.10");
    private static readonly Oid<string> SysDescr = Oid<string>.Parse("1.3.6.1.2.1.1.1");

    // ── the type flows from the MIB to the call site ───────────────────────────────────────────────

    /// <summary>
    /// The value comes back as the type the OID carries, with no cast written anywhere. The assignment is
    /// the assertion: it would not compile if the type did not flow.
    /// </summary>
    [Fact]
    public async Task A_typed_read_returns_the_type_its_oid_carries()
    {
        var agent = new Answering(_ => SnmpValue.Counter32(500));

        Counter32 octets = await agent.GetValueAsync(IfInOctets.Instance(3));

        Assert.Equal(new Counter32(500), octets);
    }

    /// <summary>
    /// <b>A scalar's instance is named by the type, not by the caller.</b> RFC 2578 §7.1.12 gives a scalar
    /// exactly one instance and RFC 3416 §4.2.1 makes a GET name an instance rather than an object, which is
    /// why <c>snmpget sysDescr</c> is answered <c>noSuchInstance</c> the world over. The MIB already knows
    /// the object is a scalar, so the zero is the SDK's to add and never a thing a person types.
    /// </summary>
    [Fact]
    public async Task A_scalars_instance_is_the_object_with_its_zero()
    {
        Oid asked = default;
        var agent = new Answering(oid => { asked = oid; return SnmpValue.OctetString("a device"u8.ToArray()); });

        string description = await agent.GetValueAsync(SysDescr.Instance());

        Assert.Equal("1.3.6.1.2.1.1.1.0", asked.ToString());
        Assert.Equal("a device", description);
    }

    /// <summary>A column's instance is its row's index, and a compound index is the row's whole key.</summary>
    [Fact]
    public void A_columns_instance_is_its_rows_index()
    {
        Assert.Equal("1.3.6.1.2.1.2.2.1.10.3", IfInOctets.Instance(3).ToString());
        Assert.Equal(
            "1.3.6.1.2.1.4.22.1.2.5.10.0.0.1",
            Oid<byte[]>.Parse("1.3.6.1.2.1.4.22.1.2").Instance(Oid.Parse("5.10.0.0.1")).ToString());
    }

    // ── and absence is never a value ───────────────────────────────────────────────────────────────

    /// <summary>
    /// An exception varbind is the agent saying the object is not there (RFC 3416 §4.2.1). Read as a value
    /// it would answer zero, which is a reading no caller could tell from a real one.
    /// </summary>
    [Theory]
    [InlineData(SmiType.NoSuchObject)]
    [InlineData(SmiType.NoSuchInstance)]
    [InlineData(SmiType.EndOfMibView)]
    public async Task An_object_that_is_not_there_is_not_read_as_a_value(SmiType absence)
    {
        var agent = new Answering(_ => SnmpValue.Exception(absence));

        SnmpNoSuchObjectException refused = await Assert.ThrowsAsync<SnmpNoSuchObjectException>(
            async () => await agent.GetValueAsync(IfInOctets.Instance(3)));

        Assert.Equal(absence, refused.Kind);
        Assert.Equal(IfInOctets.Instance(3).ToOid(), refused.Object);
    }

    /// <summary>A caller polling an object a device may not implement asks instead of catching.</summary>
    [Fact]
    public async Task A_caller_can_ask_whether_the_object_is_there()
    {
        Assert.Null(await new Answering(_ => SnmpValue.Exception(SmiType.NoSuchInstance)).GetValueOrDefaultAsync(IfInOctets.Instance(3)));
        Assert.Equal(new Counter32(500), await new Answering(_ => SnmpValue.Counter32(500)).GetValueOrDefaultAsync(IfInOctets.Instance(3)));
    }

    /// <summary>
    /// An agent that answers a syntax its MIB does not declare is refused, because the typed read inherits
    /// the check rather than restating it.
    /// </summary>
    [Fact]
    public async Task An_answer_of_another_syntax_is_refused()
    {
        var agent = new Answering(_ => SnmpValue.OctetString("not a counter"u8.ToArray()));

        await Assert.ThrowsAsync<InvalidCastException>(async () => await agent.GetValueAsync(IfInOctets.Instance(3)));
    }

    // ── a compiled module is navigable both ways ───────────────────────────────────────────────────

    /// <summary>
    /// <b>The name when you know it, the walk when you do not.</b> Every SNMP tool calls the object
    /// <c>ifInOctets</c> and never its path, so the flat name is what a person writes. But finding the right
    /// object is the thing practitioners struggle with most, and a path you can walk with an editor answers
    /// that in a way no command-line tool ever could. Both come from one parse, so neither can drift from
    /// the other — asserted here rather than assumed.
    /// </summary>
    [Fact]
    public void A_compiled_module_is_navigable_by_name_and_by_path()
    {
        Assert.Equal("1.3.6.1.2.1.2.2.1.10", Mib.IfInOctets.ToString());
        Assert.Equal(Mib.IfInOctets, Mib.IfTable.IfEntry.IfInOctets);
        Assert.Equal(Mib.IfDescr, Mib.IfTable.IfEntry.IfDescr);
    }

    /// <summary>
    /// The position came from the corpus and the type came from the module text, which is the split RFC 2578
    /// itself makes: §3.5 assigns the position in a tree any module may extend, §7.1 fixes the type in the
    /// one file. So a vendor module needs none of its imports at build time and still reads typed.
    /// </summary>
    [Fact]
    public async Task A_read_through_a_compiled_module_carries_its_type()
    {
        Oid asked = default;
        var agent = new Answering(oid => { asked = oid; return SnmpValue.Counter32(500); });

        Counter32 octets = await agent.GetValueAsync(Mib.IfTable.IfEntry.IfInOctets.Instance(3));

        Assert.Equal("1.3.6.1.2.1.2.2.1.10.3", asked.ToString());
        Assert.Equal(new Counter32(500), octets);
    }

    /// <summary>
    /// Structure is not readable: RFC 2578 §7.1.12 makes a table and its row not-accessible, so no OID is
    /// offered for one. An OID that could never be read would only invite the attempt.
    /// </summary>
    [Fact]
    public void A_table_and_its_row_are_not_offered_as_readable_objects()
    {
        Type entry = typeof(Mib.IfTable.IfEntry);

        Assert.DoesNotContain("IfTable", entry.GetProperties().Select(p => p.Name));
        Assert.DoesNotContain("IfEntry", entry.GetProperties().Select(p => p.Name));
        // At least the five columns the fixture keeps. Not `== 5`: that form ratified B1 by failing on any
        // generator that also emitted the row's INDEX, which is exactly the correct behaviour.
        Assert.True(entry.GetProperties().Length >= 5, $"expected the five columns, found {entry.GetProperties().Length}");
    }

    /// <summary>
    /// <b>The root is whatever you named the class.</b> Declare one class naming a module and the module is
    /// the root — <c>Rfc1213.IfTable.IfEntry.IfInOctets</c>, which is how you keep one file's
    /// view to itself. Declare one naming none and every compiled module merges into the single tree they
    /// really form. Same objects, same OIDs, two ways of grouping them.
    /// </summary>
    /// <remarks>
    /// Neither root is a place. A module has no OID at all and its objects scatter — IF-MIB registers under
    /// three different branches of the standard corpus — while one branch holds objects from several
    /// modules. So the module can be the <i>container</i> you chose, and the levels below it are the real
    /// tree; it can never be one of those levels.
    /// </remarks>
    [Fact]
    public void The_root_of_the_path_is_whatever_the_declaration_named()
    {
        Assert.Equal(Mib.IfInOctets, Rfc1213.IfInOctets);
        Assert.Equal(
            Mib.IfTable.IfEntry.IfInOctets,
            Rfc1213.IfTable.IfEntry.IfInOctets);

        // and neither carries a level every object shares: `mib-2` is gone from both
        Assert.Equal("1.3.6.1.2.1.2.2.1.10", Rfc1213.IfTable.IfEntry.IfInOctets.ToString());
        Assert.Equal("1.3.6.1.2.1.1.1", Rfc1213.SysDescr.ToString());
    }

    // ── the typed OID is not a downgrade ───────────────────────────────────────────────────────────

    /// <summary>
    /// <see cref="Oid{T}"/>'s own summary claims it "implements everything <see cref="Oid"/> implements and
    /// forwards to it". It did not: <c>Append</c>, <c>Concat</c>, <c>Suffix</c>, <c>StartsWith</c>,
    /// <c>Create</c>, <c>EncodedLength</c> and the one-argument <c>TryParse</c> were all missing, so a typed
    /// OID was a downgrade wearing a type parameter. Pinned so the claim stays true.
    /// </summary>
    [Fact]
    public void A_typed_oid_does_everything_an_untyped_one_does()
    {
        Oid<Counter32> typed = Oid<Counter32>.Create([1, 3, 6, 1]);

        Assert.Equal(Oid.Parse("1.3.6.1"), typed.ToOid());
        Assert.Equal(Oid.Parse("1.3.6.1").EncodedLength, typed.EncodedLength);
        Assert.Equal("1.3.6.1.7", typed.Append(7).ToString());
        Assert.Equal("1.3.6.1.2.1", typed.Concat(Oid.Parse("2.1")).ToString());
        Assert.Equal(Oid.Parse("1"), typed.Suffix(Oid.Parse("1.3.6")));
        Assert.True(typed.StartsWith(Oid.Parse("1.3")));
        Assert.True(Oid<Counter32>.TryParse("1.3.6.1", out Oid<Counter32> parsed));
        Assert.Equal(typed, parsed);
    }
}
