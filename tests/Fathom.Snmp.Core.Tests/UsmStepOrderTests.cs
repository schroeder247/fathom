// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The order of RFC 3414 §3.2's checks is a security property, not a style.</b> The steps run
/// 3 (engine id) → 4 (user) → 5 (security level) → 6 (digest) → 7 (timeliness) → 8 (decryption), and a
/// message that fails several must fail on the <i>first</i>. The counter a Report names tells the sender
/// exactly how far their datagram got, so answering out of order turns the engine into an oracle: report
/// <c>unsupportedSecLevels</c> for an unknown user and you have confirmed the user exists.
/// <para>
/// Fathom's source order is right. Nothing tested it, so reordering two branches — the kind of edit a
/// refactor makes without thinking — silently opens the oracle. Defect ids H28 and A14 (September 2026 review).
/// </para>
/// </summary>
public sealed class UsmStepOrderTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x6f, 0x72, 0x64, 0x72];

    /// <summary>The one user this engine knows: authenticated, not private.</summary>
    private static UsmUser Known() => UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));

    private static SnmpAgent Agent() => new(SnmpVariableSet.From(
        [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], Mib));

    /// <summary>A request built to the caller's specification, reportable so the engine explains itself.</summary>
    private static byte[] Request(string user, byte[] engineId, AuthProtocol auth, PrivProtocol priv, string passphrase, bool reportable = true)
    {
        var credentials = new UsmCredentials
        {
            UserName = user,
            Auth = auth,
            AuthKey = auth == AuthProtocol.None ? [] : UsmCrypto.PasswordToKey(auth, System.Text.Encoding.ASCII.GetBytes(passphrase), engineId),
            Priv = priv,
            PrivKey = priv == PrivProtocol.None ? [] : UsmCrypto.DerivePrivKey(auth, priv, System.Text.Encoding.ASCII.GetBytes(passphrase), engineId),
        };

        SnmpSecurityLevel level = (auth, priv) switch
        {
            (AuthProtocol.None, _) => SnmpSecurityLevel.NoAuthNoPriv,
            (_, PrivProtocol.None) => SnmpSecurityLevel.AuthNoPriv,
            _ => SnmpSecurityLevel.AuthPriv,
        };

        return V3Codec.Encode(
            new V3Message
            {
                MessageId = 1,
                Reportable = reportable,
                SecurityLevel = level,
                Security = new UsmSecurityParameters { EngineId = engineId, UserName = user, EngineBoots = 1, EngineTime = 5 },
                ScopedPdu = new ScopedPdu
                {
                    ContextEngineId = engineId,
                    Pdu = new Pdu
                    {
                        Type = PduType.GetRequest,
                        RequestId = 21,
                        Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)],
                    },
                },
            },
            credentials, stackalloc byte[8]);
    }

    private static async Task<Oid> ReportedCounterAsync(UsmEngine engine, byte[] datagram)
    {
        byte[]? replied = await engine.ProcessAsync(datagram, Agent());
        Assert.NotNull(replied);
        V3Message report = V3Codec.Decode(replied!, (_, _) => null, out _, out _);
        Assert.NotNull(report.ScopedPdu?.Pdu);
        return Assert.Single(report.ScopedPdu!.Pdu!.Varbinds).Oid;
    }

    /// <summary>
    /// <b>Step 3 before step 4.</b> A datagram naming both a foreign engine and an unknown user must report
    /// the engine, never the user. Reporting the user would answer a question the sender has no business
    /// getting an answer to, from an engine that is not even theirs.
    /// </summary>
    [Fact]
    public async Task A_wrong_engine_id_is_reported_before_the_user_is_judged()
    {
        var engine = new UsmEngine(EngineId, [Known()], engineBoots: 1);
        byte[] foreign = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x66, 0x6f, 0x72, 0x65];

        Oid counter = await ReportedCounterAsync(engine, Request("nobody", foreign, AuthProtocol.None, PrivProtocol.None, ""));

        Assert.Equal(UsmStats.UnknownEngineIds, counter);
    }

    /// <summary>
    /// <b>Step 4 before steps 5 and 6.</b> An unknown user asking at a level nobody supports, with a digest
    /// that cannot verify, must report the unknown user. Reporting the level instead would confirm the name
    /// exists — a user-name enumerator, one datagram per guess.
    /// </summary>
    [Fact]
    public async Task An_unknown_user_is_reported_before_the_level_or_the_digest()
    {
        var engine = new UsmEngine(EngineId, [Known()], engineBoots: 1);

        Oid counter = await ReportedCounterAsync(
            engine, Request("ghost", EngineId, AuthProtocol.HmacSha256, PrivProtocol.Aes128, "some-other-passphrase"));

        Assert.Equal(UsmStats.UnknownUserNames, counter);
    }

    /// <summary>
    /// <b>Step 5 before step 6.</b> A known but unauthenticated user, asked for at authPriv with a digest the
    /// engine holds no key to check, must report the unsupported level. Reaching the digest check would say
    /// "this user exists and is keyed" to someone who has just proved they hold no key.
    /// </summary>
    [Fact]
    public async Task An_unsupported_level_is_reported_before_the_digest_is_judged()
    {
        var engine = new UsmEngine(EngineId, [UsmUsers.Define("reader", _ => { })], engineBoots: 1);   // noAuthNoPriv user

        Oid counter = await ReportedCounterAsync(
            engine, Request("reader", EngineId, AuthProtocol.HmacSha256, PrivProtocol.None, "whatever-passphrase"));

        Assert.Equal(UsmStats.UnsupportedSecLevels, counter);
        Assert.False(engine.Stats.ContainsKey(UsmStats.WrongDigests), "step 6 ran for a request step 5 had already refused");
    }

    /// <summary>
    /// <b>Step 6 before step 7, and step 6 answers (H2).</b> RFC 3414 §3.2 step 6 increments
    /// <c>usmStatsWrongDigests</c> and returns <c>authenticationFailure</c>, which RFC 3412 §7.1.3 turns into a
    /// Report. It goes out <i>unauthenticated</i>: a datagram whose digest does not verify must never draw the
    /// timeliness Report, which is signed — answering one to an unverified sender would hand a forger a signed
    /// statement of the engine's clock. Silence here left a manager with a wrong passphrase looking at a
    /// timeout, indistinguishable from a dead agent.
    /// </summary>
    [Fact]
    public async Task A_bad_digest_is_reported_as_usmStatsWrongDigests_and_never_with_a_signed_clock()
    {
        var engine = new UsmEngine(EngineId, [Known()], engineBoots: 1);

        // Right user, right level, wrong key — and a stale clock besides, so it fails step 6 and step 7.
        byte[] datagram = Request("operator", EngineId, AuthProtocol.HmacSha256, PrivProtocol.None, "the-wrong-passphrase");

        byte[]? replied = await engine.ProcessAsync(datagram, Agent());

        Assert.NotNull(replied);
        V3Message report = V3Codec.Decode(replied!, (_, _) => null, out _, out _);
        Assert.Equal(SnmpSecurityLevel.NoAuthNoPriv, report.SecurityLevel);
        Assert.Equal(PduType.Report, report.ScopedPdu!.Pdu!.Type);
        Assert.Equal(UsmStats.WrongDigests, Assert.Single(report.ScopedPdu.Pdu.Varbinds).Oid);
        Assert.False(engine.Stats.ContainsKey(UsmStats.NotInTimeWindows), "a message that did not authenticate was answered with the clock");
    }

    /// <summary>
    /// <b>H2.</b> An authPriv message that fails its digest is never decrypted, so its PDU class cannot be
    /// determined — and then, and only then, the reportable flag decides (RFC 3412 §7 preamble (a)). Set, it
    /// earns the Report; clear, it earns silence, and is counted either way.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_undecryptable_bad_digest_is_reported_only_when_the_flag_asks(bool reportable)
    {
        var engine = new UsmEngine(EngineId, [Private()], engineBoots: 1);

        byte[]? replied = await engine.ProcessAsync(
            Request("secret", EngineId, AuthProtocol.HmacSha256, PrivProtocol.Aes128, "the-wrong-passphrase", reportable), Agent());

        Assert.Equal(reportable, replied is not null);
        Assert.Equal(1L, engine.Stats[UsmStats.WrongDigests]);
    }

    // ── H2: a user is served at the level it was provisioned for ───────────────────────────────────

    /// <summary>The one private user: authPriv, with one passphrase for both keys so the request helper can build it.</summary>
    private static UsmUser Private() => UsmUsers.Define("secret", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "auth-pass-1234"));

    private static UsmCredentials Keys(UsmUser user) => new()
    {
        UserName = user.UserName,
        Auth = user.Auth,
        Priv = user.Priv,
        AuthKey = UsmCrypto.PasswordToKey(user.Auth, System.Text.Encoding.ASCII.GetBytes("auth-pass-1234"), EngineId),
        PrivKey = user.Priv == PrivProtocol.None ? [] : UsmCrypto.DerivePrivKey(user.Auth, user.Priv, System.Text.Encoding.ASCII.GetBytes("auth-pass-1234"), EngineId),
    };

    /// <summary>
    /// <b>H2.</b> A user provisioned authPriv answered an authNoPriv request — in the clear — so data the
    /// operator configured as encrypted crossed the wire readable. The provisioned level is the user's floor,
    /// which RFC 3415 expresses as <c>vacmAccessSecurityLevel</c>: a request below it has no access entry
    /// (<c>noAccessEntry</c>), and RFC 3413 §3.2(5) answers that with <c>authorizationError(16)</c>, index 0.
    /// The refusal is signed at the request's own level, so the manager can trust it, and carries no data.
    /// </summary>
    [Fact]
    public async Task A_request_below_the_users_provisioned_level_is_refused_with_authorizationError()
    {
        UsmUser user = Private();
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1);

        byte[]? replied = await engine.ProcessAsync(
            Request("secret", EngineId, AuthProtocol.HmacSha256, PrivProtocol.None, "auth-pass-1234"), Agent());

        Assert.NotNull(replied);
        V3Message answer = V3Codec.Decode(replied!, (_, _) => Keys(user), out bool authenticated, out _);
        Assert.True(authenticated);
        Pdu pdu = answer.ScopedPdu!.Pdu!;
        Assert.Equal(PduType.Response, pdu.Type);
        Assert.Equal(SnmpErrorStatus.AuthorizationError, pdu.Status);
        Assert.Equal(0, pdu.ErrorIndex);
        Assert.DoesNotContain(pdu.Varbinds, v => v.Value.Type == SmiType.OctetString);   // sysName did not leave
    }

    /// <summary>
    /// <b>H2.</b> And a noAuthNoPriv request naming a keyed user gets the same refusal rather than silence:
    /// the user's existence is already what <c>usmStatsUnknownUserNames</c> answers, so nothing new is told,
    /// and a manager configured at the wrong level learns why instead of timing out.
    /// </summary>
    [Fact]
    public async Task An_unauthenticated_request_for_a_keyed_user_is_refused_with_authorizationError()
    {
        var engine = new UsmEngine(EngineId, [Known()], engineBoots: 1);

        byte[]? replied = await engine.ProcessAsync(
            Request("operator", EngineId, AuthProtocol.None, PrivProtocol.None, ""), Agent());

        Assert.NotNull(replied);
        V3Message answer = V3Codec.Decode(replied!, (_, _) => null, out _, out _);
        Assert.Equal(SnmpSecurityLevel.NoAuthNoPriv, answer.SecurityLevel);
        Assert.Equal(SnmpErrorStatus.AuthorizationError, answer.ScopedPdu!.Pdu!.Status);
        Assert.DoesNotContain(answer.ScopedPdu.Pdu.Varbinds, v => v.Value.Type == SmiType.OctetString);
    }

    /// <summary>
    /// The floor answers requests only: a trap sent below the user's level gets nothing back, because a
    /// Response to an unconfirmed PDU is never generated (RFC 3416 §4.2.4).
    /// </summary>
    [Fact]
    public async Task A_trap_below_the_users_provisioned_level_is_dropped_not_answered()
    {
        var engine = new UsmEngine(EngineId, [Known()], engineBoots: 1);
        V3Message parsed = V3Codec.Decode(Request("operator", EngineId, AuthProtocol.None, PrivProtocol.None, ""), (_, _) => null, out _, out _);
        byte[] trap = V3Codec.Encode(
            parsed with { ScopedPdu = parsed.ScopedPdu! with { Pdu = parsed.ScopedPdu!.Pdu! with { Type = PduType.TrapV2 } } },
            new UsmCredentials { UserName = "operator" },
            stackalloc byte[8]);

        Assert.Null(await engine.ProcessAsync(trap, Agent()));
    }

    /// <summary>The control: at its provisioned level the same user is answered, with the data, encrypted.</summary>
    [Fact]
    public async Task A_request_at_the_users_provisioned_level_is_answered()
    {
        UsmUser user = Private();
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1);

        byte[]? replied = await engine.ProcessAsync(
            Request("secret", EngineId, AuthProtocol.HmacSha256, PrivProtocol.Aes128, "auth-pass-1234"), Agent());

        V3Message answer = V3Codec.Decode(replied!, (_, _) => Keys(user), out bool authenticated, out bool decrypted);
        Assert.True(authenticated && decrypted);
        Assert.Equal("core-1", Assert.Single(answer.ScopedPdu!.Pdu!.Varbinds).Value.As<string>());
    }

    // ── A14: a refusal counts even when it says nothing ────────────────────────────────────────────

    /// <summary>
    /// <b>A14.</b> RFC 3414 §3.2 steps 3, 4, 5, 7 and 8 each say the counter <b>is incremented</b> and an
    /// error indication is returned. The increment is unconditional; RFC 3412 §7.1.3(b) gates only the
    /// <i>Report</i>. Fathom calls <c>Count</c> from inside <c>BuildReport</c>, so a sender who clears the
    /// reportable flag — which costs them one bit — is refused invisibly.
    /// <para>
    /// The consequence is operational: <c>usmStats</c> is where an operator looks to see a v3 scan in
    /// progress, and a scanner that clears one flag leaves every counter at zero.
    /// </para>
    /// </summary>
    [Fact]
    public async Task An_unreportable_refusal_still_counts_even_though_it_says_nothing()
    {
        var engine = new UsmEngine(EngineId, [Known()], engineBoots: 1);

        // An Unconfirmed-Class PDU is the case that genuinely earns no Report (RFC 3412 §7 preamble (a)), so
        // it is the one that shows the counter is not gated with it. A *request* carrying a clear flag is no
        // longer the example: §6.4 requires it to be processed as though the flag were set, so A15's fix makes
        // it reportable and this test would otherwise be asserting the behaviour A15 removed.
        byte[] asked = Request("ghost", EngineId, AuthProtocol.None, PrivProtocol.None, "");
        V3Message parsed = V3Codec.Decode(asked, (_, _) => null, out _, out _);
        byte[] unconfirmed = V3Codec.Encode(
            parsed with
            {
                Reportable = true,       // set, and still no Report: the class decides, not the bit
                ScopedPdu = parsed.ScopedPdu! with { Pdu = parsed.ScopedPdu!.Pdu! with { Type = PduType.TrapV2 } },
            },
            new UsmCredentials { UserName = "ghost", Auth = AuthProtocol.None, Priv = PrivProtocol.None },
            stackalloc byte[8]);

        Assert.Null(await engine.ProcessAsync(unconfirmed, Agent()));   // silent: a trap never earns a Report
        Assert.Equal(1L, engine.Stats[UsmStats.UnknownUserNames]);      // and counted, as RFC 3414 §3.2(4) requires
    }
}
