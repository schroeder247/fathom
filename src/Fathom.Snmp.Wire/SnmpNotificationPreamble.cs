// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0

namespace Fathom.Snmp;

/// <summary>
/// The two OIDs RFC 3416 §4.2.6 puts at the head of every SNMPv2 notification, defined once. They are wire
/// facts: the v1 translation below the model reads and writes them. So they live with the wire, which
/// cannot see the builder above it.
/// <para>
/// Internal, and named for what it holds. This was a public <c>Fathom.Snmp.SnmpNotifications</c> beside the
/// public <c>Fathom.SnmpNotifications</c>, so every reader's <c>using Fathom; using Fathom.Snmp;</c> made an
/// unqualified <c>SnmpNotifications.Trap</c> CS0104. The public face is that class, whose
/// <c>SysUpTime0</c>/<c>SnmpTrapOid0</c> are these.
/// </para>
/// </summary>
internal static class SnmpNotificationPreamble
{
    /// <summary><c>sysUpTime.0</c> — the first varbind of every SNMPv2 notification.</summary>
    internal static readonly Oid SysUpTime0 = Oid.Parse("1.3.6.1.2.1.1.3.0");

    /// <summary><c>snmpTrapOID.0</c> — the second varbind; its value is the notification's identity.</summary>
    internal static readonly Oid SnmpTrapOid0 = Oid.Parse("1.3.6.1.6.3.1.1.4.1.0");
}
