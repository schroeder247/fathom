Every release is on the [releases page](https://github.com/schroeder247/fathom/releases), and what changed in each is the
[changelog](https://github.com/schroeder247/fathom/blob/main/CHANGELOG.md). Alphas are marked as pre-releases, so name the tag when you download one.
How to install each form is [Install](https://schroeder247.github.io/fathom/articles/get-started/install.html) in the docs.

## What a release ships

| Form | Files |
| --- | --- |
| Windows | an MSI (x64, arm64) |
| macOS | a `.pkg` (Apple silicon, Intel) |
| Linux | deb, rpm and Arch packages (x64, arm64), and a `PKGBUILD` |
| Anywhere | a bundle with an install script (system-wide or per user), and the .NET tool `Fathom.Snmp.Cli` |
| Package managers | Homebrew, Scoop and winget manifests |
| Bare files | the module (`Fathom.Snmp-<version>.zip`), the self-contained CLI per platform (`fathom-snmp-<version>-<rid>.tar.gz`, `.zip` on Windows), the NuGet packages |
| Checksums | `SHA256SUMS.txt` over all of them |

Each installer puts in the `fathom` command, the PowerShell module and, if you ask, the SDK's NuGet packages as a
local package source. The installers are not signed yet, so SmartScreen and Gatekeeper warn the first time.

## The releases

| Release | Date | Notes |
| --- | --- | --- |
| [0.1.0-alpha.6](https://github.com/schroeder247/fathom/releases/tag/v0.1.0-alpha.6) | 2026-12-01 | the current alpha; it predates the installers and the `Fathom.Snmp` names (see below) |

Everything merged since is under *Unreleased* in the changelog and reaches you with the next alpha, or from source.

### 0.1.0-alpha.6

This alpha's files carry the old names: the module is `Fathom-<version>.zip`, the CLI is
`fathom-<version>-<rid>.tar.gz`, and the NuGet packages are `Fathom.Core` and the rest. Download them in a browser
from the [release page](https://github.com/schroeder247/fathom/releases/tag/v0.1.0-alpha.6), or with the GitHub CLI, which needs no sign-in for a public
repository:

```bash
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'Fathom-*.zip'                # the PowerShell module
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'fathom-*-linux-x64.tar.gz'   # or osx-arm64, osx-x64, linux-arm64, win-x64 (.zip)
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'SHA256SUMS.txt'
```

When you move on from it, remove its module: `Fathom` and the later `Fathom.Snmp` do not load in one session.
[Install](https://schroeder247.github.io/fathom/articles/get-started/install.html) has the command.

## Versioning

Fathom is versioned `0.1.0-alpha.N` until the public surface settles. An alpha can break anything, and no release
carries compatibility shims for an earlier one; the changelog's *Breaking changes* section says what moved.

## See also

[[FAQ]] · [[Roadmap]]
