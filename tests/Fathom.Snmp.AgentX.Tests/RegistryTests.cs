// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.AgentX.Tests;

/// <summary>
/// <b>Who is authoritative where</b> (RFC 2741 §7.1.4): the more specific registration first, then the lower priority
/// value; the same region twice at one priority refused; ranges expanded; and a session's whole footprint gone with it.
/// </summary>
public sealed class RegistryTests : IDisposable
{
    private readonly SnmpAgentXMaster _master = new(new SnmpAgentXMasterOptions());
    private uint _sessions;

    public void Dispose() => _master.Dispose();

    private AgentXMasterSession Session()
    {
        var connection = new AgentXMasterConnection(1, new AgentXConnection(Stream.Null, "test"), default, [], 0);
        return new AgentXMasterSession(++_sessions, connection, new AgentXOpen(default, 0, default, $"session {_sessions}"), 0, _master);
    }

    private static AgentXRegister Register(string subtree, byte priority = 127, byte range = 0, uint upper = 0, string? context = null)
        => new(new AgentXHeader(AgentXPduType.Register, AgentXFlags.NetworkByteOrder, 0, 0, 0), 0, priority, range, Oid.Parse(subtree), upper) { Context = context };

    private AgentXRegion? Owner(string oid, string context = "") => _master.Registry.Partition(context).Locate(Oid.Parse(oid)).Region;

