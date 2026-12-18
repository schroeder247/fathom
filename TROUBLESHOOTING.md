<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Troubleshooting Fathom

The troubleshooting guide lives on the documentation site, symptom first:

- [Troubleshoot](https://schroeder247.github.io/fathom/articles/how-to/troubleshoot.html) — timeouts and connectivity, SNMPv3 authentication
  failures, walks that behave oddly, notifications that do not arrive, configuration that does not bind,
  and how to reproduce a problem against a served fixture instead of the device.
- [Errors and exceptions](https://schroeder247.github.io/fathom/articles/reference/errors.html) — what throws, what to catch, and what is a
  value rather than an exception.
- [Diagnostics and log events](https://schroeder247.github.io/fathom/articles/reference/diagnostics.html) — every log event with its stable
  ID, and the five that mean something is quietly degraded.

The wiki's [FAQ](https://github.com/schroeder247/fathom/wiki/FAQ) has the quick answers. Still stuck? Open an issue with the Fathom version, the SNMP version and security level, the exception type
and message, and — if you can — a `fathom get` / `snmpget` comparison against the same object. A packet
capture of one failing exchange resolves most protocol-level questions immediately.
