// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What a listener or a receiver says of the messages it takes</b>: a server span and a duration per request its agent
/// answers, a consumer span and a count per notification, and a count of what it refused, with why. Every transport
/// holds one, so an agent is measured alike over UDP, TCP, TLS and DTLS.
/// </summary>
/// <remarks>
/// SNMP carries no trace context, so each is a trace of its own: the loops these run in leave the span they were
/// started under (<see cref="FathomTelemetry.Detach"/>). A requester is on the span and never on a metric, since who asks
/// is not this side's to bound.
/// </remarks>
internal sealed class SnmpServerTelemetry(FathomMetrics? metrics, string transport, TimeProvider? clock = null)
{
    /// <summary>The message could not be read as SNMP.</summary>
    public const string Undecodable = "undecodable";

    /// <summary>The agent chose silence, as it does for a community it does not accept.</summary>
    public const string Declined = "declined";

    /// <summary>A v3 message came at less than its user's provisioned level.</summary>
    public const string BelowLevel = "below_level";

    /// <summary>A v3 message reached a listener with no engine to open it.</summary>
    public const string NoEngine = "no_engine";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>What it measures on.</summary>
    public FathomMetrics Metrics { get; } = metrics ?? FathomMetrics.Unhosted;

    /// <summary>Where it listens, once it does: on every span, so a process with several agents tells them apart.</summary>
    public IPEndPoint? EndPoint { get; set; }

    /// <summary><paramref name="agent"/>, each request it answers measured.</summary>
    public ISnmpAgent Observe(ISnmpAgent agent) => new Observed(this, agent);

    /// <summary>A message got no further, and why.</summary>
    /// <param name="reason">One of this type's words, or the usmStats counter that says it.</param>
    public void Refused(string reason) => Metrics.Refused(transport, reason == UsmEngine.BelowLevel ? BelowLevel : reason);

    /// <summary>A message as the notification it is, received: the span it ends is what the notification's reader links to.</summary>
    /// <exception cref="SnmpException">It is not a notification.</exception>
    public SnmpNotification Receive(SnmpMessage message, IPEndPoint source, TimeProvider time)
    {
        bool inform = message.Pdu.Type is PduType.InformRequest;
        using Activity? activity = Start(inform ? FathomTelemetryNames.SpanInform : FathomTelemetryNames.SpanTrap, ActivityKind.Consumer, message.Version, source);
        try
        {
            SnmpNotification notification = SnmpNotification.From(message, source, time);
            activity?.SetTag(FathomTelemetryNames.TagTrapOid, notification.TrapOid.ToString());
            Metrics.NotificationReceived(inform, message.Version, transport);
            return notification;
        }
        catch (Exception malformed)
        {
            activity.Fail(malformed);
            Refused(Undecodable);
            throw;
        }
    }

    private Activity? Start(string name, ActivityKind kind, SnmpVersion version, IPEndPoint? from)
    {
        if (!FathomTracing.Source.HasListeners()) return null;
        var tags = new TagList
        {
            { FathomTelemetryNames.TagVersion, FathomMetrics.VersionOf(version) },
            { FathomTelemetryNames.TagNetworkTransport, transport },
        };
        if (EndPoint is { } at)
        {
            tags.Add(FathomTelemetryNames.TagServerAddress, at.Address.ToString());
            tags.Add(FathomTelemetryNames.TagServerPort, at.Port);
        }

        if (from is not null)
        {
            tags.Add(FathomTelemetryNames.TagClientAddress, from.Address.ToString());
            tags.Add(FathomTelemetryNames.TagClientPort, from.Port);
        }

        return FathomTracing.Source.StartActivity(name, kind, parentContext: default, tags);
    }

    private sealed class Observed(SnmpServerTelemetry telemetry, ISnmpAgent inner) : ISnmpStagingAgent
    {
        bool ISnmpStagingAgent.CanStage => inner is ISnmpStagingAgent { CanStage: true };

        public async ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            // A notification is the receiver application's to measure (Receive), as it is that application's to accept.
            if (SpanOf(request.Pdu.Type) is not { } span) return await inner.HandleAsync(request, context, cancellationToken).ConfigureAwait(false);

            using Activity? activity = telemetry.Start(span, ActivityKind.Server, request.Version, context.Source);
            long started = telemetry._clock.GetTimestamp();
            void Served(string? error) => telemetry.Metrics.Served(span, request.Version, telemetry.Transport, telemetry._clock.GetElapsedTime(started), error);
            try
            {
                SnmpMessage? reply = await inner.HandleAsync(request, context, cancellationToken).ConfigureAwait(false);
                if (reply is null)
                {
                    activity?.SetTag(FathomTelemetryNames.TagErrorType, Declined);
                    telemetry.Refused(Declined);
                    return null;
                }

                // An error-status is an answer: it is tagged, and the span is not in error, because the agent did not fail.
                string? error = reply.Pdu.Status is SnmpErrorStatus.NoError ? null : reply.Pdu.Status.RfcName;
                if (error is not null) activity?.SetTag(FathomTelemetryNames.TagErrorType, error);
                Served(error);
                return reply;
            }
            catch (Exception failure)
            {
                activity.Fail(failure);
                Served(FathomErrorType.Of(failure));
                throw;
            }
        }

