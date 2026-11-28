# The documentation site

DocFX. The articles are hand-written; the API reference is generated from the XML doc comments in the
source; every non-trivial C# example is a `#region` of a **real test file**, copied into the page and
checked against it. The binding contract for all of it — site map, vocabulary, page rules, snippet rule —
is `docs/DOCS-PLAN.md` in the repository. Read that before adding or moving a page; this file is
about building the site.

## Build it

```bash
dotnet tool install --global docfx --version 2.78.5    # the version .github/workflows/docs.yml pins
export PATH="$PATH:$HOME/.dotnet/tools"

dotnet build ../src/Fathom.Mib.Generator/Fathom.Mib.Generator.csproj -c Release   # docfx resolves the generator from here
docfx metadata docfx.json     # API reference ← XML docs
docfx build    docfx.json     # the site      → docfx/_site
docfx serve    _site          # http://localhost:8080
```

Or all of it in one script from the repository root — `tools/build-docs.ps1` (PowerShell 7) builds the
assemblies and the generator, compiles the cmdlet help, syncs the generated reference pages, then runs
`docfx metadata` and `docfx build`; `-Check` is what CI runs (a stale help file, a stale synced page or any
DocFX warning fails it) and `-Serve` previews.

Both `docfx/api/*.yml` and `docfx/_site/` are generated and git-ignored.

## Layout

```text
docfx/
  index.md                  the landing page: what Fathom is, one short example, where to go
  toc.yml                   top-level navigation (Articles · PowerShell · API reference)
  api/                      GENERATED — do not edit
  articles/
    toc.yml                 THE MAP — every article is listed here, and only written ones
    overview.md             the three surfaces (SDK / PowerShell / CLI), the packages, the vocabulary table
    get-started/            install · quickstart: C# · quickstart: PowerShell · quickstart: the CLI
    tutorial/               "Build a monitored environment": index + steps 01–09 over ONE running example
    concepts/               the model · the MIB provider and names · channels and decorators ·
                            how monitoring works · composition · security
    how-to/                 one task per page, no theory, links to the concept; cli.md is the CLI reference
    powershell/             the numbered learning path, 00 (a lab agent) to 09 (configuration files)
    reference/              the fluent surface · the feature catalog · the configuration file · errors ·
                            diagnostics · roadmap · pages GENERATED from docs/*.md (architecture,
                            conventions, coverage, RFC conformance)
    cookbook.md             recipes, first rungs first, every one a usage-only snippet
  powershell/               platyPS cmdlet pages: one per cmdlet, Fathom.md (the module), about_Fathom.md
```

`articles/reference/architecture.md`, `conventions.md`, `coverage.md` and `rfc-conformance.md` are
generated from the design documents in `docs/`. Edit the originals, then:

```bash
python3 tools/sync-docs.py            # regenerate, rewriting cross-links for the site
python3 tools/sync-docs.py --check    # what CI asks: do the pages match their sources?
```

Editing a copy instead is the mistake this guards, and `tests/Fathom.Docs.Tests` fails if a passage does
not survive the copy.

## The rule this site is built on

**An example is the usage, not the test.** Every non-trivial C# example lives as a `#region` inside a test
method, and the region holds only what a caller would write — the arrange and the assert stay outside it,
and what the example prints is a `// prints:` comment the test asserts against:

```csharp
[Fact]
public async Task Read_one_value()
{
    using SnmpAgentHost agent = data.Serve();                 // arrange, outside the region: data is the fixture's SnmpVariableSet
    var target = new SnmpTarget { EndPoint = agent.EndPoint, Community = "public" };

    #region read-one-value
    ISnmpChannel channel = factory.Create(target);
    Varbind name = await channel.GetAsync(Oid.Parse("1.3.6.1.2.1.1.5.0"));
    Console.WriteLine(name.Value.As<string>());               // prints: lab-router
    #endregion

    Assert.Contains("lab-router", name.Value.As<string>());   // assert, outside the region
}
```

The page includes it in the short DocFX form:

```markdown
[!code-csharp[](../../tests/Fathom.Mib.Tests/Tutorial/Step01_ReadOneValue.cs#read-one-value)]
```

and `tools/expand-snippets.py` expands that, in place, into an ordinary `csharp` fence holding the region's
body between `<!-- snippet: … -->` / `<!-- endsnippet -->` markers naming the source. The expanded form is
what ships, because DocFX is the only renderer that understands the short one: github.com shows the
`[!code-…]` line as literal text, and a plain fence renders everywhere.

The copy is what makes rot possible, so it is what gets checked. `tests/Fathom.Docs.Tests` requires every
snippet to resolve to a file with that exact `#region` **and to still match the code inside it**
(`Every_included_code_region_exists_in_the_source_it_names`), and rejects a region that carries test
scaffolding — `[Fact]`, `Assert.`, a method signature, `_rig`, `TestRig` — as an example
(`A_snippet_is_usage_not_a_test`). `python3 tools/expand-snippets.py --check` says the first of those from
the command line. Both run without DocFX, so CI does not need the tool.

Region names are kebab-case and unique across the repository. Tutorial steps live in
`tests/Fathom.Mib.Tests/Tutorial/StepNN_*.cs`, one class per step, regions named `tutorial-NN-*`;
quickstarts in `QuickstartTests.cs`; recipes keep their files. Setup a page's Setup block covers
(`factory`, `mib`, `target`) stays outside the region; a test-only helper (`Str(...)`, `Rig(...)`,
`_rig.Target(...)`) never appears inside one — hoist it above the region into a named variable.

When you add an example:

1. Write the test first, with the usage in a `#region <kebab-name>` and the arrange/assert around it.
2. Include the region from the page in the short form, and run `python3 tools/expand-snippets.py`.
3. Follow the example with its output in a ```` ```text ```` fence, or a `// prints:` comment in the region.
4. Run `dotnet test tests/Fathom.Docs.Tests` before you push.

## What else the tests check

The same suite fails on: a page under `articles/` that `articles/toc.yml` does not list
(`Every_written_article_is_in_the_table_of_contents`); a TOC entry with no page behind it
(`Every_article_the_table_of_contents_promises_is_written`); a relative link to nothing; a YAML example in
flow style (`- { name: … }` — write the block style `Export-SnmpTemplate` emits); a hand-written C# sample
naming a member, type or property Fathom does not have, or calling an endpoint a `device` (the API says
*target*); a diagnostics table missing an event ID the source declares; a cookbook recipe missing from the
cookbook index; and a `{{ Fill … }}` marker left in cmdlet help.

## Is anything undocumented?

```bash
python3 tools/docs-audit.py           # public types and entry verbs no article names
python3 tools/coverage-audit.py       # public members no test mentions
```

`docs-audit.py` is the documentation sibling of the coverage audit. It reads the compiler's own doc XML —
so the list is the API's, not a hand-kept one — and reports what no article reaches, plus the types a caller
never names, with a reason for each. `articles/reference/feature-catalog.md` is the completeness ledger:
every public entry verb and every cmdlet appears in it with the page that teaches it. Adding a public type
with no article is how a feature becomes invisible; this is how you find out.
