// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using CsCheck;
using Xunit;

namespace Fathom.Asn.Tests;

/// <summary>
/// <b>The decoder's contract with the network, stated as a property.</b> Every byte this layer sees arrives
/// in a UDP datagram from an unauthenticated sender, so the only promise worth making about arbitrary input
/// is a negative one: whatever arrives, the reader refuses it in the vocabulary the caller handles, and does
/// not leave by some other door.
/// <para>
/// A caller catches <see cref="BerException"/>. An <c>IndexOutOfRangeException</c>,
/// <c>NullReferenceException</c> or <c>OverflowException</c> escaping instead is an unhandled exception on a
/// receive loop — the listener's general-catch boundary turns it into a dropped datagram and a logged
/// surprise, and every layer above has to assume the parser can throw anything.
/// </para>
/// <para>
/// <b>On seeds.</b> These run unseeded, so every CI run explores territory the last one did not — that is
/// the point of a property test and the reason it found what eight passes of hand-written adversarial tests
/// had not. The cost is that a failure may not reproduce on the next run. The discipline that makes that
/// safe: CsCheck prints the seed and the shrunk input on failure, and <b>every failure it finds is then
/// pinned as a fixed case in the same file</b>, so the regression becomes deterministic even though the
/// search does not. A property that is only ever run at one seed has stopped searching.
/// </para>
/// <para>
/// Before this file, `BerCodecTests.Malformed_ber_throws` had four hand-picked inputs against twenty-six
/// defensive guards, and nothing had ever fed the parser a random byte. Defect ids H25 and H26 (September 2026 review).
/// </para>
/// </summary>
public class BerFuzzTests
{
    /// <summary>Anything the reader may legitimately raise. Everything else is a defect.</summary>
    private static void OnlyBerException(Action decode)
    {
        try
        {
            decode();
        }
        catch (BerException)
        {
            // the refusal the caller is written to handle
        }
    }

    /// <summary>
    /// Arbitrary bytes, structured as a plausible TLV so the generator spends its budget inside the parser
    /// rather than bouncing off the first byte: a real tag, a length the content may or may not honour, and
    /// random content.
    /// </summary>
    private static Gen<byte[]> Tlv =>
        Gen.Select(
            Gen.OneOf<byte>(0x02, 0x04, 0x05, 0x06, 0x30, 0x40, 0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0x80, 0x81, 0x82, 0xA0, 0xA1, 0xA2),
            Gen.Byte,
            Gen.Byte.Array[0, 64],
            (tag, length, content) => (byte[])[tag, length, .. content]);

    /// <summary>
    /// <b>H25.</b> Any byte sequence at all. This is the case a hostile sender actually has: no structure,
    /// no cooperation, just bytes on port 161.
    /// </summary>
    [Fact]
    public void Arbitrary_bytes_are_refused_as_a_ber_error_and_nothing_else()
    {
        Gen.Byte.Array[0, 512].Sample(bytes => OnlyBerException(() =>
        {
            var reader = new BerReader(bytes);
            reader.ReadTlv(out _);
        }), iter: 20_000);
    }

    /// <summary>
    /// <b>H25.</b> The same through a plausible TLV shape, which reaches the length and content guards that
    /// random noise mostly bounces off before it gets to them.
    /// </summary>
    [Fact]
    public void A_malformed_tlv_is_refused_as_a_ber_error_and_nothing_else()
    {
        Tlv.Sample(bytes => OnlyBerException(() =>
        {
            var reader = new BerReader(bytes);
            reader.ReadTlv(out _);
        }), iter: 20_000);
    }

    /// <summary>
    /// <b>H25.</b> OID decoding specifically: it is the only path that walks a variable-length sub-identifier
    /// encoding, and the only one whose destination is a caller-supplied span.
    /// </summary>
    [Fact]
    public void Arbitrary_oid_content_is_refused_as_a_ber_error_and_nothing_else()
    {
        Gen.Byte.Array[0, 256].Sample(content =>
        {
            Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];
            try
            {
                BerReader.DecodeOid(content, arcs);
            }
            catch (BerException)
            {
                // expected
            }
        }, iter: 20_000);
    }

    /// <summary>
    /// <b>H26.</b> Whatever the reader accepts, it accepts consistently: decoding the same bytes twice gives
    /// the same answer. A parser whose result depends on state left over from a previous call is one an
    /// attacker can steer by ordering their datagrams.
    /// </summary>
    [Fact]
    public void Decoding_is_deterministic()
    {
        Tlv.Sample(bytes =>
        {
            (bool ok, int length) First()
            {
                try
                {
                    var r = new BerReader(bytes);
                    r.ReadTlv(out ReadOnlySpan<byte> content);
                    return (true, content.Length);
                }
                catch (BerException) { return (false, 0); }
            }

            Assert.Equal(First(), First());
        }, iter: 5_000);
    }

    /// <summary>
    /// <b>H26.</b> The reader never reports more content than it was given. A length field is chosen by the
    /// sender; a content span longer than the datagram would be a read past the buffer.
    /// </summary>
    [Fact]
    public void Accepted_content_never_exceeds_the_input()
    {
        Tlv.Sample(bytes =>
        {
            try
            {
                var r = new BerReader(bytes);
                r.ReadTlv(out ReadOnlySpan<byte> content);
                Assert.True(content.Length <= bytes.Length,
                    $"content of {content.Length} bytes from an input of {bytes.Length}");
            }
            catch (BerException)
            {
                // refusing is always allowed
            }
        }, iter: 20_000);
    }
}
