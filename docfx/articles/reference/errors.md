# Errors

Catch `SnmpException` (`Fathom.Snmp`) for SNMP operation failures. A caller cancelling an
operation should handle `OperationCanceledException` separately. Configuration binding, host startup
and direct use of the BER reader or MIB importer have their own failure paths.

## The hierarchy

| Type | Where | Meaning | What to do |
| --- | --- | --- | --- |
| `SnmpException` | Fathom.Snmp.Wire | the base; abstract | `catch (SnmpException)` is "this SNMP operation failed"; `Target` names the device and `IsTransient` says whether asking again later may succeed with nothing changed |
| `SnmpUnreachableException` | Fathom.Snmp.Wire | the target could not be reached: every retransmit timed out, the breaker is open, the deadline passed, or this host could not send to it (no route, the interface down) | the one signal RFC 3413 gives; `EndPoint` names the target and `Reason` says which of the four; the poll logs it, says it to its readers as a failure, and asks again next tick |
| `SnmpOverloadedException` | Fathom.Snmp.Wire | a bound refused the exchange: the substrate's in-flight ceiling (`Exchange:InFlight`, `Exchange:Queue`) or a target's limits | carries `RetryAfter` when the bound can say |
| `SnmpMessageSizeException` | Fathom.Snmp.Wire | the message is larger than this host will send in one datagram; nothing was sent | a GET is split before this reaches you, so it is one binding or a SET too large for UDP: write less at once |
| `SnmpProtocolException` | Fathom.Snmp.Wire | the answer was not the protocol's: a datagram that could not be decoded where a reply was expected (the decoder's error is the inner exception), a reply that is not a Response or does not answer what was asked, a walk whose OIDs stopped increasing | a device speaking something else, a corrupted datagram, or a broken agent; a walk raises it after the rows it had already read |
| `SnmpRequestIdInUseException` | Fathom.Snmp.Wire | a request would leave under an id another request to the same target is waiting on; nothing was sent | the channels draw another id and never let it out; a caller handing an exchange its own ids does the same |
| `SnmpErrorException` | Fathom.Snmp.Wire | the agent answered with an error-status (RFC 3416 §4.2.5: `noSuchName`, `tooBig`, `wrongType`, ...) | `ErrorStatus` says what, and `Object` which object (the one `ErrorIndex` points at in the request that was sent); the constants are on `SnmpErrorStatus` |
| `SnmpAuthenticationException` | Fathom.Snmp.Core | a v3 exchange failed USM: wrong passphrase, wrong engine, a report the engine could not recover from | the credential, not the network; `Reason` says which (`UnknownUserName`, `WrongDigest`, `DecryptionError`, `UnsupportedSecurityLevel`, `NotInTimeWindow`, `UnknownEngineId`) and `Counter` the usmStats object a Report named |
| `SnmpRefusedException` | Fathom.Snmp.Core | a guard on a channel or on any level above it refused the operation: `AsReadOnly()` refused a SET, `WithinSubtree` refused an object outside its subtree | the caller's policy, applied |
| `FathomSetException` | Fathom.Snmp.Environment | a typed `SetAsync` on a scope or an environment that not every device took, thrown after all were tried | `Failures` says which devices and why; `Written` lists those that acknowledged the SET |
| `SnmpUnknownObjectException` | Fathom.Snmp.Core | a name the MIB could not resolve; `ObjectName` says which | import the module, or use the OID |
| `SmiImportException` | Fathom.Snmp.Core | a MIB module could not be imported; `Diagnostics` lists every `SmiDiagnostic` | not an `SnmpException`: a build-time failure of the corpus, not a wire failure |
| `SnmpNoSuchObjectException` | Fathom.Snmp.Wire | a v2c or v3 read returned an exception value (`noSuchObject`, `noSuchInstance`, or `endOfMibView`) where a value was required | check the OID or whether the device implements the object; handle absent objects before converting with `As<T>()` |
| `MibCompileException` | Fathom.Snmp.Core | runtime MIB compilation, signing, or validation failed (`MibAssemblyCompiler`) | inspect the compiler diagnostics in the message and fix the `.mib` text or imports |
| `BerException` | Fathom.Snmp.Asn | malformed BER encoding (bad tag, indefinite length, truncation, invalid OID, integer overflow) | not an `SnmpException`: thrown by `BerReader`/`BerLength` and wrapped as the inner exception of `SnmpProtocolException` on the wire |

## What is not an exception

- **A poll tick that fails** is logged (event 1006), counted (`FathomPollStatus.Failures`, the ticks of
  `fathom.poll.duration` tagged `error.type`) and said to every reader of the stream as data: one `SnmpVariableSample` for each object
  asked, whose `Failure` is the exception and whose `Value` is NULL. The cadence continues and the objects are asked
  again next tick.
- **A target that fails in a read across a scope** is that target's answer, not the end of the read: one sample for
  each object asked, with its `Failure`, stamped with the target, and the read goes on with the others. A read of one
  target throws, and so does a fold of one target's answer (`GetAsync`, `GetTableAsync`); a scope's
  `GetSubtreeAsync` and `GetVariablesAsync` give the failed target a set whose `Failure` says why, and a typed read of every
  target -- `GetAsync`, `GetTableAsync`, a module's `GetAsync<TSnapshot>` -- leaves it out. A module's read asks
  it once, not once a table. A text filter that reads the value never matches a failure.
- **A reload that cannot compose** is logged (event 1009) and the existing tree stays in service.
- **A dropped notification** is a count (`ISnmpNotificationReceiver.DroppedCount`) under a bounded receiver
  policy, never an exception on the receiving loop.
- **An unacknowledged inform** is `false` from `SendAsync` and event 1501, after every retransmit.

## Configuration errors

`FathomHost.From(file)` binds the configuration while constructing the host. Unknown keys and
invalid conversions can throw `InvalidOperationException` here, before `StartAsync` runs. See
[the binding example](../tutorial/06-configure-from-a-file.md#bind-it). Options validation can raise
`OptionsValidationException` when a host resolves or starts its services. Handle construction and
startup together when reporting configuration errors.

## Filtering

`channel` is the one the Setup block of [Compose a request](../how-to/compose-a-request.md#prerequisites) mints.

<!-- snippet: errors-filtering -->
```csharp
try
{
    SnmpVariableSet read = await channel.GetVariablesAsync(["sysName"]);
}
catch (SnmpUnreachableException unreachable)
{
    // the one thing every caller filters on: this target is not answering
    Console.WriteLine($"{unreachable.EndPoint}: {unreachable.Reason}");   // 10.0.0.1:161: NoAnswer
}
catch (SnmpErrorException error)
{
    Console.WriteLine($"{error.Target} said {error.ErrorStatus} for {error.Object}");   // an SnmpErrorStatus by name: NoSuchName, TooBig, ...
}
```

`SnmpUnreachableException.EndPoint` names the target, and `Reason` says why it could not be reached:
`NoAnswer` (silence past every retransmit), `CircuitOpen` (the breaker is open and nothing was sent),
`DeadlineExceeded` (the target's deadline passed), or `SendFailed` (this host could not send: the socket's own
error is the inner exception). `SnmpErrorStatus` holds the
RFC's constants (`NoSuchName`, `TooBig`, `BadValue`, `ReadOnly`, `GenErr`, `NoAccess`, ...) to compare against.

## Next

- [Diagnostics](diagnostics.md): every logged event by id.
- [Add resilience](../how-to/resilience.md): what turns silence into an open breaker.
