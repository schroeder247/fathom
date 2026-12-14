<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Conventions

The binding contract for code in this repository is `docs/CONVENTIONS.md`, read before any change; the
maintainer's general C# design philosophy above it is applied to this SDK in
`docs/PHILOSOPHY-APPLIED.md`, with the five design audits in `docs/PHILOSOPHY.md`. This page is the short form, with the type that holds each rule today.

## Investigate the language and framework first

Hand-rolling is the last resort. Reach for `IAsyncEnumerable<T>` and the BCL's async LINQ, `PeriodicTimer`
on a `TimeProvider`, `System.Threading.Channels`, `FrozenDictionary`, keyed DI, `IOptionsMonitor<T>`,
`IChangeToken`, Polly through `Microsoft.Extensions.Resilience`, service discovery, `IMeterFactory`,
`ActivitySource`. A hand-roll is allowed only as a minimal adapter over a built-in interface, with the reason
written beside it (the engine-id file lock in `Fathom.Snmp.Wire` is the worked example).

## Design around the protocol

Batch objects into one PDU; GETBULK for tables; retransmit by request id with the same bytes; one shared
UDP substrate demultiplexed by request id; poll only what is due. The API is the most native C# expression
of that: efficiency on the wire and ergonomics for the caller are one goal.

## Compose with decorators over interfaces

A cross-cutting behaviour on a channel is a decorator over `ISnmpChannel` (`SnmpChannelDecorator`), exposed
as a fluent extension: `AsReadOnly()`, `WithinSubtree(...)`. A behaviour on a tier is a decorator over the
node: `Logged(logger)`, `WithNames(mib)`. Environment-wide decoration is `AddSnmpChannelDecorator(decorate)`,
applied by the factory to every channel it mints, first registered outermost. There is no pipeline
framework.

## Handlers and events are different things

Handlers live on the channel and see an exchange out and in. Events come after, above the channel: a poll
turns what the channel let through into a stream of samples, and a reaction is LINQ over the stream
(`await foreach`, `Where`, `Windows(width)`), never a callback on the channel.

## Everything is DI-composable

Registration is `Add{Feature}` on `IServiceCollection` in the library's own namespace (`Fathom`):
`AddFathom` (with a section, or with `snmp => …` for the configuration in code — the one door), `AddSnmpMib`,
`AddSnmpChannelDecorator`, `AddSnmpNotificationSender`, `AddSnmpAgent`. Every verb writes the one options
graph (`FathomConfiguration`), so a verb and a file compose in either order. Multi-instance surfaces are
factories with one `Create(string name)` (`ISnmpChannelFactory`, `ISnmpNotificationReceiverFactory`,
`ISnmpAgentHostFactory`, `ISnmpNotificationSenderFactory`), and keyed services are the veneer over them.
Dependencies resolve at composition, never per operation.

## Configuration is derived from the components

A configurable component is one options type carrying `[OptionsSection("watches", ...)]`; the source generator
folds every such type into the graph and into `FathomConfigurationSection`, which the composition root switches
over exhaustively. There is no list of sections, keys or exemptions anywhere — a section that exists has a
key, and a section that exists is composed. A verb that would take a value a file cannot say is refused at
build time (`FA1001`); a payload only code can supply (an agent's state, a decorator) is `internal` on the graph.

## Invariants fall out of the collection type

A name declared twice is one entry because the section is a map; a target IS its values because `SnmpTarget`
is a record; the approved PowerShell verbs are `Verbs*` constants, so an unapproved verb does not compile.

## Request/reply versus streaming

Request/reply (`GET`, `GETNEXT`, `GETBULK`, `SET`) is a direct `await` at the leaf; retransmit and per-attempt
timeout are substrate concerns at the exchange. A stream (a walk, a poll, the plane, a receiver) is
`IAsyncEnumerable<T>`; a query over it is LINQ; every reader has its own bounded channel with a declared
policy (`FathomStreamPolicy`, lossless by default).

## Naming

Honour the RFC's name for anything the RFCs name (`Varbind`, `Pdu`, `Community`, `Usm`, `Vacm`, `Counter32`,
`TimeTicks`), then C# conventions on top. An instance with context is an `SnmpVariable*`
(`SnmpVariableSample`, `SnmpVariableSet`, `SnmpVariableScope`); the wire pair is `Varbind`. What ships is named
`Fathom.Snmp` (the projects, assemblies and NuGet IDs `Fathom.Snmp.*`, the module `Fathom.Snmp`, the OS packages
`fathom-snmp`), because "fathom" alone is other projects' name in those registries; the namespace you write is
`Fathom`, and the command is `fathom`.

## Testing

Four layers: the wire against `System.Formats.Asn1` and the RFC vectors; the core against served twins on
loopback with a `FakeTimeProvider`; the tiers (CLI, PowerShell, templates) against a served device; the lab
(`tests/Fathom.Snmp.Integration.Tests`) against real net-snmp agents and a real Zabbix, opt-in. Every test project
pins its own case count. Design-conformance tests (`DesignConformanceTests`) lock the event catalogue to the
attributes, the naming rules to the types, and every `Add*` verb to a container that validates.
