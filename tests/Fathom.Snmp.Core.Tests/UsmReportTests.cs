// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A Report is how one engine tells another why it refused. What gates it is the PDU's class, not the
/// wire's reportable flag.</b> RFC 3412 §7 preamble (a): a Report MUST NOT be generated "unless the PDU
/// causing generation of the Report PDU can be determined to be a member of the Confirmed Class, <b>or</b>
/// the reportableFlag is set to one <b>and the PDU class cannot be determined</b>". The flag only decides
/// the case where the class is unknowable — an undecryptable payload.
/// <para>
/// §6.4 states both halves as MUSTs. A request-type PDU arriving with the flag <i>clear</i> "MUST be
/// processed as though the reportableFlag had been set to one"; an Unconfirmed-Class PDU arriving with it
/// <i>set</i> "MUST be processed as though the reportableFlag had been set to zero". So the flag is advisory
/// in both directions and the class is decisive.
/// </para>
/// <para>
/// This file originally asserted the opposite — that a request with the flag clear is met with silence —
/// which pinned the violation rather than the rule. Defect ids A15 and H21 (September 2026 review).
/// </para>
/// </summary>
public sealed class UsmReportTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x72, 0x65, 0x70, 0x74];

    private static UsmUser Known() => UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));

    private static SnmpAgent Agent() => new(SnmpVariableSet.From(
        [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], Mib));

    /// <summary>
    /// A noAuthNoPriv request from a user the engine does not know — the simplest thing that earns a Report
    /// (<c>usmStatsUnknownUserNames</c>, RFC 3414 §3.2(4)) — with the reportable flag set as the test says.
    /// </summary>
    private static byte[] FromAStranger(bool reportable) => V3Codec.Encode(
        new V3Message
        {
            MessageId = 1,
            Reportable = reportable,
            SecurityLevel = SnmpSecurityLevel.NoAuthNoPriv,
            Security = new UsmSecurityParameters { EngineId = EngineId, UserName = "nobody" },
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
        new UsmCredentials { UserName = "nobody", Auth = AuthProtocol.None, Priv = PrivProtocol.None },
        stackalloc byte[8]);

    /// <summary>
    /// <b>H21.</b> The flag set: the engine explains itself with a Report naming the counter it bumped.
    /// This half is what makes the other half meaningful — without it, never reporting would also pass.
    /// </summary>
    [Fact]
    public async Task A_reportable_request_from_an_unknown_user_earns_a_report()
    {
        var engine = new UsmEngine(EngineId, [Known()]);

        byte[]? replied = await engine.ProcessAsync(FromAStranger(reportable: true), Agent());

        Assert.NotNull(replied);
        V3Message report = V3Codec.Decode(replied!, _ => null, out _, out _);
        Assert.NotNull(report.ScopedPdu?.Pdu);
        Assert.Contains(report.ScopedPdu!.Pdu!.Varbinds, v => v.Oid == UsmStats.UnknownUserNames);
    }

    /// <summary>
    /// <b>A15.</b> The flag clear, on a <b>request</b>. RFC 3412 §6.4 makes this a MUST: a message carrying a
    /// request-type PDU is processed as though the flag had been set, so the engine still explains itself.
    /// <para>
    /// Fathom gates on the wire bit alone, so a sender who clears one bit is met with silence. That breaks
    /// engine-id discovery for any manager that leaves it clear, and — with <b>A14</b> — makes the refusal
    /// invisible in the counters too. Clearing one bit currently buys a prober both silence and no trace.
    /// </para>
    /// </summary>
    [Fact]
    public async Task An_unreportable_request_still_earns_a_report_because_its_class_is_known()
    {
        var engine = new UsmEngine(EngineId, [Known()]);

        byte[]? replied = await engine.ProcessAsync(FromAStranger(reportable: false), Agent());

        Assert.NotNull(replied);
        V3Message report = V3Codec.Decode(replied!, _ => null, out _, out _);
        Assert.NotNull(report.ScopedPdu?.Pdu);
        Assert.Equal(PduType.Report, report.ScopedPdu!.Pdu!.Type);
        Assert.Contains(report.ScopedPdu.Pdu.Varbinds, v => v.Oid == UsmStats.UnknownUserNames);
    }

    /// <summary>
    /// <b>H21.</b> And the Report the engine does send is itself unreportable, which is the other half of the
    /// rule: even an engine that wrongly ignored the flag could not be baited into a loop by this one.
    /// </summary>
    [Fact]
    public async Task A_report_this_engine_sends_never_asks_for_one_back()
    {
        var engine = new UsmEngine(EngineId, [Known()]);

        byte[]? replied = await engine.ProcessAsync(FromAStranger(reportable: true), Agent());

        Assert.NotNull(replied);
        Assert.False(V3Codec.Decode(replied!, _ => null, out _, out _).Reportable);
    }
}
