[CONTRIBUTING.md](https://github.com/schroeder247/fathom/blob/main/CONTRIBUTING.md) is the full guide: prerequisites, the dev container, the gate, where a test
belongs, releasing and pull requests. This page is the orientation around it.

## Before you start

- For anything larger than a bug fix, open an [issue](https://github.com/schroeder247/fathom/issues/new/choose) first and say what you want to change
  and why. Fathom is an alpha, and a design talk saves a rewrite.
- Read [[Design Conventions]]: investigate what .NET already provides before writing a mechanism, design around
  the protocol, compose with decorators and DI, and use the RFCs' words.
- Security problems never go in an issue; see [SECURITY.md](https://github.com/schroeder247/fathom/blob/main/SECURITY.md).

## The gate

Every commit keeps this green, as CI does:

```bash
dotnet build Fathom.slnx -warnaserror && dotnet test --solution Fathom.slnx && dotnet format Fathom.slnx --verify-no-changes
```

You need the .NET 11 SDK that `global.json` pins, the .NET 10 runtime beside it, and PowerShell 7.6+, or open the
repository in its dev container. The suite runs against agents Fathom serves on loopback, so no hardware is needed.

## Where things live

| Folder | Holds |
| --- | --- |
| [`src/`](https://github.com/schroeder247/fathom/tree/main/src) | one project per package; [[Architecture]] maps them |
| [`tests/`](https://github.com/schroeder247/fathom/tree/main/tests) | one test project per package; the lab suite in `Fathom.Snmp.Integration.Tests` |
| [`samples/`](https://github.com/schroeder247/fathom/tree/main/samples) | `Lab` (two switches on loopback), `Tour`, `Cookbook`, `Configured`, `Service`, and `Snippets`, the docs' C# |
| [`docfx/`](https://github.com/schroeder247/fathom/tree/main/docfx) | the docs site |
| [`wiki/`](https://github.com/schroeder247/fathom/tree/main/wiki) | this wiki |
| [`docs/`](https://github.com/schroeder247/fathom/tree/main/docs) | the design contract and generated ledgers: conventions, features, coverage, RFC conformance, event IDs |
| [`installer/`](https://github.com/schroeder247/fathom/tree/main/installer) | the MSI, pkg, deb, rpm, Arch and package-manager definitions |

## Three homes for documentation

Each place does what it is best at, with the same words, the same mark and the same links between them.

| Home | Is for | Lives in |
| --- | --- | --- |
| **README** | the front door: what Fathom is, a quickstart, its components, where to go | `README.md` |
| **Docs** ([site](https://schroeder247.github.io/fathom/)) | the learning path: quickstarts, the tutorial, concepts, how-to guides, the PowerShell path, the cookbook, and the reference, every example compiled or run | `docfx/` |
| **Wiki** | the project around the code: FAQ, glossary, coming from Net-SNMP, releases, architecture, roadmap, contributing | `wiki/` |

A page that teaches someone to use Fathom goes in the docs. A page about the project, or a quick answer that points
into the docs, goes in the wiki. Neither repeats the other: one links to the other.

### How the docs stay true

Examples on the docs site are not typed by hand. A C# fence is a `#region` of a program under `samples/` that
`SnippetTests` holds word for word; a YAML fence paired with C# is bound and compared by `ConfigurationPairTests`; a
PowerShell page is run against the lab by `DocumentationExampleTests`, and its output blocks are what the run printed.
CONTRIBUTING.md's *Documentation* section has the commands that render them.

### Editing the wiki

The wiki is written in this repository, under `wiki/`, and published to the GitHub wiki when a change merges to
`main`. So a wiki page goes through a pull request like code, and an edit made in the GitHub wiki's own editor is
overwritten by the next publish. Name a page with hyphens (`Coming-from-Net-SNMP.md`) and link it as
`[[Coming from Net-SNMP]]`. `_Sidebar.md` is the navigation and `_Footer.md` the links on every page.

## See also

[[Design Conventions]] · [[Architecture]] · [[Roadmap]]
