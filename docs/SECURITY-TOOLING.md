<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Security testing tools for Fathom

**Researched 2026-09-14.** Every "works" claim below was produced by running the tool against this repository
on .NET 10 (SDK 10.0.400, Linux). Every "does not work" claim has the error. Versions and publication dates
come from the NuGet API, not from memory — several tools that appear on every "top .NET security tools" list
last shipped in 2022 and are dead.

**The one-line answer.** Five tools provably work here and together close the largest gaps: **SharpFuzz**
for coverage-guided fuzzing, **Stryker 5** for mutation, the **BCL's own `AsnReader`** as a differential
oracle, **CycloneDX** for an SBOM, and **Wycheproof plus NIST `HMAC.rsp`** for crypto vectors. Fuzzing is
not theoretical here: it found **four defects in one session**, all reachable from an unauthenticated
datagram.

---

## What the fuzzing found, before any of the recommendations

Coverage-guided fuzzing against `V3Codec.Decode` produced four datagrams that make the decoder leave by an
exception type no caller filters on. All are kept at `tests/Fathom.Snmp.Wire.Tests/Corpus/v3-crashes/` and
replayed by `V3DecodeCrashTests`.

| Escapes as | Site | Reachable |
|---|---|---|
| `DecoderFallbackException` | `V3Codec.cs:261`, `msgUserName` | **before authentication** |
| `DecoderFallbackException` | `V3Codec.cs:343`, `contextName` | plaintext scoped PDU |
| `OverflowException` ×2 | `V3Codec.cs:259-260`, engine boots and time | **before authentication** |

Register entries **A10** and **A18**. The point worth keeping: eleven hand-written adversarial passes and
100,000 blind bit-flips found the first of these and none of the rest. Coverage feedback found all four in
minutes.

---

## 1 · Coverage-guided fuzzing — **adopt**

**SharpFuzz 2.3.0** (2026-06-16, MIT). Verified here: it rewrote `Fathom.Snmp.Asn.dll`'s IL on .NET 10 without
complaint. It targets `net10.0` itself, so it is current rather than merely compatible. Measured throughput
against the BER reader: **54,046 executions per second**, 3.3 million executions in 61 seconds, 29 MB peak.

**No native toolchain is required.** The `libfuzzer-dotnet` driver is a single prebuilt binary, and its API
takes a `ReadOnlySpan<byte>`, which matches `BerReader`'s `ref struct` shape with no copy. AFL++ 5.00c is
also packaged in this distribution if the out-of-process driver is wanted instead. Do not use the README's
`wget` script for AFL — it is flagged by antivirus engines.

**What it adds over CsCheck**, which is already in use: a persistent corpus driven by edge coverage.
`BerFuzzTests` runs 20,000 unseeded iterations per property and discards the results; libFuzzer added 1,241
coverage units in 61 seconds and kept them.

**OSS-Fuzz will not take this project — it does not accept C#.** Self-hosting in CI is the only option.

One forward-looking note: .NET 11 RC1 breaks the out-of-process driver in app-host mode. Irrelevant on .NET
10, relevant at upgrade.

## 2 · Mutation testing — **adopt, and the register's H9 entry is wrong**

**Stryker.NET 5.0.0** (2026-09-11) supports Microsoft.Testing.Platform. My earlier finding that it "does not
support" MTP was produced by running it **without `--test-runner mtp`**, whose default is still VSTest. With
the flag it analyses this solution, builds it, and finds 1,062 tests. MTP support landed across 4.14.2
through 5.0.0, and 5.0.0 targets the .NET 10 runtime.

**But it cannot run here yet.** With the flag it analyses, builds, finds 1,062 tests and then aborts:
*"Initial testrun has more than 50% failing tests."* Stryker requires a green baseline, because with a red
one it cannot distinguish a killed mutation from an already-failing test. This suite has fifty deliberate
failing pins.

