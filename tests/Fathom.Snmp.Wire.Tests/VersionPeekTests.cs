// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>The dispatcher's front door.</b> Every datagram the listener receives is classified by peeking its
/// version integer before anything else decodes it: version 3 goes to the USM engine, everything else to the
/// community codec. So the set of versions this accepts is the set of ways into the process.
/// <para>
/// SNMP defines 0 (v1), 1 (v2c) and 3 (v3). Two is not a gap in the sequence by accident — it was assigned to
/// the party-based SNMPv2 that was never deployed — and four upwards are unassigned. Accepting one would cast
/// an undefined value into <see cref="SnmpVersion"/> and hand it to a codec that cannot mean anything by it.
/// </para>
/// <para>
/// Found undefended by mutation: widening the guard to accept version 2 broke no test, and no test anywhere
/// in the repository feeds an undefined version. Defect id H15 (September 2026 review).
/// </para>
/// </summary>
public class VersionPeekTests
{
    /// <summary>A datagram whose leading SEQUENCE carries just the version integer — all the peek reads.</summary>
    private static byte[] Declaring(byte version) => [0x30, 0x03, 0x02, 0x01, version];

    [Theory]
    [InlineData(0, SnmpVersion.V1)]
    [InlineData(1, SnmpVersion.V2c)]
    [InlineData(3, SnmpVersion.V3)]
    public void A_version_SNMP_defines_is_recognised(byte declared, SnmpVersion expected)
    {
        Assert.True(new BerSnmpCodec().TryPeekVersion(Declaring(declared), out SnmpVersion version));
        Assert.Equal(expected, version);
    }

    /// <summary>
    /// Every other value is refused. Two in particular: it is the one an implementer is most likely to add by
    /// pattern-matching on "v1, v2c, v3" and assuming the numbers run 1, 2, 3.
    /// </summary>
    [Theory]
    [InlineData(2)]     // party-based SNMPv2, never deployed
    [InlineData(4)]
    [InlineData(127)]
    [InlineData(255)]
    public void A_version_SNMP_does_not_define_is_refused(byte declared)
    {
        Assert.False(new BerSnmpCodec().TryPeekVersion(Declaring(declared), out _));
    }

    /// <summary>
    /// The property behind the theory: whatever the peek accepts is a value <see cref="SnmpVersion"/> actually
    /// names. Stated separately so that widening the guard fails here even if someone extends the theory above
    /// to match.
    /// </summary>
    [Fact]
    public void An_accepted_version_is_always_one_the_enum_names()
    {
        var codec = new BerSnmpCodec();

        for (int declared = 0; declared <= 255; declared++)
        {
            if (!codec.TryPeekVersion(Declaring((byte)declared), out SnmpVersion version)) continue;

            Assert.True(
                Enum.IsDefined(version),
                $"version {declared} was accepted and casts to the undefined SnmpVersion value {(int)version}");
        }
    }

    /// <summary>
    /// The other half of the door: what the peek hands to the engine, the community codec does not open as
    /// well. A community-format message whose version says 3 is not a v3 message — that envelope is the USM
    /// codec's (RFC 3412 §6) — and not a community message of any version RFC 3584 defines. Parsed, it became
    /// a message at <see cref="SnmpVersion.V3"/> carrying a community, and a listener read the version as the
    /// security model: the one whose principals arrive already authenticated.
    /// </summary>
    [Fact]
    public void A_community_message_labelled_version_3_is_refused_by_the_community_codec()
    {
        var codec = new BerSnmpCodec();
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        codec.Encode(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "anything",
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)] },
            },
            buffer);
        byte[] datagram = buffer.WrittenSpan.ToArray();
        Assert.Equal([0x02, 0x01, 0x01], datagram[2..5]);       // a short-form SEQUENCE header, then the version INTEGER
        datagram[4] = 3;

        Assert.Throws<Fathom.Asn.BerException>(() => codec.Parse(datagram));
    }

    /// <summary>Bytes that are not a BER SEQUENCE are refused rather than throwing at the listener.</summary>
    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x30 })]
    [InlineData(new byte[] { 0x02, 0x01, 0x00 })]           // an INTEGER, not a message
    [InlineData(new byte[] { 0x30, 0x03, 0x04, 0x01, 0x00 })] // SEQUENCE whose first element is not an INTEGER
    public void Bytes_that_are_not_a_message_are_refused_without_throwing(byte[] datagram)
    {
        Assert.False(new BerSnmpCodec().TryPeekVersion(datagram, out _));
    }
}
