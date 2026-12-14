<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Tour

The whole SDK in one run, on loopback: three agents served in this process (`core-1`, `core-2`, `edge-1` on
UDP 16161–16163), the environment `fathom.yaml` describes bound through `AddFathom`, and then the verbs in the
order the tutorial teaches them — the tree and its indexers, `Where` narrowing to a scope, one read across
every target, a walk grouped with async LINQ, a snapshot, a table, and `Observe` with the plan refined from
environment to scope to target to branch, ending with the cadence each leaf actually polled at.

Run it (about ten seconds; it prints `TOUR-DONE` at the end):

```text
dotnet run --project samples/Tour
```

How it starts — the tree the configuration describes:

```text
== The tree the configuration describes
dc-a  interval=5s  targets: core-1@127.0.0.1:16161, core-2@127.0.0.1:16162
dc-b  interval=(inherits)  targets: edge-1@127.0.0.1:16163

== Indexers: a scope is a collection of targets; a target is a node with branches
environment.Scopes["dc-a"]["core-1"] -> core-1 at 127.0.0.1:16161, branches: system, ifTable
```

How it ends — dc-a says five seconds, its `ifTable` branch says two, dc-b inherits the environment's ten, and
nine seconds of samples show each leaf keeping its own cadence:

```text
== Cadence per (scope, target, branch), measured from the samples' timestamps
dc-a  core-1  ifTable  5 ticks, every ~2.0s, first at +1.0s
dc-a  core-1  system   2 ticks, every ~5.0s, first at +1.0s
dc-a  core-2  ifTable  4 ticks, every ~2.0s, first at +2.0s
dc-a  core-2  system   2 ticks, every ~5.0s, first at +2.0s
dc-b  edge-1  system   1 ticks, one tick, first at +3.0s
```

The tutorial that draws on it is [Build a monitored environment](../../docfx/articles/tutorial/index.md).
