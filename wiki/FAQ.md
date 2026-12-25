Short answers, each with the page that has the long one. Missing a question? Open an [issue](https://github.com/schroeder247/fathom/issues/new/choose).

## About the project

**What is Fathom?** An SNMP SDK for .NET, with a PowerShell module and a `fathom` command line on the same engine.
It reads devices by name, watches an environment as one stream, and serves agents of its own. See the
[Overview](https://schroeder247.github.io/fathom/articles/overview.html).

**Is it ready for production?** No. It is an alpha, and the public surface still changes between releases with no
compatibility shims. Try it against the lab or a lab agent first; a write changes a device's live config.

**What does the license let me do?** Fathom is under the [Mozilla Public License 2.0](https://github.com/schroeder247/fathom/blob/main/LICENSE), a
file-level copyleft: changes to Fathom's own files are shared under the MPL, and the code you write that uses it is
yours to license as you like. It comes as is, without warranty.

**Why "Fathom"?** *To fathom*: to measure the depth of, and to understand. What ships is named `Fathom.Snmp`,
because plain "fathom" is taken in the package registries; the namespace you write is `Fathom` and the command is
`fathom`.

## Using it

**Which .NET does it need?** The libraries target .NET 10 (the LTS) and .NET 11 (the STS). The `fathom` command is
self-contained and needs no .NET installed. Building from source needs the .NET 11 SDK.
See [Install](https://schroeder247.github.io/fathom/articles/get-started/install.html).

**Which PowerShell?** PowerShell 7.6 or later. Windows PowerShell 5.1 is not supported.

**Which SNMP versions and transports?** SNMPv1, v2c and v3 with USM (HMAC-MD5 to HMAC-SHA-512 authentication, DES and
AES privacy), over UDP, TCP and TLS, and DTLS with the optional `Fathom.Snmp.Dtls` package. Every RFC and how far it
is implemented is [RFC conformance](https://schroeder247.github.io/fathom/articles/reference/rfc-conformance.html).

**Does it need Net-SNMP?** No. Fathom is .NET all the way down. The lab suite tests it against real net-snmp agents,
and [[Coming from Net-SNMP]] maps the commands you know.

**Where do MIB names come from?** The standard modules are embedded, so `sysName` and `ifTable` work with no setup.
Add your vendor's `.mib` files with the config's `Mibs:` section, `--mibs` on the CLI or `Import-SnmpMib`,
and compile them into C# types if you like. See [The MIB and names](https://schroeder247.github.io/fathom/articles/concepts/mib-and-names.html).

**Do I need a config file?** No. Every face takes an address and its words directly
(`fathom get 10.0.0.1 sysName --community public`), and C# can build the same config in code. A file pays off
once you have more than a few devices.

**Will it scan my network?** Only when you give it a network: `fathom config add 10.0.0.0/24`,
`Find-SnmpDevice -Network`, or a scope whose `Discover` names one. Everything that can is listed in
[What scans a network](https://schroeder247.github.io/fathom/articles/reference/network-requirements.html#what-scans-a-network).

**Where do secrets go?** Not in the file you commit. Communities and passphrases come from environment variables,
a mounted secrets directory or a prompt, and `Export-FathomConfig` writes `'***'` in their place. See
[Manage credentials at scale](https://schroeder247.github.io/fathom/articles/how-to/credentials-at-scale.html).

**Can Fathom be the agent, not just the manager?** Yes: a variable set serves as an agent, a twin serves a copy of a
real device, and AgentX lets snmpd's subagents register with it. See [Serve an agent](https://schroeder247.github.io/fathom/articles/how-to/serve-an-agent.html).

**Is it on nuget.org or the PowerShell Gallery?** Not yet. Every installer can register the SDK's packages as a local
package source; see [[Releases]].

## Getting help

**Something does not answer.** Start with [Troubleshoot](https://schroeder247.github.io/fathom/articles/how-to/troubleshoot.html), which goes symptom
first, and [Diagnostics](https://schroeder247.github.io/fathom/articles/reference/diagnostics.html) for every log event.

**I found a bug.** Open an [issue](https://github.com/schroeder247/fathom/issues/new/choose) with the Fathom version, the SNMP version and security level,
the exception and, if you can, the same read from `fathom get` and `snmpget`.

**I found a security problem.** Never in a public issue: [SECURITY.md](https://github.com/schroeder247/fathom/blob/main/SECURITY.md) says how to report it
privately.

## See also

[[Glossary]] · [[Coming from Net-SNMP]] · [[Releases]]
