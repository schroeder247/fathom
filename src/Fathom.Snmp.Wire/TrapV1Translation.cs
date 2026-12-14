// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
    private static SnmpValue RedactedCommunity => SnmpValue.OctetString("***");   // fresh octets per trap: nothing shared to alias

    internal readonly record struct V1Fields(
        Oid Enterprise, IPAddress AgentAddr, int Generic, int Specific, uint Timestamp, IReadOnlyList<Varbind> Varbinds);

    /// <summary>SNMPv2 notification → v1 fields (RFC 3584 §3.2). The preamble becomes the header fields.</summary>
    /// <exception cref="SnmpProtocolException">
    /// A binding is a Counter64, which RFC 1157 has no type for: §3.2 (6) says such a notification "cannot be
    /// sent using SNMPv1", so it is refused here, before a byte of it is written.
    /// </exception>
    internal static V1Fields ToV1(Pdu trap)
    {
        uint timestamp = 0;
        Oid trapOid = default;
        Oid? enterpriseOverride = null;
        IPAddress agentAddr = IPAddress.Any;
        var payload = new List<Varbind>();
        foreach (Varbind v in trap.Varbinds)
        {
            // §3.2 (6): "the translation to SNMPv1 notification parameters cannot be performed". Leaving the
            // binding out would send a different notification than was raised, and sending it would put tag
            // 0x46 in a version 1 message, which its receiver cannot decode; the sender is told instead.
            if (v.Value.Type == SmiType.Counter64)
                throw new SnmpProtocolException(
                    $"{v.Oid} is a Counter64, which SNMPv1 has no type for: a notification carrying one cannot be sent as a v1 trap (RFC 3584 §3.2 (6)). Send it at v2c or v3.");
            if (v.Oid.Equals(SnmpNotificationPreamble.SysUpTime0)) { timestamp = (uint)v.Value.AsUInt64(); continue; }
            if (v.Oid.Equals(SnmpNotificationPreamble.SnmpTrapOid0)) { trapOid = v.Value.AsOid(); continue; }
            if (v.Oid.Equals(SnmpTrapEnterprise0)) { enterpriseOverride = v.Value.AsOid(); continue; }   // §3.2(1): consumed, not forwarded
            // §3.2 (2): agent-addr is the address of the entity the notification began in. The v2 shape
            // carries that as snmpTrapAddress.0 -- put there by §3.1 (4) when a v1 trap was received, by a
            // forwarder that knows the origin, or by the originator naming itself (see Originating) -- and
            // it moves to the header, as the enterprise does. Anything else under that name is only a binding.
            if (v.Oid.Equals(SnmpTrapAddress0) && v.Value is { Type: SmiType.IpAddress } named && named.AsBytes().Length == 4)
            {
                agentAddr = new IPAddress(named.AsBytes());
                continue;
            }

            payload.Add(v);
        }
        if (trapOid.Length == 0) throw new Asn.BerException("a v1 trap needs snmpTrapOID.0 in the notification preamble");

        // §3.2(1): a standard trap (…5.1 … …5.6) folds to generic-trap 0..5; enterprise is
        // snmpTrapEnterprise.0 when the sender supplied it, else the snmpTraps family itself.
        if (trapOid.Length == SnmpTraps.Length + 1 && trapOid.StartsWith(SnmpTraps) && trapOid[^1] is >= 1 and <= 6)
            return new V1Fields(enterpriseOverride ?? SnmpTraps, agentAddr, (int)trapOid[^1] - 1, 0, timestamp, payload);

        // §3.2(2): enterprise-specific — specific-trap is the last sub-id; the next-to-last 0, when present,
        // was the padding §3.1 inserted and comes back off.
        Oid enterprise = trapOid.Length >= 2 && trapOid[^2] == 0 ? trapOid[..^2] : trapOid[..^1];
        return new V1Fields(enterpriseOverride ?? enterprise, agentAddr, 6, (int)trapOid[^1], timestamp, payload);
    }

    /// <summary>
    /// <b>A notification as its originator sends it at version 1: naming the originator.</b> RFC 3584 §3.2 (2):
    /// translated "within a notification originator application" and sent over IP, the agent-addr "SHALL be
    /// set to the IP address of the SNMP entity in which the notification originator resides". The address is
    /// said in the v2 shape's own word for it, <c>snmpTrapAddress.0</c>, which <see cref="ToV1"/> then reads —
    /// so the model still speaks one shape, and a notification that already names an address (a trap being
    /// forwarded names where it began) keeps the one it has.
    /// </summary>
    /// <param name="trap">The notification, in the SNMPv2 shape.</param>
    /// <param name="originator">
    /// The sending entity's own address. Only an IPv4 address can be an agent-addr; for any other, and for
    /// the unspecified address, the notification is left as it is and the header says 0.0.0.0 — §3.2 (2)'s
    /// answer for a notification "sent over some other transport".
    /// </param>
    internal static Pdu Originating(Pdu trap, IPAddress originator)
    {
        if (originator.IsIPv4MappedToIPv6) originator = originator.MapToIPv4();
        if (originator.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || originator.Equals(IPAddress.Any)) return trap;
        foreach (Varbind v in trap.Varbinds)
            if (v.Oid.Equals(SnmpTrapAddress0)) return trap;

        return trap with { Varbinds = [.. trap.Varbinds, new Varbind(SnmpTrapAddress0, SnmpValue.IpAddress(originator))] };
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
