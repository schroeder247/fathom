<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Crash reproducers — v3 decode

Four datagrams, each produced by coverage-guided fuzzing (SharpFuzz + libfuzzer-dotnet) against
`V3Codec.Decode`, and each making the decoder leave by an exception type outside the vocabulary a caller
filters on (`BerException` / `FormatException` / `SnmpException`).

| File | Escapes as | Site | Reachable |
|---|---|---|---|
| `crash-msgUserName-not-utf8.bin` | `DecoderFallbackException` | `V3Codec.cs:261` | before authentication |
| `crash-contextName-not-utf8.bin` | `DecoderFallbackException` | `V3Codec.cs:343` | plaintext scoped PDU |
| `crash-engineBoots-overflow.bin` | `OverflowException` | `V3Codec.cs:259-260` | before authentication |
| `crash-overflow-fuzzer-found.bin` | `OverflowException` | `V3Codec.cs:259-260` | before authentication |

Defect ids **A10** (the UTF-8 pair) and **A18** (the overflow pair) (September 2026 review).

These are kept as files rather than hex literals because they came from a fuzzer and are the shortest inputs
it shrank to. `V3DecodeCrashTests` replays every `.bin` in this directory, so adding a future reproducer is
a copy rather than a code change.
