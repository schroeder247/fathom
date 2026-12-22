<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Benchmarks

BenchmarkDotNet measurements of the hot paths: BER encode and parse, the SNMPv3 envelope at authPriv, a whole
column walked with GETBULK from a device served on loopback, and what an operation's telemetry adds to it. Nothing here
ships.

```sh
cd benchmarks/Fathom.Snmp.Benchmarks
dotnet run -c Release -- --filter '*'                    # everything, the default job
dotnet run -c Release -- --filter '*Walk*' --job short   # one suite, quicker and noisier
```

The runs are in process: BenchmarkDotNet's out-of-process toolchain generates a project under this folder, and that
project inherits the repository's build rules (warnings as errors, documented public members), which its generated
code cannot meet.

## Baseline

2026-12-14, `--job short` (3 iterations), .NET 10.0.16, Linux, Intel Xeon 2.1 GHz, 4 cores. A cloud container, so
read the means as a baseline to compare against, not as absolute numbers.

| Suite | Case | Mean | Allocated |
| --- | --- | ---: | ---: |
| BER, v2c Response | Encode, 1 varbind | 238 ns | 0 B |
| | Parse, 1 varbind | 214 ns | 376 B |
| | Encode, 50 varbinds | 7.59 µs | 0 B |
| | Parse, 50 varbinds | 5.54 µs | 8,656 B |
| | Peek the request-id, 50 varbinds | 32 ns | 0 B |
| v3, HMAC-SHA-256 + AES-128 | Encode, 1 varbind | 3.94 µs | 880 B |
| | Decode, 1 varbind | 4.41 µs | 1,656 B |
| | Encode, 50 varbinds | 13.9 µs | 5,048 B |
| | Decode, 50 varbinds | 11.6 µs | 11,616 B |
| Walk over loopback | 1,000 rows | 6.25 ms | 900 KB |
| | 10,000 rows | 62.8 ms | 8,936 KB |
| One GET, answered from memory (2026-12-22) | Nobody listening | 12.8 µs | 2.81 KB |
| | A metrics exporter | 14.4 µs | 3.07 KB |
| | A metrics exporter, every span recorded | 16.8 µs | 4.28 KB |

What it says:

- **Encoding allocates nothing**, and the demux peek is constant time whatever the PDU holds.
- **Encoding is slower than parsing** (152 ns against 111 ns per varbind). That is unusual for BER, and the first thing
  to profile.
- **A parsed varbind costs about 170 B**: the OID's arcs, the value's octets and the list. A pooled or span-backed OID
  would remove most of it.
- **A walked row costs about 6.3 µs and 915 B end to end**, with both the manager and the in-process agent counted.
  That is about 25 times the codec's share, so the cost is in the channel, the sample and the agent's traversal, not
  the wire.
- **Telemetry is paid for by who listens**: about 0.3 KB for an operation's duration and 1.2 KB more for its span. With
  nobody listening the operation is the channel's own stream, handed back unwrapped.