So the hand-rolled harness is **not** redundant: diffing against a captured baseline failure set is exactly
what Stryker declines to do. Keep it until the fix pass turns the suite green, then switch — or give Stryker
a green baseline now by excluding the pin fixtures with a test-case filter.

The runner is still labelled preview. Known sharp edges: set `MinVerSkip=true` if a design-time build
misbehaves, and if MTP mode fails, removing the `test.runner` key from `global.json` gives a VSTest path with
no project changes.

Alternatives are not worth having. Faultify last shipped 2021; Fettle, Testura.Mutation, VisualMutator and
NinjaTurtles are gone from NuGet. Stryker is the category.

## 3 · Property-based testing — **keep CsCheck; add FsCheck only for replay**

| | CsCheck 4.9.0 | FsCheck 3.4.0 |
|---|---|---|
| Published | 2026-09-13 | 2026-08-20 |
| 100k iterations | **84 ms** | 937 ms |
| Shrinking a byte array | minimal | minimal |
| Seeded replay | **not reliably reproducible** | bit-for-bit deterministic |

CsCheck is about eleven times faster and shrinks as well, so it stays the default. Its seed pins the failing
*case*, not the *search*, so replaying the same seed produced a different counterexample on three of four
runs. That is exactly why `BerFuzzTests` documents the discipline of running unseeded and pinning every
finding as a fixed case — the practice is right. Reach for FsCheck only where a bug report needs a
reproducible seed.

Worth knowing, since the package is already here: CsCheck 4.9.0 ships `SampleParallel` for linearizability
testing and a `Spec` API that does exhaustive breadth-first state-space exploration and reports a deadlock
count. SNMPv3 discovery and time synchronisation is a protocol state machine, so that is the closest thing
to a free win for concurrency.

## 4 · Differential oracle — **adopt, and it costs one `using`**

`System.Formats.Asn1.AsnReader` is in the BCL. Run it beside `BerReader` over the same bytes and compare
accept/reject. Measured across **69,086 adversarial inputs at 81,000 per second: zero unexplained
disagreements and zero escaped exception types.** Every divergence was indefinite-length BER, which the SNMP
reader rejects deliberately.

This satisfies the project's own rule about shaping the BCL rather than adding a dependency, and it confirms
the BER layer is sound — the defects are one layer up.

**Corpora**, all verified downloadable today: the PROTOS malformed-SNMP suite yields **58,279** unique UDP
payloads from packet captures on the Wireshark wiki; OSS-Fuzz's public `openssl_asn1` corpus gives **10,664**
BER files; and two captures give **144** real SNMPv3 USM messages. Check the PROTOS licence before vendoring
the bytes; a restore script is safer.

**Network fuzzers are the wrong tool and mostly dead.** Peach, fuzzowski, StateAFL and mutiny are all
abandoned; boofuzz works but has no coverage feedback. The attack surface here is a pure function from bytes
to a message, so fuzz it in process.

## 5 · Cryptographic vectors — **adopt both, with a precise scope**

**Wycheproof** (now at C2SP, Apache-2.0, last pushed 2026-09-02) covers HMAC-SHA-1 through SHA-512, about
170 cases each. It does **not** cover HMAC-MD5, AES-CFB, or DES — confirmed by enumerating the directory, and
it never did. Its `invalid` rows are the point: they are tag-forgery and truncation-acceptance probes, which
is the class of bug a MAC verifier must not have. No .NET consumer package exists; the JSON is trivially read
with `System.Text.Json`.

**NIST `hmactestvectors.zip`** is the better fit and the more surprising find. Its single `HMAC.rsp` holds
1,575 cases, and **every SNMPv3 truncation length is a native parameter**: SHA-1 at 12, SHA-224 at 16,
SHA-256 at 24, SHA-384 at 32, SHA-512 at 48 — 75 cases each. RFC 4231 cannot give you this; it truncates to
128 bits only. Public domain. No parser exists in `dotnet/runtime`; BouncyCastle's `CavpReader` is the one to
copy.

