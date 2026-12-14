// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A value that cannot work is refused where it is written, naming it.</b> Each of these used to reach the
/// wire or the tree and fail there as something else — a timeout, an empty configuration, an exploration that
/// never ends.
/// </summary>
public sealed class InputValidationTests
{
    private static ValidateOptionsResult Validate(FathomConfiguration options)
        => new ServiceCollection()
            .AddFathom()
            .BuildValidated()
            .GetServices<IValidateOptions<FathomConfiguration>>()
            .Select(validator => validator.Validate(null, options))
            .FirstOrDefault(result => result.Failed) ?? ValidateOptionsResult.Success;

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    [InlineData(-3)]
    public void Identify_Hops_outside_1_to_16_is_refused_naming_the_key(int hops)
    {
        ValidateOptionsResult result = Validate(new FathomConfiguration { Identify = new SnmpIdentifyOptions { Hops = hops } });

        Assert.True(result.Failed);
        Assert.Contains("Fathom:Identify:Hops", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void Identify_Hops_inside_the_range_is_taken(int hops)
        => Assert.False(Validate(new FathomConfiguration { Identify = new SnmpIdentifyOptions { Hops = hops } }).Failed);

    /// <summary>
    /// RFC 3414 §11.2: a passphrase is at least eight octets, and Net-SNMP refuses a shorter one locally. A
    /// shorter one used to be sent, and failed at the agent as a wrong digest — or, against a strict agent, as
    /// silence.
    /// </summary>
    [Theory]
    [InlineData("short", "priv-pass-1234")]
    [InlineData("auth-pass-1234", "1234567")]
    public void A_passphrase_shorter_than_eight_octets_is_refused_locally(string auth, string priv)
    {
        ArgumentException refused = Assert.Throws<ArgumentException>(() => UsmUsers.Define("ops", u => u
            .WithAuth(AuthProtocol.HmacSha256, auth)
            .WithPriv(PrivProtocol.Aes128, priv)));

        Assert.Contains("RFC 3414 §11.2", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(auth, refused.Message, StringComparison.Ordinal);    // never the secret itself
    }

    /// <summary>A key is the digest RFC 3414 §2.6 calls Ku, so its length is the hash's: 4 hex digits is not one.</summary>
    [Theory]
    [InlineData(AuthProtocol.HmacSha256, "abcd")]
    [InlineData(AuthProtocol.HmacMd5, "00112233445566778899aabbccddeeff00")]
    public void An_auth_key_whose_length_is_not_the_protocol_s_digest_is_refused(AuthProtocol protocol, string key)
    {
        ArgumentException refused = Assert.Throws<ArgumentException>(() => UsmUsers.Define("ops", u => u.WithAuthKey(protocol, key)));

        Assert.Contains("AuthKey", refused.Message, StringComparison.Ordinal);
        Assert.Contains("octet", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_auth_key_of_the_digest_s_length_is_taken()
    {
        UsmUser user = UsmUsers.Define("ops", u => u.WithAuthKey(AuthProtocol.HmacMd5, "00112233445566778899aabbccddeeff"));

        Assert.Equal(AuthProtocol.HmacMd5, user.Auth);
    }

    /// <summary>A security user declared in a configuration is the same user: its short passphrase is named by key.</summary>
    [Fact]
    public void A_configuration_user_with_a_short_passphrase_is_refused_naming_the_user()
    {
        var options = new FathomConfiguration { Security = new SnmpSecurityOptions() };
        options.Security.Users.Add(new SnmpUserOptions { Name = "ops", Auth = AuthProtocol.HmacSha1, AuthPassword = "short" });

        ValidateOptionsResult result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains("ops", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("RFC 3414 §11.2", result.FailureMessage, StringComparison.Ordinal);
    }
}
