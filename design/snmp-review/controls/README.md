<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Security regression report for the Fathom SDK

**Commit [3a66ad5](https://github.com/schroeder247/fathom/commit/3a66ad58047d8b1f0395e5769a6a064d0148592a)** on `codex/snmp-standards-review`. The build used a Git archive of this commit.

## What the results establish

**1,454 passed, 0 failed and 0 skipped** across all 20 test projects and 38 framework-specific test modules. There were 767 passes on .NET 10 and 687 on .NET 11. Of the passes, 992 came from control-related groups and 462 from supporting behavior. All 70 selected classes and 11 additional methods ran on the frameworks that each project targets.

The selection draws from the regular .NET suite and includes [secret handling, access rules and SNMP transport behavior](https://github.com/schroeder247/fathom/blob/3a66ad58047d8b1f0395e5769a6a064d0148592a/docfx/articles/concepts/security.md). These counts overlap the [full solution run](https://github.com/schroeder247/fathom/pull/125). They do not establish that every path is secure. The run did not include a Daybreak scan, penetration testing or a dependency advisory review.

## Results by behavior

Each passed test case counts once per target framework. The first table covers checks related to security controls. Some classes also exercise ordinary operations such as reads, writes and notifications. The second table records supporting functional checks separately. The [case counts](checks.csv) identify every selected class and individual method.

### Control-related checks

| Area | Representative behavior | .NET 10 passed | .NET 11 passed | Failed | Skipped |
|---|---|---:|---:|---:|---:|
| Access control | VACM selection and exclusions for reads and notifications, plus AgentX access policy | 52 | 52 | 0 | 0 |
| Secrets and redaction | Host configuration, encrypted settings, log redaction, registration and retention of references | 93 | 93 | 0 | 0 |
| Secret providers | Disposable Linux secret service, loopback AWS and Vault test services and an Azure mock | 48 | 48 | 0 | 0 |
| Shell interfaces | Secret handling, display, export, logging, module dependency and v3 command behavior | 80 | — | 0 | 0 |
| Application and export interfaces | HTTP configuration and endpoint behavior, template output and translation rules | 48 | 48 | 0 | 0 |
| SNMPv3 and engine state | USM and hash conformance vectors, v3 codec behavior, user stores, engine identity and processing order | 128 | 128 | 0 | 0 |
| TLS and DTLS | Transport certificate mapping, connection and notification behavior and counters | 44 | 44 | 0 | 0 |
| MIB loading and generation | Compiled module provenance, reload, diagnostics and generated types | 43 | 43 | 0 | 0 |
| **Subtotal** | **992 passed** | 536 | 456 | 0 | 0 |

### Supporting checks

| Area | Representative behavior | .NET 10 passed | .NET 11 passed | Failed | Skipped |
|---|---|---:|---:|---:|---:|
| Message bounds and encoding | OID limits, ASN.1 interoperability, reply and notification size budgets | 41 | 41 | 0 | 0 |
| SET and AgentX integrity | SET validation and publication, AgentX staging and registration | 35 | 35 | 0 | 0 |
| Configuration and lifecycle | Binding, generated configuration metadata, target routing, selection and host ownership | 96 | 96 | 0 | 0 |
| Persistence and data processing | Store configuration and history, calculations, aggregate consistency and anomaly reporting | 53 | 53 | 0 | 0 |
| Loopback integration | In-process twin contract including authenticated reads and polling | 6 | 6 | 0 | 0 |
| **Subtotal** | **462 passed** | 231 | 231 | 0 | 0 |

## What ran

- A rootless Linux Podman build compiled all 49 projects in `Fathom.slnx` in Release with warnings as errors. The build had zero warnings and errors. The build container had network access for package restore. The restore excluded advisory auditing for this run only.
- A fresh unprivileged container ran the test assemblies with external networking disabled, all Linux capabilities dropped and privilege escalation disabled. The fixtures used loopback, a disposable Linux keyring, simulated AWS and HashiCorp endpoints, and an Azure HTTP handler. No live cloud vaults, production credentials or external devices were used.
- SDK 11.0.101 ran the selected tests on .NET 10.0.16 and 11.0.1. CLI and PowerShell target .NET 10 only. The container included PowerShell 7.7.1.
- Five analyzer checks could not start their assertions on the first .NET 10 run because Roslyn needed a reference package absent from the offline cache. After staging `Microsoft.NETCore.App.Ref` 8.0.0, all seven configuration generator cases passed offline. The totals and coverage include only the replacement run for this module. No product code or test expectations changed.
- The runner used Microsoft.Testing.Platform filters. Each test process required at least as many cases as requested selectors. A separate check matched every selector against its TRX results, including theory rows. Each run used a dedicated results folder. The results checker rejected the original incomplete run and accepted all 148 combinations of selection and framework after the rerun.

## Execution evidence across product projects

The 41 Cobertura reports recorded execution in **260 of 332 tracked product C# files** across **22 of 22 source projects**. Of 27,356 distinct product source lines with coverage records, **16,762 had at least one hit**. The counts combine tracked source paths and line numbers with positive hits across all the reports. Each path and line pair counts once. Files without line records, other languages and generated sources outside the tracked file set do not contribute to the executed-line count.

A file counts as reached if the runtime reported at least one executed line. A file may contain declarations only, generated code or code for another operating system. A project can also execute at build time outside the test process. Counts describe which code ran, without implying that a particular behavior was asserted on every line.

| Project under `src/Fathom.Snmp.*` | Tracked C# files | Files with line records | Files reached | Lines reached |
|---|---:|---:|---:|---:|
| AgentX | 15 | 14 | 14 | 1320 |
| Analysis | 1 | 1 | 1 | 36 |
| Asn | 4 | 4 | 4 | 172 |
| AspNetCore | 1 | 1 | 1 | 157 |
| Cli | 17 | 17 | 12 | 1136 |
| Compute | 4 | 3 | 3 | 45 |
| Configuration | 4 | 4 | 4 | 268 |
| Configuration.Generator | 2 | 2 | 2 | 221 |
| Core | 107 | 98 | 79 | 4214 |
| Dtls | 6 | 6 | 6 | 351 |
| Environment | 45 | 45 | 30 | 1865 |
| Hosting | 47 | 44 | 41 | 2293 |
| Mib.Generator | 4 | 4 | 4 | 827 |
| Mib.Runtime | 1 | 1 | 1 | 225 |
| PowerShell | 25 | 25 | 17 | 877 |
| Secrets.Aws | 1 | 1 | 1 | 28 |
| Secrets.AzureKeyVault | 1 | 1 | 1 | 7 |
| Secrets.HashiCorpVault | 1 | 1 | 1 | 47 |
| Secrets.System | 5 | 5 | 3 | 165 |
| Store | 3 | 3 | 3 | 107 |
| Templates | 5 | 5 | 5 | 720 |
| Wire | 33 | 31 | 27 | 1681 |
| **All projects** | 332 | 316 | 260 | 16762 |

### Repeating the checks with the committed scripts

On [745848e](https://github.com/schroeder247/fathom/commit/745848ed4ed8754129de6d422b63c2f2b0424950),
both framework runs passed on the first attempt with the analyzer fixture staged. All 148
class or method selections across the two runtimes matched the baseline, with **1,454 passes,
zero failures and zero skips**. The checker also rejected missing and duplicate reports,
reduced counts, a failed case and a skipped case in separate control runs.

The rerun reached the same 260 files and 16,769 of the 27,356 lines with records. Compared
with the table above, AgentX reached four fewer lines and Core reached eleven more. The table
preserves the original measurement. The test counts are the regression baseline. Coverage
describes what executed during each run.

## Limits and reproduction

This Linux run excludes Windows DPAPI, macOS Keychain, external lab services and deployment environments. It does not exercise every production path. The selection omitted shell installers, packaging scripts, CI workflows and the two standalone smoke projects.

### Prepare the build

Use a disposable checkout of the branch containing these scripts. The measurement above is
pinned to the product revision that was tested. Install the [Linux prerequisites](../../../docfx/articles/get-started/install.md#check-it-works),
including the local keyring, and use Bash, GNU `timeout` and Python 3.10 or later. Run the
following from the repository root with package access.

```bash
dotnet build Fathom.slnx -c Release -warnaserror
dotnet restore design/snmp-review/controls/fixture.csproj --configfile nuget.config
```

The [fixture](fixture.csproj) stages the reference pack for Roslyn's analyzer tests.
Keep the same build outputs and NuGet package cache for the next step. With Podman, mount
both in the test container at the paths used during the build. Use an unprivileged user
and `--network none` during test execution. Coverage can instrument assemblies in place,
so run other jobs against separate outputs.

### Run and check

Use a new results directory. The [runner](verify-controls.sh) writes one log, TRX file and
Cobertura report per selection. The [checker](verify-results.py) can run on the host with
the same results directory. It requires one TRX per group and checks each class or method
against [checks.csv](checks.csv). A missing selection, reduced pass count, failed test or
skipped test fails verification.

```bash
results=$(mktemp -d)
bash design/snmp-review/controls/verify-controls.sh "$results"
python3 design/snmp-review/controls/verify-results.py "$results" --coverage
```

Omit `--coverage` to check the test outcomes alone. With the flag, the checker reads the
Cobertura reports and prints the per-project source counts for the current checkout. Use
a clean source tree from the tested revision. It ignores `bin` and `obj` folders.

Inspect `output.log` in a failing group's folder before retrying. Keep raw test outputs
local. They can include paths or diagnostic values specific to a machine. When a test
selection changes, review the new counts and the affected contracts before updating
the baseline.
