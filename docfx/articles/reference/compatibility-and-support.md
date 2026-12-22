# Compatibility and support

What Fathom runs on, how it is versioned, what a release may break and where fixes go. What it does not do yet is
[Limits and known issues](limits-and-known-issues.md).

## Platforms

| | Supported |
| --- | --- |
| .NET | .NET 10 (the LTS) and .NET 11; every library targets both, and the tests run on both |
| .NET Framework, .NET Standard | no |
| Operating systems | Windows, macOS and Linux, x64 and arm64; every change is built and tested on all three |
| PowerShell | 7.6 or later; not Windows PowerShell 5.1 |
| The `fathom` command line | self-contained: it needs no .NET on the machine |
| Native AOT and trimming | `Asn`, `Wire`, `Core`, `Hosting`, `Environment`, `Configuration`, `AgentX`, `Dtls` and `Compute` are AOT-compatible, and a natively compiled program is built on every change. `Store`, `Analysis`, `Ldap`, `Templates`, `AspNetCore`, `Mib.Runtime` and the PowerShell module are not |

## SNMP

| | Supported |
| --- | --- |
| Versions | SNMPv1, SNMPv2c and SNMPv3, as a manager and as an agent |
| SNMPv3 security | USM (RFC 3414, with the SHA-2 and AES additions), and the transport security model over TLS and DTLS |
| Transports | UDP, TCP, TLS; DTLS with the separate `Fathom.Snmp.Dtls` package |
| Tested against | net-snmp 5.9.4, in the integration suite |

The clause-by-clause statement, with the test that proves each, is [RFC conformance](rfc-conformance.md).

## Versions and what may break

Fathom is versioned `0.1.0-alpha.N` until the public surface settles.

| | In an alpha |
| --- | --- |
| The public API | can change in any release |
| Configuration keys | can change in any release; a file with a key that is gone is refused at start, naming the key |
| Cmdlet names and parameters | can change in any release |
| Compatibility shims, migrations | none are shipped |
| Where a break is recorded | the *Breaking changes* section of the [changelog](https://github.com/schroeder247/fathom/blob/main/CHANGELOG.md), with what to write instead |

Pin the exact version you tested, and read *Breaking changes* before you move to the next one.

## Fixes

| | |
| --- | --- |
| Security fixes | for the latest alpha only; a fix ships as the next alpha |
| Reporting a vulnerability | privately, through the repository's [security advisories](https://github.com/schroeder247/fathom/security/advisories/new); never in a public issue |
| Bugs and questions | [issues](https://github.com/schroeder247/fathom/issues) |
| Support | best effort by the maintainers; there is no commercial support and no service level |

## Releases

Every release is on the [releases page](https://github.com/schroeder247/fathom/releases), marked as a pre-release
while Fathom is in alpha. What each one ships and how to download it is the wiki's
[Releases](https://github.com/schroeder247/fathom/wiki/Releases) page; how to install it is
[Install](../get-started/install.md).

## Next steps

- [Limits and known issues](limits-and-known-issues.md).
- [Install](../get-started/install.md).
