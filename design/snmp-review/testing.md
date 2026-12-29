<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Testing the SNMP SDK

Start with a fault a caller could observe. Pick the smallest test that would distinguish the correct
result from that fault. The [coverage ledger](../../docs/COVERAGE.md) lists the existing suites.
The [standards check](check.sh) selects regressions within those suites by the xUnit trait
`Regression=Standards`. It runs on .NET 10 and 11.

## Choosing a test

| Question | Test and evidence |
| --- | --- |
| Can a value be represented? | Use a theory in the owning library. [BER](../../tests/Fathom.Snmp.Asn.Tests/BerInteropTests.cs) compares bytes against `System.Formats.Asn1`. [DateAndTime](../../tests/Fathom.Snmp.Wire.Tests/DateAndTimeTests.cs) exercises both representable and overflowing UTC offsets. |
| Will the agent honor a request? | Supply a PDU and inspect its response and resulting state. [GETBULK](../../tests/Fathom.Snmp.Core.Tests/AgentGetBulkTests.cs) checks the exact ordered prefix. [SET](../../tests/Fathom.Snmp.Core.Tests/AgentSetTests.cs) checks which writer succeeded and which values were stored. |
| What happens between protocol steps? | Use an exchange or participant that records attempts. [SNMPv3](../../tests/Fathom.Snmp.Core.Tests/V3ChannelTests.cs) checks both identifiers on retransmission and the cursor on a smaller bulk request. [AgentX](../../tests/Fathom.Snmp.AgentX.Tests/AgentXAgentResponderTests.cs) exercises preparation, abandonment, conflicts, undo and resource release. |
| Do the layers agree? | Use real loopback endpoints. [Channel selection](../../tests/Fathom.Snmp.Core.Tests/EnvironmentsTests.cs) gives the default and overridden destinations different answers and makes the fallback exchange refuse requests. [UDP SET](../../tests/Fathom.Snmp.Core.Tests/AgentTests.cs) reads both values back through a second channel. [TLS and informs](../../tests/Fathom.Snmp.Core.Tests/SnmpMessageSizeTests.cs) measure the encoded reply. |
| Will another implementation agree? | Run [one contract](../../tests/Fathom.Snmp.Integration.Tests/AgentContract.cs) against both the in-process estate and Net-SNMP. Use [packaged consumers](shell-bind.sh) to check the actual source address of each SDK, CLI and PowerShell operation. Verify each batch write independently before the next writer can overwrite it. |