        private static string? SpanOf(PduType type) => type switch
        {
            PduType.GetRequest => FathomTelemetryNames.SpanGet,
            PduType.GetNextRequest => FathomTelemetryNames.SpanGetNext,
            PduType.GetBulkRequest => FathomTelemetryNames.SpanGetBulk,
            PduType.SetRequest => FathomTelemetryNames.SpanSet,
            _ => null,
        };
    }

    private string Transport => transport;
}

/// <summary>
/// <b>The sessions beneath a TCP, TLS or DTLS transport</b>: how long each took to set up, and how many are open. A
/// session outlives the operation that needed it and serves many others, so its span is a trace of its own that the
/// operations link to, on a source of its own (<see cref="FathomTracing.SessionsSourceName"/>), as .NET's own
/// connection spans are.
/// </summary>
/// <param name="metrics">What it measures on; the package's own meter when <see langword="null"/>.</param>
/// <param name="transport">The transport as the log says it: <c>TCP</c>, <c>TLS</c>, <c>DTLS</c>.</param>
/// <param name="client">Whether this side opens the sessions, or accepts them.</param>
/// <param name="clock">The clock a setup is timed on.</param>
internal sealed class SnmpSessionTelemetry(FathomMetrics? metrics, string transport, bool client, TimeProvider clock)
{
    private readonly FathomMetrics _metrics = metrics ?? FathomMetrics.Unhosted;
#pragma warning disable CA1308 // a tag's value, which the semantic conventions write in lower case; not a normalisation for comparison
    private readonly string _transport = transport.ToLowerInvariant();
#pragma warning restore CA1308
    private readonly string _role = client ? "client" : "server";
    private readonly bool _client = client;
    private readonly TimeProvider _clock = clock;

    /// <summary>A session is being set up, until it opens, fails, or this is disposed.</summary>
    /// <param name="peer">Who with.</param>
    public Setup Begin(IPEndPoint peer) => new(this, peer);

    /// <summary>One setup: a span that ends when the session is open or has failed. Its caller's ambient span is back once it is disposed.</summary>
    public sealed class Setup : IDisposable
    {
        private readonly SnmpSessionTelemetry _sessions;
        private readonly long _started;
        private readonly FathomTelemetry.Detached _ambient;
        private readonly Activity? _activity;

        internal Setup(SnmpSessionTelemetry sessions, IPEndPoint peer)
        {
            _sessions = sessions;
            _started = sessions._clock.GetTimestamp();
            ActivityLink[] cause = SnmpClientTelemetry.Current is { } operation ? [new ActivityLink(operation.Context)] : [];
            _ambient = FathomTelemetry.Detach();
            if (!FathomTracing.Sessions.HasListeners()) return;
            var tags = new TagList
            {
                { FathomTelemetryNames.TagSessionTransport, sessions._transport },
                { FathomTelemetryNames.TagSessionRole, sessions._role },
                { sessions._client ? FathomTelemetryNames.TagServerAddress : FathomTelemetryNames.TagClientAddress, peer.Address.ToString() },
                { sessions._client ? FathomTelemetryNames.TagServerPort : FathomTelemetryNames.TagClientPort, peer.Port },
            };
            _activity = FathomTracing.Sessions.StartActivity(
                FathomTelemetryNames.SpanSessionSetup, sessions._client ? ActivityKind.Client : ActivityKind.Server, parentContext: default, tags, cause);
        }

        /// <summary>The session is open. Its loops may be started now: no span is ambient.</summary>
        public Open Opened()
        {
            _sessions._metrics.SessionSetUp(_sessions._transport, _sessions._role, _sessions._clock.GetElapsedTime(_started));
            var open = new Open(_sessions, _activity?.Context ?? default);
            _activity?.Dispose();
            return open;
        }

        /// <summary>The session could not be set up.</summary>
        public void Failed(Exception failure)
        {
            _sessions._metrics.SessionSetUp(_sessions._transport, _sessions._role, _sessions._clock.GetElapsedTime(_started), failure);
            _activity.Fail(failure);
            _activity?.Dispose();
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _activity?.Dispose();
            _ambient.Dispose();
        }
    }

    /// <summary>One open session, counted until it is disposed, however many times that is.</summary>
    public sealed class Open : IDisposable
    {
        private readonly SnmpSessionTelemetry _sessions;
        private readonly ActivityContext _setup;
        private int _closed;

        internal Open(SnmpSessionTelemetry sessions, ActivityContext setup)
        {
            _sessions = sessions;
            _setup = setup;
            sessions._metrics.SessionsOpen(sessions._transport, sessions._role, +1);
        }

        /// <summary>The operation now running uses this session: its span links to the session's, once.</summary>
        public void Used()
        {
            if (_setup != default && SnmpClientTelemetry.Current is { } operation && !operation.Links.Any(link => link.Context == _setup))
                operation.AddLink(new ActivityLink(_setup));
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) _sessions._metrics.SessionsOpen(_sessions._transport, _sessions._role, -1);
        }
    }
}
