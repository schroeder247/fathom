// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What AgentX says of itself</b>: a client span and a duration per PDU a master asks a subagent, beneath the span of
/// the SNMP request that needed it; a server span per PDU a subagent answers; and the instruments of
/// <see cref="SnmpAgentXTelemetryNames"/>. One per meter factory, whoever asks, since a master and its subagents in one
/// process share a meter and its observed amounts must be told once.
/// </summary>
/// <remarks>AgentX carries no trace context, so a subagent's spans are traces of their own, as an agent's are.</remarks>
internal sealed class AgentXTelemetry
{
    private static readonly ActivitySource Source = FathomTelemetry.SourceOf<AgentXTelemetry>();
    private static readonly ConditionalWeakTable<IMeterFactory, AgentXTelemetry> Hosted = [];

    private readonly ConcurrentDictionary<SnmpAgentXMaster, byte> _masters = new();
    private readonly Counter<long> _dispatched;
    private readonly Histogram<double> _dispatches;
    private readonly Counter<long> _timeouts;
    private readonly Counter<long> _notifications;
    private readonly Counter<long> _opened;

    private AgentXTelemetry(Meter meter)
    {
        meter.CreateObservableUpDownCounter(SnmpAgentXTelemetryNames.Sessions, () => _masters.Keys.Sum(master => master.OpenSessions.Count), "{session}", "Subagent sessions open on the master");
        meter.CreateObservableUpDownCounter(SnmpAgentXTelemetryNames.Registrations, () => _masters.Keys.Sum(master => master.Registry.Count), "{registration}", "Registrations in force on the master");
        _dispatched = meter.CreateCounter<long>(SnmpAgentXTelemetryNames.Dispatched, "{pdu}", "PDUs the master sent subagents for SNMP requests");
        _dispatches = meter.CreateHistogram(SnmpAgentXTelemetryNames.DispatchDuration, "s", "How long a subagent took to answer the master", advice: FathomTelemetry.Seconds);
        _timeouts = meter.CreateCounter<long>(SnmpAgentXTelemetryNames.Timeouts, "{pdu}", "PDUs a subagent did not answer in time");
        _notifications = meter.CreateCounter<long>(SnmpAgentXTelemetryNames.Notifications, "{notification}", "Notifications subagents sent the master");
        _opened = meter.CreateCounter<long>(SnmpAgentXTelemetryNames.Opened, "{session}", "Sessions a subagent opened with its master");
    }

    /// <summary>What a part measures on: the meter of the host's factory, or the package's own.</summary>
    /// <param name="meters">The host's factory, when there is one.</param>
    public static AgentXTelemetry Of(IMeterFactory? meters) => meters is null ? Bare.Telemetry : Hosted.GetValue(meters, static factory => new(factory.Create(FathomTelemetry.MeterOf<AgentXTelemetry>())));

    // Made when the first part with no host is, so a host's own process never has both.
    private static class Bare
    {
        public static readonly AgentXTelemetry Telemetry = new(new Meter(FathomTelemetry.MeterOf<AgentXTelemetry>()));
    }

    /// <summary>A master is running: its sessions and registrations are told until this is disposed.</summary>
    public Running Run(SnmpAgentXMaster master)
    {
        _masters.TryAdd(master, 0);
        return new Running(this, master);
    }

    /// <summary>A PDU on its way to a subagent, until it is disposed.</summary>
    public Dispatch Dispatching(AgentXPduType type, AgentXMasterSession session, TimeProvider clock)
    {
        _dispatched.Add(1, new KeyValuePair<string, object?>(SnmpAgentXTelemetryNames.TagPdu, Word(type)));
        return new Dispatch(this, type, Start(Span(type), ActivityKind.Client, session.Description), clock);
    }

    /// <summary>A PDU a subagent did not answer in time.</summary>
    public void TimedOut(AgentXMasterSession session) => _timeouts.Add(1, new KeyValuePair<string, object?>(SnmpAgentXTelemetryNames.TagSubagent, session.Description));

