// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>A USM protocol reads by the name an administrator gives it, on every face.</b> The command line took net-snmp's
/// names (<c>SHA-256</c>, <c>AES</c>) and the module and the files took only the enumeration's, so <c>Auth: SHA</c>,
/// written as snmpd.conf writes it, was refused in a file and taken on the command line.
/// </summary>
public sealed class ProtocolNameTests
{
    [Theory]
    [InlineData("MD5", AuthProtocol.HmacMd5)]
    [InlineData("SHA", AuthProtocol.HmacSha1)]
    [InlineData("sha-1", AuthProtocol.HmacSha1)]
    [InlineData("SHA-256", AuthProtocol.HmacSha256)]
    [InlineData("sha384", AuthProtocol.HmacSha384)]
    [InlineData("SHA-512", AuthProtocol.HmacSha512)]
    [InlineData("HmacSha256", AuthProtocol.HmacSha256)]
    [InlineData(" none ", AuthProtocol.None)]
    public void An_authentication_protocol_reads_by_net_snmps_name_or_its_own(string name, AuthProtocol expected)
    {
        Assert.True(AuthProtocol.TryParseName(name, out AuthProtocol read));
        Assert.Equal(expected, read);
        Assert.Equal(expected, AuthProtocol.ParseName(name));
    }

    [Theory]
    [InlineData("DES", PrivProtocol.Des)]
    [InlineData("AES", PrivProtocol.Aes128)]
    [InlineData("aes-128", PrivProtocol.Aes128)]
    [InlineData("AES-192", PrivProtocol.Aes192)]
    [InlineData("AES-256", PrivProtocol.Aes256)]
    [InlineData("AES-192C", PrivProtocol.Aes192Reeder)]
    [InlineData("aes256c", PrivProtocol.Aes256Reeder)]
    [InlineData("Aes256Reeder", PrivProtocol.Aes256Reeder)]
    public void A_privacy_protocol_reads_by_net_snmps_name_or_its_own(string name, PrivProtocol expected)
        => Assert.Equal(expected, PrivProtocol.ParseName(name));

    [Theory]
    [InlineData("4")]                                                                  // Enum.Parse took a number as HMAC-SHA-256
    [InlineData("SHA3")]
    [InlineData("")]
    [InlineData(null)]
    public void A_name_that_is_no_protocol_is_refused_with_the_names_that_are(string? name)
    {
        Assert.False(AuthProtocol.TryParseName(name, out _));
        Assert.Contains("SHA-256", Assert.Throws<FormatException>(() => AuthProtocol.ParseName(name!)).Message, StringComparison.Ordinal);
        Assert.Contains("AES-256C", Assert.Throws<FormatException>(() => PrivProtocol.ParseName(name!)).Message, StringComparison.Ordinal);
    }

    // net-snmp offers SHA-224 (RFC 7860's usmHMAC128SHA224AuthProtocol); Fathom does not speak it, and says why rather
    // than calling it no protocol at all.
    [Theory]
    [InlineData("SHA-224")]
    [InlineData("sha224")]
    [InlineData("HmacSha224")]
    public void SHA_224_is_refused_as_a_protocol_dotnet_cannot_compute_not_as_no_protocol(string name)
    {
        string refused = Assert.Throws<FormatException>(() => AuthProtocol.ParseName(name)).Message;

        Assert.DoesNotContain("is not an authentication protocol", refused, StringComparison.Ordinal);
        Assert.Contains("RFC 7860", refused, StringComparison.Ordinal);
        Assert.Contains("SHA-256", refused, StringComparison.Ordinal);
    }

    [Fact]
    public void A_credential_file_reads_the_same_names()
    {
        UsmUser user = UsmUserText.Parse("ops", "auth = SHA-256\nauthPassword = auth-pass-2026\npriv = AES\nprivPassword = priv-pass-2026");

        Assert.Equal((AuthProtocol.HmacSha256, PrivProtocol.Aes128), (user.Auth, user.Priv));
        Assert.Contains("SHA-256", Assert.Throws<FormatException>(() => UsmUserText.Parse("ops", "auth = SHA3\nauthPassword = auth-pass-2026")).Message, StringComparison.Ordinal);
    }
}
