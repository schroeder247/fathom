<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Baseline test record

Reviewed `5fe10d22619627ddef2efdd37d99b0e3b4b8f724` on 29 December 2026 UTC. The [findings](README.md) and [standards map](standards.md) explain what each type of test covers.

**6,208 of 6,236 existing framework-specific test cases passed across the Linux runs.** There were no outstanding failures in that suite. The remaining 28 are platform-specific skips. Separately, the review assertions exposed behavior that the current suite allows.

| Run | Passed | Failed | Skipped | Accounting |
|---|---:|---:|---:|---|
| Release solution, non-root, benchmark flag enabled | 6,164 | 0 | 72 | 38 assemblies across 20 test projects. Elapsed 4m 03s. |
| Integration lab, .NET 10 and 11 | 54 | 0 | 0 | 27 each. Covers 42 previously skipped cases and repeats 12. |
| LibreNMS corpus, .NET 10 and 11 | 2 | 0 | 0 | Both previously skipped cases. |
| **Existing cases combined** | **6,208** | **0** | **28** | Matched by project, target framework and test name. Windows DPAPI 22 including six elevated, macOS Keychain six. |
| Opt-in protocol and SDK review, .NET 10 and 11 | 20 | 44 | 0 | The same 10 passed and 22 failed per runtime. Includes controls and recommendations. |
| Separate Net-SNMP consumer comparison | 3 | 3 | 0 | Two packaged SDK reads and CLI GET honored bind. CLI override, CLI GETNEXT and PowerShell GET used the default source. |

Each target framework counts as a separate execution. CLI and PowerShell test projects target only .NET 10. The independent checks deliberately express the desired outcomes and are outside the solution's test counts. Failed cases are not a count of distinct defects.

## Environment and commands

Rootless Podman 6.2.1 on `linux-workstation`, Ubuntu 26.04.1 x64 SDK container, .NET SDK 11.0.101, runtimes 10.0.16 and 11.0.1, PowerShell 7.7.1 and Net-SNMP tools reporting 5.9.4.pre2. Used an archive of the branch base in a private working directory. No change to the development machine's SDK, application configuration or existing lab was needed.

```bash
dotnet restore Fathom.slnx
dotnet build Fathom.slnx -c Release --no-restore -warnaserror -m:4
dotnet pack Fathom.slnx -c Release --no-build -warnaserror --output /tmp/packages
dotnet format Fathom.slnx --verify-no-changes --no-restore --verbosity diagnostic
FATHOM_BENCHMARKS=1 dotnet test --solution Fathom.slnx -c Release --no-build \
  --results-directory /tmp/final-trx --max-parallel-test-modules 3 -- --report-trx
```

* Restore and Release build succeeded with zero build warnings or errors. Packing produced 18 library packages at `0.1.0-alpha.6` plus symbol packages. A separate consumer restored Environment and Configuration from the local package output with dependencies cached, compiled for both frameworks and performed typed reads. This checks the public package path independently of project references.
* Formatting exited successfully. An initial run reported a workspace loading warning. The diagnostic repeat reported zero of 1,788 files formatted. The generators' Debug outputs were built for the formatting workspace.
* The solution tests ran as a regular user with loopback ping available, a working DNS resolver and access to NuGet for the Roslyn test reference assemblies. The benchmark flag exercises the gated binder test. No general performance ranking or full BenchmarkDotNet run is claimed.
* The first root run returned 6,154 passed, six failed and 76 skipped. Root could write folders intended to be unwritable, and PowerShell examples needed loopback ping. An offline rerun lacked DNS, and the internal-only bridge prevented generator tests from resolving NuGet. Repeating the full suite with those prerequisites fixed produced the clean result above. No product patches, test exclusions or lowered minimums were used to obtain it.

### Supplemental coverage

The isolated [integration lab](../../tests/Fathom.Snmp.Integration.Tests/lab/README.md) used a private Compose project. The stock subnet was occupied. A temporary Compose copy and `FATHOM_LAB_*` endpoint overrides placed the same fixture roles on `10.99.77.0/24`. The existing network and services were left alone. The lab setup prepared the agents and Zabbix fixture, then the Release integration assemblies ran with `FATHOM_LAB=1` and `--minimum-expected-tests 27` on each runtime. Use [the repository runner](../../tests/Fathom.Snmp.Integration.Tests/lab/test.sh) in a dedicated lab with an unused subnet.

The exercise included six Net-SNMP devices and a legacy agent, real reads and walks, data type boundaries, version-specific responses, USM interoperability, SET, traps, informs, both directions of AgentX, Zabbix polling and projection, Prometheus generation and scraping, and a Vault development fixture. The lab does not establish behavior for every vendor implementation or live cloud service.

