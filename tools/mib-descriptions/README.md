<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
This README only; each MIB file beside it carries its own copyright and licence, unchanged.
-->
# MIB text for the built-in corpus's descriptions

The built-in corpus (`src/Fathom.Snmp.Core/Resources/mib-index.tsv`) gives every node a DESCRIPTION when that node comes
from one of these files. The files are copied unchanged from upstream. Each one is here because its licence permits
redistributing it and text taken from it. Two rules decide that, and they are checked by
`CorpusDescriptionTests` rather than trusted:

- **IETF Trust BSD.** The module's own text carries the IETF Trust's grant: "Redistribution and use in source and
  binary forms, with or without modification, is permitted…" (the Simplified BSD License, per the Trust's Legal
  Provisions, section 4.c).
- **net-snmp's own modules.** `NET-SNMP-*`, `UCD-*` and `LM-SENSORS-MIB`, under net-snmp's BSD-style licence
  (`COPYING` in net-snmp).

Modules that meet neither rule are **not** copied here, and their nodes in the corpus carry no description. That
includes IETF modules published before November 2008, whose terms permit copying verbatim but not modification,
IEEE's MIBs, and IANA's registries, whose published files do not carry the grant. The corpus's other columns
(names, OIDs, syntax, enumerations) are unaffected and stay as they are.

Regenerate the description column after changing these files with `FATHOM_WRITE_CORPUS=1` on the Core tests, and
review the diff.

| File | Upstream | Licence |
| --- | --- | --- |
| `ENTITY-MIB.txt` | [librenms@9ebc2813865d](https://github.com/librenms/librenms/blob/9ebc2813865d93d08b418fd91115b66e476a1d47/mibs/ENTITY-MIB) | IETF Trust BSD (in the module) |
| `IANA-ENTITY-MIB.txt` | [librenms@9ebc2813865d](https://github.com/librenms/librenms/blob/9ebc2813865d93d08b418fd91115b66e476a1d47/mibs/IANA-ENTITY-MIB) | IETF Trust BSD (in the module) |
| `IPV6-ICMP-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/IPV6-ICMP-MIB.txt) | IETF Trust BSD (in the module) |
| `IPV6-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/IPV6-MIB.txt) | IETF Trust BSD (in the module) |
| `IPV6-TCP-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/IPV6-TCP-MIB.txt) | IETF Trust BSD (in the module) |
| `IPV6-UDP-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/IPV6-UDP-MIB.txt) | IETF Trust BSD (in the module) |
| `OSPFV3-MIB.txt` | [librenms@9ebc2813865d](https://github.com/librenms/librenms/blob/9ebc2813865d93d08b418fd91115b66e476a1d47/mibs/OSPFV3-MIB) | IETF Trust BSD (in the module) |
| `SNMP-TLS-TM-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/SNMP-TLS-TM-MIB.txt) | IETF Trust BSD (in the module) |
| `SNMP-TSM-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/SNMP-TSM-MIB.txt) | IETF Trust BSD (in the module) |
| `SNMP-USM-HMAC-SHA2-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/SNMP-USM-HMAC-SHA2-MIB.txt) | IETF Trust BSD (in the module) |
| `UUID-TC-MIB.txt` | [librenms@9ebc2813865d](https://github.com/librenms/librenms/blob/9ebc2813865d93d08b418fd91115b66e476a1d47/mibs/UUID-TC-MIB) | IETF Trust BSD (in the module) |
| `VRRPV3-MIB.txt` | [librenms@9ebc2813865d](https://github.com/librenms/librenms/blob/9ebc2813865d93d08b418fd91115b66e476a1d47/mibs/VRRPV3-MIB) | IETF Trust BSD (in the module) |
| `LM-SENSORS-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/LM-SENSORS-MIB.txt) | net-snmp BSD-style |
| `NET-SNMP-AGENT-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/NET-SNMP-AGENT-MIB.txt) | net-snmp BSD-style |
| `NET-SNMP-EXAMPLES-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/NET-SNMP-EXAMPLES-MIB.txt) | net-snmp BSD-style |
| `NET-SNMP-EXTEND-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/NET-SNMP-EXTEND-MIB.txt) | net-snmp BSD-style |
| `NET-SNMP-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/NET-SNMP-MIB.txt) | net-snmp BSD-style |
| `NET-SNMP-PASS-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/NET-SNMP-PASS-MIB.txt) | net-snmp BSD-style |
| `NET-SNMP-TC.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/NET-SNMP-TC.txt) | net-snmp BSD-style |
| `NET-SNMP-VACM-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/NET-SNMP-VACM-MIB.txt) | net-snmp BSD-style |
| `UCD-DEMO-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/UCD-DEMO-MIB.txt) | net-snmp BSD-style |
| `UCD-DISKIO-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/UCD-DISKIO-MIB.txt) | net-snmp BSD-style |
| `UCD-DLMOD-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/UCD-DLMOD-MIB.txt) | net-snmp BSD-style |
| `UCD-IPFWACC-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/UCD-IPFWACC-MIB.txt) | net-snmp BSD-style |
| `UCD-SNMP-MIB.txt` | [net-snmp v5.9.4](https://github.com/net-snmp/net-snmp/blob/v5.9.4/mibs/UCD-SNMP-MIB.txt) | net-snmp BSD-style |
