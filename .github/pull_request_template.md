<!-- Before opening: read docs/CONVENTIONS.md — it is the design contract for this repo. -->

## What & why



## What ran, and what did not

<!-- The command, the platform, and the passed, failed and skipped counts. Say "not run" for the rest. -->

## Conventions checklist (see [docs/CONVENTIONS.md](../docs/CONVENTIONS.md))

- [ ] Used a **built-in framework/primitive** where one exists (IAsyncEnumerable + async LINQ, PeriodicTimer, TimeProvider,
      BackgroundService, Channels, FrozenDictionary, keyed DI) — no reflexive hand-rolling.
- [ ] Designed **around the SNMP protocol** and expressed it in the **most native C#** (efficient wire + ergonomic API).
- [ ] Composed with **decorators over interfaces + DI** (`Add{Feature}`, `Func<T,T>` configure), not a bespoke framework.
- [ ] **Handlers on the channel** (out & in) and **consumers (`await foreach`, async LINQ) of the monitor or plane above** are kept distinct.
- [ ] SNMP vocabulary, **qualified type names**; what ships is named `Fathom.Snmp` (`Fathom.Snmp.*`, `fathom-snmp`), the namespace is `Fathom`.
- [ ] Tests added; the gate is green (`dotnet build Fathom.slnx -warnaserror && dotnet test --solution Fathom.slnx && dotnet format Fathom.slnx --verify-no-changes`).
