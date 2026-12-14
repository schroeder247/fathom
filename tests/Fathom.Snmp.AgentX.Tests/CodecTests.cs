// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using Fathom.Snmp;
using Xunit;

namespace Fathom.AgentX.Tests;

/// <summary>
/// <b>AgentX's encoding, against RFC 2741's own examples</b> (§5) and round-tripped in both byte orders for every PDU
/// type, so a PDU this side writes is one net-snmp reads and the reverse.
/// </summary>
public sealed class CodecTests
{
    private static AgentXHeader Header(AgentXPduType type, bool big, AgentXFlags flags = AgentXFlags.None)
        => new(type, flags | (big ? AgentXFlags.NetworkByteOrder : AgentXFlags.None), 7, 11, 13);

    private static T RoundTrip<T>(T pdu) where T : AgentXPdu
    {
        byte[] wire = AgentXCodec.Encode(pdu);
        Assert.True(AgentXCodec.TryReadHeader(wire.AsSpan(0, AgentXHeader.Size), out AgentXHeader header, out int length, out string? fatal), fatal);
        Assert.Equal(wire.Length - AgentXHeader.Size, length);
        Assert.Equal(0, length % 4);                                                   // §6.1: always a multiple of four
        AgentXPdu decoded = AgentXCodec.Decode(header, wire.AsSpan(AgentXHeader.Size));
        return Assert.IsType<T>(decoded);
    }

    [Fact]
    public void SysDescr_is_written_with_the_internet_prefix_compressed_as_the_RFC_shows()
    {
        // §5.1's example: sysDescr.0 (1.3.6.1.2.1.1.1.0) is n_subid 4, prefix 2, then 1.1.1.0.
        var writer = new AgentXWriter(bigEndian: true);
        writer.Oid(Oid.Parse("1.3.6.1.2.1.1.1.0"));

        Assert.Equal(new byte[] { 4, 2, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0 }, writer.ToArray());
    }

    [Fact]
    public void An_oid_outside_the_internet_subtree_is_written_whole()
    {
        // §5.1's other example: 1.2.3.4 is n_subid 4, prefix 0.
        var writer = new AgentXWriter(bigEndian: false);
        writer.Oid(Oid.Parse("1.2.3.4"));

        Assert.Equal(new byte[] { 4, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 4, 0, 0, 0 }, writer.ToArray());
    }