Two gaps worth recording honestly. **RFC 7860 contains no test vectors at all**, so there is no normative
source for SHA-2 key localisation; the values in use cross-validate against Net-SNMP and should be described
that way rather than as normative. And **single-DES vectors were withdrawn in 2005**; triple-DES CBC vectors
with three identical keys are arithmetically the same thing.

Two BCL facts that matter: `HMACSHA224` does not exist in .NET, so that protocol is necessarily hand-rolled
or BouncyCastle — a philosophy exception worth writing at the site. And HMAC-MD5 is unavailable under the
FIPS SymCrypt provider, so `usmHMACMD5AuthProtocol` needs a capability probe or it throws on a FIPS host.

## 6 · Concurrency — **mostly no, honestly**

There is no data-race detector for managed .NET and no path to one. ThreadSanitizer is a compile-time
instrumentation pass; C# is emitted at runtime by the JIT, and a moving garbage collector invalidates
address-keyed shadow memory. The runtime issue exploring it has been dormant since 2023, and CoreCLR's build
accepts only the address sanitizer. Microsoft CHESS is dead and its successor P# is gone.

**Microsoft Coyote** works — verified on .NET 10 with xUnit v3 — and found an injected lost update and an
async deadlock. But it is effectively unmaintained (last substantive commit 2024-07, a .NET 10 compatibility
pull request sitting unreviewed), and more decisively **it does not intercept `System.Threading.Channels`,
sockets, `PeriodicTimer`, or `CancellationTokenSource`** — which is most of this engine. Treat it as a scoped
experiment, not infrastructure.

**What to do instead**, in order of value per hour:

1. **CsCheck `Spec` and `SampleParallel`** — already present, and the right shape for the USM state machine.
2. **`Microsoft.CodeAnalysis.BannedApiAnalyzers`** — makes `.Result`, `.Wait()`, `Thread.Sleep` and friends
   *compile errors* with a justification string. Enforceable policy rather than a suppressible warning, and
   the in-SDK analyzers have no such rule.
3. **Meziantou.Analyzer, VS Threading Analyzers, AsyncFixer** — all maintained; between them they cover
   blocking calls, `async void`, and the `Task<T>`-to-`Task` conversion that silently discards a result.
4. **`FakeTimeProvider`** — already used here; every retry, timeout and poll interval driven by an injected
   clock removes the timing nondeterminism that makes concurrency bugs look flaky.

---

## Static analysis and supply chain

**The analyzer floor here is already high** — `AnalysisLevel=latest-all`, warnings as errors, trim and AOT
warnings promoted, several security rules individually raised, and thirty-two justified suppressions. Any
additional SAST has to beat that floor, not a bare one.

**Two tools every "best .NET security tools" list recommends are dead.** Security Code Scan last shipped
**2022-09-05**; installed here, it **dumped core** trying to load a .NET 10 project, unable to resolve
`System.Runtime 10.0.0.0`. Puma Security Rules last shipped **2022-02-01**. Neither should be adopted.

**SonarAnalyzer.CSharp 10.34.0** (2026-09-09) is the one maintained analyzer worth evaluating, as a NuGet
analyzer with no server.

**Supply chain is in better shape than expected.** `dotnet list package --vulnerable --include-transitive`
reports no vulnerable packages across all sixteen projects, and NuGet audit is already running on defaults
without being configured. A sweep for credential-shaped literals outside tests found nothing.

**CycloneDX 6.2.0 works** — verified, producing a spec 1.7 SBOM with 58 components and licence data for one
project. Note it names the component `Fathom.Snmp.Core@0.0.0`, because the package version metadata is still
placeholder: the packaging gap showing up in an artefact a buyer would read.

`gitleaks 8.30.1` and `syft 1.51.0` are both packaged in this distribution if secret scanning and a second
SBOM format are wanted.

---

## Recommended order

