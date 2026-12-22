// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>What a listener will hold for peers it has not judged yet</b>: how many connections, how many from one address,
/// how long each may say nothing, and how large a message may be. One record, as Kestrel's <c>KestrelServerLimits</c>
/// is one, so an operator reads and sets a listener's bounds in one place and every stream listener (TCP, TLS) is
/// bounded by the same words.
/// </summary>
/// <remarks>
/// The defaults are generous to a manager and close a peer that is not one: a manager connects to ask, asks in whole
/// messages, and reconnects when a session it left idle has gone. A connection that sends one message and then holds
/// its slot forever, or a thousand of them from one host, is not a manager.
/// </remarks>
public sealed record SnmpServerLimits
{
    /// <summary>The limits a listener given none is bounded by.</summary>
    public static SnmpServerLimits Default { get; } = new();

    /// <summary>
    /// The most connections served at once; 1024 by default. Past it the listener stops accepting until one ends, and
    /// the operating system's backlog holds or refuses the rest.
    /// </summary>
    public int MaxConnections { get; init; } = 1024;

    /// <summary>
    /// The most connections served at once from one address; 64 by default. One more is closed as it is accepted
    /// (1615), so one host cannot take every slot <see cref="MaxConnections"/> allows.
    /// </summary>
    public int MaxConnectionsPerAddress { get; init; } = 64;

    /// <summary>
    /// How long a connection has, from accept, to be admitted (a TLS handshake) and to send its first whole message;
    /// ten seconds by default.
    /// </summary>
    public TimeSpan AdmissionTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a connection may say nothing between messages before it is closed (1618); five minutes by default.
    /// A manager whose session was closed for idleness opens another on its next request.
    /// </summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a message that has begun has to arrive whole; ten seconds by default.</summary>
    public TimeSpan MessageTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The largest message accepted from a stream, in octets; 1 MiB by default, far past any agent's msgMaxSize.</summary>
    public int MaxMessageSize { get; init; } = 1 << 20;

    /// <summary>These limits, or the reason they cannot bound a listener.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A count is not positive, or a duration is not.</exception>
    internal SnmpServerLimits Validated()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConnections);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConnectionsPerAddress);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxMessageSize, 484);                    // RFC 3412 §1: every engine takes 484
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(AdmissionTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(IdleTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MessageTimeout, TimeSpan.Zero);
        return this;
    }
}
