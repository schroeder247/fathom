// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The wire, as a node.</b> A channel is an <see cref="ISnmpQueryable"/> like every tier above it, so the
/// composite reaches the metal without changing vocabulary — a decorator written for a scope composes here,
/// and a caller descending the tree never meets a second shape.
/// </summary>
/// <remarks>
/// <para>
/// It <b>yields</b>. The SDK this replaces returned <c>Task&lt;IReadOnlyList&lt;Varbind&gt;&gt;</c>, which
/// meant a walk of ten thousand rows materialised before the caller saw the first one, and a wide read
/// could not begin work until the slowest object in the batch came back. A stream here is what makes the
/// stream above it honest.
/// </para>
/// <para>
/// Below this interface the vocabulary changes to the protocol's, and that is deliberate: one PDU is one
/// round trip, and pretending otherwise would lie about the wire. <see cref="ISnmpExchange"/> is where that
/// boundary sits.
/// </para>
/// <para>
/// <b>Threads and ownership.</b> A channel is safe to share: any number of callers may read and write through one
/// at once, each request carrying its own request ID that the exchange beneath answers by. It is cheap, and holds no
/// socket of its own: the sockets, the v3 engine state and the target's breaker belong to the <see cref="SnmpEngine"/>
/// that minted it, so disposing a channel closes none of them. A channel a factory or an engine minted for you is
/// yours to dispose; one a container injected by name is the container's, and disposing it ends nothing.
/// </para>
/// </remarks>
public interface ISnmpChannel : ISnmpQueryable, ISnmpWritable, IAsyncDisposable
{
    /// <summary>Whose values this channel carries.</summary>
    SnmpTarget Target { get; }

    /// <summary>
    /// <b>One GETNEXT</b> (RFC 3416 §4.2.2): the lexicographic successor of each object, in one PDU — what
    /// <c>snmpgetnext</c> asks. A walk is this verb in a loop; this is the single step, for the caller who
    /// wants exactly one.
    /// </summary>
    /// <param name="objects">The objects whose successors to read; an object need not exist to have one.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default);

    /// <summary>
    /// <b>One GETBULK</b> (RFC 3416 §4.2.3): the first <paramref name="nonRepeaters"/> objects answered with one
    /// successor each, the rest with up to <paramref name="maxRepetitions"/> successors, interleaved row by row —
    /// what <c>snmpbulkget -Cn -Cr</c> asks. v2c and v3 only: RFC 1157 has no such PDU, and a v1 channel throws
    /// <see cref="NotSupportedException"/> rather than send one.
    /// </summary>
    /// <param name="objects">The objects whose successors to read.</param>
    /// <param name="nonRepeaters">How many of the leading objects are read once (the PDU's non-repeaters).</param>
    /// <param name="maxRepetitions">How many successors each remaining object is read for (the PDU's max-repetitions).</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
        IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default);
}

/// <summary>
/// An exchange that authenticates the peer and provides integrity and privacy for every message.
/// Implement this contract on a secure transport or its decorators to use <see cref="TsmCodec"/>
/// with <see cref="SnmpEngine"/>. The engine relies on the transport for all three guarantees.
/// </summary>
public interface ISnmpSecureExchange : ISnmpExchange;

/// <summary>
/// <b>One request, one reply.</b> The protocol boundary: below here a PDU is a round trip and the shape is
/// request/response, because that is what UDP and RFC 3416 actually are.
/// </summary>
/// <remarks>
/// Correlation, retransmission, the in-flight bound and socket multiplexing all live behind this — a caller
/// hands over bytes and a request id and gets bytes back, and never learns how many sockets served it.
/// </remarks>
public interface ISnmpExchange : IAsyncDisposable
{
    /// <summary>Send <paramref name="request"/> and wait for the reply carrying <paramref name="requestId"/>.</summary>
    /// <param name="request">The encoded PDU.</param>
    /// <param name="requestId">The id the reply must echo — how a reply is matched to its question.</param>
    /// <param name="target">Where to send it.</param>
    /// <param name="timeout">How long to wait before this attempt is spent.</param>
    /// <param name="cancellationToken">A cancellation token, which aborts the socket operation.</param>
    ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
        ReadOnlyMemory<byte> request,
        int requestId,
        IPEndPoint target,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Send <paramref name="datagram"/> and do not wait for anything.
    /// </summary>
    /// <remarks>
    /// A trap is unconfirmed by definition (RFC 3416 §4.2.6): nothing comes back, and waiting for a reply
    /// that will never arrive would turn every notification into a timeout. An inform is confirmed and goes
    /// through <see cref="ExchangeAsync"/> instead, which is the whole difference between the two.
    /// </remarks>
    /// <param name="datagram">The encoded message.</param>
    /// <param name="target">Where to send it.</param>
    /// <param name="cancellationToken">A cancellation token, which aborts the socket operation.</param>
    ValueTask SendAsync(
        ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default);
}