The [LibreNMS MIB directory](https://github.com/librenms/librenms/tree/f9a3c3eeddcdcaee922bd83964a8ea1ae0aaf75a/mibs) was mounted read-only in a separate container without network access. The checkout contained 5,001 files. [MibCorpusTests](../../tests/Fathom.Snmp.Core.Tests/MibCorpusTests.cs) passed in about 2m 13s and 2m 44s. The checks require more than 20,000 nodes, representative names and printable diagnostics. They do not require each file to import without warnings.

```bash
for framework in net10.0 net11.0; do
    FATHOM_MIB_CORPUS=/mibs dotnet "tests/Fathom.Snmp.Core.Tests/bin/Release/$framework/Fathom.Snmp.Core.Tests.dll" \
        --filter-method '*The_librenms_corpus_imports_and_the_common_names_resolve' \
        --minimum-expected-tests 1 --report-trx --results-directory "/tmp/corpus/$framework"
done
```

## Reproduce the new checks

Run from the repository root after the Release build. The second command uses Linux loopback, an unused UDP port (default 21161), `snmpd`, `snmpget`, `pwsh` and the packed output. Omit `FATHOM_REVIEW_PACKAGES` for just the CLI and PowerShell checks. Set `FATHOM_REVIEW_VERSION` when testing a later package version.

```bash
bash design/snmp-review/check.sh
FATHOM_REVIEW_PACKAGES=/tmp/packages bash design/snmp-review/shell-bind.sh
```

These commands reproduce the checks with the branch's current code. The baseline harness used a temporary build import. [check.sh](check.sh) now selects the standards regressions by trait across the Release test assemblies. [See the new results](fix-results.md).

After running the review harness I rebuilt the ordinary AgentX test assembly without the opt-in import. All 105 original AgentX tests and both documentation-claim checks passed on each runtime. These repeat checks are excluded from the totals.

### Existing Release solution by test project

The counts below precede the separate lab and corpus runs. The solution run had no failed cases.

| Fathom.Snmp.*.Tests | .NET 10 pass | Skip | .NET 11 pass | Skip |
|---|---:|---:|---:|---:|
| AgentX | 105 | 0 | 105 | 0 |
| Analysis | 2 | 0 | 2 | 0 |
| Asn | 60 | 0 | 60 | 0 |
| AspNetCore | 15 | 0 | 15 | 0 |
| Cli | 331 | 0 | — | — |
| Compute | 34 | 0 | 34 | 0 |
| Configuration | 65 | 0 | 65 | 0 |
| Configuration.Generator | 7 | 0 | 7 | 0 |
| Core | 1847 | 1 | 1847 | 1 |
| Dtls | 14 | 0 | 14 | 0 |
| Integration | 6 | 21 | 6 | 21 |
| Mib.Runtime | 50 | 0 | 50 | 0 |
| PowerShell | 447 | 0 | — | — |
| Secrets.Aws | 6 | 0 | 6 | 0 |
| Secrets.AzureKeyVault | 5 | 0 | 5 | 0 |
| Secrets.HashiCorpVault | 8 | 0 | 8 | 0 |
| Secrets.System | 29 | 14 | 29 | 14 |
| Store | 27 | 0 | 27 | 0 |
| Templates | 47 | 0 | 47 | 0 |
| Wire | 366 | 0 | 366 | 0 |

### Opt-in cases

The test name, parameter values and result agree across .NET 10 and .NET 11. The controls include an ordinary failed SET, a stale serial, a partial GETBULK row, valid BER encodings, two SMI cases, a shorter TLS context and a larger inform allowance.

| Case | Each runtime |
|---|---|
| `A_TSM_reply_fits_the_advertised_message_sizeAsync(engineLength: 32, nameLength: 32)` | Failed |
| `A_TSM_reply_fits_the_advertised_message_sizeAsync(engineLength: 5, nameLength: 0)` | Passed |
| `A_binding_count_limit_does_not_turn_GETBULK_into_tooBigAsync` | Failed |
| `A_bulk_answer_keeps_a_partial_last_row_in_request_orderAsync` | Passed |
| `A_comment_can_end_before_the_assignment_on_the_same_line` | Passed |
| `A_definite_long_length_can_have_leading_zeroes(width: 2)` | Passed |
| `A_definite_long_length_can_have_leading_zeroes(width: 5)` | Failed |
| `A_failed_second_binding_leaves_the_first_unchangedAsync` | Passed |
| `A_fixed_index_and_a_final_implied_index_have_no_length_prefix` | Passed |
| `A_large_second_arc_decodes_independently_of_the_writer` | Failed |
| `A_serial_number_is_echoed_before_the_incrementAsync` | Passed |
| `A_v3_retransmission_should_have_a_fresh_message_idAsync` | Failed |
| `A_volatile_row_cannot_be_changed_to_permanentAsync` | Failed |
| `AgentX_abandoned_test_does_not_consume_a_serial_numberAsync` | Failed |
| `AgentX_test_does_not_publish_a_change_before_commitAsync` | Failed |
| `An_active_target_address_cannot_change_in_placeAsync` | Failed |
| `An_incomplete_target_cannot_go_activeAsync` | Failed |
| `An_incomplete_target_is_not_readyAsync` | Failed |
| `An_inform_acknowledgement_respects_the_originators_limitAsync(limit: 1472)` | Passed |
| `An_inform_acknowledgement_respects_the_originators_limitAsync(limit: 484)` | Failed |
| `An_inform_too_large_to_acknowledge_is_not_deliveredAsync` | Failed |
| `Cancellation_stops_a_walk_of_multiple_roots_between_itemsAsync` | Failed |
| `Oid_encoding_matches_the_framework(dotted: "1.3.6.1.4.1.4294967295")` | Passed |
| `Oid_encoding_matches_the_framework(dotted: "2.4294967215.1")` | Passed |
| `Oid_encoding_matches_the_framework(dotted: "2.4294967216.1")` | Failed |
| `Oid_encoding_matches_the_framework(dotted: "2.4294967295.1")` | Failed |
| `Reading_only_the_first_answer_still_applies_one_whole_twin_setAsync` | Failed |
| `SysName_is_at_most_255_octetsAsync` | Failed |
| `Target_retries_are_in_the_range_zero_to_255Async` | Failed |
| `TryParse_reports_a_UTC_instant_before_year_one_without_throwing` | Failed |
| `TryParse_reports_a_date_outside_the_CLR_range_without_throwing` | Failed |
| `Two_managers_cannot_both_take_the_same_serial_numberAsync` | Failed |
