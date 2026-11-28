# API reference

Every public type in Fathom, generated from the XML documentation in the source. The doc comments are
build-enforced (`GenerateDocumentationFile` with warnings-as-errors), so a stale `<see cref>` after a rename
is a build failure rather than a broken link here.

| Package | What lives there |
| --- | --- |
| `Fathom.Asn` | The zero-copy BER reader and writer everything else stands on. |
| `Fathom.Wire` | The wire: OIDs, typed SMI values, varbinds, PDUs, the codec, USM and the target. |
| `Fathom.Core` | The SDK: the MIB and its generated types, channels, the configuration and context, the environment, the data plane, agents, notifications, discovery. |
| `Fathom.Templates` | Zabbix and Prometheus templates from a variable set or a configuration. |
| `Fathom.Store` | The durable store of samples on EF Core. |
| `Fathom.Analysis` | Spikes and change points over a measurement stream. |
| `Fathom.Ldap` | The estate read out of an LDAP directory. |
| `Fathom.AspNetCore` | The configuration, the tree and the plane as HTTP endpoints. |
| `Fathom.PowerShell` | The binary module's cmdlets. |

Browse the namespaces in the table of contents.

Looking for how to *use* something rather than what it is? Start with the
[cookbook](../articles/cookbook.md) — every recipe there is a passing test.
