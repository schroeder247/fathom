<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# MIBs for the lab's snmp_exporter check

The snmp_exporter generator resolves what it walks through net-snmp's MIB parser, so it needs the text of
every MIB a module names. These are the six IF-MIB needs, copied unchanged from net-snmp's own distribution
at the tag `v5.9.4` (`https://github.com/net-snmp/net-snmp/tree/v5.9.4/mibs`).

net-snmp carries them without their RFCs' notices (SNMPv2-MIB keeps a one-line reference to RFC 3418), so
`REUSE.toml` states each one's terms: IF-MIB (RFC 2863), SNMPv2-MIB (RFC 3418), SNMPv2-SMI (RFC 2578),
SNMPv2-TC (RFC 2579) and SNMPv2-CONF (RFC 2580) come from RFCs published before November 2008 and are under
the Internet Society's Full Copyright Statement (`LICENSES/LicenseRef-ISOC-Full-Copyright-Statement.txt`),
which permits copying them for implementing the standard, not the IETF Trust's BSD grant; IANAifType-MIB is
IANA's registry, which IANA publishes under CC0 1.0 (<https://www.iana.org/help/licensing-terms>).

The lab mounts this folder read-only into the generator container (the `snmp-generator` service in compose.yaml). Nothing in the SDK reads it.
