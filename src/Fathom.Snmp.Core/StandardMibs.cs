// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Mibs;

// The standard modules a network is described in, as types. Each line is the whole declaration; the build
// fills the class from the corpus the SDK ships (see MibModuleAttribute). A consumer types a vendor module the
// same way, from a .mib file given to its own compiler.

/// <summary>SNMPv2-MIB (RFC 3418): the <c>system</c> group, <c>sysORTable</c> — what a device says it is and implements.</summary>
[MibModule("SNMPv2-MIB")]
public static partial class SnmpV2Mib;

/// <summary>IF-MIB (RFC 2863): interfaces, their counters, <c>ifXTable</c>, <c>ifStackTable</c>.</summary>
[MibModule("IF-MIB")]
public static partial class IfMib;

/// <summary>IP-MIB (RFC 4293): addresses, the neighbour cache (<c>ipNetToPhysicalTable</c>), IP counters.</summary>
[MibModule("IP-MIB")]
public static partial class IpMib;

/// <summary>LLDP-MIB (IEEE 802.1AB): who is on each port, and how they are reached.</summary>
[MibModule("LLDP-MIB")]
public static partial class LldpMib;

/// <summary>BRIDGE-MIB (RFC 4188): bridge ports and the forwarding database — which MAC was learned where.</summary>
[MibModule("BRIDGE-MIB")]
public static partial class BridgeMib;

/// <summary>ENTITY-MIB (RFC 6933): chassis, modules, ports — what a device is made of, and which port is which interface.</summary>
[MibModule("ENTITY-MIB")]
public static partial class EntityMib;

/// <summary>HOST-RESOURCES-MIB (RFC 2790): storage, processors, running software.</summary>
[MibModule("HOST-RESOURCES-MIB")]
public static partial class HostResourcesMib;
