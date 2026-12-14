// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Serving what you captured.</b> A variable set read off a real device is served straight back, which
/// makes a simulator out of a snapshot and needs no second model of anything.
/// </summary>
/// <remarks>
/// This is the loop the whole design closes: the MIB describes the tree, a walk materialises one target's
/// slice of it into a <see cref="SnmpVariableSet"/>, and <c>Serve</c> re-materialises that slice as
/// something another manager can read. A test rig, a proxy and a simulator are the same verb.
/// </remarks>
public static class SnmpServe
{
    /// <summary>Serve these variables on a UDP port.</summary>
    /// <param name="values">What to serve.</param>
    /// <param name="bind">Where to listen; an ephemeral port when the port is zero.</param>
    /// <param name="community">Who may read it, or <see langword="null"/> to answer anyone.</param>
    /// <param name="writeCommunity">Who may write it (and read it); no one when <see langword="null"/>.</param>
    /// <param name="codec">How a message becomes bytes.</param>
    /// <param name="logger">Where a bad datagram is reported.</param>
    public static ISnmpListener Serve(
        this SnmpVariableSet values,
        IPEndPoint? bind = null,
        string? community = null,
        string? writeCommunity = null,
        ISnmpCodec? codec = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        return new SnmpAgent(values, community, writeCommunity).Serve(bind, codec, logger);
    }

    /// <summary>Serve an agent of your own on a UDP port.</summary>
    /// <param name="agent">What answers the requests.</param>
    /// <param name="bind">Where to listen.</param>
    /// <param name="codec">How a message becomes bytes.</param>
    /// <param name="logger">Where a bad datagram is reported.</param>
    public static ISnmpListener Serve(
        this ISnmpAgent agent,
        IPEndPoint? bind = null,
        ISnmpCodec? codec = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return new UdpSnmpListener(agent, bind ?? new IPEndPoint(IPAddress.Loopback, 0), codec, logger: logger);
    }

    /// <summary>Serve a twin: what it holds now, and whatever it is fed after, answered on a socket.</summary>
    /// <param name="twin">The twin.</param>
    /// <param name="bind">Where to listen; any free loopback port when <see langword="null"/>.</param>
    /// <param name="community">The community it answers reads from; anyone when <see langword="null"/>.</param>
    /// <param name="writeCommunity">Who may write it (and read it); no one when <see langword="null"/>.</param>
    /// <param name="codec">The codec; BER when <see langword="null"/>.</param>
    /// <param name="logger">Where the listener logs.</param>
    public static ISnmpListener Serve(
        this SnmpTwin twin,
        IPEndPoint? bind = null,
        string? community = null,
        string? writeCommunity = null,
        ISnmpCodec? codec = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(twin);
        return new SnmpAgent(twin, community, writeCommunity).Serve(bind, codec, logger);
    }

    /// <summary>
    /// Serve a stream: one twin per target the stream reports, each on its own socket, fed for as long as the
    /// stream runs. Over the plane this is the proxy farm; over a replay it is the network as it was.
    /// </summary>
    /// <param name="samples">The stream.</param>
    /// <param name="bind">Where a target's twin listens, by target name; any free loopback port when <see langword="null"/>.</param>
    /// <param name="community">The community every twin answers; anyone when <see langword="null"/>.</param>
    /// <param name="mib">The names the twins answer in.</param>
    /// <param name="codec">The codec; BER when <see langword="null"/>.</param>
    /// <param name="logger">Where the listeners log.</param>
    public static SnmpServedTwins Serve(
        this IAsyncEnumerable<SnmpVariableSample> samples,
        Func<string, IPEndPoint>? bind = null,
        string? community = null,
        SnmpMib? mib = null,
        ISnmpCodec? codec = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return new SnmpServedTwins(samples, bind ?? (_ => new IPEndPoint(IPAddress.Loopback, 0)), community, mib ?? SnmpMib.Default, codec, logger);
    }
}