1. **Fix the four fuzzer findings.** They are pinned and reachable pre-authentication.
2. **Revisit Stryker 5** once the suite is green — it works with `--test-runner mtp` but refuses a red
   baseline, so the hand-rolled harness stays until then.
3. **Add the differential oracle.** One `using`, no dependency, 81k inputs per second.
4. **Stand up SharpFuzz in CI** with a checked-in corpus, following the OPC Foundation's layout — the same
   job on the same framework, with every corpus entry replayed as a deterministic test.
5. **Add the crypto vectors**, Wycheproof for the SHA family and `HMAC.rsp` for the truncations.
6. **Add the four analyzers**, starting with banned APIs.
7. **Generate an SBOM in CI** and put a licence expression in the packages so it is not `0.0.0`.

---

## Static analysis and supply chain, in detail

### Two facts that reframe the rest

**The repository is private, on a personal account.** Verified: `schroeder247/fathom`, `"isPrivate": true`, owner type User. Roughly sixty percent of the tooling below is free **only on public repositories**, and two items cannot be bought at all on a personal account — secret scanning and push protection require an enterprise plan with managed users. Going public is not a side quest; it is the single decision that unlocks most of this list for nothing.

**There is already a hard build gate nobody configured.** Verified by querying MSBuild:

| Property | Effective value |
|---|---|
| `NuGetAudit` | `true` — **SDK default, not set by this repo** |
| `NuGetAuditMode` | `all` (transitive) — **SDK default *because* the projects target `net10.0`**; on `net9.0` or lower the default is `direct` |
| `NuGetAuditLevel` | `low` — **SDK default, not set by this repo** |

> **Correction (2026-09-14).** An earlier version of this table presented these as repository configuration.
> They are not: `grep -rn NuGetAudit` over every `.props`, `.csproj` and `.config` in the repo returns
> **nothing**. The values are right, but only as .NET 10 SDK defaults — and `NuGetAuditMode=all` holds
> *solely* because the TFM is `net10.0`. NuGet's own guidance is that "audit is configured at a repository
> level"; nothing here pins it, so a multi-target, a TFM change, or an SDK default change silently moves the
> posture. Combined with `TreatWarningsAsErrors=true`, that posture turns any new transitive advisory into a
> build failure — the release-blocking risk described below is live and unpinned. .NET 10 also enables
> `RestoreEnablePackagePruning` by default, which reduces the false positives that make it painful.
| `TreatWarningsAsErrors` | `true` |

Those combine: **any newly published advisory, at any severity, anywhere in the transitive closure, hard-fails `dotnet restore`.** No repository change required — someone else's disclosure breaks the build overnight. Three consequences. Builds are not reproducible over time, so bisecting and rebuilding a tagged release become unreliable. The blast radius is unrelated work: a low-severity advisory on a transitive of a test-only package blocks an urgent fix. And it blocks its own remedy, because the update command does an implicit restore and fails the same way.

The fix is to separate visibility from fatality rather than raise the level — raising `NuGetAuditLevel` suppresses *reporting*, not just erroring, so you lose the signal. Make the advisory codes warnings on pull-request builds and errors in a dedicated daily audit job and at release.

### Static analysis — the finding that matters more than the tool

**Every C# taint engine anchors "untrusted input" to ASP.NET.** A UDP datagram, a BER decode buffer, an SNMP agent's response — none is a recognised source in CodeQL, Sonar or Semgrep. CodeQL's remote-source definition covers query strings, MVC parameters, WCF and OWIN, and searching it for sockets returns nothing.

So the highest-value item here is not adopting a scanner. It is **writing a CodeQL model pack** declaring Fathom's own receive and decode entry points as remote sources, which makes all forty-four default taint queries apply to the actual threat surface. Without it they idle.