A boundary, a failure path and a successful control often explain more than a large table of equivalent
inputs. Prefer fixed expected values, especially for conversions. A round trip alone can hide a reader
and writer making the same mistake. Keep multiple assertions together when they describe one outcome,
such as the error index and unchanged state after a rejected SET. Exclude tests of generated getters,
framework behavior in isolation, and repetitions of the same protocol matrix in every shell.
See [Microsoft’s unit testing guidance](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-best-practices)
and [integration testing guidance](https://learn.microsoft.com/en-us/aspnet/core/test/integration-tests).

## Time, isolation and diagnostics

- Signal completion directly when possible. [Eventually](../../tests/Shared/Eventually.cs) observes a
  predicate under a real deadline and honors runner cancellation. A zero budget gives one observation.
  Drive the poll schedule with [FakeTimeProvider](https://learn.microsoft.com/en-us/dotnet/core/extensions/timeprovider-testing).
  Wait for subscriptions and completed ticks before interpreting a missing result.
- Bind port zero for a loopback listener. A silent UDP endpoint should own its port. Keep mutable state
  local to each case. [xUnit collections](https://xunit.net/docs/running-tests-in-parallel) serialize
  the two Zabbix tests in a runner. The server can continue an import after a client timeout, so the tests
  also use distinct template groups. Run the two frameworks sequentially against a dedicated lab.
- The [Microsoft.Testing.Platform minimum](https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-cli-options)
  counts executed cases. A filtered run of a project still inherits its minimum. Run the built test
  executable directly for subsets and give that subset its own minimum. Review skips separately from
  totals. A passing minimum cannot detect one removed case offset by a new one.
- Coverage can rewrite assemblies during a run. Finish coverage before using the same outputs for other
  processes, or give each runner an independent build directory. Use uncovered branches to identify
  missing behavior. Confirm important assertions by deliberately introducing a fault in a disposable copy.

## Reproducing the checks

From the repository root with the pinned SDK, both runtimes and the [CI prerequisites](../../.github/workflows/ci.yml) installed, run

```sh
dotnet build Fathom.slnx -c Release -warnaserror
bash design/snmp-review/check.sh
dotnet test --solution Fathom.slnx -c Release --no-build --results-directory trx -- --report-trx --coverage --coverage-output-format cobertura
```

The [lab instructions](../../tests/Fathom.Snmp.Integration.Tests/lab/README.md) describe the live services.
Six twin cases run by default. The lab requires all 27 cases per runtime. On Linux, run the separate
[package and shell fixture](shell-bind.sh) with `FATHOM_REVIEW_PACKAGES` set to the output directory
of `dotnet pack Fathom.slnx -c Release --no-build -warnaserror --output packages`. Set
`FATHOM_MIB_CORPUS` to the extracted [LibreNMS MIB directory](https://github.com/librenms/librenms/tree/f9a3c3eeddcdcaee922bd83964a8ea1ae0aaf75a/mibs)
for the optional corpus test. Keep throughput measurements outside timing-sensitive correctness assertions.

For the optional comparison, run each framework on its own after the correctness suite finishes.

```sh
for tfm in net10.0 net11.0
do
    FATHOM_BENCHMARKS=1 dotnet "tests/Fathom.Snmp.Core.Tests/bin/Release/$tfm/Fathom.Snmp.Core.Tests.dll" \
        --filter-method Fathom.Core.Tests.CascadeCandidateTests.The_candidate_is_quadratic_in_the_configuration_and_that_is_why_it_lost \
        --minimum-expected-tests 1 || exit 1
done
```

## Results on linux-workstation

Podman ran the Release build with SDK 11.0.101, .NET 10 and 11 and PowerShell 7.7.1. The build had
zero warnings and errors. Formatting passed. The final solution run used `--max-parallel-test-modules 3`
and TRX output with coverage disabled. Each test on each target framework counts once.

| Check | Passed | Additional cases beyond the solution run |
| --- | ---: | ---: |
| Default run across 20 projects and 38 modules | 6,283 of 6,357 discovered | — |
| Dedicated integration lab | 54 of 54 | 42 |
| LibreNMS corpus | 2 of 2 | 2 |
| Opt-in cascade measurement | 2 of 2 | 2 |

Of 74 initial skips, these separate runs covered 46. The combined result was **6,329 passed, 0 failed
and 28 unexecuted**. The remaining 14 per runtime require Windows or macOS system secret stores.
The following checks supply additional evidence without inflating that total.

- All 52 standards regressions passed on each runtime. All 46 selected timing and concurrency cases
  passed in three consecutive runs per runtime (276 executions).
- Net-SNMP observed the configured source address for all 12 packaged consumer operations.
  The fixture verified each batch SET by reading the result before the next write.
- In a disposable copy, removing the GETBULK repetition cap broke both positive repetition cases
  and left both zero controls green. Running the lab suite with no lab and a required count of 27
  failed as expected. Six passing cases and 21 skips cannot satisfy the minimum.

An earlier coverage run measured 62,987 of 75,589 lines (83.33%) and 23,204 of 29,875 branches
(77.67%). The figures include samples and exclude the separate lab and corpus runs. Test timing and
isolation changed afterward. Product code stayed the same.

### Issues found during verification

- A Zabbix import timed out and a later import collided with the same group. Tests now use separate
  groups and a three-minute import deadline. Ordinary API calls retain the 30-second deadline.
  Both frameworks passed against a freshly provisioned lab.
- A corpus process crashed while coverage was rewriting the shared build outputs. Both corpus runs
  passed using an isolated read-only build. The overlap is a plausible cause of the crash.
- A single concurrent benchmark sample measured 4.9× against the existing 5× threshold.
  Five paired trials in alternating order gave isolated medians of 5.7× and 5.1× on .NET 10 and 11.
  The threshold is unchanged. Results depend on machine load, so keep this comparison opt-in.
