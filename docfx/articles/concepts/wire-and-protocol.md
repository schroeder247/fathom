# SNMP on the wire

A GET for `sysName.0` gives us an example small enough to follow from an object name to the bytes on
the network. For a first look at managers and agents, start with [SNMP in five minutes](../get-started/snmp-primer.md).
The [conformance reference](../reference/rfc-conformance.md) maps protocol operations to the SDK.

## 1. Read a BER value

ASN.1 defines the message structure. The Basic Encoding Rules (BER) describe how to encode it.
Each element has an identifier (including its tag), a length and content. Constructed elements
such as a sequence contain other elements. Here is one complete varbind from the GET request.

```text
30 0C                       SEQUENCE, 12 content octets
   06 08                    OBJECT IDENTIFIER, 8 content octets
      2B 06 01 02 01 01 05 00
   05 00                    NULL, no content
```

The object is `1.3.6.1.2.1.1.5.0`. BER combines its first two arcs into a single number
(40 × 1 + 3 = 43, or `2B`). Encode that number and each remaining arc in base 128, most significant
group first. Bit 7 marks each octet that has a successor in the same number. For example, an arc of
128 takes two octets (`81 00`). The first combined number can also take several octets.

[SNMP's BER rules](https://www.rfc-editor.org/rfc/rfc3417.html#section-8) require definite lengths.
A length from 0 to 127 fits in one octet. In the long form, the first octet has its high bit set.
Its low seven bits give the number of octets that follow to encode the length in big-endian order.
For example, `81 80` encodes 128. Leading zeroes in a long length are legal. INTEGER content has a different rule. Use the shortest signed two's-complement
representation, so positive 128 needs `00 80` to keep its sign. Fathom writes that form and also reads the padded
integers some agents send. A response to this GET can replace
the NULL with an OCTET STRING containing the device's name.

### SNMP wire tags

| Tag | Class / P-C | SNMP type | Wire notes |
| --- | --- | --- | --- |
| `0x02` | Universal / Primitive | `INTEGER` / `Integer32` | Signed 32-bit two's complement (`-2³¹..2³¹-1`) |
| `0x04` | Universal / Primitive | `OCTET STRING` | Raw bytes (UTF-8 for `SnmpAdminString`) |
| `0x05` | Universal / Primitive | `NULL` | Zero content bytes (used in GET/GETNEXT/GETBULK requests) |
| `0x06` | Universal / Primitive | `OBJECT IDENTIFIER` | 2..128 sub-identifiers (`0..2³²-1` each) |
| `0x30` | Universal / Constructed | `SEQUENCE` | Messages, `HeaderData`, `ScopedPDU`, varbind lists, varbinds |
| `0x40` | Application / Primitive | `IpAddress` | Exactly 4 octets (IPv4) |
| `0x41` | Application / Primitive | `Counter32` | Unsigned 32-bit monotonic counter (wraps modulo `2³²`) |
| `0x42` | Application / Primitive | `Gauge32` / `Unsigned32` | Unsigned 32-bit value. A gauge may rise or fall |
| `0x43` | Application / Primitive | `TimeTicks` | Hundredths of a second (`uint32`) |
| `0x44` | Application / Primitive | `Opaque` | Arbitrary nested BER bytes |
| `0x46` | Application / Primitive | `Counter64` | Unsigned 64-bit monotonic counter (**v2c/v3 only**) |
| `0x80` | Context / Primitive | `noSuchObject` | Zero-byte IMPLICIT NULL exception (v2c/v3 only) |
| `0x81` | Context / Primitive | `noSuchInstance` | Zero-byte IMPLICIT NULL exception (v2c/v3 only) |
| `0x82` | Context / Primitive | `endOfMibView` | Zero-byte IMPLICIT NULL exception (v2c/v3 only) |
| `0xA0`–`0xA8` | Context / Constructed | PDU | `GetRequest` (`A0`), `GetNext` (`A1`), `Response` (`A2`), `Set` (`A3`), `TrapV1` (`A4`), `GetBulk` (`A5`), `Inform` (`A6`), `TrapV2` (`A7`), `Report` (`A8`) |

## 2. SMIv2 types, table `INDEX` encoding, and `RowStatus`

A v1 agent cannot return `Counter64`. Fathom skips those instances on v1 walks and returns
`noSuchName` for a direct v1 GET. SMIv2 `BITS` uses an OCTET STRING with bit zero in the most
significant position of the first octet.

To identify a cell, append the encoded indexes to the column OID in the order listed in the row's
`INDEX` clause. For example, `ifInOctets.3` refers to the interface whose `ifIndex` is 3.
[SMIv2 §7.7](https://www.rfc-editor.org/rfc/rfc2578.html#section-7.7) defines the following encodings.

| INDEX column syntax | OID suffix encoding (RFC 2578 §7.7) | Example |
| --- | --- | --- |
| Non-negative integer | 1 arc per value | `ifIndex = 3` → `.3` |
| Fixed-length `OCTET STRING` (e.g. `MacAddress`, `SIZE (6)`) | `N` arcs (no length prefix) | `00:1A:2B:3C:4D:5E` → `.0.26.43.60.77.94` |
| Variable-length `OCTET STRING` (without `IMPLIED`) | length arc, then byte arcs | `"eth0"` → `.4.101.116.104.48` |
| Variable-length `OCTET STRING` (final index with `IMPLIED`, minimum length at least 1) | byte arcs only (no length prefix) | `"ops"` → `.111.112.115` |
| `OBJECT IDENTIFIER` | arc count then arcs, or just arcs for a final `IMPLIED` index | `1.3.6` → `.3.1.3.6` without `IMPLIED` |
| `IpAddress` | 4 arcs (one per octet) | `192.0.2.10` → `.192.0.2.10` |

### `RowStatus` lifecycle (RFC 2579 §2)

Send the creation request and the initial columns in one SET. Fathom's built-in agent checks
required columns and restricts changes to active rows for the two `SNMP-TARGET-MIB` tables.
For other tables, it applies the generic [`RowStatus` transitions](https://www.rfc-editor.org/rfc/rfc2579.html#section-2).
When writing to another agent, check that table's MIB for additional rules.

```mermaid
stateDiagram-v2
    [*] --> active : "createAndGo(4) — complete"
    [*] --> notInService : "createAndWait(5) — complete"
    [*] --> notReady : "createAndWait(5) — missing columns"
    notReady --> notInService : "SET missing columns"
    notInService --> active : "SET active(1)"
    active --> notInService : "SET notInService(2)"
    active --> [*] : "SET destroy(6)"
    notInService --> [*] : "SET destroy(6)"
    notReady --> [*] : "SET destroy(6)"
```

After a successful SET, read the row with a GET to see its new state. The response echoes the
values submitted. See [Write safely](../how-to/write-safely.md) for protected rows and spin locks.

## 3. Follow an SNMPv3 request

### USM

Here is a common first exchange with an unknown engine using an authenticated USM user.
The probe learns the engine ID. For authenticated requests, Fathom learns the authoritative
clock from an authenticated Report or response. A configured engine ID skips the probe.
An engine that accepts the initial clock can answer the first request directly.

```mermaid
sequenceDiagram
    participant M as Manager
    participant A as Agent
    M->>A: Discovery probe with empty engine ID
    A-->>M: Report with authoritative engine ID
    Note over M: Localize keys for this engine
    M->>A: Authenticated GET with initial clock
    opt Clock synchronization required
        A-->>M: Authenticated usmStatsNotInTimeWindows Report
        M->>A: Retry GET with synchronized boots and time
    end
    A-->>M: Authenticated response
```

With `AuthPriv`, the scoped PDU is also encrypted. The manager caches engine state for later
requests. See [USM discovery](https://www.rfc-editor.org/rfc/rfc3414.html#section-4).

### TSM

With TLS or DTLS, the transport authenticates peers and protects the bytes. SNMPv3 uses security
model 4, an empty `msgSecurityParameters` field and a plaintext scoped PDU inside the protected
transport. [Context discovery](https://www.rfc-editor.org/rfc/rfc5343.html) is separate from USM.
A manager can ask for `snmpEngineID.0` using the special context engine ID `80 00 00 00 06`.

## 4. Choose an exchange

| Exchange | Conventional ports | Framing and setup |
| --- | --- | --- |
| `UdpSnmpExchange` | UDP 161 for commands, 162 for notifications | One SNMP message per datagram. The default exchange. |
| `TcpSnmpExchange` | TCP 161 for commands | Use the outer BER length to delimit messages on the stream. |
| `TlsSnmpExchange` | TCP 10161 and 10162 | BER messages inside TLS over `SslStream`. |
| `DtlsSnmpExchange` | UDP 10161 and 10162 | DTLS 1.2 in the optional `Fathom.Snmp.Dtls` package. |

For engine-managed TSM, pair `TsmCodec` with an `ISnmpSecureExchange` and a v3 target without
a USM user. Set the destination port explicitly. The engine builds a retry pipeline from the
target and its resilience settings. Set `Retries = 0` for a reliable stream and check any named
retry policy. Creating a raw channel by hand leaves retries to the supplied exchange.

[The UDP mapping](https://www.rfc-editor.org/rfc/rfc3417.html#section-3.2) recommends support for
messages up to 1,472 octets. Fathom uses this as a starting GET budget and also honors a smaller
USM peer limit. A multi-binding GET can span several requests. On `tooBig` the channel can retry
with fewer bindings. A SET stays together. The built-in agent also limits community and
unauthenticated USM replies to 1,472 bytes. The actual path MTU can differ.

## 5. Interpret the result

| Observation | What to check |
| --- | --- |
| No usable reply before timeout | `SnmpUnreachableException` with `Reason == SnmpUnreachableReason.NoAnswer`. Silence alone cannot distinguish packet loss, a wrong community and a deliberate drop. |
| Missing object or instance on GET | v1 returns `noSuchName`. In v2c and v3, inspect the sample's `Value.IsException` (`Raw.IsException` in PowerShell) for `noSuchObject` or `noSuchInstance`. A typed read requiring a value can throw `SnmpNoSuchObjectException`. |
| End of a walk | A v1 `noSuchName` or v2c/v3 `endOfMibView` can terminate the walk normally. A subtree walk also ends on leaving that subtree. |
| Response with a PDU error | Check `SnmpErrorException.ErrorStatus` and `ErrorIndex`. A positive index names the binding starting at 1. Zero means the error identifies no particular binding. |
| USM Report | The channel handles discovery and clock synchronization. A credential-related Report can raise `SnmpAuthenticationException`. Some requests time out without a Report. |
| Reply violates the expected ordering or structure | `SnmpProtocolException` can identify failures such as a non-increasing walk OID. A discarded datagram may instead lead to a timeout. |

## Next steps

- [Security](security.md) — communities, USM, TSM, VACM, and secret protection.
- [RFC conformance](../reference/rfc-conformance.md) — implementation notes and test evidence.
- [Troubleshoot](../how-to/troubleshoot.md) — diagnosing timeouts, auth failures, and odd walks.
- [Errors and exceptions](../reference/errors.md) — the full exception hierarchy.
