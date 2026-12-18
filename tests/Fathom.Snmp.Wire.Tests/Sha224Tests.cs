// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>SHA-224 and HMAC-SHA-224</b>, the one hash RFC 7860 needs that .NET does not ship, held to the published vectors:
/// FIPS 180-4's examples (via NIST's CSRC example values) and RFC 4231's HMAC-SHA-224 test cases.
/// </summary>
public sealed class Sha224Tests
{
    private static string Sha224(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[Fathom.Snmp.Sha224.HashSize];
        Fathom.Snmp.Sha224.HashData(data, hash);
        return Convert.ToHexStringLower(hash);
    }

    [Theory]
    [InlineData("", "d14a028c2a3a2bc9476102bb288234c415a2b01f828ea62ac5b3e42f")]
    [InlineData("abc", "23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7")]
    [InlineData("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", "75388b16512776cc5dba5da1fd890150b0c6455cb4f58b1952522525")]
    public void The_hash_is_fips_180_4s(string message, string expected)
        => Assert.Equal(expected, Sha224(Encoding.ASCII.GetBytes(message)));

    /// <summary>A million 'a's, appended in pieces that straddle the block boundary, is FIPS 180-4's long example.</summary>
    [Fact]
    public void A_million_as_in_odd_pieces_is_the_long_example()
    {
        using UsmDigest digest = UsmDigest.CreateHash(UsmDigest.Sha224Name);
        byte[] piece = Encoding.ASCII.GetBytes(new string('a', 999));
        for (int i = 0; i < 1000; i++) digest.AppendData(piece);
        digest.AppendData(Encoding.ASCII.GetBytes(new string('a', 1000)));

        Assert.Equal("20794655980c91d8bbb4c1ea97618a4bf03f42581948b2ee4ee7ad67", Convert.ToHexStringLower(digest.GetHashAndReset()));
        digest.AppendData("abc"u8);                                                // reset: the next hash starts over
        Assert.Equal("23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7", Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    [Theory]
    [InlineData("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b", "4869205468657265", "896fb1128abbdf196832107cd49df33f47b4b1169912ba4f53684b22")]
    [InlineData("4a656665", "7768617420646f2079612077616e7420666f72206e6f7468696e673f", "a30e01098bc6dbbf45690f3a7e9e6d0f8bbea2a39e6148008fd05e44")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        "54657374205573696e67204c6172676572205468616e20426c6f636b2d53697a65204b6579202d2048617368204b6579204669727374",
        "95e9a0db962095adaebe9b2d6f0dbce2d499f112f2d2b7273fa6870e")]
    public void The_hmac_is_rfc_4231s(string key, string data, string expected)
    {
        Span<byte> mac = stackalloc byte[64];
        int written = UsmDigest.HmacData(UsmDigest.Sha224Name, Convert.FromHexString(key), Convert.FromHexString(data), mac);

        Assert.Equal(28, written);
        Assert.Equal(expected, Convert.ToHexStringLower(mac[..written]));
    }

    /// <summary>The truncated USM MAC is the first 16 octets of HMAC-SHA-224 under the SHA-224-localized key, the same over the received message's three pieces.</summary>
    [Fact]
    public void Usm_authenticates_with_the_leftmost_128_bits()
    {
        byte[] key = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha224, "maplesyrup", Convert.FromHexString("000000000000000000000002"));
        byte[] message = [.. "before"u8, .. new byte[16], .. "after"u8];
        Span<byte> full = stackalloc byte[64];
        UsmDigest.HmacData(UsmDigest.Sha224Name, key, message, full);

        Assert.Equal(28, key.Length);
        Assert.Equal(full[..16].ToArray(), UsmCrypto.Authenticate(AuthProtocol.HmacSha224, key, message));
        Assert.Equal(full[..16].ToArray(), UsmCrypto.Authenticate(AuthProtocol.HmacSha224, key, message, 6, 16));
    }
}
