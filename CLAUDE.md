<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Fathom — instructions for AI agents

## ⚠️ Read the conventions first — every time

**The root philosophy for all C# work in this repository is [`design/PHILOSOPHY-APPLIED.md`](design/PHILOSOPHY-APPLIED.md)**
(the maintainer's general C# design philosophy, applied to Fathom)
— shape the BCL and native .NET so well, and mate it to the problem so closely, that all functionality
falls out of code design; a hand-roll means back to the drawing board (prove it is not in C#, .NET, or a
Microsoft NuGet package); native interfaces implemented all the way down; full logging, designed error
handling, and TDD always. [`docs/CONVENTIONS.md`](docs/CONVENTIONS.md) and [`docs/PHILOSOPHY.md`](docs/PHILOSOPHY.md)
below are those principles made concrete for this SDK; consult PHILOSOPHY-APPLIED §7 before re-opening a decision it records.
`design/` holds the maintainers' internal notes (decision log, proposals, reviews): read them, cite them in code
comments if needed, but never link them from the README, `docfx/` or `docs/`, which are public user documentation.

**Before writing or changing any code, read [`docs/CONVENTIONS.md`](docs/CONVENTIONS.md) and follow it.**
**Before reviewing or designing, run the five audits in [`docs/PHILOSOPHY.md`](docs/PHILOSOPHY.md)** —
Collection (everything is its collection), Native (the language already wrote it), Census (if every
caller must say it, the API should know it), Vocabulary (verbs mean what the BCL promises), Flow
(the thing IS the stream; composition over new abstractions).
It is the binding design contract for this repository. Do not invent a new shape for something the
conventions already cover; if a feature genuinely can't be expressed that way, say so and ask before
diverging.

**Before writing or moving any documentation page, read [`design/DOCS-PLAN.md`](design/DOCS-PLAN.md)** — the
binding contract for every page under `docfx/` and for the README: site map, vocabulary, page rules, snippet rule.

The rules that most often get violated, in short (the doc is authoritative):

1. **Investigate the language/framework first — hand-rolling is the last resort** (CONVENTIONS §0a).
   Reach for `IAsyncEnumerable<T>` + the BCL's async LINQ (no Rx in the library), `PeriodicTimer`,
   `TimeProvider`, `BackgroundService`, `System.Threading.Channels`, `FrozenDictionary`, keyed DI — not a
   bespoke version. If you must hand-roll, make it a *minimal adapter over the built-in interface* and document why.
2. **Design around the SNMP protocol, express it in the most native C#** (§0) — batch into one PDU,
   GETBULK for tables, one shared UDP substrate, poll only what's due. Efficiency and ergonomics are one goal.
3. **Compose with decorators over interfaces + fluent extensions, not pipeline frameworks** (§1).
4. **Everything is DI-composable**, `Add{Feature}` extensions in the library's own root namespace,
   `Func<T,T>` configure delegates, resolve at composition (§2).
5. **Handlers live on the channel and bubble up from the base (out & in); reactions are LINQ over the
   stream above (`await foreach` on a node's `Observe(plan)` monitor or on the `FathomDataPlane`)** — they are
   different things (§ "Handlers vs. events").
6. **Names: SNMP vocabulary, qualified type names; `Snmp` qualifies what SNMP defines, `Fathom` the rest** — the wire
   pair is `Varbind`; an instance with host is an `SnmpVariable*` (RFC 3416 §2.1); the tree, the plane, policies,
   sinks, rules and the server are `Fathom*`; assembly = root namespace (§6).

## Workflow

- Match the surrounding code's style; keep the four-layer test discipline; run the full test suite
  (`dotnet build Fathom.slnx -warnaserror && dotnet test --solution Fathom.slnx`, on the .NET 11 SDK that
  `global.json` pins with the .NET 10 runtime beside it — the libraries target the latest LTS and STS, so their tests
  run on both; Microsoft.Testing.Platform mode, every project pinning its own case count) and keep it
  green before committing. `dotnet format Fathom.slnx --verify-no-changes` is a CI gate too.
- The public surface of every package is written down in its `PublicAPI.Unshipped.txt`, and the build fails on a public
  member the list does not name (RS0016) or a listed one that is gone (RS0017). After a deliberate change, write the
  lists with `dotnet format analyzers src/<Package>/<Package>.csproj --diagnostics RS0016 RS0017` (a member a source
  generator writes is added by hand, from the build's own message) and review the `.txt` diff as the API change.
- Commit/push only when asked. Branch off `main` first if you're on it.
- The living project notes live in the agent's own memory; this file is the repo-local contract.