    /// <summary>A subagent opened a session.</summary>
    public void Opened(string subagent) => _opened.Add(1, new KeyValuePair<string, object?>(SnmpAgentXTelemetryNames.TagSubagent, subagent));

    /// <summary>A notification a subagent sent arrived: counted, and the span its readers link to, until disposed.</summary>
    public Activity? Notified(AgentXMasterSession session, Oid trap)
    {
        _notifications.Add(1, new KeyValuePair<string, object?>(SnmpAgentXTelemetryNames.TagSubagent, session.Description));
        return Start(SnmpAgentXTelemetryNames.SpanNotify, ActivityKind.Consumer, session.Description)?.SetTag(FathomTelemetryNames.TagTrapOid, trap.ToString());
    }

    /// <summary>A subagent's notification on its way to its master.</summary>
    public static Activity? Notifying(string subagent, Oid trap)
        => Start(SnmpAgentXTelemetryNames.SpanNotify, ActivityKind.Producer, subagent)?.SetTag(FathomTelemetryNames.TagTrapOid, trap.ToString());

    /// <summary>A subagent answers what its master dispatched.</summary>
    public static Activity? Answering(string subagent, AgentXPduType type) => Start(Span(type), ActivityKind.Server, subagent);

    private static Activity? Start(string? name, ActivityKind kind, string subagent)
        => name is not null && Source.HasListeners()
            ? Source.StartActivity(name, kind, parentContext: default, [new(SnmpAgentXTelemetryNames.TagSubagent, subagent)])
            : null;

    // The PDUs that carry an SNMP request (RFC 2741 §7.2), which are the ones worth a span; the rest keep the session.
    private static string? Span(AgentXPduType type) => type switch
    {
        AgentXPduType.Get => SnmpAgentXTelemetryNames.SpanGet,
        AgentXPduType.GetNext => SnmpAgentXTelemetryNames.SpanGetNext,
        AgentXPduType.GetBulk => SnmpAgentXTelemetryNames.SpanGetBulk,
        AgentXPduType.TestSet => SnmpAgentXTelemetryNames.SpanTestSet,
        AgentXPduType.CommitSet => SnmpAgentXTelemetryNames.SpanCommitSet,
        AgentXPduType.UndoSet => SnmpAgentXTelemetryNames.SpanUndoSet,
        AgentXPduType.CleanupSet => SnmpAgentXTelemetryNames.SpanCleanupSet,
        _ => null,
    };

    private static string Word(AgentXPduType type) => Span(type)!["AgentX ".Length..];

    /// <summary>A running master, until it stops.</summary>
    public readonly struct Running(AgentXTelemetry telemetry, SnmpAgentXMaster master) : IDisposable
    {
        public void Dispose() => telemetry._masters.TryRemove(master, out _);
    }

    /// <summary>One PDU and the wait for its answer.</summary>
    public readonly struct Dispatch(AgentXTelemetry telemetry, AgentXPduType type, Activity? activity, TimeProvider clock) : IDisposable
    {
        private readonly long _started = clock.GetTimestamp();

        /// <summary>The subagent answered. An error-status is an answer: it is tagged, and the span is not in error.</summary>
        public void Answered(AgentXResponse response)
        {
            string? error = response.Succeeded ? null : response.Status.RfcName;
            if (error is not null) activity?.SetTag(FathomTelemetryNames.TagErrorType, error);
            Record(error);
        }

        /// <summary>It did not, and why.</summary>
        public void Failed(Exception failure)
        {
            activity.Fail(failure);
            Record(FathomErrorType.Of(failure));
        }

        private void Record(string? error)
        {
            var tags = new TagList { { SnmpAgentXTelemetryNames.TagPdu, Word(type) } };
            if (error is not null) tags.Add(FathomTelemetryNames.TagErrorType, error);
            telemetry._dispatches.Record(clock.GetElapsedTime(_started).TotalSeconds, tags);
        }

        public void Dispose() => activity?.Dispose();
    }
}
