// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>One line a window for what anyone on the network can make an agent say.</b> An undecodable datagram or a refused
/// v3 message is said at Warning, and a sender who sends a hundred thousand a second would write a hundred thousand lines
/// a second (beta SEC-005): the first of a window is said, the rest are counted, and the next one said after the window
/// first says how many were held (event 1623). The counters that RFC 3414's usmStats keep go on counting every one.
/// </summary>
/// <remarks>
/// One gate per event and per listener, not per source: a flood's sources are whatever the sender writes, and a table of
/// them would be the next thing to exhaust. Lock-free: a datagram's worker never waits on another's logging.
/// Log sampling (<c>Microsoft.Extensions.Telemetry</c>) is the host's, applies to every category alike and says nothing
/// of what it dropped; this is the agent's own account of its own refusals.
/// </remarks>
internal sealed partial class SnmpLogGate(int eventId, TimeProvider? clock = null)
{
    /// <summary>How long a gate stays shut after it said one.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long _opensAt = long.MinValue;
    private long _held;

    /// <summary>
    /// Whether this occurrence is to be said; when it is, and others were held since the last one said, that is said first.
    /// </summary>
    /// <param name="logger">Where the held count is said.</param>
    public bool Admit(ILogger? logger)
    {
        if (logger is null) return false;
        long now = _clock.GetTimestamp();
        long opensAt = Volatile.Read(ref _opensAt);
        if (now < opensAt || Interlocked.CompareExchange(ref _opensAt, now + (long)(Window.TotalSeconds * _clock.TimestampFrequency), opensAt) != opensAt)
        {
            Interlocked.Increment(ref _held);
            return false;
        }

        if (Interlocked.Exchange(ref _held, 0) is > 0 and long held) Held(logger, held, eventId, Window.TotalSeconds);
        return true;
    }

    [LoggerMessage(EventId = 1623, Level = LogLevel.Warning, Message = "{Held} more like event {EventId} were not said in the {Window:0}s after the last one was; the counters count every one")]
    private static partial void Held(ILogger logger, long held, int eventId, double window);
}
