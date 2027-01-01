// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>RFC 3584 §3.2, the way out.</b> A notification is modelled in the SNMPv2 shape and leaves at version 1
/// as an RFC 1157 Trap-PDU; the six numbered rules of §3.2 say what each header field is — and that some
/// notifications have no version 1 form at all.
/// </summary>
public sealed class TrapV1TranslationTests
{
    private static readonly BerSnmpCodec Codec = new();
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid SnmpTrapAddress0 = Oid.Parse("1.3.6.1.6.3.18.1.3.0");

    private static SnmpMessage Trap(SnmpVersion version, params Varbind[] payload) => new()
    {
        Version = version,
        Community = "public",
        Pdu = new Pdu
        {
            Type = PduType.TrapV2,
            Varbinds =
            [
                new Varbind(SnmpNotificationPreamble.SysUpTime0, SnmpValue.TimeTicks(4242)),
                new Varbind(SnmpNotificationPreamble.SnmpTrapOid0, SnmpValue.ObjectIdentifier(LinkDown)),
                .. payload,
            ],
        },
    };

    private static byte[] Encode(SnmpMessage message)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Codec.Encode(message, buffer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// §3.2 (6): "if the SNMPv2 variable-bindings contain any objects whose type is Counter64, the
    /// translation to SNMPv1 notification parameters cannot be performed ... the notification cannot be sent
    /// using SNMPv1". RFC 1157 has no 64-bit counter, so tag 0x46 inside a version 1 message is a datagram
    /// its receiver cannot decode; the notification is refused, saying which binding and why, and nothing is encoded.
    /// </summary>
    [Fact]
    public void A_notification_carrying_a_counter64_is_refused_at_v1_and_never_encoded()
    {
        Oid ifHCInOctets = Oid.Parse("1.3.6.1.2.1.31.1.1.1.6.3");
        var wide = new Varbind(ifHCInOctets, SnmpValue.Counter64(5_000_000_000));

        SnmpProtocolException refused = Assert.Throws<SnmpProtocolException>(() => Encode(Trap(SnmpVersion.V1, wide)));

        Assert.Contains(ifHCInOctets.ToString(), refused.Message, StringComparison.Ordinal);
        Assert.Contains("Counter64", refused.Message, StringComparison.Ordinal);
        Assert.Contains((byte)0x46, Encode(Trap(SnmpVersion.V2c, wide)));       // and at v2c it is carried, as it always was
    }

    /// <summary>
    /// §3.2 (2): where the notification carries <c>snmpTrapAddress.0</c> — the address of the entity it began
    /// in, which a forwarder holds for a trap it is passing on — the Trap-PDU's agent-addr is that address. It
    /// moves into the header rather than being sent twice: read back, the trap names its origin once.
    /// </summary>
    [Fact]
    public void A_v1_trap_carries_the_address_its_notification_names_as_agent_addr()
    {
        IPAddress origin = IPAddress.Parse("192.0.2.7");

        byte[] datagram = Encode(Trap(SnmpVersion.V1, new Varbind(SnmpTrapAddress0, SnmpValue.IpAddress(origin))));

        // Read back, the header's agent-addr is the one snmpTrapAddress.0 there is (RFC 3584 §3.1 (4)).
        Varbind named = Assert.Single(Codec.Parse(datagram).Pdu.Varbinds, binding => binding.Oid.Equals(SnmpTrapAddress0));
        Assert.Equal(SnmpValue.IpAddress(origin), named.Value);
    }

    /// <summary>§3.2 (2), the other half: with no address named, agent-addr is 0.0.0.0 — the RFC's word for "not said".</summary>
    [Fact]
    public void A_v1_trap_with_no_address_named_says_0_0_0_0()
    {
        Varbind named = Assert.Single(Codec.Parse(Encode(Trap(SnmpVersion.V1))).Pdu.Varbinds, binding => binding.Oid.Equals(SnmpTrapAddress0));

        Assert.Equal(SnmpValue.IpAddress(IPAddress.Any), named.Value);
    }

    /// <summary>
    /// A binding named <c>snmpTrapAddress.0</c> that is not an IpAddress names no address: it stays a binding,
    /// and agent-addr says 0.0.0.0 rather than four octets of something else.
    /// </summary>
    [Fact]
    public void A_trap_address_that_is_not_an_ip_address_is_left_a_binding()
    {
        var mistaken = new Varbind(SnmpTrapAddress0, SnmpValue.OctetString("192.0.2.7"u8.ToArray()));

        IReadOnlyList<Varbind> back = Codec.Parse(Encode(Trap(SnmpVersion.V1, mistaken))).Pdu.Varbinds;

        Assert.Contains(mistaken, back);
        Assert.Contains(new Varbind(SnmpTrapAddress0, SnmpValue.IpAddress(IPAddress.Any)), back);
    }

    [Fact]
    public void Enterprise_specific_traps_derive_the_header_from_the_notification_oid_and_keep_the_payload()
    {
        var enterprise = new Varbind(Oid.Parse("1.3.6.1.6.3.1.1.4.3.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.111")));
        SnmpMessage original = Trap(SnmpVersion.V1, enterprise);
        Oid notification = Oid.Parse("1.3.6.1.4.1.222.0.9");
        SnmpMessage message = original with
        {
            Pdu = original.Pdu with { Varbinds = [original.Pdu.Varbinds[0], new(SnmpNotificationPreamble.SnmpTrapOid0, SnmpValue.ObjectIdentifier(notification)), enterprise] },
        };
        Pdu decoded = Codec.Parse(Encode(message)).Pdu;
        Assert.Equal(notification, decoded.Varbinds[1].Value.AsOid());
        Assert.Equal(enterprise, Assert.Single(decoded.Varbinds, binding => binding.Oid == enterprise.Oid));
    }
}
