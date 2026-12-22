// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>One span and one duration per operation a channel is asked for</b> — a GET, a SET, a whole walk — whatever version
/// it speaks and whatever carries it. The operation is the caller's unit: the datagrams it took, a GET split to fit or a
/// walk's pages, are counted on its span, and a retransmit is an event on it, as OpenTelemetry's RPC conventions have a
/// client span cover the call with its retries.
/// </summary>
/// <remarks>
/// Both channels hold one. Nothing is wrapped and nothing is built for a stream nobody is listening to: the operation is
/// then the channel's own stream, handed back as it is.
/// </remarks>
internal sealed class SnmpClientTelemetry(SnmpTarget target, ISnmpExchange exchange, FathomMetrics? metrics, TimeProvider clock)
{
    private readonly FathomMetrics _metrics = metrics ?? FathomMetrics.Unhosted;

    private bool Listening => _metrics.Measuring || FathomTracing.Source.HasListeners();

    /// <summary>An operation's samples, measured as they are read.</summary>
    /// <param name="operation">Its span's name: <see cref="FathomTelemetryNames.SpanGet"/>….</param>
    /// <param name="samples">What it answers.</param>
    public IAsyncEnumerable<SnmpVariableSample> Operation(string operation, IAsyncEnumerable<SnmpVariableSample> samples)
        => Listening ? ObservedAsync(operation, samples) : samples;

    /// <summary>An operation that answers once.</summary>
    /// <param name="operation">Its span's name.</param>
    /// <param name="run">The operation.</param>
    public async Task<T> OperationAsync<T>(string operation, Func<Task<T>> run)
    {
        if (!Listening) return await run().ConfigureAwait(false);

        using Activity? activity = Start(operation);
        long started = clock.GetTimestamp();
        try
        {
            T answer = await run().ConfigureAwait(false);
            _metrics.Operated(operation, target, Transport, clock.GetElapsedTime(started));
            return answer;
        }
        catch (Exception failure)
        {
            _metrics.Operated(operation, target, Transport, clock.GetElapsedTime(started), failure);
            activity.Fail(failure);
            throw;
        }
    }

    /// <summary>A notification going out: a producer span, and a count of what was sent, or not and why.</summary>
    /// <param name="notification">What is sent.</param>
    /// <param name="version">The version it leaves at.</param>
    /// <param name="send">The sending; <see langword="false"/> when an inform was not acknowledged.</param>
    public async Task<bool> NotifyAsync(SnmpNotification notification, SnmpVersion version, Func<Task<bool>> send)
    {
        bool inform = notification.IsInform;
        using Activity? activity = Start(inform ? FathomTelemetryNames.SpanInform : FathomTelemetryNames.SpanTrap, ActivityKind.Producer, version);
        activity?.SetTag(FathomTelemetryNames.TagTrapOid, notification.TrapOid.ToString());
        try
        {
            bool sent = await send().ConfigureAwait(false);
            // The one way it answers false: an inform nobody acknowledged, after its last retransmit.
            _metrics.NotificationSent(inform, version, Transport, target, sent ? null : FathomErrorType.Timeout);
            if (!sent) activity?.SetTag(FathomTelemetryNames.TagErrorType, FathomErrorType.Timeout).SetStatus(ActivityStatusCode.Error, "the inform was not acknowledged");
            return sent;
        }
        catch (Exception failure)
        {
            _metrics.NotificationSent(inform, version, Transport, target, FathomErrorType.Of(failure));
            activity.Fail(failure);
            throw;
        }
    }

    /// <summary>A request is sent again: counted, and an event on the operation whose request it is.</summary>
    /// <param name="metrics">Where it is counted.</param>
    /// <param name="target">Who did not answer.</param>
    /// <param name="attempt">Which retransmit, from 1.</param>
    public static void Retransmitted(FathomMetrics? metrics, SnmpTarget target, int attempt)
    {
        metrics?.Retransmitted(target);
        Current?.AddEvent(new ActivityEvent(FathomTelemetryNames.EventRetransmit, tags: new ActivityTagsCollection { [FathomTelemetryNames.TagAttempt] = attempt }));
    }

