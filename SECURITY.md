<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Security policy

## Supported versions

Fathom is in alpha. Only the **latest alpha release** receives security fixes; a fix ships as the next alpha,
not as a patch to an older one.

| Version | Supported |
| --- | --- |
| the latest `0.1.0-alpha.N` on [Releases](https://github.com/schroeder247/fathom/releases) | yes |
| any earlier alpha | no — upgrade to the latest |

## Reporting a vulnerability

**Do not report a vulnerability in a public issue, discussion or pull request.**

Report it privately through GitHub: on the repository's **Security** tab choose
**[Report a vulnerability](https://github.com/schroeder247/fathom/security/advisories/new)**. That opens a private
security advisory visible only to you and the maintainers.

Please include:

- the Fathom version (`Get-Module -Name Fathom.Snmp`, `fathom --version`, or the package version) and your OS;
- the face affected — SDK, PowerShell module or CLI — and the SNMP version (v1, v2c, v3) involved;
- what an attacker can do, and from where (for example: an unauthenticated datagram to an agent, a crafted
  reply to a manager, a configuration file);
- the smallest reproduction you can give — ideally against an agent served on loopback (`samples/Lab`) — and,
  for a parser issue, the offending bytes as hex or a file.

**Never include real secrets**: community strings, USM passphrases, keys, or device addresses and names from
your network. Replace them with placeholders.

## What to expect

Fathom is maintained on a best-effort basis and provided as is, without warranty (see [LICENSE](LICENSE)). We
aim to acknowledge a report within a week, agree on its severity with you, and publish a fix in the next alpha
together with an advisory that credits you unless you prefer otherwise. There is no bug bounty.