This is not hypothetical. The dynamic predicate endpoint takes an unauthenticated query-string parameter and compiles it, crossing an assembly boundary on the way. The platform's own taint rules cannot see it for three independent reasons: the source is not registered, the sink is not registered, and those rules explicitly do not track across assemblies. That is the strongest single argument for CodeQL, which does.

**`AnalysisModeSecurity` is a proven no-op here.** Byte-diffing the SDK's own configuration files shows the security-mode file is an exact subset: 94 security rules, identical, all already enabled by `latest-all`. Changing it would accomplish nothing.

**Verdicts.** Adopt CodeQL, once public, with `security-extended` — of the eleven rules it adds over the default suite, nine are web-only but two catch a cached cryptographic transform, which is a classic USM bug. Avoid `security-and-quality`; its hundred quality queries duplicate rules already at error severity. Evaluate Semgrep's free tier, noting its C# support trails the language version in use here, so a clean result needs its skipped-file count checked. Skip the Sonar analyzer package: its licence changed in 2024 from LGPL to a source-available licence whose non-competition clause arguably prohibits feeding its output to an AI assistant, and its taint rules are server-side only anyway.

One genuine surprise: **Puma Scan is not dead after all.** The legacy packages are, but a 2022-branded package was revived in August 2026 under MPL-2.0, and it carries a rule for dynamic LINQ injection that no other tool has. Worth a one-off local run against the predicate endpoint, not CI.

### Repository-shape blockers

Two things silently break dependency automation before any tool is chosen.

- **The tool manifest was at the repository root**, where Dependabot does not look — it reads `.config/dotnet-tools.json` only. This was my own artefact from installing Stryker, and I have moved it.
- **`global.json` contains `//` comments.** The SDK accepts them; Dependabot parses with strict JSON and fails every run.

### Release integrity — the free win

**Author signing is optional and a certificate is the wrong first move.** Since June 2023 no public certificate authority will issue a code-signing key you can export, so the familiar pattern of a certificate file in a CI secret is dead. Registering a certificate is also a one-way latch: once you have one, every future upload must be signed.

Two things are free and strictly better. Every package uploaded is **already repository-signed**, and that signature embeds an owner list, so a consumer can pin trust to the publishing account with no certificate at all. And **trusted publishing** exchanges a short-lived token for a publish, which removes the long-lived API key that would otherwise be the worst credential in the pipeline.

Add build provenance attestation alongside it. One caveat worth knowing: the OpenSSF Scorecard reads release *asset filenames* rather than the attestations interface, so an attestation scores zero unless the bundle is also uploaded as a release asset — a five-line workaround for a check that has been open since 2024.

### What to do first

Six items are free, take about two hours, and work whether or not the repository goes public.

1. **Defuse the audit gate** — warnings on pull requests, errors in a daily job and at release.
2. **Fix the packaging metadata and add a root licence file.** This is the binding constraint on SBOM quality: without a licence expression the packages appear unlicensed in every downstream bill of materials, which fails the current government minimum elements outright. Source linking is already implicitly enabled; only the properties are missing.
3. **Write `SECURITY.md`**, with an explicit scope section saying that SNMPv1 community strings are insecure by design and not a Fathom vulnerability. That section is the shield against the reports you will otherwise receive.
4. **Add a permissions block to the CI workflow**, which the docs workflow already has.
5. **Fix the three repository-shape blockers above.**
6. **Triage secrets across the full history before going public** — going public triggers a free back-scan of every commit at once, and that should not be the moment something real is discovered. Expect the RFC 3414 test vectors to produce false positives; there is no key material in the tree.

---

## The first-party platform packages — already referenced, largely unused

The .NET platform does ship security and telemetry libraries, and Fathom already depends on the right ones.
The gap is not the dependency list; it is that their defining features are never called.

### `Microsoft.Extensions.Telemetry` — one of four features used

The package exposes four entry points. Measured usage across `src/`:

