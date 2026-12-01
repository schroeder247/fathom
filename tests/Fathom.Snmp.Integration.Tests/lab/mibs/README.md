# MIBs for the lab's snmp_exporter check

The snmp_exporter generator resolves what it walks through net-snmp's MIB parser, so it needs the text of
every MIB a module names. These are the six IF-MIB needs, copied unchanged from net-snmp's own distribution
at the tag `v5.9.4` (`https://github.com/net-snmp/net-snmp/tree/v5.9.4/mibs`). Each file carries its
original copyright notice and the terms under which the IETF (or IANA) permits copying it.

The lab mounts this folder read-only into the generator container (the `snmp-generator` service in compose.yaml). Nothing in the SDK reads it.
