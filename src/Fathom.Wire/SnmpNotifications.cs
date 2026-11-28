// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom.Snmp;

/// <summary>
/// The two OIDs RFC 3416 puts at the head of every SNMPv2 notification. They are wire facts, so they live
/// with the wire — the fluent builder that used to share this class is composition and belongs above it.
/// </summary>
public static class SnmpNotifications
{
    /// <summary><c>sysUpTime.0</c> — the first varbind of every SNMPv2 notification.</summary>
    public static readonly Oid SysUpTime0 = Oid.Parse("1.3.6.1.2.1.1.3.0");

    /// <summary><c>snmpTrapOID.0</c> — the second varbind; its value is the notification's identity.</summary>
    public static readonly Oid SnmpTrapOid0 = Oid.Parse("1.3.6.1.6.3.1.1.4.1.0");
}