    [Fact]
    public void The_more_specific_registration_is_authoritative_whatever_the_priorities()
    {
        AgentXMasterSession mib2 = Session(), ip = Session();
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Register(mib2, Register("1.3.6.1.2.1", priority: 1), out _));
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Register(ip, Register("1.3.6.1.2.1.4", priority: 200), out _));

        Assert.Same(ip, Owner("1.3.6.1.2.1.4.1.0")?.Session);
        Assert.Same(mib2, Owner("1.3.6.1.2.1.3.1")?.Session);
        Assert.Same(mib2, Owner("1.3.6.1.2.1.5")?.Session);
        Assert.Null(Owner("1.3.6.1.4.1"));                                             // nobody's: the decorated agent's
    }

    [Fact]
    public void Between_equally_specific_registrations_the_lower_priority_value_wins()
    {
        AgentXMasterSession low = Session(), high = Session();
        _master.Registry.Register(high, Register("1.3.6.1.4.1.99999", priority: 127), out _);
        _master.Registry.Register(low, Register("1.3.6.1.4.1.99999", priority: 50), out _);

        Assert.Same(low, Owner("1.3.6.1.4.1.99999.1.0")?.Session);
    }

    [Fact]
    public void The_same_region_at_the_same_priority_is_a_duplicate_but_not_in_another_context()
    {
        _master.Registry.Register(Session(), Register("1.3.6.1.4.1.99999"), out _);

        Assert.Equal(AgentXError.DuplicateRegistration, _master.Registry.Register(Session(), Register("1.3.6.1.4.1.99999"), out _));
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Register(Session(), Register("1.3.6.1.4.1.99999", priority: 126), out _));
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Register(Session(), Register("1.3.6.1.4.1.99999", context: "lab"), out _));
        Assert.NotNull(Owner("1.3.6.1.4.1.99999.1", "lab"));
    }

    [Fact]
    public void A_range_registration_stands_for_one_subtree_per_value_of_its_range()
    {
        // §6.2.3's example: 1.3.6.1.2.1.2.2.1.[1-22].7 -- every column of ifTable's row 7, and nothing of row 8.
        AgentXMasterSession row = Session();
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Register(row, Register("1.3.6.1.2.1.2.2.1.1.7", range: 10, upper: 22), out AgentXRegion? region));

        Assert.Equal(22, region!.Subtrees.Count);
        Assert.Same(row, Owner("1.3.6.1.2.1.2.2.1.5.7")?.Session);
        Assert.Same(row, Owner("1.3.6.1.2.1.2.2.1.22.7")?.Session);
        Assert.Null(Owner("1.3.6.1.2.1.2.2.1.5.8"));
        Assert.Null(Owner("1.3.6.1.2.1.2.2.1.23.7"));
    }

    [Theory]
    [InlineData("1.3.6.1.4.1", 9, 4u, (int)AgentXError.ParseError)]               // the sub-identifier is not in the subtree
    [InlineData("1.3.6.1.4.1.5", 7, 4u, (int)AgentXError.ParseError)]             // the bound is below the start
    [InlineData("1.3.6.1.4.1.1", 7, 5000u, (int)AgentXError.RequestDenied)]       // wider than the master expands
    public void A_malformed_or_unbounded_range_is_refused(string subtree, int range, uint upper, int refused)
        => Assert.Equal((AgentXError)refused, _master.Registry.Register(Session(), Register(subtree, range: (byte)range, upper: upper), out _));

    [Fact]
    public void The_whole_tree_is_not_a_region()
        => Assert.Equal(AgentXError.RequestDenied, _master.Registry.Register(Session(), new AgentXRegister(default, 0, 127, 0, default, 0), out _));

    [Fact]
    public void An_unregister_names_the_registration_exactly()
    {
        AgentXMasterSession session = Session();
        _master.Registry.Register(session, Register("1.3.6.1.4.1.99999", priority: 90), out _);

        Assert.Equal(AgentXError.UnknownRegistration, _master.Registry.Unregister(session, Register("1.3.6.1.4.1.99999", priority: 91), out _));
        Assert.Equal(AgentXError.UnknownRegistration, _master.Registry.Unregister(Session(), Register("1.3.6.1.4.1.99999", priority: 90), out _));
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Unregister(session, Register("1.3.6.1.4.1.99999", priority: 90), out _));
        Assert.Null(Owner("1.3.6.1.4.1.99999.1"));
    }

    [Fact]
    public void The_partition_walks_from_region_to_region_as_the_RFC_example_does()
    {
        // §7.2.5.3's example: A at mib-2, B at ip, C at tcp. After B's last object comes A again (icmp), then C.
        AgentXMasterSession a = Session(), b = Session(), c = Session();
        _master.Registry.Register(a, Register("1.3.6.1.2.1"), out _);
        _master.Registry.Register(b, Register("1.3.6.1.2.1.4"), out _);
        _master.Registry.Register(c, Register("1.3.6.1.2.1.6"), out _);
        AgentXPartition partition = _master.Registry.Partition(string.Empty);

        AgentXSpan inIp = partition.Locate(Oid.Parse("1.3.6.1.2.1.4.20"));
        Assert.Same(b, inIp.Region?.Session);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.5"), inIp.End);
        Assert.True(partition.TryNext(inIp, out AgentXSpan afterIp));
        Assert.Same(a, afterIp.Region?.Session);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.6"), afterIp.End);
        Assert.True(partition.TryNext(afterIp, out AgentXSpan tcp));
        Assert.Same(c, tcp.Region?.Session);
    }

    [Fact]
    public void The_first_oid_after_a_subtree_carries_past_a_full_sub_identifier()
    {
        Assert.Equal(Oid.Parse("1.3.6.2"), AgentXPartition.After(Oid.Parse("1.3.6.1")));
        Assert.Equal(Oid.Parse("1.4"), AgentXPartition.After(new Oid([1, 3, uint.MaxValue])));
        Assert.Equal(0, AgentXPartition.After(new Oid([uint.MaxValue])).Length);
    }

    [Fact]
    public void A_closed_session_takes_its_registrations_indices_and_capabilities_with_it()
    {
        AgentXMasterSession session = Session(), other = Session();
        _master.Registry.Register(session, Register("1.3.6.1.4.1.99999"), out _);
        _master.Registry.AddCapabilities(session, string.Empty, Oid.Parse("1.3.6.1.4.1.99999.10"), "caps");
        _master.Registry.Allocate(session, string.Empty, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.1.1"), SnmpValue.Integer(5))], AgentXFlags.None, out _, out _);

        _master.Registry.Remove(session);

        Assert.Null(Owner("1.3.6.1.4.1.99999.1"));
        Assert.Empty(_master.Registry.Capabilities(string.Empty).Rows);
        Assert.NotNull(_master.Registry.Capabilities(string.Empty).Changed);
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Allocate(other, string.Empty, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.1.1"), SnmpValue.Integer(5))], AgentXFlags.None, out _, out _));
    }

    private static readonly Oid IndexName = Oid.Parse("1.3.6.1.4.1.99999.2.1.1");

    [Fact]
    public void A_specific_index_value_is_allocated_once()
    {
        AgentXMasterSession first = Session(), second = Session();
        Varbind five = new(IndexName, SnmpValue.Integer(5));

        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Allocate(first, string.Empty, [five], AgentXFlags.None, out Varbind[] allocated, out _));
        Assert.Equal([five], allocated);
        Assert.Equal(AgentXError.IndexAlreadyAllocated, _master.Registry.Allocate(second, string.Empty, [five], AgentXFlags.None, out _, out int at));
        Assert.Equal(1, at);
    }

    [Fact]
    public void A_new_index_is_never_one_allocated_before_and_any_index_may_be()
    {
        AgentXMasterSession session = Session();
        Varbind asked = new(IndexName, SnmpValue.Integer(0));

        _master.Registry.Allocate(session, string.Empty, [asked], AgentXFlags.NewIndex, out Varbind[] first, out _);
        Assert.Equal(1, first[0].Value.AsInt64());
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Deallocate(session, string.Empty, first, out _));

        _master.Registry.Allocate(session, string.Empty, [asked], AgentXFlags.NewIndex, out Varbind[] second, out _);
        Assert.Equal(2, second[0].Value.AsInt64());                                      // 1 was released, and is never new again

        _master.Registry.Allocate(session, string.Empty, [asked], AgentXFlags.AnyIndex, out Varbind[] any, out _);
        Assert.Equal(1, any[0].Value.AsInt64());                                         // but it is free
    }

    [Fact]
    public void An_index_keeps_the_syntax_it_was_first_allocated_in()
    {
        AgentXMasterSession session = Session();
        _master.Registry.Allocate(session, string.Empty, [new Varbind(IndexName, SnmpValue.Integer(1))], AgentXFlags.None, out _, out _);

        Assert.Equal(AgentXError.IndexWrongType, _master.Registry.Allocate(session, string.Empty, [new Varbind(IndexName, SnmpValue.OctetString([1]))], AgentXFlags.None, out _, out _));
        Assert.Equal(AgentXError.IndexWrongType, _master.Registry.Allocate(session, string.Empty, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.3"), SnmpValue.Counter32(1))], AgentXFlags.None, out _, out _));
    }

    [Fact]
    public void An_allocation_is_all_or_nothing()
    {
        AgentXMasterSession session = Session(), other = Session();
        _master.Registry.Allocate(other, string.Empty, [new Varbind(IndexName, SnmpValue.Integer(7))], AgentXFlags.None, out _, out _);

        Assert.Equal(AgentXError.IndexAlreadyAllocated, _master.Registry.Allocate(session, string.Empty,
            [new Varbind(IndexName, SnmpValue.Integer(6)), new Varbind(IndexName, SnmpValue.Integer(7))], AgentXFlags.None, out _, out int at));
        Assert.Equal(2, at);
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Allocate(other, string.Empty, [new Varbind(IndexName, SnmpValue.Integer(6))], AgentXFlags.None, out _, out _));
    }

    [Fact]
    public void Only_the_session_holding_an_index_releases_it()
    {
        AgentXMasterSession holder = Session(), other = Session();
        Varbind held = new(IndexName, SnmpValue.Integer(3));
        _master.Registry.Allocate(holder, string.Empty, [held], AgentXFlags.None, out _, out _);

        Assert.Equal(AgentXError.IndexNotAllocated, _master.Registry.Deallocate(other, string.Empty, [held], out int at));
        Assert.Equal(1, at);
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Deallocate(holder, string.Empty, [held], out _));
    }

    [Fact]
    public void A_string_index_is_generated_as_its_number()
    {
        _master.Registry.Allocate(Session(), string.Empty, [new Varbind(IndexName, SnmpValue.OctetString([]))], AgentXFlags.AnyIndex, out Varbind[] allocated, out _);

        Assert.Equal("1"u8.ToArray(), allocated[0].Value.AsBytes().ToArray());
    }

    [Fact]
    public void A_range_cannot_share_an_expanded_subtree_at_the_same_priority()
    {
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Register(Session(), Register("1.3.6.1.2.1.4", range: 7, upper: 8), out _));
        Assert.Equal(AgentXError.DuplicateRegistration, _master.Registry.Register(Session(), Register("1.3.6.1.2.1.7", range: 7, upper: 9), out _));
        Assert.Equal(AgentXError.RequestDenied, _master.Registry.Register(Session(), Register("1.3.6.1.2.1.9", priority: 0), out _));
        Assert.Null(Owner("1.3.6.1.2.1.9"));
    }

    [Fact]
    public void A_registered_instance_does_not_own_longer_sibling_indexes()
    {
        AgentXRegister entry = Register("1.3.6.1.4.1.99999.97");
        entry = entry with { Header = entry.Header with { Flags = AgentXFlags.InstanceRegistration } };
        Assert.Equal(AgentXError.NoAgentXError, _master.Registry.Register(Session(), entry, out _));
        Assert.NotNull(Owner("1.3.6.1.4.1.99999.97"));
        Assert.Null(Owner("1.3.6.1.4.1.99999.97.98"));
    }
}
