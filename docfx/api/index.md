<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# API reference

Every public type in Fathom, generated from the XML documentation in the source. The doc comments are
build-enforced (`GenerateDocumentationFile` with warnings-as-errors), so a stale `<see cref>` after a rename
is a build failure rather than a broken link here.

| Package | What lives there |
| --- | --- |
| `Fathom.Snmp.Asn` | The zero-copy BER reader and writer everything else stands on. |
| `Fathom.Snmp.Wire` | The wire: OIDs, typed SMI values, varbinds, PDUs, the codec, USM and the target. |
| `Fathom.Snmp.Core` | The SDK: the MIB and its generated types, channels, the configuration and context, the environment, the data plane, agents, notifications, discovery. |
| `Fathom.Snmp.Templates` | Zabbix and Prometheus templates from a variable set or a configuration. |
| `Fathom.Snmp.Store` | The durable store of samples on EF Core. |
| `Fathom.Snmp.Analysis` | Spikes and change points over a measurement stream. |
| `Fathom.Snmp.Ldap` | The estate read out of an LDAP directory. |
| `Fathom.Snmp.AspNetCore` | The configuration, the tree and the plane as HTTP endpoints. |
| `Fathom.Snmp.PowerShell` | The binary module's cmdlets. |

Browse the namespaces in the table of contents.

Looking for how to *use* something rather than what it is? Start with the
[cookbook](../articles/cookbook.md) — every recipe there is a passing test.
