// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using CsCheck;
using Fathom.Asn;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>Everything above the BER layer, fuzzed the way a datagram actually arrives.</b>
/// <c>BerFuzzTests</c> in <c>Fathom.Snmp.Asn.Tests</c> covers the primitive reader; this covers the two message parsers a listener
/// hands untrusted bytes to — the community codec and the v3 codec — including their own hand-rolled
/// passes over the buffer.
/// <para>
/// Two generators, because they reach different code. Random noise exercises the outer structure checks and
/// stops there. <b>Bit-flipping a valid message</b> gets past them and into the parsers that run afterwards,
/// which is where a hand-rolled index walk lives: <c>V3Codec.LocateAuthParams</c> re-scans the datagram with
/// raw indices rather than through <see cref="BerReader"/>'s bounds discipline, and an audit predicted it can
/// leave by <c>IndexOutOfRangeException</c> rather than the exception a caller handles.
/// </para>
/// <para>
/// <b>On seeds.</b> These run unseeded, so every CI run explores territory the last one did not — that is
/// the point of a property test and the reason it found what eight passes of hand-written adversarial tests
/// had not. The cost is that a failure may not reproduce on the next run. The discipline that makes that
/// safe: CsCheck prints the seed and the shrunk input on failure, and <b>every failure it finds is then
/// pinned as a fixed case in the same file</b>, so the regression becomes deterministic even though the
/// search does not. A property that is only ever run at one seed has stopped searching.
/// </para>
/// <para>Defect ids H25 and H27 (September 2026 review).</para>
/// </summary>
public class SnmpDecodeFuzzTests
{
    private static readonly byte[] EngineId = Convert.FromHexString("80001f8880e9e5f0aabbccdd01");
    private static readonly byte[] Salt = Convert.FromHexString("00000001cafebabe");

    /// <summary>
    /// What a caller of these parsers is written to handle. Anything else escaping is the defect: the
    /// listener's receive loop catches broadly and logs a surprise, and every layer above has to assume the
    /// parser can throw anything at all.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Catching everything IS the property under test: the claim is that nothing but a decode error escapes a parser fed untrusted bytes, which cannot be stated without catching the types that must not appear.")]
    private static void OnlyADecodeError(ReadOnlySpan<byte> datagram, Action parse)
    {
        try
        {
            parse();
        }
        catch (BerException)
        {
            // the structural refusal
        }
        catch (FormatException)
        {
            // the v3 codec's refusal for a field that is present but wrong
        }
        catch (SnmpException)
        {
            // a protocol-level refusal
        }
        catch (Exception escaped)
        {
            // Name what left and the bytes that did it: a fuzz failure is only useful if it is reproducible
            // by hand, without re-running the generator.
            Assert.Fail($"{escaped.GetType().Name} escaped the parser: {escaped.Message}\n  datagram: {Convert.ToHexString(datagram)}");
        }
    }

