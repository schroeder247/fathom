<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Snippets: the documentation site's C#, compiled

Every C# example on the documentation site that is not a [Cookbook](../Cookbook) recipe is a `#region` here, and
the page's fence is that region word for word ([docs/DOCS-PLAN.md §4](../../docs/DOCS-PLAN.md)). `SnippetTests`
fails when a page and its region differ; `FATHOM_WRITE_SNIPPETS=1` re-renders the pages from the regions.

- One file per page, in the page's folder: `Concepts/Components.cs` is `docfx/articles/concepts/components.md`.
- One method per example. The method's parameters are what the page's Setup block or an earlier example
  defined; they stay outside the region, so the region is the usage alone.
- Region names start with the page's name (`components-channel`), so they stay unique across the repository.
- The files are `namespace Snippets.*`, outside `Fathom`, with the `using` lines a reader writes, so a region
  compiles here only if it compiles in a reader's program.
- The three fences on the site that are not regions, and why, are listed in DOCS-PLAN §4.
- `Program.cs` is the landing page's example, a whole program that serves its own device:

```bash
dotnet run --project samples/Snippets
```

```text
core-1
Fathom lab core router
```

The rest is built with the solution and never run; an output a page shows for it was taken from a run against
agents served on loopback.