    /// <summary>A request is sent again, by the sender this measures.</summary>
    public void Retransmitted(int attempt) => Retransmitted(_metrics, target, attempt);

    /// <summary>One request of an operation is being waited on, until disposed: counted as active, and on the operation's span.</summary>
    public FathomMetrics.ActiveRequest Request()
    {
        if (Current is { IsAllDataRequested: true } activity)
            activity.SetTag(FathomTelemetryNames.TagRequests, activity.GetTagItem(FathomTelemetryNames.TagRequests) is int already ? already + 1 : 1);
        return _metrics.Requesting();
    }

    /// <summary>
    /// The operation's own span, when it is the ambient one. When this source is not listened to the ambient span is the
    /// caller's -- a web request's, say -- and nothing of the wire is written on it.
    /// </summary>
    public static Activity? Current => Activity.Current is { } ambient && ReferenceEquals(ambient.Source, FathomTracing.Source) ? ambient : null;

    // The duration is the time spent waiting on the stream, not the time its reader took between samples: a walk whose
    // rows are written to a slow database is not a slow device.
    private async IAsyncEnumerable<SnmpVariableSample> ObservedAsync(
        string operation, IAsyncEnumerable<SnmpVariableSample> samples, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using Activity? activity = Start(operation);
        TimeSpan took = TimeSpan.Zero;
        Exception? failure = null;
        IAsyncEnumerator<SnmpVariableSample> reading = samples.GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                SnmpVariableSample sample;
                long asked = clock.GetTimestamp();
                try
                {
                    // Every resumption runs under its caller's ambient span, not the one this iterator left off with: what
                    // an iterator sets is undone when it yields. So the operation's span is made current for each step.
                    if (activity is not null) Activity.Current = activity;
                    if (!await reading.MoveNextAsync().ConfigureAwait(false)) break;
                    sample = reading.Current;
                }
                catch (Exception thrown)
                {
                    failure = thrown;
                    throw;
                }
                finally
                {
                    took += clock.GetElapsedTime(asked);
                }

                yield return sample;
            }
        }
        finally
        {
            // Reached by the end, by a failure, and by a reader that stopped early, which is a success as far as it went.
            await reading.DisposeAsync().ConfigureAwait(false);
            _metrics.Operated(operation, target, Transport, took, failure);
            if (failure is not null) activity.Fail(failure);
        }
    }

    private string? Transport => (exchange as ISnmpTransport)?.Transport;

    // The tags a sampler may decide by are there when it is asked.
    private Activity? Start(string operation, ActivityKind kind = ActivityKind.Client, SnmpVersion? version = null)
    {
        if (!FathomTracing.Source.HasListeners()) return null;
        var tags = new TagList
        {
            { FathomTelemetryNames.TagTarget, target.Name },
            { FathomTelemetryNames.TagServerAddress, target.ResolvedEndPoint.Address.ToString() },
            { FathomTelemetryNames.TagServerPort, target.ResolvedEndPoint.Port },
            { FathomTelemetryNames.TagVersion, FathomMetrics.VersionOf(version ?? target.Version) },
        };
        if (Transport is { } transport) tags.Add(FathomTelemetryNames.TagNetworkTransport, transport);
        return FathomTracing.Source.StartActivity(operation, kind, parentContext: default, tags);
    }
}

/// <summary>
/// What carries an exchange's messages, as the semantic conventions' <c>network.transport</c> says it: <c>udp</c>, also
/// beneath DTLS, or <c>tcp</c>, also beneath TLS. A capability beside <see cref="ISnmpExchange"/>, as
/// <see cref="ISnmpVettedExchange"/> is: an exchange of a caller's own owes nothing, and its spans leave the tag out.
/// </summary>
internal interface ISnmpTransport
{
    /// <summary>The transport's word.</summary>
    string? Transport { get; }
}