| Feature | What it does | Used |
|---|---|---|
| `AddGlobalBuffer` | hold log records, flush on demand | **yes**, 2 files |
| `EnableRedaction` | apply the classification taxonomy to log records | **no** |
| `EnableEnrichment` | attach ambient dimensions to every record | no |
| `AddLogEnricher` | contribute those dimensions | no |

The buffering is the one in use — it is what holds trace-level wire logs until a poll tick fails.

### The redaction pipeline is wired at one end only

This is the finding the package audit makes concrete, and it has three parts, all verified:

1. **The classification exists.** `[Secret]` is a real `DataClassificationAttribute` over a Fathom taxonomy,
   applied at 19 sites across the target, options, notification and policy models.
2. **The redactor is registered.** `AddRedaction(r => r.SetRedactor<ErasingRedactor>(FathomTaxonomy.Secret))`
   runs inside `AddFathom`.
3. **Nothing connects them to a log.** `EnableRedaction()` is **never called**, so the logging pipeline never
   consults the redactor. And of 34 `[LoggerMessage]` methods, **none** uses `[LogProperties]` and none has a
   classified parameter — so even with redaction enabled there would be nothing for it to act on.

So a registration that reads like a security control is inert. What does protect secrets today is unrelated:
`ProtectedSecret` holds them as ciphertext and its `ToString` is redacted, and record `PrintMembers`
overrides keep them out of formatted output. Those work. The classification-driven path does not.

**The fix is entirely first-party and needs no new dependency:** call `EnableRedaction()` on the logging
builder, and put `[LogProperties]` on the log methods that take a model carrying `[Secret]`. That is what
turns the attribute from documentation into enforcement, and it is what the package was added for.

This also explains a cross-cutting gap noted elsewhere in the register: `[Secret]` has no effect on
`System.Text.Json` either, which is the credential-disclosure defect. The same attribute, unread by two
different serialisers, for two different reasons.

### Packages that map onto open defects and are not referenced

| Package | Latest | Maps to |
|---|---|---|
| ~~`Microsoft.AspNetCore.DataProtection`~~ | 11.0.0-rc.1 | **Evaluated for C5 and rejected — this row was wrong.** Microsoft's documentation says the data-protection APIs are "not primarily intended for indefinite persistence of confidential payloads"; keys roll every 90 days and `Unprotect` throws on a revoked key. Decisively, a payload is bound to a **key ring**, whereas Fathom's token must travel *with the configuration file* — committed to a repository, copied between hosts, opened anywhere the operator supplies the passphrase. Passphrase-derived encryption is correct for a portable config file. .NET 10 ships no Argon2id or scrypt, so `Rfc2898DeriveBytes.Pbkdf2` **is** the platform answer and the existing hand-roll passes the design contract. Its two real defects are the iteration count and the missing AAD — see **C9** in the defect register. |
| `Microsoft.AspNetCore.Authentication.Certificate` | 11.0.0-rc.1 | **C2** — the anonymous HTTP surface. Certificate authentication suits an operator-to-agent control plane better than a bearer scheme. |
| `Microsoft.Extensions.Diagnostics.ExceptionSummarization` | 10.10.0 | turns the broad catch boundaries into dimensioned failure telemetry rather than a logged surprise. |
| `Microsoft.Extensions.AmbientMetadata.Application` | 10.10.0 | supplies the enrichment dimensions `EnableEnrichment` would attach. |
| `OpenTelemetry.Extensions.Hosting` | 1.18.0 | the readiness review noted the meter and activity source are correctly shaped and nothing exports them. Not Microsoft-owned, but it is the standard consumer. |

### Why this matters more than the scanner choice

Three of the defects in the register are the same shape: **a platform mechanism adopted halfway.** The
classification attribute is applied and never enforced. The compliance redactor is registered and never
reached. The secret protector is implemented and never constructible. In each case the correct tool was
already chosen and the wiring stops short — which is exactly the failure the project's own design contract
warns about, and which no static analyser will report, because a registration that does nothing is
indistinguishable from one that does.
