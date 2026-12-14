<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Troubleshooting Fathom

The troubleshooting guide lives on the documentation site, symptom first:

- [Troubleshoot](docfx/articles/how-to/troubleshoot.md) — timeouts and connectivity, SNMPv3 authentication
  failures, walks that behave oddly, notifications that do not arrive, configuration that does not bind,
  and how to reproduce a problem against a served fixture instead of the device.
- [Errors and exceptions](docfx/articles/reference/errors.md) — what throws, what to catch, and what is a
  value rather than an exception.
- [Diagnostics and log events](docfx/articles/reference/diagnostics.md) — every log event with its stable
  ID, and the five that mean something is quietly degraded.

Still stuck? Open an issue with the Fathom version, the SNMP version and security level, the exception type
and message, and — if you can — a `fathom get` / `snmpget` comparison against the same object. A packet
capture of one failing exchange resolves most protocol-level questions immediately.
