// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.NetworkInformation;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// What a probe of a target found: whether the host answers a ping, whether the agent answers SNMP, and
/// what it said about itself.
/// </summary>
/// <param name="Target">The target's name.</param>
/// <param name="EndPoint">The address it was probed at.</param>
/// <param name="Reachable">Whether the host answered an ICMP echo; <see langword="false"/> too where ICMP could not be sent.</param>
/// <param name="PingRoundTrip">The echo's round trip, when it answered.</param>
/// <param name="Answers">Whether the agent answered a read of <c>sysName.0</c> and <c>sysUpTime.0</c>.</param>
/// <param name="RoundTrip">How long that read took, when it answered.</param>
/// <param name="SysName">What the agent calls itself.</param>
/// <param name="UpTime">How long the agent has been up.</param>
/// <param name="Error">Why it did not answer, or what was wrong with what it said.</param>
public sealed record SnmpTargetProbe(
    string Target,
    IPEndPoint EndPoint,
    bool Reachable,
    TimeSpan? PingRoundTrip,
    bool Answers,
    TimeSpan? RoundTrip,
    string? SysName,
    TimeSpan? UpTime,
    string? Error)
{
    /// <summary>
    /// Whether an ICMP echo could be sent from this host at all. <see langword="false"/> where it could not -- no
    /// capability, no ping utility -- and then <see cref="Reachable"/> is not an answer, because nothing was asked:
    /// a surface that shows it shows "unknown", and the SNMP answer decides.
    /// </summary>
    public bool Pinged { get; init; } = true;
}

/// <summary>
/// <b>Is it there, and is it an agent?</b> The first two questions about a device, answered the framework's
/// way: <see cref="Ping"/> for the host, then one read through the container's channel factory for the agent,
/// so the probe speaks exactly as the tree would — same resolution, same words, same substrate.
/// </summary>
public static class SnmpProbe
{
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid SysUpTime = Oid.Parse("1.3.6.1.2.1.1.3.0");

    /// <summary>Probe a target.</summary>
    /// <param name="target">Which; a name resolves as the tree would resolve it.</param>
    /// <param name="channels">The container's factory, so the read is the tree's kind of read.</param>
    /// <param name="clock">The clock the round trip is measured on; the system clock by default.</param>
    /// <param name="cancellationToken">Ends the probe.</param>
    public static async Task<SnmpTargetProbe> ProbeAsync(SnmpTarget target, ISnmpChannelFactory channels, TimeProvider? clock = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(channels);
        clock ??= TimeProvider.System;

        ISnmpChannel channel = channels.Create(target);
        await using (channel.ConfigureAwait(false))
        {
            return await ProbeAsync(target, channel, clock, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Only whether it is an agent, and which: a sweep's question, with no ping first.</summary>
    internal static async Task<SnmpTargetProbe> AskAsync(SnmpTarget target, ISnmpChannelFactory channels, CancellationToken cancellationToken)
    {
        ISnmpChannel channel = channels.Create(target);
        await using (channel.ConfigureAwait(false))
        {
            return await ReadAsync(target, channel, TimeProvider.System, reachable: false, pinged: false, pingRoundTrip: null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Probe through a channel the caller already owns, including its configured transport and policies.</summary>
    /// <param name="channel">The channel to probe.</param>
    /// <param name="cancellationToken">Ends the probe.</param>
    public static Task<SnmpTargetProbe> ProbeAsync(this ISnmpChannel channel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return ProbeAsync(channel.Target, channel, TimeProvider.System, cancellationToken);
    }

    private static async Task<SnmpTargetProbe> ProbeAsync(SnmpTarget target, ISnmpChannel channel, TimeProvider clock, CancellationToken cancellationToken)
    {
        IPEndPoint endPoint = channel.Target.ResolvedEndPoint;

        bool reachable = false, pinged = true;
        TimeSpan? pingRoundTrip = null;
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(endPoint.Address, target.Timeout, cancellationToken: cancellationToken).ConfigureAwait(false);
            reachable = reply.Status == IPStatus.Success;
            if (reachable) pingRoundTrip = TimeSpan.FromMilliseconds(reply.RoundtripTime);
        }
        catch (PingException)
        {
            // No ICMP from here -- a container without the capability, a host that forbids it. The SNMP answer decides.
            pinged = false;
        }
        catch (PlatformNotSupportedException)
        {
            // Unprivileged on Unix, .NET pings through the system's ping utility, and a slim container or a locked-down
            // host has none: the same "no ICMP from here", said differently. Found by the lab's runner, which has none.
            pinged = false;
        }

        return await ReadAsync(target, channel, clock, reachable, pinged, pingRoundTrip, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SnmpTargetProbe> ReadAsync(SnmpTarget target, ISnmpChannel channel, TimeProvider clock, bool reachable, bool pinged, TimeSpan? pingRoundTrip, CancellationToken cancellationToken)
    {
        IPEndPoint endPoint = channel.Target.ResolvedEndPoint;
        long started = clock.GetTimestamp();
        try
        {
            SnmpVariableSet read = await channel.GetVariablesAsync([SysName.ToString(), SysUpTime.ToString()], cancellationToken: cancellationToken).ConfigureAwait(false);
            TimeSpan roundTrip = clock.GetElapsedTime(started);
            // It answered, whatever it said: an answer of the wrong type is a column left empty and said in Error, never a
            // probe that throws and takes the rest of a sweep with it (beta PSX-009).
            string? name = read.TryGetValue(SysName.ToString(), out SnmpValue named) && !named.IsException ? named.ToString() : null;
            bool timed = read.TryGetValue(SysUpTime.ToString(), out SnmpValue up) && !up.IsException;
            return new SnmpTargetProbe(
                target.Name, endPoint, reachable, pingRoundTrip, Answers: true, roundTrip, name,
                timed && up.Type is SmiType.TimeTicks ? up.As<TimeSpan>() : null,
                Error: timed && up.Type is not SmiType.TimeTicks ? $"it answered sysUpTime.0 with {up.Type}, where its MIB says TimeTicks" : null)
            { Pinged = pinged };
        }
        catch (SnmpException failure)
        {
            return new SnmpTargetProbe(target.Name, endPoint, reachable, pingRoundTrip, Answers: false, RoundTrip: null, SysName: null, UpTime: null, failure.Message) { Pinged = pinged };
        }
    }
}
