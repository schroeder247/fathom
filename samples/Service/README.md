<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Service

Fathom as a long-running service, in the shape .NET gives every one: the generic host, the configuration in
`appsettings.json`, secrets as files from `CREDENTIALS_DIRECTORY`, `AddSystemd()` for readiness, the
watchdog and journald levels on Linux, `AddWindowsService()` for the service control manager, and the
configuration's `Logging.Buffer` word holding the wire's trace in the host's log buffer until a poll fails.
`Fathom:AgentX` in the same configuration makes its agent the master snmpd's subagents register with (`Master`), or
serves a saved device into another master (`Subagents`) — [Extend an agent with AgentX](../../docfx/articles/how-to/agentx.md).

Run it by hand:

```text
dotnet run --project samples/Service
```

Run it for three seconds and stop (what the samples gate does):

```text
FATHOM_SERVICE_RUN_FOR=00:00:03 dotnet run --project samples/Service
```

Install it: `fathom.service` is the unit, with `Type=notify`, `WatchdogSec`, and a `LoadCredential=` that
drops the community where `AddKeyPerFile` reads it. The how-to is
[Run as a service](../../docfx/articles/how-to/run-as-a-service.md).

