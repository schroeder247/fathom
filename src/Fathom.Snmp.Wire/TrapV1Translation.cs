// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;

namespace Fathom.Snmp;

/// <summary>
/// The RFC 3584 §3.1/§3.2 translation between the RFC 1157 Trap-PDU and the SNMPv2 notification shape —
/// stated once, here, and serialized by each codec. The model side of this SDK speaks only the v2 shape
/// (sysUpTime.0 + snmpTrapOID.0 + payload); the v1 Trap-PDU (enterprise, agent-addr, generic-trap,
/// specific-trap, time-stamp) exists purely at the wire, exactly like the v1 error-status dialect.
/// </summary>
internal static class TrapV1Translation
{
    /// <summary>The standard trap family (coldStart … egpNeighborLoss): 1.3.6.1.6.3.1.1.5.(generic+1).</summary>
    private static readonly Oid SnmpTraps = Oid.Parse("1.3.6.1.6.3.1.1.5");
    private static readonly Oid SnmpTrapAddress0 = Oid.Parse("1.3.6.1.6.3.18.1.3.0");
    private static readonly Oid SnmpTrapCommunity0 = Oid.Parse("1.3.6.1.6.3.18.1.4.0");
    private static readonly Oid SnmpTrapEnterprise0 = Oid.Parse("1.3.6.1.6.3.1.1.4.3.0");

    /// <summary>
    /// <b>What <c>snmpTrapCommunity.0</c> carries: the redaction, never the community</b> (M12). The community
    /// a trap arrived with is the credential the device is configured with, and it already travels on the
    /// message — <see cref="SnmpMessage.Community"/>, kept out of <c>ToString</c>, and from there the
    /// notification's <c>[Secret]</c> <c>Community</c>. A varbind is data: every view renders it, every exporter
    /// serialises it, the wire log prints it at trace. Carrying the string here as well put the secret back in
    /// clear past every guard on the property, so the varbind keeps RFC 3584's shape (present, an OCTET STRING,
    /// in its place) and says <c>***</c>, the SDK's one redaction.
    /// </summary>
    private static SnmpValue RedactedCommunity => SnmpValue.OctetString("***"u8.ToArray());   // fresh octets per trap: nothing shared to alias

    internal readonly record struct V1Fields(
        Oid Enterprise, IPAddress AgentAddr, int Generic, int Specific, uint Timestamp, IReadOnlyList<Varbind> Varbinds);

    /// <summary>SNMPv2 notification → v1 fields (RFC 3584 §3.2). The preamble becomes the header fields.</summary>
    internal static V1Fields ToV1(Pdu trap)
    {
        uint timestamp = 0;
        Oid trapOid = default;
        Oid? enterpriseOverride = null;
        var payload = new List<Varbind>();
        foreach (Varbind v in trap.Varbinds)
        {
            if (v.Oid.Equals(SnmpNotificationPreamble.SysUpTime0)) { timestamp = (uint)v.Value.AsUInt64(); continue; }
            if (v.Oid.Equals(SnmpNotificationPreamble.SnmpTrapOid0)) { trapOid = v.Value.AsOid(); continue; }
            if (v.Oid.Equals(SnmpTrapEnterprise0)) { enterpriseOverride = v.Value.AsOid(); continue; }   // §3.2(1): consumed, not forwarded
            payload.Add(v);
        }
        if (trapOid.Length == 0) throw new Asn.BerException("a v1 trap needs snmpTrapOID.0 in the notification preamble");

        // §3.2(1): a standard trap (…5.1 … …5.6) folds to generic-trap 0..5; enterprise is
        // snmpTrapEnterprise.0 when the sender supplied it, else the snmpTraps family itself.
        if (trapOid.Length == SnmpTraps.Length + 1 && trapOid.StartsWith(SnmpTraps) && trapOid[^1] is >= 1 and <= 6)
            return new V1Fields(enterpriseOverride ?? SnmpTraps, IPAddress.Any, (int)trapOid[^1] - 1, 0, timestamp, payload);

        // §3.2(2): enterprise-specific — specific-trap is the last sub-id; the next-to-last 0, when present,
        // was the padding §3.1 inserted and comes back off.
        Oid enterprise = trapOid.Length >= 2 && trapOid[^2] == 0 ? trapOid[..^2] : trapOid[..^1];
        return new V1Fields(enterpriseOverride ?? enterprise, IPAddress.Any, 6, (int)trapOid[^1], timestamp, payload);
    }

    /// <summary>v1 fields → the SNMPv2 notification shape (RFC 3584 §3.1), with the three appended
    /// bookkeeping varbinds (agent-addr, community, enterprise) so nothing the v1 header said is lost — the
    /// community's in its redacted form (see <see cref="RedactedCommunity"/>).</summary>
    internal static Pdu ToV2(in V1Fields fields)
    {
        Oid trapOid;
        if (fields.Generic is >= 0 and <= 5) trapOid = SnmpTraps.Append((uint)(fields.Generic + 1));   // §3.1(1)
        else trapOid = [.. fields.Enterprise.Arcs, 0u, (uint)fields.Specific];                          // §3.1(2): enterprise ‖ 0 ‖ specific

        var vars = new List<Varbind>(fields.Varbinds.Count + 5)
        {
            new(SnmpNotificationPreamble.SysUpTime0, SnmpValue.TimeTicks(fields.Timestamp)),
            new(SnmpNotificationPreamble.SnmpTrapOid0, SnmpValue.ObjectIdentifier(trapOid)),
        };
        vars.AddRange(fields.Varbinds);
        vars.Add(new Varbind(SnmpTrapAddress0, SnmpValue.IpAddress(fields.AgentAddr)));    // §3.1(4)
        vars.Add(new Varbind(SnmpTrapCommunity0, RedactedCommunity));                         // §3.1(4), redacted: see below
        vars.Add(new Varbind(SnmpTrapEnterprise0, SnmpValue.ObjectIdentifier(fields.Enterprise)));
        return new Pdu { Type = PduType.TrapV2, RequestId = 0, Varbinds = vars };
    }
}
