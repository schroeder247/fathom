// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// The messages, source-generated. <see cref="LoggerMessageAttribute"/> emits a strongly typed, allocation-free
/// write per event — no boxing of the arguments, no format string parsed at runtime, and an
/// <c>IsEnabled</c> check ahead of any of it, so a disabled level costs a branch.
/// </summary>
internal static partial class FathomLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Debug, Message = "{Node}: {Verb} {What}")]
    public static partial void ReadStarting(ILogger logger, string node, string verb, string what);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Debug, Message = "{Node}: {Verb} yielded {Samples} sample(s) in {Elapsed:0.#}ms")]
    public static partial void ReadCompleted(ILogger logger, string node, string verb, long samples, double elapsed);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning, Message = "{Node}: {Verb} {What} failed after {Samples} sample(s)")]
    public static partial void ReadFailed(ILogger logger, Exception error, string node, string verb, string what, long samples);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Debug, Message = "{Node}: {Verb} cancelled after {Samples} sample(s)")]
    public static partial void ReadCancelled(ILogger logger, string node, string verb, long samples);

    /// <summary>Per sample, and therefore Trace: the level you turn on to chase one value, never in production.</summary>
    [LoggerMessage(EventId = 1004, Level = LogLevel.Trace, Message = "{Node}: {ObjectName} = {Value}")]
    public static partial void Sample(ILogger logger, string node, string objectName, SnmpValue value);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Information, Message = "{Node}: watching {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s")]
    public static partial void Watching(ILogger logger, string node, int objects, double interval, double offset);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "{Node}: tick {Tick} failed; the cadence continues and the objects are asked again next tick")]
    public static partial void PollFailed(ILogger logger, Exception error, string node, long tick);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Information, Message = "{Node}: polling {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s")]
    public static partial void Polling(ILogger logger, string node, int objects, double interval, double offset);

    // A node that keeps failing says so once, at Warning (1002, 1006), then at Debug each time after, and once more when
    // it answers again: an outage costs a line per state change, not a line per tick (beta PERF-004).
    [LoggerMessage(EventId = 1040, Level = LogLevel.Debug, Message = "{Node}: tick {Tick} failed too ({Failures} in a row): {Reason}")]
    public static partial void PollFailedAgain(ILogger logger, string node, long tick, long failures, string reason);

    [LoggerMessage(EventId = 1041, Level = LogLevel.Information, Message = "{Node}: tick {Tick} answered again, after {Failures} failed tick(s)")]
    public static partial void PollRecovered(ILogger logger, string node, long tick, long failures);

    [LoggerMessage(EventId = 1042, Level = LogLevel.Debug, Message = "{Node}: {Verb} {What} failed too ({Failures} in a row): {Reason}")]
    public static partial void ReadFailedAgain(ILogger logger, string node, string verb, string what, long failures, string reason);

    [LoggerMessage(EventId = 1043, Level = LogLevel.Information, Message = "{Node}: {Verb} {What} answered again, after {Failures} failed read(s)")]
    public static partial void ReadRecovered(ILogger logger, string node, string verb, string what, long failures);

    [LoggerMessage(EventId = 1037, Level = LogLevel.Information, Message = "{Node}: not polling {Objects}: the device's capabilities statement says it does not implement them")]
    public static partial void NotImplemented(ILogger logger, string node, string objects);

    [LoggerMessage(EventId = 1038, Level = LogLevel.Warning, Message = "{Definition}")]
    public static partial void Unused(ILogger logger, string definition);

    [LoggerMessage(EventId = 1039, Level = LogLevel.Warning, Message = "{Declaration}")]
    public static partial void Doubled(ILogger logger, string declaration);

    [LoggerMessage(EventId = 1046, Level = LogLevel.Information, Message = "Configuration key '{Key}' was written over HTTP by '{User}'")]
    public static partial void ConfigurationWritten(ILogger logger, string key, string user);

    [LoggerMessage(EventId = 1047, Level = LogLevel.Warning, Message = "A write of config key '{Key}' over HTTP by '{User}' was refused: {Reason}")]
    public static partial void ConfigurationWriteRefused(ILogger logger, string key, string user, string reason);

    [LoggerMessage(EventId = 1008, Level = LogLevel.Information, Message = "{Node}: the config changed; {Targets} target(s), polls: {Added} started, {Removed} stopped, {Kept} kept")]
    public static partial void Reconciled(ILogger logger, string node, int targets, int added, int removed, int kept);

    [LoggerMessage(EventId = 1009, Level = LogLevel.Error, Message = "{Node}: the config changed but the tree could not follow it; the tree is as it was")]
    public static partial void ReconcileFailed(ILogger logger, string node, Exception failure);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Information, Message = "'{Service}' resolved to {Endpoints} endpoint(s)")]
    public static partial void Discovered(ILogger logger, string service, int endpoints);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Warning, Message = "'{Service}' could not be resolved; its last known endpoints stand")]
    public static partial void DiscoveryFailed(ILogger logger, Exception failure, string service);

    [LoggerMessage(EventId = 1013, Level = LogLevel.Information, Message = "the MIB corpus was imported again (generation {Generation}): {Nodes} node(s); the tree composes over the new names")]
    public static partial void CorpusReloaded(ILogger logger, int generation, int nodes);

    [LoggerMessage(EventId = 1014, Level = LogLevel.Error, Message = "the MIB corpus changed but could not be imported again; the corpus is as it was")]
    public static partial void CorpusReloadFailed(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 1015, Message = "policy '{Policy}' matched {Target}: {Message}")]
    public static partial void PolicyMatched(ILogger logger, LogLevel level, string policy, string target, string message);

    [LoggerMessage(EventId = 1016, Level = LogLevel.Information, Message = "policy '{Policy}' denies {Target}; it is not composed")]
    public static partial void PolicyDenied(ILogger logger, string policy, string target);

    [LoggerMessage(EventId = 1017, Level = LogLevel.Information, Message = "policy '{Policy}' is in force at {Target}: {ObjectName} = {Value}")]
    public static partial void PolicyActivated(ILogger logger, string policy, string target, string objectName, SnmpValue value);

    [LoggerMessage(EventId = 1018, Level = LogLevel.Information, Message = "policy '{Policy}' is released at {Target}: {ObjectName} = {Value}")]
    public static partial void PolicyReleased(ILogger logger, string policy, string target, string objectName, SnmpValue value);

    [LoggerMessage(EventId = 1019, Level = LogLevel.Information, Message = "policy '{Policy}' is released at {Target}: its hold of {Holds} has passed")]
    public static partial void PolicyExpired(ILogger logger, string policy, string target, TimeSpan holds);

    /// <remarks>
    /// <paramref name="details"/> carries the target itself as log tags, and it is the one place the
    /// <c>[Secret]</c> classification becomes load-bearing for logging: <c>SnmpTarget.Community</c> and the
    /// USM passphrases are marked, so a host that calls <c>EnableRedaction()</c> has the registered
    /// <c>ErasingRedactor</c> erase them before the record reaches a sink. Without some method handing the
    /// pipeline something classified, the redactor <c>AddFathom</c> registers could never fire (G16).
    /// <para>
    /// <c>AddFathom</c> does not call <c>EnableRedaction()</c>: a library reconfiguring its host's logging
    /// pipeline would change the host's own records too. The SDK supplies the classification; the host
    /// decides whether to redact. Where Fathom <i>is</i> the host -- a <c>FathomHost</c>, which is
    /// what the PowerShell module and the CLI run on -- it enables redaction, so the shell's streams and the
    /// CLI's stderr only ever see the erased value.
    /// </para>
    /// </remarks>
    [LoggerMessage(EventId = 1020, Level = LogLevel.Information, Message = "{Target} is {Model}{Vendor} and implements {Modules}")]
    public static partial void Identified(ILogger logger, string target, string model, string vendor, string modules, [LogProperties] SnmpTarget details);

    [LoggerMessage(EventId = 1021, Level = LogLevel.Warning, Message = "{Target} could not be identified; it is composed as declared")]
    public static partial void IdentifyFailed(ILogger logger, Exception exception, string target);

    [LoggerMessage(EventId = 1022, Level = LogLevel.Information, Message = "{Service} reaches {Count} neighbour(s) of {Seed}: {Addresses}")]
    public static partial void Explored(ILogger logger, string service, int count, string seed, string addresses);

    [LoggerMessage(EventId = 1023, Message = "{Environment}/{Scope}/{Target}: {ObjectName} = {Value} at {At}")]
    public static partial void Sample(ILogger logger, LogLevel level, string? environment, string? scope, string? target, string objectName, SnmpValue value, DateTimeOffset at);

    [LoggerMessage(EventId = 1024, Level = LogLevel.Error, Message = "sink '{Sink}' ({Kind}) stopped on a failure; the plane continues without it")]
    public static partial void SinkFailed(ILogger logger, Exception exception, string sink, string kind);

    [LoggerMessage(EventId = 1025, Level = LogLevel.Information, Message = "sink '{Sink}' ({Kind}) is fed{Where}")]
    public static partial void SinkStarted(ILogger logger, string sink, string kind, string where);

    [LoggerMessage(EventId = 1026, Level = LogLevel.Error, Message = "the changed config's sinks were refused; the sinks fed before stay as they were")]
    public static partial void SinksRefused(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1027, Level = LogLevel.Warning, Message = "the followed config's change was not taken; the last good config stays live: {Reason}")]
    public static partial void ConfigurationChangeRefused(ILogger logger, string reason);

    [LoggerMessage(EventId = 1028, Level = LogLevel.Information, Message = "the followed config validates again; its change is taken")]
    public static partial void ConfigurationChangeTaken(ILogger logger);

    [LoggerMessage(EventId = 1057, Level = LogLevel.Information, Message = "the socket set of {Exchange} follows its changed Exchange words: {Sockets} socket(s) of its own, bound to {Bind}; requests go out on it from now, and the set it replaces closes once what it waits for has answered")]
    public static partial void ExchangeFollowed(ILogger logger, string exchange, int sockets, string bind);

    [LoggerMessage(EventId = 1058, Level = LogLevel.Warning, Message = "the socket set of {Exchange} could not be opened from its changed Exchange words, so the set in use stays in use: {Reason}")]
    public static partial void ExchangeNotFollowed(ILogger logger, Exception failure, string exchange, string reason);

    [LoggerMessage(EventId = 1059, Level = LogLevel.Debug, Message = "the socket set of {Exchange} is open: {Sockets} socket(s) of its own, bound to {Bind}")]
    public static partial void ExchangeOpened(ILogger logger, string exchange, int sockets, string bind);

    [LoggerMessage(EventId = 1029, Level = LogLevel.Warning, Message = "'{Service}' names no target in {Environment}, so it explores nothing; the environment holds {Targets}")]
    public static partial void SeedUnknown(ILogger logger, string service, string environment, string targets);

    [LoggerMessage(EventId = 1030, Level = LogLevel.Warning, Message = "rule '{Message}' could not be judged against {Target} {ObjectName}; the other rules continue, and this one is still asked of every sample, its later failures unsaid")]
    public static partial void RuleFailed(ILogger logger, Exception exception, string message, string? target, string objectName);

    [LoggerMessage(EventId = 1031, Level = LogLevel.Error, Message = "the plane's {Reader} stopped on a failure; the plane and its other readers continue")]
    public static partial void ReaderFailed(ILogger logger, Exception exception, string reader);

    [LoggerMessage(EventId = 1036, Level = LogLevel.Error, Message = "an identify pass failed; the devices are as the last pass left them, and the next pass runs on the cadence")]
    public static partial void IdentifyPassFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1035, Level = LogLevel.Error, Message = "a policy's hold on {Target} ended but the tree could not be routed again; its polls stay as they were until the next change")]
    public static partial void HoldLiftFailed(ILogger logger, Exception exception, string target);

    [LoggerMessage(EventId = 1032, Level = LogLevel.Warning, Message = "a reader of the plane fell behind: its buffer of {Buffer} sample(s) is full, so its oldest samples give way to the newest; the polls do not wait")]
    public static partial void ReaderFellBehind(ILogger logger, int buffer);

    [LoggerMessage(EventId = 1033, Level = LogLevel.Information, Message = "a reader of the plane caught up, having dropped {Dropped} sample(s) while it was behind")]
    public static partial void ReaderCaughtUp(ILogger logger, long dropped);

    [LoggerMessage(EventId = 1034, Level = LogLevel.Information, Message = "{Service} leaves {Count} neighbour(s) in none of its Networks: {Addresses}")]
    public static partial void NeighborsOutside(ILogger logger, string service, int count, string addresses);

    [LoggerMessage(EventId = 1052, Level = LogLevel.Warning, Message = "the secret store '{Store}' ({Kind}) could not give every secret again; those read before stay in use: {Reason}")]
    public static partial void SecretsStale(ILogger logger, string store, string kind, string reason);

    [LoggerMessage(EventId = 1053, Level = LogLevel.Information, Message = "the secret store '{Store}' ({Kind}) gives every secret again")]
    public static partial void SecretsReadAgain(ILogger logger, string store, string kind);

    [LoggerMessage(EventId = 1054, Level = LogLevel.Information, Message = "{Count} secret(s) changed in the store '{Store}' ({Kind}); what uses them is made again")]
    public static partial void SecretsRotated(ILogger logger, int count, string store, string kind);

    [LoggerMessage(EventId = 1010, Message = "{Message}: {Device} {ObjectName} = {Value} at {At:O}")]
    public static partial void Rule(ILogger logger, LogLevel level, string message, string device, [TagName("Environment")] string? environment, [TagName("Scope")] string? scope, [TagName("Target")] string? target, [TagName("Interface")] string? @interface, string objectName, string value, DateTimeOffset at);

    [LoggerMessage(EventId = 1055, Message = "cleared after {Duration}: {Message}: {Device} {ObjectName} = {Value} at {At:O}")]
    public static partial void RuleCleared(ILogger logger, LogLevel level, string? duration, string message, string device, [TagName("Environment")] string? environment, [TagName("Scope")] string? scope, [TagName("Target")] string? target, [TagName("Interface")] string? @interface, string objectName, string value, DateTimeOffset at);

    [LoggerMessage(EventId = 1056, Level = LogLevel.Error, Message = "sink '{Name}' could not deliver an alert to {Host}, and gave it up: {Alert}")]
    public static partial void AlertUndelivered(ILogger logger, Exception exception, string name, string host, string alert);
}