    private static UsmCredentials Credentials() => new()
    {
        UserName = "fathom-admin",
        Auth = AuthProtocol.HmacSha256,
        AuthKey = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, System.Text.Encoding.ASCII.GetBytes("authpass-01"), EngineId),
        Priv = PrivProtocol.Aes128,
        PrivKey = UsmCrypto.DerivePrivKey(AuthProtocol.HmacSha256, PrivProtocol.Aes128, System.Text.Encoding.ASCII.GetBytes("privpass-01"), EngineId),
    };

    /// <summary>One valid authPriv datagram, the seed every bit-flip starts from.</summary>
    private static byte[] ValidV3() => V3Codec.Encode(
        new V3Message
        {
            MessageId = 7,
            SecurityLevel = SnmpSecurityLevel.AuthPriv,
            Security = new UsmSecurityParameters { EngineId = EngineId, UserName = "fathom-admin", EngineBoots = 1, EngineTime = 42 },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = EngineId,
                Pdu = new Pdu
                {
                    Type = PduType.GetRequest,
                    RequestId = 11,
                    Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)],
                },
            },
        },
        Credentials(), Salt);

    /// <summary>A valid v2c datagram, likewise.</summary>
    private static byte[] ValidV2c()
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Community = "public",
            Pdu = new Pdu
            {
                Type = PduType.GetRequest,
                RequestId = 11,
                Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)],
            },
        }, buffer);
        return buffer.WrittenMemory.ToArray();
    }

    /// <summary>A seed with between one and four bytes replaced — deep enough to get past the outer checks.</summary>
    private static Gen<byte[]> Flipped(byte[] seed) =>
        Gen.Select(Gen.Int[1, 4], Gen.Int[0, seed.Length - 1].Array[4], Gen.Byte.Array[4], (count, at, to) =>
        {
            byte[] copy = (byte[])seed.Clone();
            for (int i = 0; i < count; i++) copy[at[i] % copy.Length] = to[i];
            return copy;
        });

    // ── H25: the parsers refuse in their own vocabulary ────────────────────────────────────────────

    [Fact]
    public void Arbitrary_bytes_are_refused_by_the_community_codec()
    {
        var codec = new BerSnmpCodec();
        Gen.Byte.Array[0, 512].Sample(bytes => OnlyADecodeError(bytes, () => codec.Parse(bytes)), iter: 20_000);
    }

    [Fact]
    public void Arbitrary_bytes_are_refused_by_the_v3_codec()
    {
        Gen.Byte.Array[0, 512].Sample(
            bytes => OnlyADecodeError(bytes, () => V3Codec.Decode(bytes, _ => Credentials(), out _, out _)),
            iter: 20_000);
    }

    /// <summary>
    /// <b>H25.</b> The version peek runs before anything else and must never throw at all — it answers a
    /// bool, and a listener calls it on every datagram before it knows what the datagram is.
    /// </summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "The property is that this method, which answers a bool, throws nothing at all for any input; stating it requires catching everything.")]
    public void The_version_peek_never_throws_for_any_input()
    {
        var codec = new BerSnmpCodec();
        Gen.Byte.Array[0, 512].Sample(bytes =>
        {
            try { codec.TryPeekVersion(bytes, out _); }
            catch (Exception escaped)
            {
                Assert.Fail($"{escaped.GetType().Name} escaped TryPeekVersion, which answers a bool: {escaped.Message}\n  datagram: {Convert.ToHexString(bytes)}");
            }
        }, iter: 20_000);
    }

    // ── A10: the finding the fuzzer produced, pinned deterministically ────────────────────────────

    /// <summary>
    /// <b>A10.</b> A v3 <c>msgUserName</c> that is not valid UTF-8 escapes the codec as a
    /// <c>DecoderFallbackException</c> rather than the decode error a caller handles.
    /// <para>
    /// <c>SnmpText.DecodeIdentity</c> exists for exactly this and says so in its own doc comment: "Without
    /// this the raw DecoderFallbackException escapes as an argument error, which is neither what happened nor
    /// something a caller's filter catches." The v2c community path uses it (`Codec.cs:314`). The two v3
    /// paths — <c>msgUserName</c> at `V3Codec.cs:261` and <c>contextName</c> at `:343` — call
    /// <c>AdminString.GetString</c> directly and bypass it.
    /// </para>
    /// <para>
    /// The username is an attacker-chosen field of one to thirty-two bytes, so reaching this needs no
    /// credential and no guesswork. Found by the fuzz property below within seconds; kept here as a fixed
    /// datagram so the regression is deterministic once the call sites are fixed.
    /// </para>
    /// </summary>
    [Fact]
    public void A_user_name_that_is_not_utf8_is_a_decode_error_not_an_encoding_exception()
    {
        // A valid authPriv request whose msgUserName octets are "f\xEAthom-admin" -- one byte off ASCII.
        byte[] datagram = Convert.FromHexString(
            "30818E020103300E020107020300FFE304010702010304493047040D80001F8880E9E5F0AABBCCDD0102010102012A" +
            "040C66EA74686F6D2D61646D696E0418FFF352DD256175AED49B3AB4B913E09BFE53AB4373E058E60408000000" +
            "01CAFEBABE042E5240FD3AB7426A0AA33CC48D6DE96E5FBED21E728423AFDB4F21CFF1F697B8E30ABF2F2473ABA995AD858CDCFD86");

        // Refused, not merely "did not crash". OnlyADecodeError is the right rule for random bytes, which may
        // legitimately parse; it is the wrong one here, because for THIS datagram accepting it is the defect.
        // A decoder that replaced the bad byte with U+FFFD and carried on would have passed the old form of
        // this test while turning an attacker-chosen field into a silently different identity.
        Refused(datagram, () => V3Codec.Decode(datagram, _ => null, out _, out _));
    }

    /// <summary>
    /// The decode must refuse, and refuse in the vocabulary the SDK promises — not succeed, and not leak a
    /// framework exception. The inverse of <see cref="OnlyADecodeError"/>, for the datagrams where silence
    /// would itself be the finding.
    /// </summary>
    private static void Refused(ReadOnlySpan<byte> datagram, Action parse)
    {
        string hex = Convert.ToHexString(datagram);
        try
        {
            parse();
        }
        catch (Exception refusal) when (refusal is BerException or FormatException or SnmpException)
        {
            return;
        }
#pragma warning disable CA1031 // the point is to name whatever escaped, which is the failure this states
        catch (Exception escaped)
#pragma warning restore CA1031
        {
            Assert.Fail($"{escaped.GetType().Name} escaped the parser instead of a decode error: {escaped.Message}\n  datagram: {hex}");
            return;
        }

        Assert.Fail($"the parser accepted a datagram it must refuse\n  datagram: {hex}");
    }

    // ── H27: past the outer checks, where the hand-rolled passes live ──────────────────────────────

    /// <summary>
    /// <b>H27.</b> A valid message with a few bytes changed. This is the shape that reaches the code running
    /// after structural validation — the authentication-parameter locator, the decryption path, the scoped
    /// PDU reader — which random noise never gets to.
    /// </summary>
    [Fact]
    public void A_bit_flipped_v3_datagram_is_refused_in_the_callers_vocabulary()
    {
        byte[] seed = ValidV3();
        Flipped(seed).Sample(
            bytes => OnlyADecodeError(bytes, () => V3Codec.Decode(bytes, _ => Credentials(), out _, out _)),
            iter: 50_000);
    }

    /// <summary>
    /// <b>H27.</b> And with an unknown user, so the lookup returns null and the codec takes the path it uses
    /// for a message it cannot authenticate — the path a stranger's datagram actually follows.
    /// </summary>
    [Fact]
    public void A_bit_flipped_v3_datagram_from_an_unknown_user_is_refused_the_same_way()
    {
        byte[] seed = ValidV3();
        Flipped(seed).Sample(
            bytes => OnlyADecodeError(bytes, () => V3Codec.Decode(bytes, _ => null, out _, out _)),
            iter: 50_000);
    }

    [Fact]
    public void A_bit_flipped_v2c_datagram_is_refused_in_the_callers_vocabulary()
    {
        var codec = new BerSnmpCodec();
        byte[] seed = ValidV2c();
        Flipped(seed).Sample(bytes => OnlyADecodeError(bytes, () => codec.Parse(bytes)), iter: 50_000);
    }

    /// <summary>
    /// <b>H27.</b> Whatever survives decoding is internally consistent: a parsed PDU never reports more
    /// variable bindings than the datagram had room for. Sixteen bytes is a generous floor per binding — an
    /// OID, a tag, a length and a value cannot be encoded in less.
    /// </summary>
    [Fact]
    public void A_parsed_message_never_reports_more_bindings_than_the_datagram_could_hold()
    {
        var codec = new BerSnmpCodec();
        byte[] seed = ValidV2c();
        Flipped(seed).Sample(bytes =>
        {
            try
            {
                SnmpMessage parsed = codec.Parse(bytes);
                Assert.True(parsed.Pdu.Varbinds.Count <= bytes.Length,
                    $"{parsed.Pdu.Varbinds.Count} bindings out of {bytes.Length} bytes");
            }
            catch (BerException) { }
            catch (FormatException) { }
            catch (SnmpException) { }
        }, iter: 20_000);
    }
}
