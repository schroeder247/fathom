// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An encrypted secret is either readable or refused; it is never used as itself.</b> The SDK ships the
/// whole mechanism — <c>FathomSecretProtector</c>, PBKDF2 at 210,000 iterations, AES-256-GCM, and a
/// self-describing <c>enc.v1.</c> token — and a guard, <c>FathomSecrets.RequirePlain</c>, whose own comment
/// says it "runs on every path that builds runtime objects … so a token is never silently sent on the wire
/// as itself".
/// <para>
/// It runs on none of them. The verb that registered a protector was <c>Encrypt(this IServiceCollection,
/// string)</c> in the pre-rebuild <c>Fathom.Mib</c>, which the rebuild archived; the implementation stayed
/// behind in <c>Fathom.Snmp.Wire</c> with nothing left to reach it. So the error message names an API that does
/// not exist, and the concepts page still configurations the workflow.
/// </para>
/// <para>Defect id C5 (September 2026 review).</para>
/// </summary>
public class EncryptedSecretTests
{
    /// <summary>A well-formed token nothing in this process holds the credential for.</summary>
    private const string Token = "enc.v1.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    /// <summary>
    /// <b>C5.</b> The dangerous half. With no protector composed, the token is not refused — it is carried
    /// through composition and becomes the literal community string the SDK puts on the wire. The device
    /// rejects it, so this reads as an authentication failure rather than as the configuration error it is,
    /// and the ciphertext of the real community travels the network in cleartext.
    /// </summary>
    [Fact]
    public void An_unreadable_encrypted_community_is_refused_rather_than_sent_as_itself()
    {
        var configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1:161", t => t.WithCommunity(Token)));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(configuration));

        Assert.Contains("enc.v1.", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>C5.</b> And the error must name a verb that exists. A message telling an operator to compose
    /// <c>Encrypt("…")</c> sends them looking for an API that was archived — worse than no message, because
    /// it reads as their mistake.
    /// </summary>
    [Fact]
    public void The_refusal_names_a_composition_verb_this_assembly_actually_offers()
    {
        System.Reflection.MethodInfo[] verbs = [.. typeof(FathomServiceCollectionExtensions).GetMethods()];

        Assert.Contains(verbs, m => m.Name is "AddFathomSecretProtection" or "Encrypt");
    }

    /// <summary>
    /// <b>C5.</b> The subsystem must be reachable at all. <c>IFathomSecretProtector</c> has two implementations
    /// and is never once used as a type: no parameter, no field, no DI registration. A crypto feature that
    /// cannot be switched on is either wired up or deleted — shipping it dark is the worst of the three.
    /// </summary>
    [Fact]
    public void The_secret_protector_is_reachable_through_composition()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddFathom(snmp => snmp.Environment("lab", lab => lab.Target("core-1", "10.0.0.1:161")));

        Assert.Contains(services, d => d.ServiceType == typeof(IFathomSecretProtector));
    }
}
