# API reference

Every public type in Fathom, generated from the XML documentation in the source. The doc comments are
build-enforced (`GenerateDocumentationFile` with warnings-as-errors), so a stale `<see cref>` after a rename
is a build failure rather than a broken link here.

| Assembly | What lives there |
| --- | --- |
| [`Fathom.Asn`](Fathom.Asn.yml) | The zero-copy BER reader and writer everything else stands on. |
| [`Fathom.Snmp`](Fathom.Snmp.yml) | The typed SMI model, PDUs, codec, transport, channels, agent, USM and VACM. |
| [`Fathom.Mib`](Fathom.Mib.yml) | The MIB catalog, typed model binding, scopes, the environment, and the agent host. |
| [`Fathom.Snmp.Dataflow`](Fathom.Snmp.Dataflow.yml) | Optional TPL Dataflow primitives for consumer-built graphs. |
| [`Fathom.Snmp.EntityFramework`](Fathom.Snmp.EntityFramework.yml) | The durable store: spool, cache, history, retention. |
| [`Fathom.PowerShell`](Fathom.PowerShell.yml) | The binary module's cmdlets. |

Looking for how to *use* something rather than what it is? Start with the
[cookbook](../articles/cookbook.md) — every recipe there is a passing test.