    [Fact]
    public void The_null_oid_is_four_zero_octets()
    {
        var writer = new AgentXWriter(bigEndian: true);
        writer.Oid(default);

        Assert.Equal(new byte[4], writer.ToArray());
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 8)]
    [InlineData(3, 8)]
    [InlineData(4, 8)]
    [InlineData(5, 12)]
    public void An_octet_string_is_padded_to_four_octets(int length, int written)
    {
        var writer = new AgentXWriter(bigEndian: true);
        writer.Octets(new byte[length]);

        Assert.Equal(written, writer.ToArray().Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_header_integer_follows_the_byte_order_flag(bool big)
    {
        byte[] wire = AgentXCodec.Encode(new AgentXBare(new AgentXHeader(AgentXPduType.Ping, big ? AgentXFlags.NetworkByteOrder : AgentXFlags.None, 0x01020304, 5, 6)));

        uint session = big ? BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(4)) : BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(4));
        Assert.Equal(0x01020304u, session);
        Assert.Equal(1, wire[0]);                                                       // h.version
        Assert.Equal((byte)AgentXPduType.Ping, wire[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_open_round_trips(bool big)
    {
        AgentXOpen open = RoundTrip(new AgentXOpen(Header(AgentXPduType.Open, big), 9, Oid.Parse("1.3.6.1.4.1.99999.1"), "a subagent"));

        Assert.Equal(9, open.Timeout);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.99999.1"), open.Id);
        Assert.Equal("a subagent", open.Description);
        Assert.Equal(7u, open.Header.SessionId);
        Assert.Equal(11u, open.Header.TransactionId);
        Assert.Equal(13u, open.Header.PacketId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_range_registration_carries_its_upper_bound(bool big)
    {
        // §6.2.3's example: ifEntry's columns 1 through 22 of row 7.
        var register = new AgentXRegister(Header(AgentXPduType.Register, big, AgentXFlags.InstanceRegistration), 3, 100, 10, Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), 22) { Context = "lab" };

        AgentXRegister read = RoundTrip(register);

        Assert.Equal((3, 100, 10, 22u), (read.Timeout, read.Priority, read.RangeSubid, read.UpperBound));
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), read.Subtree);
        Assert.Equal("lab", read.Context);
        Assert.True((read.Header.Flags & AgentXFlags.InstanceRegistration) != 0);
    }

    [Fact]
    public void An_unregister_carries_no_timeout()
    {
        AgentXRegister read = RoundTrip(new AgentXRegister(Header(AgentXPduType.Unregister, true), 3, 100, 0, Oid.Parse("1.3.6.1.4.1.99999"), 0));

        Assert.Equal(0, read.Timeout);
        Assert.Equal(100, read.Priority);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_getnext_carries_its_search_ranges(bool big)
    {
        AgentXGet read = RoundTrip(new AgentXGet(Header(AgentXPduType.GetNext, big), [
            new AgentXSearchRange(Oid.Parse("1.3.6.1.2.1.25.2"), true, Oid.Parse("1.3.6.1.2.1.25.2.1")),
            new AgentXSearchRange(Oid.Parse("1.3.6.1.2.1.1"), false, default),
        ]));

        Assert.Equal(2, read.Ranges.Count);
        Assert.True(read.Ranges[0].Include);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.25.2.1"), read.Ranges[0].End);
        Assert.False(read.Ranges[1].Bounded);
    }

    [Fact]
    public void A_getbulk_carries_its_counts()
    {
        AgentXGetBulk read = RoundTrip(new AgentXGetBulk(Header(AgentXPduType.GetBulk, false), 1, 25, [new AgentXSearchRange(Oid.Parse("1.3.6.1.2.1.2.2"), false, default)]));

        Assert.Equal((1, 25), (read.NonRepeaters, read.MaxRepetitions));
    }

    public static TheoryData<bool> Orders => [true, false];

    [Theory]
    [MemberData(nameof(Orders))]
    public void Every_value_type_round_trips(bool big)
    {
        Varbind[] values =
        [
            new(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.Integer(-42)),
            new(Oid.Parse("1.3.6.1.4.1.99999.2.0"), SnmpValue.OctetString("hello"u8.ToArray())),
            new(Oid.Parse("1.3.6.1.4.1.99999.3.0"), SnmpValue.Null),
            new(Oid.Parse("1.3.6.1.4.1.99999.4.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.6.3.1.1.5.1"))),
            new(Oid.Parse("1.3.6.1.4.1.99999.5.0"), SnmpValue.IpAddress([192, 0, 2, 1])),
            new(Oid.Parse("1.3.6.1.4.1.99999.6.0"), SnmpValue.Counter32(4_000_000_000)),
            new(Oid.Parse("1.3.6.1.4.1.99999.7.0"), SnmpValue.Gauge32(7)),
            new(Oid.Parse("1.3.6.1.4.1.99999.8.0"), SnmpValue.TimeTicks(123456)),
            new(Oid.Parse("1.3.6.1.4.1.99999.9.0"), SnmpValue.Opaque([1, 2, 3])),
            new(Oid.Parse("1.3.6.1.4.1.99999.10.0"), SnmpValue.Counter64(ulong.MaxValue - 1)),
            new(Oid.Parse("1.3.6.1.4.1.99999.11.0"), SnmpValue.Exception(SmiType.NoSuchObject)),
            new(Oid.Parse("1.3.6.1.4.1.99999.12.0"), SnmpValue.Exception(SmiType.NoSuchInstance)),
            new(Oid.Parse("1.3.6.1.4.1.99999.13.0"), SnmpValue.Exception(SmiType.EndOfMibView)),
        ];

        AgentXVarbinds read = RoundTrip(new AgentXVarbinds(Header(AgentXPduType.TestSet, big), values) { Context = "ctx" });

        Assert.Equal(values, read.Varbinds);
        Assert.Equal("ctx", read.Context);
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public void A_response_round_trips(bool big)
    {
        AgentXResponse read = RoundTrip(new AgentXResponse(Header(AgentXPduType.Response, big), 4242, (ushort)AgentXError.DuplicateRegistration, 2, [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("x"u8.ToArray()))]));

        Assert.Equal((4242u, (ushort)263, (ushort)2), (read.SysUpTime, read.Error, read.Index));
        Assert.Single(read.Varbinds);
        Assert.Equal(SnmpErrorStatus.GenErr, read.Status);                               // an AgentX error is genErr to a manager
    }

    [Fact]
    public void Agent_capabilities_and_a_close_round_trip()
    {
        AgentXAgentCaps added = RoundTrip(new AgentXAgentCaps(Header(AgentXPduType.AddAgentCaps, true), Oid.Parse("1.3.6.1.4.1.99999.10"), "the capabilities"));
        AgentXAgentCaps removed = RoundTrip(new AgentXAgentCaps(Header(AgentXPduType.RemoveAgentCaps, true), Oid.Parse("1.3.6.1.4.1.99999.10"), null));
        AgentXClose close = RoundTrip(new AgentXClose(Header(AgentXPduType.Close, false), AgentXCloseReason.Shutdown));

        Assert.Equal("the capabilities", added.Description);
        Assert.Null(removed.Description);
        Assert.Equal(AgentXCloseReason.Shutdown, close.Reason);
    }

    [Fact]
    public void A_context_is_written_only_where_the_PDU_type_carries_one()
    {
        byte[] commit = AgentXCodec.Encode(new AgentXBare(Header(AgentXPduType.CommitSet, true)) { Context = "lab" });
        byte[] ping = AgentXCodec.Encode(new AgentXBare(Header(AgentXPduType.Ping, true)) { Context = "lab" });

        Assert.Equal(AgentXHeader.Size, commit.Length);                                // §6.2.9: a CommitSet is its header
        Assert.Equal(0, commit[2] & (byte)AgentXFlags.NonDefaultContext);
        Assert.NotEqual(0, ping[2] & (byte)AgentXFlags.NonDefaultContext);
        Assert.Equal("lab", Assert.IsType<AgentXBare>(AgentXCodec.Decode(Read(ping), ping.AsSpan(AgentXHeader.Size))).Context);
    }

    private static AgentXHeader Read(byte[] wire)
    {
        Assert.True(AgentXCodec.TryReadHeader(wire, out AgentXHeader header, out _, out _));
        return header;
    }

    [Fact]
    public void A_payload_that_ends_inside_a_construct_is_unparsable_and_says_where()
    {
        byte[] wire = AgentXCodec.Encode(new AgentXOpen(Header(AgentXPduType.Open, true), 0, Oid.Parse("1.3.6.1.4.1.99999"), "cut short"));

        AgentXPdu decoded = AgentXCodec.Decode(Read(wire), wire.AsSpan(AgentXHeader.Size, wire.Length - AgentXHeader.Size - 8));

        Assert.Contains("o.descr", Assert.IsType<AgentXUnparsable>(decoded).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_type_the_RFC_does_not_define_is_unparsable()
    {
        byte[] wire = AgentXCodec.Encode(new AgentXVarbinds(Header(AgentXPduType.TestSet, true), [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.Null)]));
        wire[AgentXHeader.Size + 1] = 99;                                              // v.type = 99

        Assert.Contains("value type 99", Assert.IsType<AgentXUnparsable>(AgentXCodec.Decode(Read(wire), wire.AsSpan(AgentXHeader.Size))).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_oid_longer_than_128_sub_identifiers_is_unparsable()
    {
        byte[] payload = [200, 0, 0, 0, .. new byte[800]];

        AgentXPdu decoded = AgentXCodec.Decode(Header(AgentXPduType.RemoveAgentCaps, true), payload);

        Assert.Contains("128", Assert.IsType<AgentXUnparsable>(decoded).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_the_RFC_does_not_define_is_unparsable_but_answerable()
    {
        AgentXPdu decoded = AgentXCodec.Decode(new AgentXHeader((AgentXPduType)99, AgentXFlags.NetworkByteOrder, 1, 2, 3), []);

        Assert.Equal(3u, Assert.IsType<AgentXUnparsable>(decoded).Header.PacketId);
    }

    [Fact]
    public void A_header_of_another_version_or_an_absurd_length_cannot_be_framed()
    {
        byte[] wire = AgentXCodec.Encode(new AgentXBare(Header(AgentXPduType.Ping, true)));
        wire[0] = 2;
        Assert.False(AgentXCodec.TryReadHeader(wire, out _, out _, out string? version));
        Assert.Contains("version 2", version, StringComparison.Ordinal);

        wire[0] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(wire.AsSpan(16), AgentXCodec.MaxPayload + 4u);
        Assert.False(AgentXCodec.TryReadHeader(wire, out _, out _, out string? length));
        Assert.Contains("payload", length, StringComparison.Ordinal);
    }

    [Fact]
    public void An_ip_address_of_another_length_is_unparsable()
    {
        byte[] wire = AgentXCodec.Encode(new AgentXVarbinds(Header(AgentXPduType.TestSet, true), [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.OctetString([1, 2, 3]))]));
        wire[AgentXHeader.Size + 1] = 64;                                              // relabel the three-octet string an IpAddress

        Assert.Contains("IpAddress", Assert.IsType<AgentXUnparsable>(AgentXCodec.Decode(Read(wire), wire.AsSpan(AgentXHeader.Size))).Reason, StringComparison.Ordinal);
    }
}
